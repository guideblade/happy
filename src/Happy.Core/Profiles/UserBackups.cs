using System.Globalization;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Happy.Core;

internal static class UserBackups
{
    const int Keep = 5;
    const string Stamp = "yyyyMMdd-HHmmss-fffffff";
    const string PolicyFile = "policy.bin";
    static readonly string[] Settings =
    [
        PolicyFile,
        "installation.bin",
        "domain-checks.bin",
        "language.txt",
        "accent.txt",
        "snow.txt",
        "log-retention.txt",
        "log-recording.txt",
        "usage.json",
        @"Updates\mode.txt",
        @"Updates\hide-release-notes.txt",
    ];

    // The two histories rotate independently. A provider refresh cannot evict
    // a recovery point created by Setup. Secret files stay DPAPI ciphertext.
    internal static void Capture(string home, bool update)
    {
        if (!Exists(home, directory: true))
            return;
        var files = Settings
            .Where(name =>
                (update || name == PolicyFile)
                && (!name.Contains('\\') || Exists(Path.Combine(home, "Updates"), directory: true))
                && Exists(Path.Combine(home, name), directory: false)
            )
            .ToArray();
        if (files.Length == 0)
            return;

        var parent = PrivateFolder(Path.Combine(home, "Backups"));
        var root = PrivateFolder(Path.Combine(parent, update ? "Updates" : "Policies"));
        string name =
            DateTime.UtcNow.ToString(Stamp, CultureInfo.InvariantCulture)
            + "-"
            + Guid.NewGuid().ToString("N");
        string staging = PrivateFolder(Path.Combine(root, "." + name));
        try
        {
            foreach (var file in files)
            {
                if (file.Contains('\\'))
                    PrivateFolder(Path.Combine(staging, "Updates"));
                CopyVerified(Path.Combine(home, file), Path.Combine(staging, file));
            }
            Directory.Move(staging, Path.Combine(root, name));
        }
        catch
        {
            Remove(staging);
            throw;
        }

        foreach (
            var old in Directory
                .GetDirectories(root)
                .Where(path => IsSnapshot(Path.GetFileName(path)))
                .OrderDescending(StringComparer.Ordinal)
                .Skip(Keep)
        )
            Remove(old);
    }

    static bool Exists(string path, bool directory)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            if (
                (attributes & FileAttributes.ReparsePoint) != 0
                || attributes.HasFlag(FileAttributes.Directory) != directory
            )
                throw new IOException("Unexpected settings path.");
            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
    }

    static string PrivateFolder(string path)
    {
        if (!Exists(path, directory: true))
        {
            using var account = WindowsIdentity.GetCurrent();
            var acl = new DirectorySecurity();
            acl.SetAccessRuleProtection(true, false);
            foreach (
                var sid in new[]
                {
                    account.User!,
                    new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                }
            )
                acl.AddAccessRule(
                    new FileSystemAccessRule(
                        sid,
                        FileSystemRights.FullControl,
                        InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                        PropagationFlags.None,
                        AccessControlType.Allow
                    )
                );
            new DirectoryInfo(path).Create(acl);
        }
        return path;
    }

    static void CopyVerified(string source, string target)
    {
        using var input = File.OpenRead(source);
        using var output = File.Open(
            target,
            FileMode.CreateNew,
            FileAccess.ReadWrite,
            FileShare.None
        );
        input.CopyTo(output);
        output.Flush(flushToDisk: true);
        output.Position = input.Position = 0;
        if (!SHA256.HashData(input).AsSpan().SequenceEqual(SHA256.HashData(output)))
            throw new IOException("Backup verification failed.");
    }

    static bool IsSnapshot(string name) =>
        name.Length == Stamp.Length + 33
        && name[Stamp.Length] == '-'
        && DateTime.TryParseExact(
            name.AsSpan(0, Stamp.Length),
            Stamp,
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out _
        )
        && Guid.TryParseExact(name.AsSpan(Stamp.Length + 1), "N", out _);

    // Never recursively delete a user directory, follow links or touch
    // unrecognized files. A locked old snapshot can be pruned next time.
    static void Remove(string folder)
    {
        try
        {
            if (!Exists(folder, directory: true))
                return;
            var updates = Path.Combine(folder, "Updates");
            bool hasUpdates = Exists(updates, directory: true);
            // Older snapshots included the former per-user early update preference.
            foreach (var name in Settings.Append(@"Updates\early-updates.txt"))
            {
                string file = Path.Combine(folder, name);
                if (Exists(file, directory: false))
                    File.Delete(file);
            }
            if (hasUpdates)
                Directory.Delete(updates);
            Directory.Delete(folder);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
