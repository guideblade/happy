using System.Buffers.Binary;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Windows;

namespace Happy.Desktop;

// The broker and machine installer never need a user's token, profile, session
// or executable path. This helper runs only in the original interactive session.
internal static class UpdateHandoff
{
    static readonly string Editor = Path.Combine(MachineUpdate.App, "Happy.exe");

    static void RequireInteractiveUser()
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (
            !Environment.UserInteractive
            || identity.IsSystem
            || new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)
        )
            throw new UnauthorizedAccessException();
    }

    internal static async Task<int> Start(
        AppRelease release,
        string after,
        string ticket,
        EventWaitHandle ready,
        CancellationToken token
    )
    {
        RequireInteractiveUser();
        if (!Editor.Equals(Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException();
        var target = new UpdateTarget(release.Version, release.Size, release.Hash, ticket);

        // A private, reusable copy avoids mapping any installation file during
        // replacement. This copy is never launched with administrator privileges.
        foreach (string path in new[] { PolicyStore.Home, AppUpdates.Folder })
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException();
        string folder = MachineUpdate.ProtectedFolder(Path.Combine(AppUpdates.Folder, "Handoff"));
        foreach (
            var name in new[]
            {
                "Happy.exe",
                "Happy.dll",
                "Happy.Core.dll",
                "Happy.Windows.dll",
                "Happy.deps.json",
                "Happy.runtimeconfig.json",
            }
        )
        {
            var destination = Path.Combine(folder, name);
            File.Delete(destination);
            using var input = File.OpenRead(Path.Combine(MachineUpdate.App, name));
            using var output = File.Open(
                destination,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None
            );
            input.CopyTo(output);
        }
        token.ThrowIfCancellationRequested();
        using var helper = Process.Start(
            new ProcessStartInfo(Path.Combine(folder, "Happy.exe"))
            {
                UseShellExecute = false,
                WorkingDirectory = folder,
                ArgumentList =
                {
                    "--handoff-update",
                    Environment.ProcessId.ToString(),
                    after,
                    target.Encode(),
                },
            }
        ) ?? throw new IOException();
        long started = Stopwatch.GetTimestamp();
        while (!ready.WaitOne(0))
        {
            if (helper.HasExited)
                return helper.ExitCode == 0 ? 1603 : helper.ExitCode;
            if (Stopwatch.GetElapsedTime(started) > TimeSpan.FromMinutes(2))
                return 1460;
            await Task.Delay(100, token);
        }
        return 0;
    }

    // Setup signals only completion and outcome. These global events convey no
    // authority to install. Editor approval stays in the original session.
    internal static EventWaitHandle ResultEvent(string ticket, bool success)
    {
        using var user = WindowsIdentity.GetCurrent();
        var acl = new EventWaitHandleSecurity();
        acl.SetAccessRuleProtection(true, false);
        acl.SetOwner(user.User!);
        acl.AddAccessRule(
            new EventWaitHandleAccessRule(
                user.User!,
                EventWaitHandleRights.FullControl,
                AccessControlType.Allow
            )
        );
        acl.AddAccessRule(
            new EventWaitHandleAccessRule(
                new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                EventWaitHandleRights.Modify,
                AccessControlType.Allow
            )
        );
        var handle = EventWaitHandleAcl.Create(
            false,
            EventResetMode.ManualReset,
            @"Global\Happy.Setup." + ticket + (success ? ".Success" : ""),
            out bool created,
            acl
        );
        if (created)
            return handle;
        handle.Dispose();
        throw new IOException();
    }

    internal static bool ApprovedExit(string ticket, Func<bool> exited)
    {
        var name = "Happy.Update." + ticket;
        using var ready = EventWaitHandle.OpenExisting(name, EditorReservation.LocalEditor);
        using var approval = EventWaitHandle.OpenExisting(
            name + ".Approved",
            EditorReservation.LocalEditor
        );
        return ready.Set() && exited() && approval.WaitOne(0);
    }

    internal static async Task Upload(
        Stream cache,
        Stream pipe,
        Action confirmAndBackup,
        CancellationToken token
    )
    {
        await cache.CopyToAsync(pipe, token).ConfigureAwait(false);
        var word = new byte[4];
        await pipe.ReadExactlyAsync(word, token).ConfigureAwait(false);
        if (!word.AsSpan().SequenceEqual("UPD1"u8))
        {
            int failure = BinaryPrimitives.ReadInt32LittleEndian(word);
            throw new System.ComponentModel.Win32Exception(failure == 0 ? 13 : failure);
        }
        var challenge = new byte[16];
        await pipe.ReadExactlyAsync(challenge, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        confirmAndBackup();
        await pipe.WriteAsync(challenge, token).ConfigureAwait(false);
    }

    internal static int Run(string[] args)
    {
        bool closed = false;
        try
        {
            RequireInteractiveUser();
            if (
                args is not ["--handoff-update", var parent, var after, var request]
                || after is not ("tray" or "restart" or "exit")
                || !int.TryParse(parent, out int pid)
                || pid <= 0
            )
                return 87;
            var target = UpdateTarget.Parse(request);
            using var self = Process.GetCurrentProcess();
            using var editor = Process.GetProcessById(pid);
            if (
                editor.SessionId != self.SessionId
                || !Editor.Equals(editor.MainModule?.FileName, StringComparison.OrdinalIgnoreCase)
                || editor.HasExited
            )
                return 5;
            using var finished = ResultEvent(target.Ticket, false);
            using var success = ResultEvent(target.Ticket, true);
            using (var gate = EditorReservation.Reserve(PolicyStore.SharedHome, pid, out _))
            {
                if (gate == null)
                    return 1618;
                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
                int result = Broker
                    .SendAsync(
                        new BrokerRequest("install-update", Update: request),
                        async (pipe, token) =>
                        {
                            using var cache = File.OpenRead(
                                Path.Combine(AppUpdates.Folder, "Happy-Setup.exe")
                            );
                            if (cache.Length != target.Size)
                                throw new InvalidDataException();
                            await Upload(
                                    cache,
                                    pipe,
                                    () =>
                                    {
                                        if (
                                            !ApprovedExit(target.Ticket, () =>
                                                editor.WaitForExit(15000)
                                            )
                                        )
                                            throw new OperationCanceledException();
                                        closed = true;
                                        UserBackups.Capture(PolicyStore.Home, update: true);
                                        ReleaseNotes.RememberPreviousInstall();
                                    },
                                    token
                                )
                                .ConfigureAwait(false);
                        },
                        timeout.Token
                    )
                    .GetAwaiter()
                    .GetResult();
                if (result != 0)
                    throw new System.ComponentModel.Win32Exception(result);
                if (
                    !finished.WaitOne(TimeSpan.FromMinutes(10))
                    || !success.WaitOne(0)
                    || MachineUpdate.Installed() != target.Version
                )
                    throw new IOException();
            }

            // Ordinary startup performs migration before showing the editor.
            // On an explicit tray exit perform only that migration and stay closed.
            var start = new ProcessStartInfo(Editor)
            {
                UseShellExecute = false,
                WorkingDirectory = MachineUpdate.App,
            };
            if (after == "exit")
                start.ArgumentList.Add("--migrate-install");
            else if (after == "tray")
                start.ArgumentList.Add("--updated-in-tray");
            using var updated = Process.Start(start) ?? throw new IOException();
            if (after == "exit" && (!updated.WaitForExit(30000) || updated.ExitCode != 0))
                throw new IOException();
            return 0;
        }
        catch (Exception error)
        {
            if (closed)
            {
                UiLanguage.Current.Load();
                MessageBox.Show(
                    Tr(
                        "Happy couldn’t finish the update. Open Happy again or run Setup to repair it."
                    ),
                    "Happy"
                );
            }
            return error switch
            {
                System.ComponentModel.Win32Exception ex => ex.NativeErrorCode,
                InvalidDataException => 13,
                UnauthorizedAccessException => 5,
                OperationCanceledException => 1223,
                _ => 1603,
            };
        }
    }
}
