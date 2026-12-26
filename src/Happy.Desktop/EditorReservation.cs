using System.Security.AccessControl;
using System.Security.Principal;

namespace Happy.Desktop;

// Only interactive editors register. Each holds a delete-on-close marker so that
// even an unclean process exit releases its place without relying on window titles.
internal static class EditorReservation
{
    internal static readonly string ExitRequest =
        $@"Local\Happy.Install.Exit.{Environment.ProcessId}";
    internal static readonly NamedWaitHandleOptions LocalEditor = new()
    {
        CurrentUserOnly = true,
        CurrentSessionOnly = true,
    };

    internal static EventWaitHandle? ListenForExit()
    {
        try
        {
            using var account = WindowsIdentity.GetCurrent();
            var access = new EventWaitHandleSecurity();
            // Do not inherit grants from the session's shared object directory.
            access.SetAccessRuleProtection(true, false);
            access.SetOwner(account.User!);
            access.AddAccessRule(
                new EventWaitHandleAccessRule(
                    account.User!,
                    EventWaitHandleRights.FullControl,
                    AccessControlType.Allow
                )
            );
            var request = EventWaitHandleAcl.Create(
                false,
                EventResetMode.AutoReset,
                ExitRequest,
                out bool created,
                access
            );
            if (created)
                return request;
            request.Dispose();
        }
        catch (Exception e)
            when (e
                    is UnauthorizedAccessException
                        or IOException
                        or WaitHandleCannotBeOpenedException
            )
        {
            // A name collision must not prevent normal editor startup.
        }
        return null;
    }

    // Install.ps1 owns both events. Hold the reply across the modal prompt so a
    // later request can never reuse an earlier confirmation. Open the one-shot
    // permission only after the user decides. On timeout the script takes it
    // back, and if the script exits the permission disappears with its handle.
    internal static bool ConfirmInstallExit(string name, Func<bool> idle, Func<bool> confirm)
    {
        bool Claim()
        {
            if (!EventWaitHandle.TryOpenExisting(name + ".Pending", LocalEditor, out var pending))
                return false;
            using (pending)
                return pending.WaitOne(0);
        }

        try
        {
            if (!EventWaitHandle.TryOpenExisting(name + ".Reply", LocalEditor, out var reply))
                return false;
            using (reply)
            {
                bool accepted = TryAcceptExit(idle, confirm, Claim);
                reply.Set();
                return accepted;
            }
        }
        catch (Exception e)
            when (e
                    is UnauthorizedAccessException
                        or IOException
                        or WaitHandleCannotBeOpenedException
            )
        {
            return false;
        }
    }

    internal static bool TryAcceptExit(Func<bool> idle, Func<bool> confirm, Func<bool> claim) =>
        idle() && confirm() && idle() && claim();

    static string Gate(string folder)
    {
        var path = Path.Combine(folder, "editor-update.lock");
        if (
            File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint)
            || File.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)
        )
            throw new IOException();
        return path;
    }

    internal static IDisposable? Enter(string folder)
    {
        using var process = Process.GetCurrentProcess();
        return Enter(folder, process.SessionId, process.Id);
    }

    internal static IDisposable? Enter(string folder, int session, int pid)
    {
        try
        {
            // Registration needs write sharing. Both the initiating editor and
            // Setup can hold the read-only gate throughout their handoff.
            using var gate = File.Open(
                Gate(folder),
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.ReadWrite
            );
            return new FileStream(
                Path.Combine(folder, $"editor-{session}-{pid}.lock"),
                FileMode.CreateNew,
                FileAccess.ReadWrite,
                FileShare.None,
                1,
                FileOptions.DeleteOnClose
            );
        }
        catch (IOException e) when (e.HResult == unchecked((int)0x80070020))
        {
            return null;
        }
    }

    // Older releases do not register lifetime markers. Include any running copy
    // of this installed image, even if Windows hides its path in another session.
    static IEnumerable<int> LegacySessions()
    {
        if (
            !string.Equals(
                Path.GetFileName(Environment.ProcessPath),
                "Happy.exe",
                StringComparison.OrdinalIgnoreCase
            )
        )
            yield break;
        foreach (var process in Process.GetProcessesByName("Happy"))
        {
            using (process)
            {
                if (process.Id == Environment.ProcessId)
                    continue;
                int session;
                try
                {
                    session = process.SessionId;
                    if (
                        process.MainModule?.FileName is { } path
                        && !path.Equals(Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)
                    )
                        continue;
                }
                catch (InvalidOperationException)
                {
                    continue; // The other process has exited.
                }
                catch (System.ComponentModel.Win32Exception)
                {
                    session = process.SessionId;
                }
                yield return session;
            }
        }
    }

    internal static IDisposable? Reserve(string folder, out int[] blockers) =>
        Reserve(folder, Environment.ProcessId, out blockers, LegacySessions());

    internal static IDisposable? Reserve(
        string folder,
        int pid,
        out int[] blockers,
        IEnumerable<int>? legacy = null
    )
    {
        blockers = [];
        FileStream gate;
        try
        {
            gate = File.Open(Gate(folder), FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        catch (IOException e) when (e.HResult == unchecked((int)0x80070020))
        {
            return null;
        }
        try
        {
            var sessions = new SortedSet<int>(legacy ?? []);
            foreach (string path in Directory.EnumerateFiles(folder, "editor-*-*.lock"))
            {
                var parts = Path.GetFileNameWithoutExtension(path).Split('-');
                if (
                    parts.Length == 3
                    && int.TryParse(parts[1], out int session)
                    && int.TryParse(parts[2], out int other)
                    && other != pid
                )
                    sessions.Add(session);
            }
            if (sessions.Count == 0)
                return gate;
            blockers = sessions.ToArray();
            gate.Dispose();
            return null;
        }
        catch
        {
            gate.Dispose();
            throw;
        }
    }

    internal static EventWaitHandle Acknowledgment(out string ticket)
    {
        ticket = Guid.NewGuid().ToString("N");
        return UpdateEvent(ticket, EventResetMode.ManualReset, EventWaitHandleRights.Modify);
    }

    internal static EventWaitHandle Approval(string ticket) =>
        UpdateEvent(
            ticket + ".Approved",
            EventResetMode.AutoReset,
            EventWaitHandleRights.Synchronize
        );

    static EventWaitHandle UpdateEvent(
        string suffix,
        EventResetMode mode,
        EventWaitHandleRights installerRights
    )
    {
        // A different administrator can signal readiness and wait for approval.
        // Only the editor's account can grant that approval.
        using var account = WindowsIdentity.GetCurrent();
        var security = new EventWaitHandleSecurity();
        security.SetAccessRuleProtection(true, false);
        security.SetOwner(account.User!);
        security.AddAccessRule(
            new EventWaitHandleAccessRule(
                account.User!,
                EventWaitHandleRights.FullControl,
                AccessControlType.Allow
            )
        );
        security.AddAccessRule(
            new EventWaitHandleAccessRule(
                new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                installerRights,
                AccessControlType.Allow
            )
        );
        var ready = EventWaitHandleAcl.Create(
            false,
            mode,
            @"Local\Happy.Update." + suffix,
            out bool created,
            security
        );
        if (created)
            return ready;
        ready.Dispose();
        throw new IOException();
    }

    internal static bool ApproveUpdate(EventWaitHandle approval, bool idle, bool eligible) =>
        idle && eligible && approval.Set();

    internal static bool CanClose(bool idle, bool exiting, bool cancelled, bool restored) =>
        idle && !exiting && !cancelled && !restored;
}
