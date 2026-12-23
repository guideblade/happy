using System.Runtime.CompilerServices;

namespace Happy.Core;

// Setup provisions the directory. Its ACL is the access boundary: any local
// account with a copy of a machine-protected blob could decrypt it.
internal static class SharedPolicy
{
    internal const string ChangedMessage =
        "Routing settings changed in another window. Review the latest settings and try again.";
    const int Keep = 5;

    // Policy.Id intentionally omits some editor settings. Compare the entire
    // encrypted snapshot when saving, even if the routing revision is unchanged.
    sealed record Snapshot(DateTime Written, byte[] Digest);

    static readonly ConditionalWeakTable<Policy, Snapshot> Snapshots = new();

    internal static Policy Load(string folder)
    {
        string path = PolicyPath(folder);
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
        byte[] encrypted;
        using (var input = Open(path))
            encrypted = Read(input);
        if (
            !Snapshots.TryGetValue(previous, out var saved)
            || !SHA256.HashData(encrypted).AsSpan().SequenceEqual(saved.Digest)
        )
            throw new IOException(ChangedMessage);

        string Backup(int i) => Path.Combine(folder, $"policy.{i}.bin");
        for (int i = Keep; i >= 1; i--)
            Exists(Backup(i)); // Refuse links before rotating any files.
        for (int i = Keep; i > 1; i--)
            if (Exists(Backup(i - 1)))
                File.Move(Backup(i - 1), Backup(i), overwrite: true);
        Write(Backup(1), encrypted, previous: null);
        Publish(path, next, saved);
    }

    static void Publish(string path, Policy policy, Snapshot? previous)
    {
        byte[] data = policy.Serialize();
        try
        {
            var encrypted = ProtectedData.Protect(data, null, DataProtectionScope.LocalMachine);
            var digest = SHA256.HashData(encrypted);
            var written = Write(path, encrypted, previous);
            Snapshots.AddOrUpdate(policy, new Snapshot(written, digest));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(data);
        }
    }

    static DateTime Write(string path, byte[] data, Snapshot? previous)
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
            if (previous != null && written <= previous.Written)
            {
                written = previous.Written.AddTicks(1);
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
    static FileStream Open(string path)
    {
        Check(File.GetAttributes(path), directory: false);
        return File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
    }

    static byte[] Read(FileStream input)
    {
        byte[] data = new byte[checked((int)input.Length)];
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
