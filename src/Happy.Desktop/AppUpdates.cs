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
    static readonly Uri Latest = new(
        "https://api.github.com/repos/guideblade/happy/releases/latest"
    );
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

    internal static async Task<AppRelease?> Check(CancellationToken token)
    {
        try
        {
            byte[] json = await GitHubDownload
                .Get(Latest, token, redirects: false)
                .ConfigureAwait(false);
            return Parse(json, Current);
        }
        catch (HttpRequestException ex)
            when (ex.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
        {
            // Users of a shared VPN exit also share the anonymous API quota.
            return await CheckPublicPage(Current, token).ConfigureAwait(false);
        }
    }

    const string Releases = "https://github.com/guideblade/happy/releases/";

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

    internal static async Task<AppRelease?> CheckPublicPage(
        Version current,
        CancellationToken token
    )
    {
        var redirect = await GitHubDownload
            .Redirect(new Uri(Releases + "latest"), token)
            .ConfigureAwait(false);
        const string prefix = Releases + "tag/";
        if (!redirect.AbsoluteUri.StartsWith(prefix, StringComparison.Ordinal))
            throw new InvalidDataException();
        var version = StableVersion(redirect.AbsoluteUri[prefix.Length..]);
        if (version <= current)
            return null;
        var assets = await GitHubDownload
            .Get(new Uri(Releases + "expanded_assets/v" + version), token, redirects: false)
            .ConfigureAwait(false);
        return ParseAssets(version, Encoding.UTF8.GetString(assets));
    }

    // Only accept the digest control for our exact filename in GitHub's generated
    // asset list. Never parse release notes, follow page links or trust rounded sizes.
    internal static AppRelease ParseAssets(Version version, string html)
    {
        var release = new AppRelease(version, null, "");
        string link = $"href=\"{release.Url.AbsolutePath}\"";
        string marker =
            $"aria-label=\"Copy to clipboard digest for Happy-Setup-{version}-x64.exe\"";
        int start = html.IndexOf(marker, StringComparison.Ordinal);
        if (
            start < 0
            || start != html.LastIndexOf(marker, StringComparison.Ordinal)
            || !html.Contains(link, StringComparison.Ordinal)
        )
            throw new InvalidDataException();
        int end = html.IndexOf('>', start);
        const string prefix = "value=\"sha256:";
        int value =
            end < 0 ? -1 : html.IndexOf(prefix, start, end - start, StringComparison.Ordinal);
        if (
            value < 0
            || value + prefix.Length + 64 >= end
            || html[value + prefix.Length + 64] != '"'
        )
            throw new InvalidDataException();
        string hash = html.Substring(value + prefix.Length, 64);
        if (!hash.All(Uri.IsHexDigit))
            throw new InvalidDataException();
        return release with { Hash = hash };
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
        var release = new AppRelease(version, size, digest[7..]);
        if (asset.GetProperty("browser_download_url").GetString() != release.Url.AbsoluteUri)
            throw new InvalidDataException();
        return release;
    }
}

internal sealed record AppRelease(Version Version, long? Size, string Hash)
{
    internal const int MaxBytes = 256 * 1024 * 1024;
    internal Uri Url =>
        new(
            $"https://github.com/guideblade/happy/releases/download/v{Version}/Happy-Setup-{Version}-x64.exe"
        );

    internal bool Automatic(UpdateMode mode, UpdateMode operation, Version current) =>
        Version > current && Version.Major == current.Major && mode >= operation;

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

    internal async Task Download(string folder, IProgress<int> progress, CancellationToken token)
    {
        Directory.CreateDirectory(folder);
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
                await GitHubDownload
                    .CopyTo(Url, output, Size ?? MaxBytes, token, progress: progress)
                    .ConfigureAwait(false);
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

    internal Task<FileStream> VerifyInstaller(string folder, CancellationToken token) =>
        OpenVerified(Cached(folder), token);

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
                || Size.HasValue && file.Length != Size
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
