using System.Security.AccessControl;
using System.Security.Principal;

namespace Happy.Platform;

static partial class Machine
{
    // Called under Global\RouteLock.Configuration. Rescue bypasses this path.
    static int RecoverRouterUpgrade()
    {
        var helper = Path.Combine(Engine.Here, "Guard.exe");
        return RouterFiles.Recover(
            Root,
            () => UpgradeControl(helper, "upgrade-unlocked"),
            () => UpgradeControl(helper, "upgrade-stop"),
            (revision, paused) =>
                StoredRevisionMatches(revision)
                && RestartUpgrade(helper, revision, paused, updated: false)
        );
    }

    internal sealed partial class RouterFiles
    {
        const string JournalName = "router-upgrade.json";
        readonly string transaction = Guid.NewGuid().ToString("N");
        string? journal;

        // A present journal means "not committed". The original generation
        // wins even after the last move if the new service was never confirmed.
        // Recorded hashes make rollback idempotent across a second interruption.
        sealed record Generation(string? Old, string Next);

        sealed record Manifest(
            int Version,
            string Transaction,
            string Revision,
            bool Paused,
            bool HasSwitch,
            bool HasWorker,
            string? Scope,
            Generation[] Files
        );

        static string[] Targets(string root, bool hasSwitch, bool hasWorker)
        {
            var folder = Path.Combine(root, "Private");
            var paths = new List<string> { Path.Combine(root, "Guard.exe") };
            if (hasSwitch)
                paths.Add(Path.Combine(root, "Switch.exe"));
            paths.Add(Path.Combine(folder, Engine.CoreName));
            if (hasWorker)
                foreach (var name in RuleHashes.Files.Keys.Order(StringComparer.Ordinal))
                    paths.Add(Path.Combine(folder, name));
            paths.Add(Path.Combine(folder, "logs.sid"));
            paths.Add(Path.Combine(folder, "config.bin"));
            paths.Add(Path.Combine(root, "ready.txt"));
            return paths.ToArray();
        }

        static bool Exists(string path, bool directory = false)
        {
            try
            {
                var attributes = File.GetAttributes(path);
                if (
                    attributes.HasFlag(FileAttributes.ReparsePoint)
                    || attributes.HasFlag(FileAttributes.Directory) != directory
                )
                    throw new InvalidDataException();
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

        static string? Hash(string path)
        {
            if (!Exists(path))
                return null;
            using var file = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(file));
        }

        // Recovery cannot accept a marker writable by a non-administrator.
        // Setup provisions this directory with only Administrators and SYSTEM.
        static void CheckDirectory(string folder)
        {
            var acl = new DirectoryInfo(folder).GetAccessControl();
            if (!acl.AreAccessRulesProtected)
                throw new InvalidDataException();
            foreach (
                FileSystemAccessRule rule in acl.GetAccessRules(
                    true,
                    true,
                    typeof(SecurityIdentifier)
                )
            )
            {
                var sid = (SecurityIdentifier)rule.IdentityReference;
                if (
                    rule.AccessControlType == AccessControlType.Allow
                    && !sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid)
                    && !sid.IsWellKnown(WellKnownSidType.LocalSystemSid)
                )
                    throw new InvalidDataException();
            }
        }

        internal void Begin(
            string root,
            string revision,
            bool paused,
            bool hasSwitch,
            bool hasWorker
        )
        {
            string folder = Path.Combine(root, "Private");
            if (
                !Exists(root, true)
                || !Exists(folder, true)
                || !RuleUpdate.Hex(revision, 16)
                || !files.Select(f => f.Path).SequenceEqual(Targets(root, hasSwitch, hasWorker))
                || Exists(Path.Combine(folder, "pause")) != paused
            )
                throw new InvalidDataException();
            if (root.Equals(Root, StringComparison.OrdinalIgnoreCase))
                CheckDirectory(folder);
            var items = files
                .Select(file =>
                {
                    var old =
                        file.Backup == null ? null : Hash(file.Backup) ?? throw new IOException();
                    if (Hash(file.Path) != old)
                        throw new IOException();
                    return new Generation(old, Hash(file.Next) ?? throw new IOException());
                })
                .ToArray();
            var manifest = new Manifest(
                1,
                transaction,
                revision,
                paused,
                hasSwitch,
                hasWorker,
                Hash(Path.Combine(folder, "rules.scope")),
                items
            );
            string path = Path.Combine(folder, JournalName);
            string temp = path + "." + transaction;
            using (var file = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(file, manifest, RuleUpdate.Options);
                file.Flush(true);
            }
            File.Move(temp, path);
            journal = path;
        }

        internal static int Recover(
            string root,
            Func<bool> unlocked,
            Func<bool> stop,
            Func<string, bool, bool> restart
        )
        {
            try
            {
                string folder = Path.Combine(root, "Private");
                string journal = Path.Combine(folder, JournalName);
                if (!Exists(root, true) || !Exists(folder, true) || !Exists(journal))
                    return 0;
                if (root.Equals(Root, StringComparison.OrdinalIgnoreCase))
                    CheckDirectory(folder);
                Manifest data;
                using (var input = File.OpenRead(journal))
                {
                    if (input.Length is < 1 or > 16_384)
                        return RestoreFailed;
                    data = JsonSerializer.Deserialize<Manifest>(input, RuleUpdate.Options)
                        ?? throw new InvalidDataException();
                }
                // Never use a path from the journal. Both destinations and
                // suffixes are reconstructed from the fixed deployment layout.
                var paths = Targets(root, data.HasSwitch, data.HasWorker);
                if (
                    data.Version != 1
                    || !Guid.TryParseExact(data.Transaction, "N", out var id)
                    || data.Transaction != id.ToString("N")
                    || !RuleUpdate.Hex(data.Revision, 16)
                    || data.Files.Length != paths.Length
                    || Exists(Path.Combine(folder, "pause")) != data.Paused
                    || Hash(Path.Combine(folder, "rules.scope")) != data.Scope
                )
                    return RestoreFailed;
                string Next(int i) => paths[i] + "." + data.Transaction;
                string Backup(int i) => Next(i) + ".previous";
                var restore = new List<int>();
                for (int i = paths.Length - 1; i >= 0; --i)
                {
                    var item = data.Files[i];
                    if (
                        !RuleUpdate.Hex(item.Next, 64)
                        || (item.Old != null && !RuleUpdate.Hex(item.Old, 64))
                    )
                        return RestoreFailed;
                    var current = Hash(paths[i]);
                    if (current == item.Old)
                        continue;
                    if (current != item.Next || Hash(Backup(i)) != item.Old)
                        return RestoreFailed;
                    restore.Add(i);
                }
                // Both native checks verify the SCM state. The normal stop
                // also verifies all persistent blocks. Neither creates filters.
                bool off = unlocked();
                if (!off && !stop())
                    return RecoveryUnverified;
                foreach (var i in restore)
                {
                    if (data.Files[i].Old == null)
                        File.Delete(paths[i]);
                    else
                        File.Move(Backup(i), paths[i], true);
                }
                for (int i = 0; i < paths.Length; i++)
                    if (Hash(paths[i]) != data.Files[i].Old)
                        return RestoreFailed;
                if (!off && !unlocked() && !restart(data.Revision, data.Paused))
                    return RecoveryUnverified;
                File.Delete(journal);
                for (int i = 0; i < paths.Length; i++)
                {
                    try
                    {
                        File.Delete(Next(i));
                        File.Delete(Backup(i));
                    }
                    catch (IOException) { }
                }
                // The caller must explicitly retry its request against the
                // recovered state, especially after an Emergency Unlock.
                return Restored;
            }
            catch
            {
                return RestoreFailed;
            }
        }
    }
}
