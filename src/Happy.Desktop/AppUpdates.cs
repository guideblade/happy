using System.Net.Http;

namespace Happy.Desktop;

internal enum UpdateMode
{
    Manual,
    Check,
    Download,
    Install,
}

internal static class AppUpdates
{
    static readonly Uri Repository = new("https://api.github.com/repos/guideblade/happy/");
    const string Releases = "https://github.com/guideblade/happy/releases/";
    static long apiRetryTicks;
    internal static readonly string Folder = Path.Combine(PolicyStore.Home, "Updates");
    internal static Version Current => Version.Parse(EditorVersion.Current.Version);

    internal static UpdateMode Load(string folder)
    {
        try
        {
            string value = File.ReadAllText(Path.Combine(folder, "mode.txt"));
            return
                Enum.TryParse<UpdateMode>(value, out var mode)
                && mode.ToString() == value
                && Enum.IsDefined(mode)
                ? mode
                : UpdateMode.Manual;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return UpdateMode.Check;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return UpdateMode.Manual;
        }
    }

    internal static void Save(string folder, UpdateMode mode) =>
        SaveSetting(folder, "mode.txt", mode.ToString());

    internal static void SaveSetting(string folder, string name, string value)
    {
        Directory.CreateDirectory(folder);
        string temp = Path.Combine(folder, Path.GetRandomFileName());
        try
        {
            File.WriteAllText(temp, value);
            File.Move(temp, Path.Combine(folder, name), true);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    // Only the automatic transfer in this same check may share its API result.
    // Keep the proof separate from the release saved by the UI or compared at launch.
    internal sealed class DownloadProof(AppRelease release, bool early, long started)
    {
        AppRelease? pending = release;

        internal bool Consume(AppRelease candidate, Func<bool> earlyUpdates) =>
            ReferenceEquals(Interlocked.Exchange(ref pending, null), candidate)
            && Stopwatch.GetElapsedTime(started) <= TimeSpan.FromSeconds(30)
            && candidate.Commit != null
            && candidate.TagObject != null
            && candidate.IsAvailable(DateTimeOffset.UtcNow)
            && (!early || earlyUpdates());
    }

    internal static async Task<(
        AppRelease? Release,
        DateTimeOffset? RetryAt,
        DownloadProof? Proof
    )> Check(CancellationToken token)
    {
        long started = Stopwatch.GetTimestamp();
        bool early = false;
        var (release, retry) = await Check(
                Current,
                GetMetadata,
                token,
                redirect: GitHubDownload.Redirect,
                earlyUpdates: () => early = Machine.EarlyUpdatesEnabled()
            )
            .ConfigureAwait(false);
        return (
            release,
            retry,
            release == null ? null : new DownloadProof(release, early, started)
        );
    }

    static async Task<byte[]> GetMetadata(Uri url, CancellationToken token)
    {
        // Manual checks during a known cooldown can still consult the public page.
        token.ThrowIfCancellationRequested();
        var retry = new DateTimeOffset(Interlocked.Read(ref apiRetryTicks), TimeSpan.Zero);
        if (retry > DateTimeOffset.UtcNow)
            throw new GitHubRateLimitException(HttpStatusCode.TooManyRequests, retry);
        try
        {
            return await GitHubDownload.Get(url, token, redirects: false).ConfigureAwait(false);
        }
        catch (GitHubRateLimitException limit)
        {
            Interlocked.Exchange(ref apiRetryTicks, limit.RetryAt.UtcTicks);
            throw;
        }
    }

    // The public link can rule out an update. It cannot supply an installer,
    // establish a tag's ancestry, or prove when a release became eligible.
    static async Task<bool> AlreadyCurrent(
        Version current,
        Func<Uri, CancellationToken, Task<Uri>> redirect,
        CancellationToken token
    )
    {
        const string prefix = Releases + "tag/";
        try
        {
            token.ThrowIfCancellationRequested();
            var location = await redirect(new Uri(Releases + "latest"), token)
                .ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            string target = location.OriginalString;
            return location.IsAbsoluteUri
                && target.StartsWith(prefix, StringComparison.Ordinal)
                && StableVersion(target[prefix.Length..]) <= current;
        }
        catch (Exception ex)
            when (ex
                    is HttpRequestException
                        or IOException
                        or InvalidDataException
                        or UriFormatException
                || ex is OperationCanceledException && !token.IsCancellationRequested
            )
        {
            // Preserve the original API failure and its retry time.
            token.ThrowIfCancellationRequested();
            return false;
        }
    }

    // GitHub ignores target_commitish for existing tags. Verify the actual Git
    // objects. A rate-limited HTML listing cannot establish either ancestry or age.
    internal static async Task<(AppRelease? Release, DateTimeOffset? RetryAt)> Check(
        Version current,
        Func<Uri, CancellationToken, Task<byte[]>> get,
        CancellationToken token,
        DateTimeOffset? now = null,
        Func<Uri, CancellationToken, Task<Uri>>? redirect = null,
        Func<bool>? earlyUpdates = null
    )
    {
        async Task<JsonElement> Read(string path)
        {
            var bytes = await get(new Uri(Repository, path), token).ConfigureAwait(false);
            return JsonSerializer.Deserialize<JsonElement>(bytes);
        }

        async Task<(string Type, string Sha)> Reference(string name)
        {
            var data = await Read("git/ref/" + name).ConfigureAwait(false);
            if (data.GetProperty("ref").GetString() != "refs/" + name)
                throw new InvalidDataException();
            var obj = data.GetProperty("object");
            return (obj.GetProperty("type").GetString() ?? "", Sha(obj));
        }

        byte[] latest;
        try
        {
            latest = await get(new Uri(Repository, "releases/latest"), token).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
            when (redirect != null
                && ex.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests
            )
        {
            if (await AlreadyCurrent(current, redirect, token).ConfigureAwait(false))
                return (null, null);
            throw;
        }

        try
        {
            var release = Parse(latest, current);
            if (release == null)
                return (null, null);

            string name = "v" + release.Version;
            var tag = await Reference("tags/" + name).ConfigureAwait(false);
            string commit = tag.Sha;
            bool urgent = false;
            if (tag.Type == "tag")
            {
                var annotation = await Read("git/tags/" + tag.Sha).ConfigureAwait(false);
                var target = annotation.GetProperty("object");
                if (
                    Sha(annotation) != tag.Sha
                    || annotation.GetProperty("tag").GetString() != name
                    || target.GetProperty("type").GetString() != "commit"
                )
                    throw new InvalidDataException();
                commit = Sha(target);
                var intent = $"Publish Happy {release.Version} urgent";
                var message = annotation.GetProperty("message").GetString();
                urgent =
                    message == intent || message == intent + "\n" || message == intent + "\r\n";
            }
            else if (tag.Type != "commit")
                throw new InvalidDataException();

            var main = await Reference("heads/main").ConfigureAwait(false);
            if (main.Type != "commit")
                throw new InvalidDataException();
            if (commit != main.Sha)
            {
                var comparison = await Read($"compare/{commit}...{main.Sha}?per_page=1")
                    .ConfigureAwait(false);
                if (
                    comparison.GetProperty("status").GetString() != "ahead"
                    || comparison.GetProperty("behind_by").GetInt32() != 0
                    || Sha(comparison.GetProperty("base_commit")) != commit
                    || Sha(comparison.GetProperty("merge_base_commit")) != commit
                )
                    throw new InvalidDataException();
            }
            // The editor only receives releases it can offer now. A retry
            // time can move a scheduled check forward without caching the offer.
            var eligible = release with
            {
                Commit = commit,
                TagObject = tag.Sha,
                // Another session can revoke early updates while GitHub responds.
                AvailableAt =
                    urgent || earlyUpdates?.Invoke() == true
                        ? release.Published
                        : release.AvailableAt,
            };
            return eligible.IsAvailable(now ?? DateTimeOffset.UtcNow)
                ? (eligible, null)
                : (null, eligible.AvailableAt);
        }
        catch (Exception ex)
            when (ex
                    is JsonException
                        or KeyNotFoundException
                        or InvalidOperationException
                        or FormatException
                        or ArgumentOutOfRangeException
            )
        {
            throw new InvalidDataException("Incomplete GitHub release metadata.", ex);
        }
    }

    static string Sha(JsonElement value)
    {
        string? sha = value.GetProperty("sha").GetString();
        if (sha is not { Length: 40 } || !sha.All(char.IsAsciiHexDigit))
            throw new InvalidDataException();
        return sha;
    }

    // Re-check the complete identity before using a downloaded or cached
    // installer. Main can advance, but the approved tag and asset must agree.
    internal static async Task Revalidate(AppRelease expected, CancellationToken token)
    {
        // Explicit downloads and all launches require a new proof, even during a cooldown.
        var (current, _) = await Check(
                Current,
                GetMetadata,
                token,
                earlyUpdates: Machine.EarlyUpdatesEnabled
            )
            .ConfigureAwait(false);
        EnsureCurrent(expected, current, DateTimeOffset.UtcNow);
    }

    internal static void EnsureCurrent(AppRelease expected, AppRelease? fresh, DateTimeOffset now)
    {
        if (fresh == null || expected != fresh || fresh.Commit == null || !fresh.IsAvailable(now))
            throw new InvalidDataException();
    }

    static DateTimeOffset Timestamp(JsonElement item, string key)
    {
        if (
            !item.TryGetProperty(key, out var value)
            || value.ValueKind != JsonValueKind.String
            || value.GetString() is not { Length: >= 20 } text
            || !(text.EndsWith('Z') || text[^6] is '+' or '-')
            || !value.TryGetDateTimeOffset(out var timestamp)
            || timestamp == DateTimeOffset.MinValue
            || timestamp >= DateTimeOffset.MaxValue.AddHours(-1)
        )
            throw new InvalidDataException();
        return timestamp.ToUniversalTime();
    }

    static Version StableVersion(string? tag)
    {
        if (
            tag is not ['v', ..]
            || !Version.TryParse(tag[1..], out var version)
            || version.Build < 0
            || version.Revision >= 0
            || tag != "v" + version
        )
            throw new InvalidDataException();
        return version;
    }

    internal static AppRelease? Parse(byte[] json, Version current)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean())
            throw new InvalidDataException();
        var version = StableVersion(root.GetProperty("tag_name").GetString());
        if (version <= current)
            return null;

        string name = $"Happy-Setup-{version}-x64.exe";
        var matches = root.GetProperty("assets")
            .EnumerateArray()
            .Where(a => a.GetProperty("name").GetString() == name)
            .ToArray();
        if (matches.Length != 1)
            throw new InvalidDataException();
        var asset = matches[0];
        string? digest = asset.GetProperty("digest").GetString();
        long size = asset.GetProperty("size").GetInt64();
        if (
            asset.GetProperty("state").GetString() != "uploaded"
            || size is <= 0 or > AppRelease.MaxBytes
            || digest is not { Length: 71 }
            || !digest.StartsWith("sha256:", StringComparison.Ordinal)
            || !digest[7..].All(Uri.IsHexDigit)
        )
            throw new InvalidDataException();
        // Replacing an installer on an older release starts a fresh waiting period.
        var published = new[]
        {
            Timestamp(root, "published_at"),
            Timestamp(asset, "created_at"),
            Timestamp(asset, "updated_at"),
        }.Max();
        var release = new AppRelease(version, size, digest[7..])
        {
            Published = published,
            AvailableAt = published.AddHours(1),
        };
        if (asset.GetProperty("browser_download_url").GetString() != release.Url.AbsoluteUri)
            throw new InvalidDataException();
        return release;
    }
}

internal sealed record AppRelease(Version Version, long Size, string Hash)
{
    internal DateTimeOffset Published { get; init; }
    internal DateTimeOffset? AvailableAt { get; init; }
    internal string? Commit { get; init; }
    internal string? TagObject { get; init; }

    internal bool IsAvailable(DateTimeOffset now) => AvailableAt is { } start && now >= start;

    internal const int MaxBytes = 256 * 1024 * 1024;
    internal Uri Url =>
        new(
            $"https://github.com/guideblade/happy/releases/download/v{Version}/Happy-Setup-{Version}-x64.exe"
        );

    internal bool Automatic(UpdateMode mode, UpdateMode operation, Version current) =>
        IsAvailable(DateTimeOffset.UtcNow)
        && Version > current
        && Version.Major == current.Major
        && mode >= operation;

    // One cache slot. The filename never comes from release metadata.
    static string Cached(string folder) => Path.Combine(folder, "Happy-Setup.exe");

    internal async Task<bool> IsCached(string folder, CancellationToken token)
    {
        if (!File.Exists(Cached(folder)))
            return false;
        try
        {
            using var file = await OpenVerified(Cached(folder), token).ConfigureAwait(false);
            return true;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    internal async Task Download(
        string folder,
        IProgress<int> progress,
        CancellationToken token,
        AppUpdates.DownloadProof? proof = null
    )
    {
        token.ThrowIfCancellationRequested();
        if (proof?.Consume(this, Machine.EarlyUpdatesEnabled) != true)
            await AppUpdates.Revalidate(this, token).ConfigureAwait(false);
        await Transfer(
                folder,
                (output, ct) => GitHubDownload.CopyTo(Url, output, Size, ct, progress: progress),
                token
            )
            .ConfigureAwait(false);
    }

    internal async Task Transfer(
        string folder,
        Func<Stream, CancellationToken, Task> copy,
        CancellationToken token
    )
    {
        Directory.CreateDirectory(folder);
        for (int attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                await TransferOnce(folder, copy, token).ConfigureAwait(false);
                return;
            }
            catch (Exception ex)
                when (!token.IsCancellationRequested
                    && ex
                        is HttpIOException
                            or HttpRequestException { StatusCode: null }
                            or OperationCanceledException
                            or EndOfStreamException
                )
            {
                if (attempt != 0)
                    throw new UpdateTransferException(ex);
                await Task.Delay(400, token).ConfigureAwait(false);
            }
        }
    }

    async Task TransferOnce(
        string folder,
        Func<Stream, CancellationToken, Task> copy,
        CancellationToken token
    )
    {
        string temp = Path.Combine(folder, Path.GetRandomFileName());
        try
        {
            await using (
                var output = new FileStream(
                    temp,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    65536,
                    FileOptions.Asynchronous
                )
            )
            {
                await copy(output, token).ConfigureAwait(false);
                if (output.Length < Size)
                    throw new EndOfStreamException();
            }
            using (await OpenVerified(temp, token).ConfigureAwait(false))
                token.ThrowIfCancellationRequested();
            File.Move(temp, Cached(folder), true);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    internal Task<FileStream> VerifyInstaller(string folder, CancellationToken token)
    {
        if (Commit == null || !IsAvailable(DateTimeOffset.UtcNow))
            throw new InvalidDataException();
        return OpenVerified(Cached(folder), token);
    }

    async Task<FileStream> OpenVerified(string path, CancellationToken token)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException();
        var file = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            65536,
            FileOptions.Asynchronous | FileOptions.SequentialScan
        );
        try
        {
            if (
                file.Length is <= 0 or > MaxBytes
                || file.Length != Size
                || !Convert
                    .ToHexString(await SHA256.HashDataAsync(file, token).ConfigureAwait(false))
                    .Equals(Hash, StringComparison.OrdinalIgnoreCase)
            )
                throw new InvalidDataException();
            return file;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }
}

internal sealed class UpdateTransferException(Exception inner)
    : IOException("The update transfer was interrupted.", inner) { }
