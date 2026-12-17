using System.Text.RegularExpressions;

namespace Happy.Desktop;

// The portable companion has its own lifetime. Only manage Happy's private copy.
internal sealed class SpotifyCompanion(string folder)
{
    internal static readonly SpotifyCompanion Current = new(
        Path.Combine(PolicyStore.Home, "Companions", "BurntSushi")
    );
    const string Asset = "BurntSushi.exe";
    const string Repo = "OpenByteDev/burnt-sushi";
    const string Latest = "https://api.github.com/repos/" + Repo + "/releases/latest";
    const int Limit = GitHubDownload.MaxBytes;
    readonly string binary = Path.Combine(folder, Asset);
    readonly string manifest = Path.Combine(folder, "release.json");

    internal sealed record Release(string Version, long Size, string Sha256)
    {
        internal Uri Download =>
            new("https://github.com/" + Repo + "/releases/download/" + Version + "/" + Asset);

        internal bool Valid() =>
            Version is { Length: <= 64 }
            && Regex.IsMatch(Version, @"\Av?[0-9]+\.[0-9]+\.[0-9]+(?:\.[0-9]+)?\z")
            && Size is > 0 and <= Limit
            && Sha256 is { Length: 64 }
            && Sha256.All(Uri.IsHexDigit);

        internal void Verify(byte[] bytes)
        {
            if (
                !Valid()
                || bytes.Length != Size
                || !Convert
                    .ToHexString(SHA256.HashData(bytes))
                    .Equals(Sha256, StringComparison.OrdinalIgnoreCase)
            )
                throw new Exception(
                    Tr("BurntSushi failed verification. Nothing was launched or installed.")
                );
        }
    }

    internal static Release ParseRelease(byte[] bytes)
    {
        using var doc = JsonDocument.Parse(bytes);
        var data = doc.RootElement;
        if (data.GetProperty("draft").GetBoolean() || data.GetProperty("prerelease").GetBoolean())
            throw new Exception(Tr("No stable BurntSushi release is available."));
        var asset = data.GetProperty("assets")
            .EnumerateArray()
            .SingleOrDefault(a => a.GetProperty("name").GetString() == Asset);
        if (
            asset.ValueKind != JsonValueKind.Object
            || !asset.TryGetProperty("digest", out var field)
            || field.GetString() is not string digest
            || !digest.StartsWith("sha256:", StringComparison.Ordinal)
        )
            throw new Exception(
                Tr("GitHub did not provide a portable release with a SHA-256 checksum.")
            );
        var release = new Release(
            data.GetProperty("tag_name").GetString() ?? "",
            asset.GetProperty("size").GetInt64(),
            digest[7..]
        );
        if (
            !release.Valid()
            || asset.GetProperty("browser_download_url").GetString() != release.Download.AbsoluteUri
        )
            throw new Exception(
                Tr("Unexpected BurntSushi release details. Nothing was installed.")
            );
        return release;
    }

    internal static async Task<Release> LatestRelease(CancellationToken token) =>
        ParseRelease(
            await GitHubDownload.Get(new Uri(Latest), token, redirects: false).ConfigureAwait(false)
        );

    internal Release? Installed()
    {
        if (!File.Exists(manifest) || !File.Exists(binary) || new FileInfo(manifest).Length > 4096)
            return null;
        try
        {
            var info = JsonSerializer.Deserialize<Release>(File.ReadAllBytes(manifest));
            return info?.Valid() == true ? info : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal bool HasFiles => File.Exists(manifest) || File.Exists(binary);

    internal enum Running
    {
        Stopped,
        Managed,
        Other,
    }

    internal Running Status()
    {
        var result = Running.Stopped;
        foreach (var task in Process.GetProcessesByName("BurntSushi"))
        {
            using (task)
            {
                try
                {
                    if (
                        string.Equals(
                            task.MainModule?.FileName,
                            binary,
                            StringComparison.OrdinalIgnoreCase
                        )
                    )
                        result = Running.Managed;
                    else if (result == Running.Stopped)
                        result = Running.Other;
                }
                catch (Exception ex)
                    when (ex
                            is InvalidOperationException
                                or System.ComponentModel.Win32Exception
                                or NotSupportedException
                    )
                {
                    if (result == Running.Stopped)
                        result = Running.Other;
                }
            }
        }
        return result;
    }

    void EnsureStopped()
    {
        if (Status() == Running.Managed)
            throw new Exception(Tr("Exit BurntSushi from its tray icon first."));
    }

    internal bool Matches(Release release)
    {
        if (
            Installed() != release
            || !File.Exists(binary)
            || new FileInfo(binary).Length != release.Size
        )
            return false;
        using var file = File.OpenRead(binary);
        return Verified(file, release);
    }

    internal async Task<string> InstallLatest(CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(75));
        var release = await LatestRelease(limit.Token).ConfigureAwait(false);
        if (Matches(release))
            return "BurntSushi " + release.Version + Tr(" is up to date.");
        var bytes = await GitHubDownload.Get(release.Download, limit.Token).ConfigureAwait(false);
        Install(release, bytes, limit.Token);
        return Tr("Installed BurntSushi ")
            + release.Version
            + Tr(". Choose Start when you’re ready.");
    }

    internal void Install(Release release, byte[] bytes, CancellationToken token)
    {
        release.Verify(bytes);
        token.ThrowIfCancellationRequested();
        EnsureStopped();
        Directory.CreateDirectory(folder);
        var prefix = Path.Combine(folder, Guid.NewGuid().ToString("N"));
        string pending = prefix + ".tmp",
            record = prefix + ".json",
            previous = prefix + ".bak";
        try
        {
            File.WriteAllBytes(pending, bytes);
            File.WriteAllBytes(record, JsonSerializer.SerializeToUtf8Bytes(release));
            token.ThrowIfCancellationRequested();
            bool updating = File.Exists(binary);
            if (updating)
                File.Replace(pending, binary, previous);
            else
                File.Move(pending, binary);
            try
            {
                File.Move(record, manifest, true);
            }
            catch
            {
                if (updating)
                    File.Move(previous, binary, true);
                else
                    File.Delete(binary);
                throw;
            }
            File.Delete(previous);
        }
        finally
        {
            File.Delete(pending);
            File.Delete(record);
        }
    }

    static bool Verified(FileStream file, Release release) =>
        file.Length == release.Size
        && Convert
            .ToHexString(SHA256.HashData(file))
            .Equals(release.Sha256, StringComparison.OrdinalIgnoreCase);

    internal void Start()
    {
        if (Status() != Running.Stopped)
            throw new Exception(
                Tr("BurntSushi is already running. Exit it from its tray icon first.")
            );
        if (Installed() is not Release release || !File.Exists(binary))
            throw new Exception(Tr("Use Update to repair this installation."));
        using var file = File.OpenRead(binary);
        if (!Verified(file, release))
            throw new Exception(
                Tr("The installed file has changed. Use Update to verify and repair it.")
            );
        using var process = Process.Start(
            new ProcessStartInfo(binary) { UseShellExecute = false, WorkingDirectory = folder }
        );
    }

    internal void Remove()
    {
        EnsureStopped();
        File.Delete(binary);
        File.Delete(manifest);
    }
}
