using System.Net.Http;

namespace Happy.Desktop;

internal static partial class AppUpdates
{
    const string SigningKey =
        "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEbEVZ9s3ftl/9wZB+XTmHxxEU0QFrv6uEV/1zcnqIFij2323Z1wB7rSkyAzNC65WtiU5AMs5H7Iy2XrPUl23Vnw==";
    const int ManifestLimit = 16 * 1024;
    static readonly Uri Refs = new(
        "https://github.com/guideblade/happy.git/info/refs?service=git-upload-pack"
    );

    static Task<(AppRelease? Release, DateTimeOffset? RetryAt)> Discover(
        CancellationToken token,
        Func<bool> earlyUpdates
    ) =>
        Discover(
            Current,
            GitHubDownload.Redirect,
            (url, ct) =>
                url == Refs
                    ? GitHubDownload.Get(url, ct, redirects: false, limit: 1024 * 1024)
                    : GitHubDownload.Get(url, ct, limit: ManifestLimit),
            GetMetadata,
            token,
            earlyUpdates
        );

    // Manual checks, scheduled checks and revalidation all start outside the REST
    // cooldown. A redirect is sufficient to rule out an update, never to install it.
    internal static async Task<(AppRelease? Release, DateTimeOffset? RetryAt)> Discover(
        Version current,
        Func<Uri, CancellationToken, Task<Uri>> redirect,
        Func<Uri, CancellationToken, Task<byte[]>> download,
        Func<Uri, CancellationToken, Task<byte[]>> api,
        CancellationToken token,
        Func<bool> earlyUpdates,
        string publicKey = SigningKey,
        DateTimeOffset? now = null
    )
    {
        token.ThrowIfCancellationRequested();
        Version latest;
        AppRelease? evidence = null;
        try
        {
            const string prefix = Releases + "tag/";
            var location = await redirect(new Uri(Releases + "latest"), token)
                .ConfigureAwait(false);
            if (
                !location.IsAbsoluteUri
                || !location.OriginalString.StartsWith(prefix, StringComparison.Ordinal)
            )
                throw new InvalidDataException();
            latest = StableVersion(location.OriginalString[prefix.Length..]);
        }
        catch (Exception ex) when (Unavailable(ex, token))
        {
            token.ThrowIfCancellationRequested();
            evidence = await ReadApi(current, api, token).ConfigureAwait(false);
            if (evidence == null)
                return (null, null);
            latest = evidence.Version;
        }
        token.ThrowIfCancellationRequested();
        if (latest <= current)
            return (null, null);

        var url = new Uri($"{Releases}download/v{latest}/Happy-update.json");
        byte[] bytes = await download(url, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        var (release, main) = VerifyManifest(bytes, current, latest, publicKey);

        // The signer proved ancestry up to this exact tip. If the branch has
        // advanced, require independent live ancestry and identical release data.
        if (evidence == null)
        {
            bool matches;
            try
            {
                matches = ReleaseRefs.Matches(
                    await download(Refs, token).ConfigureAwait(false),
                    release,
                    main
                );
            }
            catch (Exception ex) when (Unavailable(ex, token))
            {
                matches = false;
            }
            token.ThrowIfCancellationRequested();
            if (!matches)
                evidence = await ReadApi(current, api, token).ConfigureAwait(false)
                    ?? throw new InvalidDataException();
        }
        token.ThrowIfCancellationRequested();
        if (evidence != null && evidence != release)
            throw new InvalidDataException();
        return Offer(release, earlyUpdates, now ?? DateTimeOffset.UtcNow);
    }

    static bool Unavailable(Exception ex, CancellationToken token) =>
        !token.IsCancellationRequested
        && ex
            is HttpRequestException
                or IOException
                or InvalidDataException
                or UriFormatException
                or OperationCanceledException;

    internal static (AppRelease? Release, DateTimeOffset? RetryAt) Offer(
        AppRelease release,
        Func<bool> earlyUpdates,
        DateTimeOffset now
    )
    {
        // Another session can revoke early updates while GitHub responds.
        if (release.Urgent || earlyUpdates())
            release = release with { AvailableAt = release.Published };
        return release.IsAvailable(now) ? (release, null) : (null, release.AvailableAt);
    }

    static (AppRelease Release, string Main) VerifyManifest(
        byte[] bytes,
        Version current,
        Version latest,
        string publicKey
    )
    {
        if (bytes.Length > ManifestLimit)
            throw new InvalidDataException();
        try
        {
            using var envelope = JsonDocument.Parse(bytes);
            byte[] payload = envelope.RootElement.GetProperty("payload").GetBytesFromBase64();
            byte[] signature = envelope.RootElement.GetProperty("signature").GetBytesFromBase64();
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
            if (
                !key.VerifyData(
                    payload,
                    signature,
                    HashAlgorithmName.SHA256,
                    DSASignatureFormat.Rfc3279DerSequence
                )
            )
                throw new InvalidDataException();

            using var doc = JsonDocument.Parse(payload);
            var root = doc.RootElement;
            if (root.GetProperty("schema").GetString() != "guideblade/happy/v1")
                throw new InvalidDataException();
            var release = Parse(root.GetProperty("release"), current);
            if (release == null || release.Version != latest)
                throw new InvalidDataException();
            return (
                release with
                {
                    Commit = Sha(root, "commit"),
                    TagObject = Sha(root, "tagObject"),
                    Urgent = root.GetProperty("urgent").GetBoolean(),
                },
                Sha(root, "main")
            );
        }
        catch (Exception ex)
            when (ex
                    is CryptographicException
                        or JsonException
                        or KeyNotFoundException
                        or InvalidOperationException
                        or FormatException
                        or ArgumentOutOfRangeException
            )
        {
            throw new InvalidDataException("Invalid signed Happy release.", ex);
        }
    }
}
