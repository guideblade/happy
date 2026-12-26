using System.Text.Json.Serialization;

namespace Happy.Core;

internal static partial class SharedPolicy
{
    // A cache entry can supply picker contents, never an approved baseline, account
    // consent, refresh schedule or selected payload. The encrypted policy is self-contained.
    sealed record CatalogItem(string Context, Guid Generation, Subscription Feed);

    sealed record Overlay(string Context, Guid Generation, Subscription Stored);

    sealed class CatalogFile
    {
        public required int Version { get; init; }
        public Dictionary<string, CatalogItem> Items { get; init; } = [];

        [JsonIgnore]
        internal DateTime? Written { get; set; }
    }

    static string CatalogPath(string folder) => Path.Combine(folder, "catalogs.bin");

    static string Context(Subscription feed, string payload)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(
            new
            {
                feed.Source,
                feed.Registered,
                payload,
                Baseline = feed.ForRevision(),
            }
        );
        try
        {
            return Convert.ToHexString(SHA256.HashData(bytes));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    internal static bool HasCatalogChanges(string folder, Policy current)
    {
        var path = CatalogPath(folder);
        DateTime? written = null;
        try
        {
            if (Exists(path))
                written = File.GetLastWriteTimeUtc(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return !Snapshots.TryGetValue(current, out var saved) || written != saved.CatalogWritten;
    }

    static CatalogFile ReadCatalogs(string folder)
    {
        var path = CatalogPath(folder);
        DateTime? written = null;
        try
        {
            if (!Exists(path))
                return new() { Version = 1 };
            using var file = Open(path);
            written = File.GetLastWriteTimeUtc(file.SafeFileHandle);
            var data = ProtectedData.Unprotect(Read(file), null, DataProtectionScope.LocalMachine);
            try
            {
                var cache = JsonSerializer.Deserialize<CatalogFile>(data);
                if (cache is { Version: 1, Items: not null })
                {
                    cache.Written = written;
                    return cache;
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(data);
            }
        }
        catch (Exception e)
            when (e
                    is IOException
                        or CryptographicException
                        or JsonException
                        or UnauthorizedAccessException
            )
        {
            // A missing or damaged optional catalog must never disable the saved server.
        }
        return new() { Version = 1, Written = written };
    }

    static void WriteCatalogs(string folder, CatalogFile catalogs)
    {
        var path = CatalogPath(folder);
        Exists(path);
        var data = JsonSerializer.SerializeToUtf8Bytes(catalogs);
        try
        {
            var encrypted = ProtectedData.Protect(data, null, DataProtectionScope.LocalMachine);
            catalogs.Written = Write(path, encrypted, catalogs.Written);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(data);
        }
    }

    // A manual edit persists the original approved catalog, even if an editor
    // opened the document after a refresh. A new selection establishes a new baseline.
    static Dictionary<string, Subscription> StoredFeeds(Policy next, Snapshot saved)
    {
        if (saved.Overlays.Count == 0)
            return next.Feeds;
        var stored = new Dictionary<string, Subscription>(next.Feeds);
        foreach (var (key, overlay) in saved.Overlays)
        {
            if (
                stored.TryGetValue(key, out var edit)
                && next.Profiles.TryGetValue(key, out var payload)
                && overlay.Context == Context(edit, payload)
            )
                stored[key] = overlay.Stored.WithSchedule(edit.RefreshHours);
        }
        return stored;
    }

    static int Prune(CatalogFile cache, Policy policy, Dictionary<string, Subscription> stored)
    {
        int before = cache.Items.Count;
        foreach (var (key, item) in cache.Items)
            if (
                item?.Feed is not { Nodes.Count: > 0, Omitted: not null }
                || item.Feed.Nodes.Any(n => n?.Data == null || n.Name == null)
                || !stored.TryGetValue(key, out var feed)
                || !policy.Profiles.TryGetValue(key, out var payload)
                || item.Context != Context(feed, payload)
            )
                cache.Items.Remove(key);
        return before - cache.Items.Count;
    }

    static void Attach(Policy policy, CatalogFile cache)
    {
        var snapshot = Snapshots.GetValue(policy, _ => throw new IOException(ChangedMessage));
        snapshot.CatalogWritten = cache.Written;
        foreach (var (key, item) in cache.Items)
        {
            var stored = policy.Feeds[key];
            snapshot.Overlays[key] = new(item.Context, item.Generation, stored);
            policy.Feeds[key] = item.Feed.WithBaseline(stored);
        }
    }

    internal static Policy SaveCatalogs(
        string folder,
        Policy previous,
        IReadOnlyDictionary<string, Subscription> updates
    )
    {
        PolicyPath(folder);
        using var writer = Lock(folder);
        var current = Load(folder, out var cache);
        if (
            !Snapshots.TryGetValue(previous, out var before)
            || !Snapshots.TryGetValue(current, out var latest)
        )
            throw new IOException(ChangedMessage);
        foreach (var (key, update) in updates)
        {
            if (
                !previous.Feeds.TryGetValue(key, out var old)
                || !previous.Profiles.TryGetValue(key, out var original)
                || !current.Feeds.TryGetValue(key, out var feed)
                || !current.Profiles.TryGetValue(key, out var payload)
                || update.Source != old.Source
                || update.Registered != old.Registered
                || feed.RefreshHours != old.RefreshHours
                || before.Overlays.GetValueOrDefault(key)?.Generation
                    != latest.Overlays.GetValueOrDefault(key)?.Generation
                || Context(old, original) != Context(feed, payload)
            )
                throw new IOException(ChangedMessage);
            if (update.Nodes.Count == 0)
                throw new InvalidDataException();
            string context = latest.Overlays.GetValueOrDefault(key)?.Context
                ?? Context(feed, payload);
            cache.Items[key] = new(context, Guid.NewGuid(), update.ForSelection());
        }
        WriteCatalogs(folder, cache);
        // The user document and its history have not changed. Publish the effective
        // snapshot without letting this cache update invalidate other editors.
        foreach (var (key, overlay) in latest.Overlays)
            current.Feeds[key] = overlay.Stored;
        latest.Overlays.Clear();
        Attach(current, cache);
        return current;
    }

    // File sharing works across Windows sessions and the handle can be disposed on
    // any continuation thread. A process exit releases the claim automatically.
    internal static IDisposable? TryClaimRefresh(string folder, string source, bool registered)
    {
        PolicyPath(folder);
        string id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source)));
        string path = Path.Combine(folder, $"refresh-{id}-{(registered ? 1 : 0)}.lock");
        Exists(path);
        try
        {
            return new RefreshClaim(
                new FileStream(
                    path,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    1,
                    FileOptions.DeleteOnClose
                )
            );
        }
        catch (IOException e) when (e.HResult == unchecked((int)0x80070020))
        {
            return null;
        }
    }

    sealed class RefreshClaim : IDisposable
    {
        readonly FileStream file;
        readonly Timer expiry;

        internal RefreshClaim(FileStream handle)
        {
            file = handle;
            expiry = new Timer(
                _ => Dispose(),
                null,
                TimeSpan.FromMinutes(2),
                Timeout.InfiniteTimeSpan
            );
        }

        public void Dispose()
        {
            expiry.Dispose();
            file.Dispose();
        }
    }
}
