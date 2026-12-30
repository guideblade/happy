using System.Globalization;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Happy.Desktop;

// This identifies what the user agreed to install. It is never release evidence.
internal sealed record UpdateTarget(Version Version, long Size, string Hash, string Ticket)
{
    internal string Encode() => FormattableString.Invariant($"{Version}|{Size}|{Hash}|{Ticket}");

    internal static UpdateTarget Parse(string request)
    {
        if (
            request.Split('|') is not [var tag, var length, var hash, var ticket]
            || !Version.TryParse(tag, out var version)
            || version.Build < 0
            || version.Revision != -1
            || version.ToString() != tag
            || !long.TryParse(
                length,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out long size
            )
            || size is <= 0 or > AppRelease.MaxBytes
            || hash.Length != 64
            || !hash.All(char.IsAsciiHexDigit)
            || !Guid.TryParseExact(ticket, "N", out var id)
            || id.ToString("N") != ticket
        )
            throw new InvalidDataException();
        return new(version, size, hash, ticket);
    }

    internal AppRelease Check(AppRelease? fresh, Version installed, bool early, DateTimeOffset now)
    {
        if (
            fresh == null
            || fresh.Version != Version
            || Version <= installed
            || fresh.Size != Size
            || !fresh.Hash.Equals(Hash, StringComparison.OrdinalIgnoreCase)
            || fresh.Commit == null
            || fresh.TagObject == null
            || !fresh.IsAvailable(now)
            || fresh.Published > now
            || !fresh.Urgent && !early && fresh.Published.AddHours(1) > now
        )
            throw new InvalidDataException();
        return fresh;
    }
}

// Only the authenticated service calls Install. Never open a path supplied by an
// editor, run its copy of Setup, or let it choose a URL, signing key or switches.
internal static class MachineUpdate
{
    static readonly string ProgramFiles = Environment.GetFolderPath(
        Environment.SpecialFolder.ProgramFiles
    );
    internal static readonly string App = Path.Combine(ProgramFiles, "Happy");
    static readonly object Slot = new();

    internal static Version Installed()
    {
        var editor = Path.Combine(App, "Happy.dll");
        if (
            !Path.IsPathFullyQualified(ProgramFiles)
            || File.GetAttributes(ProgramFiles).HasFlag(FileAttributes.ReparsePoint)
            || File.GetAttributes(App).HasFlag(FileAttributes.ReparsePoint)
            || File.GetAttributes(editor).HasFlag(FileAttributes.ReparsePoint)
        )
            throw new InvalidDataException();
        var file = FileVersionInfo.GetVersionInfo(editor);
        if (file.ProductName != "Happy" || file.FileVersion == null)
            throw new InvalidDataException();
        return new Version(file.FileMajorPart, file.FileMinorPart, file.FileBuildPart);
    }

    // Both processes create their own fixed staging directory. The service
    // grants no access to the controller, even temporarily during a download.
    internal static string ProtectedFolder(string path)
    {
        var stage = new DirectoryInfo(path);
        using var user = WindowsIdentity.GetCurrent();
        var acl = new DirectorySecurity();
        acl.SetAccessRuleProtection(true, false);
        acl.SetOwner(user.User!);
        foreach (
            var account in new[]
            {
                user.User!,
                new SecurityIdentifier(
                    user.IsSystem
                        ? WellKnownSidType.BuiltinAdministratorsSid
                        : WellKnownSidType.LocalSystemSid,
                    null
                ),
            }
        )
            acl.AddAccessRule(
                new FileSystemAccessRule(
                    account,
                    FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                    PropagationFlags.None,
                    AccessControlType.Allow
                )
            );
        if (!stage.Exists)
            stage.Create(acl);
        stage.Refresh();
        if (stage.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new UnauthorizedAccessException();
        var actual = stage.GetAccessControl();
        if (
            actual.GetOwner(typeof(SecurityIdentifier)) is not SecurityIdentifier owner
            || owner != user.User
            || actual.GetSecurityDescriptorSddlForm(AccessControlSections.Access)
                != acl.GetSecurityDescriptorSddlForm(AccessControlSections.Access)
        )
            throw new UnauthorizedAccessException();
        return stage.FullName;
    }

    internal static void CheckProduct(string path, Version expected)
    {
        // Inno Setup pads the textual version resources with spaces.
        var file = FileVersionInfo.GetVersionInfo(path);
        if (
            file.ProductName?.TrimEnd(' ') != "Happy"
            || file.FileDescription?.TrimEnd(' ') != "Happy Setup"
            || file.ProductVersion?.TrimEnd(' ') != expected.ToString()
            || file.FileMajorPart != expected.Major
            || file.FileMinorPart != expected.Minor
            || file.FileBuildPart != expected.Build
            || file.FilePrivatePart != 0
        )
            throw new InvalidDataException();
    }

    internal static int Install(
        string request,
        Stream pipe,
        Func<Func<int>, int> authorize,
        CancellationToken stop
    )
    {
        using var account = WindowsIdentity.GetCurrent();
        if (!account.IsSystem)
            return 5;
        if (!Monitor.TryEnter(Slot))
            return 1618;
        try
        {
            var target = UpdateTarget.Parse(request);
            if (Installed() != AppUpdates.Current || target.Version <= AppUpdates.Current)
                return 13;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
            timeout.CancelAfter(TimeSpan.FromMinutes(2));
            return Stage(
                    target,
                    pipe,
                    ProtectedFolder(Path.Combine(ProgramFiles, "Happy Update")),
                    async token => (await AppUpdates.Check(token).ConfigureAwait(false)).Release,
                    authorize,
                    Installed,
                    Machine.EarlyUpdatesEnabled,
                    CheckProduct,
                    start =>
                    {
                        using var setup = Process.Start(start) ?? throw new IOException();
                        return 0;
                    },
                    timeout.Token
                )
                .GetAwaiter()
                .GetResult();
        }
        catch (InvalidDataException)
        {
            return 13;
        }
        catch (System.Net.Http.HttpRequestException)
        {
            return 12029;
        }
        finally
        {
            Monitor.Exit(Slot);
        }
    }

    // The configuration mutex belongs only to the final authorization and launch.
    // Network, transfer and editor waits must not stall routing or recovery.
    internal static async Task<int> Stage(
        UpdateTarget target,
        Stream pipe,
        string folder,
        Func<CancellationToken, Task<AppRelease?>> discover,
        Func<Func<int>, int> authorize,
        Func<Version> installed,
        Func<bool> early,
        Action<string, Version> checkProduct,
        Func<ProcessStartInfo, int> launch,
        CancellationToken token
    )
    {
        string pending = Path.Combine(folder, "pending.bin");
        string setup = Path.Combine(folder, "Happy-Setup.exe");
        File.Delete(pending);
        try
        {
            await using (
                var output = new FileStream(
                    pending,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    65536,
                    true
                )
            )
            {
                byte[] block = new byte[65536];
                for (long remaining = target.Size; remaining > 0; )
                {
                    var chunk = block.AsMemory(0, (int)Math.Min(remaining, block.Length));
                    await pipe.ReadExactlyAsync(chunk, token).ConfigureAwait(false);
                    await output.WriteAsync(chunk, token).ConfigureAwait(false);
                    remaining -= chunk.Length;
                }
                output.Flush(true);
            }

            // Independent live latest/tag/ancestry check and signature verification
            // with the release key compiled into the installed broker.
            var fresh = await discover(token).ConfigureAwait(false);
            var release = target.Check(fresh, installed(), early(), DateTimeOffset.UtcNow);
            long verified = Stopwatch.GetTimestamp();
            using (await release.OpenVerified(pending, token).ConfigureAwait(false))
            {
                // Only parse the PE resources once the bytes match a signed digest.
                checkProduct(pending, release.Version);
                // A fresh challenge prevents trailing upload data, a previous
                // approval or a broken pipe from committing this installation.
                byte[] challenge = RandomNumberGenerator.GetBytes(16);
                await pipe.WriteAsync("UPD1"u8.ToArray(), token).ConfigureAwait(false);
                await pipe.WriteAsync(challenge, token).ConfigureAwait(false);
                var reply = new byte[challenge.Length];
                await pipe.ReadExactlyAsync(reply, token).ConfigureAwait(false);
                if (!challenge.AsSpan().SequenceEqual(reply))
                    throw new InvalidDataException();
            }
            File.Move(pending, setup, true);
            using var installer = await release
                .VerifyInstaller(folder, token)
                .ConfigureAwait(false);
            return authorize(() =>
            {
                token.ThrowIfCancellationRequested();
                if (Stopwatch.GetElapsedTime(verified) > TimeSpan.FromSeconds(45))
                    return 13;
                target.Check(release, installed(), early(), DateTimeOffset.UtcNow);
                return launch(
                    new ProcessStartInfo(installer.Name)
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        WorkingDirectory = folder,
                        ArgumentList =
                        {
                            "/VERYSILENT",
                            "/NORESTART",
                            "/SUPPRESSMSGBOXES",
                            "/SP-",
                            "/HAPPYMACHINE=1",
                            "/HAPPYDISPATCH=" + target.Ticket,
                        },
                    }
                );
            });
        }
        finally
        {
            File.Delete(pending);
        }
    }
}
