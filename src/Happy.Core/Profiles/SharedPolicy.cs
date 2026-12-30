using System.Runtime.CompilerServices;

namespace Happy.Core;

// Setup provisions the directory. Its ACL is the access boundary: any local
// account with a copy of a machine-protected blob could decrypt it.
internal static partial class SharedPolicy
{
    internal const string ChangedMessage =
        "Routing settings changed in another window. Review the latest settings and try again.";
    const int Keep = 5;

    // Policy.Id intentionally omits some editor settings. Compare the entire
    // encrypted snapshot when saving, even if the routing revision is unchanged.
    sealed record Snapshot(DateTime Written, byte[] Digest)
    {
        internal DateTime? CatalogWritten { get; set; }
        internal Dictionary<string, Overlay> Overlays { get; } = [];
    }

    static readonly ConditionalWeakTable<Policy, Snapshot> Snapshots = new();

    internal static Policy Load(string folder) => Load(folder, out _);

    static Policy Load(string folder, out CatalogFile catalogs)
    {
        var policy = ReadPolicy(PolicyPath(folder));
        catalogs = ReadCatalogs(folder);
        Prune(catalogs, policy, policy.Feeds);
        Attach(policy, catalogs);
        return policy;
    }

    static Policy ReadPolicy(string path)
    {
        using var input = Open(path);
        byte[] encrypted = Read(input);
        var data = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.LocalMachine);
        try
        {
            var policy = JsonSerializer.Deserialize<Policy>(data)
                ?? throw new InvalidDataException();
            policy.Validate();
            Snapshots.Add(
                policy,
                new Snapshot(
                    File.GetLastWriteTimeUtc(input.SafeFileHandle),
                    SHA256.HashData(encrypted)
                )
            );
            return policy;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(data);
        }
    }

    internal static string ReviewToken(Policy policy) =>
        Snapshots.TryGetValue(policy, out var saved)
            ? Convert.ToHexString(saved.Digest)
            : throw new IOException(ChangedMessage);

    internal static IDisposable LockReviewed(string folder, string token)
    {
        string path = PolicyPath(folder);
        var writer = Lock(folder);
        try
        {
            using var input = Open(path);
            if (Convert.ToHexString(SHA256.HashData(input)) != token)
                throw new IOException(ChangedMessage);
            return writer;
        }
        catch
        {
            writer.Dispose();
            throw;
        }
    }

    internal static bool HasChanged(string folder, Policy current)
    {
        var file = new FileInfo(PolicyPath(folder));
        Check(file.Attributes, directory: false);
        return !Snapshots.TryGetValue(current, out var saved)
            || file.LastWriteTimeUtc != saved.Written;
    }

    internal static void Initialize(string folder, Policy seed)
    {
        string path = PolicyPath(folder);
        using var writer = Lock(folder);
        if (Exists(path))
        {
            Load(folder);
            return;
        }
        seed.Validate();
        Publish(path, seed, previous: null);
    }

    internal static void Save(string folder, Policy next, Policy previous)
    {
        next.Validate();
        string path = PolicyPath(folder);
        using var writer = Lock(folder);
        SaveLocked(folder, path, next, previous, restore: false);
    }

    internal static Policy Restore(string folder, int number, Policy previous)
    {
        if (number is < 1 or > Keep)
            throw new ArgumentOutOfRangeException(nameof(number));
        string path = PolicyPath(folder);
        using var writer = Lock(folder);
        var restored = ReadPolicy(Path.Combine(folder, $"policy.{number}.bin"));
        SaveLocked(folder, path, restored, previous, restore: true);
        return restored;
    }

    static void SaveLocked(string folder, string path, Policy next, Policy previous, bool restore)
    {
        byte[] encrypted;
        using (var input = Open(path))
            encrypted = Read(input);
        if (
            !Snapshots.TryGetValue(previous, out var saved)
            || !SHA256.HashData(encrypted).AsSpan().SequenceEqual(saved.Digest)
        )
            throw new IOException(ChangedMessage);

        var catalogs = ReadCatalogs(folder);
        var stored = restore ? next.Feeds : StoredFeeds(next, saved);
        if (restore)
            catalogs.Items.Clear();
        // Remove retired credentials and never reattach an abandoned catalog on restore.
        int removed = Prune(catalogs, next, stored);
        if (removed > 0 || (restore && catalogs.Written.HasValue))
            WriteCatalogs(folder, catalogs);
        string Backup(int i) => Path.Combine(folder, $"policy.{i}.bin");
        for (int i = Keep; i >= 1; i--)
            Exists(Backup(i)); // Refuse links before rotating any files.
        for (int i = Keep; i > 1; i--)
            if (Exists(Backup(i - 1)))
                File.Move(Backup(i - 1), Backup(i), overwrite: true);
        Write(Backup(1), encrypted, previous: null);
        Publish(path, next, saved, stored);
        next.Feeds = stored;
        Attach(next, catalogs);
    }

    static void Publish(
        string path,
        Policy policy,
        Snapshot? previous,
        Dictionary<string, Subscription>? stored = null
    )
    {
        byte[] data = policy.Serialize(stored ?? policy.Feeds);
        try
        {
            var encrypted = ProtectedData.Protect(data, null, DataProtectionScope.LocalMachine);
            var digest = SHA256.HashData(encrypted);
            var written = Write(path, encrypted, previous?.Written);
            Snapshots.AddOrUpdate(policy, new Snapshot(written, digest));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(data);
        }
    }

    static DateTime Write(string path, byte[] data, DateTime? previous)
    {
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var output = File.Open(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (output)
            {
                output.Write(data);
                output.Flush(flushToDisk: true);
            }
            var written = File.GetLastWriteTimeUtc(tmp);
            // Even two saves within one Windows clock tick must notify other editors.
            if (previous is { } last && written <= last)
            {
                written = last.AddTicks(1);
                File.SetLastWriteTimeUtc(tmp, written);
            }
            File.Move(tmp, path, overwrite: previous != null);
            return written;
        }
        catch
        {
            File.Delete(tmp);
            throw;
        }
    }

    static string PolicyPath(string folder)
    {
        Check(File.GetAttributes(folder), directory: true);
        return Path.Combine(folder, "policy.bin");
    }

    static void Check(FileAttributes attributes, bool directory)
    {
        if (
            attributes.HasFlag(FileAttributes.ReparsePoint)
            || attributes.HasFlag(FileAttributes.Directory) != directory
        )
            throw new IOException("Unexpected shared routing settings path.");
    }

    static bool Exists(string path)
    {
        try
        {
            Check(File.GetAttributes(path), directory: false);
            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
    }

    // Readers can finish reading their original snapshot during an atomic rename.
    // Run only as the interactive controller. Copy ordinary files into a new
    // directory so no old ACL, link or open writer follows the imported data.
    internal static void ImportShared(string source, string destination)
    {
        Check(File.GetAttributes(source), directory: true);
        using var writer = Lock(source);
        void Copy(string name, bool optional = false)
        {
            string path = Path.Combine(source, name);
            if (optional && !Exists(path))
                return;
            using var input = Open(path);
            var bytes = Read(input);
            if (name == "installation.bin")
            {
                var key = ProtectedData.Unprotect(bytes, null, DataProtectionScope.LocalMachine);
                try
                {
                    if (key.Length != 32)
                        throw new InvalidDataException();
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(key);
                }
            }
            using var output = File.Open(
                Path.Combine(destination, name),
                FileMode.CreateNew,
                FileAccess.Write
            );
            output.Write(bytes);
            output.Flush(true);
        }
        Copy("installation.bin");
        Copy("policy.bin");
        Copy("catalogs.bin", true);
        for (int i = 1; i <= Keep; i++)
            Copy($"policy.{i}.bin", true);
        _ = Load(destination);
    }

    static FileStream Open(string path)
    {
        Check(File.GetAttributes(path), directory: false);
        return File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
    }

    static byte[] Read(FileStream input)
    {
        long length = input.Length;
        if (length > 64 * 1024 * 1024)
            throw new InvalidDataException("Routing file is too large.");
        byte[] data = new byte[checked((int)length)];
        input.ReadExactly(data);
        return data;
    }

    static FileStream Lock(string folder)
    {
        string path = Path.Combine(folder, "policy.lock");
        var timer = Stopwatch.StartNew();
        while (true)
        {
            Exists(path);
            try
            {
                return File.Open(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException e)
                when (e.HResult == unchecked((int)0x80070020) && timer.ElapsedMilliseconds < 2000)
            {
                Thread.Sleep(25);
            }
        }
    }
}
