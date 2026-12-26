global using System.Security.Cryptography;
global using System.Text.Json;
global using System.Text.Json.Nodes;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using Happy.Core;

namespace Happy.RuleWorker;

static class RuleHost
{
    static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        "RouteLock",
        "Private"
    );
    static readonly string Config = Path.Combine(Folder, "config.bin");
    static readonly string Root = Path.GetDirectoryName(Folder)!;

    static RouterHeartbeat Status() =>
        RouterHeartbeat.Read(Path.Combine(Root, "status.txt"), out _);

    static bool Check(string json)
    {
        using var proc = Process.Start(
            new ProcessStartInfo(
                Path.Combine(Folder, "sing-box.exe"),
                "check --disable-color -c stdin"
            )
            {
                WorkingDirectory = Folder,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false),
            }
        )!;
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
        try
        {
            var write = proc.StandardInput.WriteAsync(json);
            if (!write.Wait(4500))
                return false;
            proc.StandardInput.Close();
            return proc.WaitForExit(4500) && proc.ExitCode == 0;
        }
        finally
        {
            if (!proc.HasExited)
                proc.Kill();
        }
    }

    static bool Reload(string expected, string state)
    {
        try
        {
            var previous = Status();
            if (previous.Mode == "OFF")
                return false;
            using var proc = Process.Start(
                new ProcessStartInfo(Path.Combine(Root, "Guard.exe"), "apply")
                {
                    WorkingDirectory = Root,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                }
            )!;
            if (!proc.WaitForExit(4500) || proc.ExitCode != 0)
                return false;
            return RouterHeartbeat.Confirm(("ON", state, expected), previous, () =>
            {
                Thread.Sleep(350);
                return Status();
            });
        }
        catch { }
        return false;
    }

    static int Apply(RuleUpdate request)
    {
        try
        {
            File.GetAttributes(Path.Combine(Folder, "router-upgrade.json"));
            return RuleUpdate.Recovery;
        }
        catch (FileNotFoundException) { }
        foreach (
            var path in new[]
            {
                Root,
                Folder,
                Config,
                Path.Combine(Folder, "rules.scope"),
                Path.Combine(Folder, "sing-box.exe"),
                Path.Combine(Root, "Guard.exe"),
            }
        )
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                return RuleUpdate.Invalid;
        if (
            !RuleUpdate.Boundary.TryRead(
                File.ReadAllText(Path.Combine(Folder, "rules.scope")),
                request.Scope,
                out var approved
            )
        )
            return RuleUpdate.ScopeChanged;
        // Syntax alone cannot prove SID support or Windows executable matching.
        if (
            request.UserDefaults is { Count: > 0 }
            || request.Rules.Any(rule => rule.UserSid != null || rule.Type == "App")
        )
        {
            using var core = File.OpenRead(Path.Combine(Folder, "sing-box.exe"));
            var installed = Convert.ToHexString(SHA256.HashData(core));
            if (
                installed != RouterVersion.Hash
                || File.ReadAllText(Path.Combine(Root, "ready.txt")) != installed
            )
                return RuleUpdate.Invalid;
        }
        var state = Status();
        if (
            request.Operation == "apply"
            && (state.Launch.Length > 0 || request.ExpectedLaunch != null)
            && (request.ExpectedLaunch != state.Launch || request.ExpectedState != state.State)
        )
            return RuleUpdate.Stale;
        bool stage = request.Operation == "stage";
        if (
            stage
                ? state.Mode != "OFF"
                : state.Mode != "ON"
                    || state.State is not ("DIRECT" or "READY")
                    || request.Previous != state.Revision
        )
            return RuleUpdate.Stale;
        var previous = File.ReadAllBytes(Config);
        var bytes = ProtectedData.Unprotect(previous, null, DataProtectionScope.LocalMachine);
        string old;
        try
        {
            old = Encoding.UTF8.GetString(bytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
        if (!stage && !old.StartsWith(request.Previous + "\n", StringComparison.Ordinal))
            return RuleUpdate.Stale;
        var updated = request.Rewrite(old, approved);
        if (Encoding.UTF8.GetByteCount(updated) > 15990000)
            return RuleUpdate.Invalid;
        var lines = updated.Split('\n', 4);
        if (!Check(lines[1]) || !Check(lines[2]))
            return RuleUpdate.Invalid;
        if (request.Operation == "dry" || old == updated)
            return 0;
        if (old.StartsWith(request.Revision + "\n", StringComparison.Ordinal))
            return RuleUpdate.Stale;
        bytes = Encoding.UTF8.GetBytes(updated);
        byte[] replacement;
        try
        {
            replacement = ProtectedData.Protect(bytes, null, DataProtectionScope.LocalMachine);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
        string temporary = Path.Combine(Folder, Guid.NewGuid().ToString("N") + ".tmp"),
            backup = temporary + ".previous";
        try
        {
            using (
                var f = new FileStream(
                    temporary,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None
                )
            )
            {
                f.Write(replacement);
                f.Flush(true);
            }
            var current = Status();
            if (
                (current with { Sequence = state.Sequence }) != state
                || !File.ReadAllBytes(Config).AsSpan().SequenceEqual(previous)
            )
                return RuleUpdate.Stale;
            File.Replace(temporary, Config, backup);
            if (stage || Reload(request.Revision, state.State))
            {
                try
                {
                    File.Delete(backup);
                }
                catch { }
                return 0;
            }
            try
            {
                File.Move(backup, Config, true);
            }
            catch
            {
                return RuleUpdate.Recovery;
            }
            return Reload(state.Revision, state.State) ? RuleUpdate.Restored : RuleUpdate.Recovery;
        }
        finally
        {
            try
            {
                File.Delete(temporary);
            }
            catch { }
        }
    }

    static async Task<int> Main(string[] args)
    {
        try
        {
            if (
                args.Length != 1
                || !RuleUpdate.Hex(args[0], 64)
                || !WindowsIdentity.GetCurrent().IsSystem
                || !Path.GetFullPath(AppContext.BaseDirectory)
                    .TrimEnd('\\')
                    .Equals(Folder, StringComparison.OrdinalIgnoreCase)
            )
                return 5;
            using var deadline = new CancellationTokenSource(6500);
            using var pipe = new NamedPipeClientStream(
                ".",
                "RouteLock.rules." + args[0],
                PipeDirection.In,
                PipeOptions.Asynchronous,
                TokenImpersonationLevel.Anonymous
            );
            await pipe.ConnectAsync(3000, deadline.Token);
            var length = new byte[4];
            await pipe.ReadExactlyAsync(length, deadline.Token);
            int size = BinaryPrimitives.ReadInt32LittleEndian(length);
            if (size is <= 0 or > RuleUpdate.Limit)
                return RuleUpdate.Invalid;
            var payload = new byte[size];
            await pipe.ReadExactlyAsync(payload, deadline.Token);
            pipe.Close();
            var update = RuleUpdate.Decode(payload, args[0]);
            return Apply(update);
        }
        catch (OperationCanceledException)
        {
            return RuleUpdate.Timeout;
        }
        catch (TimeoutException)
        {
            return RuleUpdate.Timeout;
        }
        catch (Exception)
        {
            return RuleUpdate.Failed;
        }
    }
}
