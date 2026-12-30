using System.Net.Http;

namespace Happy.Core;

internal sealed class GitHubRateLimitException(HttpStatusCode status, DateTimeOffset retryAt)
    : HttpRequestException("GitHub API request limit reached.", null, status)
{
    internal DateTimeOffset RetryAt { get; } = retryAt;

    internal static GitHubRateLimitException? FromResponse(
        HttpResponseMessage response,
        DateTimeOffset now
    )
    {
        if (response.StatusCode is not (HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests))
            return null;
        var headers = response.Headers;
        string? Header(string name) =>
            headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;
        bool exhausted = Header("X-RateLimit-Remaining") == "0";
        var retry = headers.RetryAfter;
        if (!exhausted && retry == null && response.StatusCode == HttpStatusCode.Forbidden)
            return null;

        DateTimeOffset? until = retry?.Date;
        if (retry?.Delta is { } delay && delay > TimeSpan.Zero && delay <= TimeSpan.FromDays(1))
            until = now + delay;
        if (
            exhausted
            && long.TryParse(Header("X-RateLimit-Reset"), out long epoch)
            && epoch > now.ToUnixTimeSeconds()
            && epoch <= now.AddDays(1).ToUnixTimeSeconds()
        )
        {
            var reset = DateTimeOffset.FromUnixTimeSeconds(epoch);
            if (until == null || reset > until)
                until = reset;
        }
        if (until == null || until <= now || until > now.AddDays(1))
            until = now.AddMinutes(exhausted ? 60 : 1);
        return new(response.StatusCode, until.Value);
    }
}

// Shared by the public list downloader and the fixed GitHub release manager.
internal static class GitHubDownload
{
    internal const int MaxBytes = 16 * 1024 * 1024;

    internal static Task<byte[]> Get(
        Uri target,
        CancellationToken token,
        bool redirects = true,
        int limit = MaxBytes,
        HttpClient? transport = null
    ) =>
        RetryOnce(
            async () =>
            {
                using var buffer = new MemoryStream();
                await CopyTo(target, buffer, limit, token, redirects, transport: transport)
                    .ConfigureAwait(false);
                return buffer.ToArray();
            },
            token
        );

    // Only retry reads that can be restarted from scratch. The installer manages
    // its own temporary files and must never append a retry to a partial file.
    static async Task<T> RetryOnce<T>(Func<Task<T>> read, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            return await read().ConfigureAwait(false);
        }
        catch (Exception ex)
            when (ex
                    is TemporaryFailure
                        or IOException
                        or HttpRequestException
                        {
                            StatusCode: null,
                            HttpRequestError: HttpRequestError.ConnectionError
                                or HttpRequestError.NameResolutionError
                                or HttpRequestError.ResponseEnded,
                        }
            )
        {
            await Task.Delay(400, token).ConfigureAwait(false);
            return await read().ConfigureAwait(false);
        }
    }

    internal sealed class TemporaryFailure(HttpStatusCode status)
        : HttpRequestException($"GitHub returned HTTP {(int)status}.", null, status);

    static void CheckStatus(Uri target, HttpResponseMessage response)
    {
        if (
            target.IdnHost == "api.github.com"
            && GitHubRateLimitException.FromResponse(response, DateTimeOffset.UtcNow)
                is { } limitError
        )
            throw limitError;
        if (
            (int)response.StatusCode is 408 or 500 or 502 or 503 or 504
            && !response.Headers.Contains("Retry-After")
        )
            throw new TemporaryFailure(response.StatusCode);
        response.EnsureSuccessStatusCode();
    }

    static readonly HttpClient client = new(
        new HttpClientHandler
        {
            UseCookies = false,
            AllowAutoRedirect = false,
            UseDefaultCredentials = false,
        }
    )
    {
        Timeout = TimeSpan.FromSeconds(28),
    };

    // Read one Location header only. The caller validates its exact owner, repo and tag.
    internal static Task<Uri> Redirect(Uri target, CancellationToken token) =>
        RetryOnce(() => ReadLocation(target, token), token);

    static async Task<Uri> ReadLocation(Uri target, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, target);
        request.Headers.UserAgent.ParseAdd("Happy");
        using var response = await client
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
            .ConfigureAwait(false);
        if ((int)response.StatusCode >= 400)
            CheckStatus(target, response);
        if (
            response.StatusCode
                is not (
                    HttpStatusCode.Found
                    or HttpStatusCode.MovedPermanently
                    or HttpStatusCode.SeeOther
                    or HttpStatusCode.TemporaryRedirect
                    or HttpStatusCode.PermanentRedirect
                )
            || response.Headers.Location is not { IsAbsoluteUri: true } location
        )
            throw new InvalidDataException("Missing GitHub release redirect.");
        return location;
    }

    internal static async Task CopyTo(
        Uri target,
        Stream output,
        long limit,
        CancellationToken token,
        bool redirects = true,
        IProgress<int>? progress = null,
        HttpClient? transport = null
    )
    {
        string tooLarge =
            limit == MaxBytes
                ? "Download is larger than 16 MB."
                : "Download exceeds the published file size.";
        for (int n = 0; n < 6; n++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, target);
            request.Headers.UserAgent.ParseAdd("Happy");
            using var response = await (transport ?? client)
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
            {
                if (
                    !redirects
                    || response.Headers.Location is not Uri location
                    || !Uri.TryCreate(target, location, out var next)
                    || next.Scheme != "https"
                    || !next.IsDefaultPort
                    || next.UserInfo != ""
                    || next.IdnHost
                        is not (
                            "github.com"
                            or "raw.githubusercontent.com"
                            or "release-assets.githubusercontent.com"
                            or "objects.githubusercontent.com"
                            or "github-releases.githubusercontent.com"
                        )
                )
                    throw new InvalidDataException(
                        "Unexpected download redirect. Nothing was saved."
                    );
                target = next;
                continue;
            }
            CheckStatus(target, response);
            long? length = response.Content.Headers.ContentLength;
            if (length > limit)
                throw new InvalidDataException(tooLarge);
            if (progress != null && length is > 0)
                limit = length.Value;
            using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            byte[] chunk = new byte[32768];
            int count,
                percent = 0;
            long received = 0;
            while (true)
            {
                try
                {
                    count = await input.ReadAsync(chunk, token).ConfigureAwait(false);
                }
                catch (IOException ex) when (ex is not HttpIOException)
                {
                    // Distinguish an interrupted response from a failed local file write.
                    throw new HttpIOException(HttpRequestError.ResponseEnded, ex.Message, ex);
                }
                if (count == 0)
                    break;
                received += count;
                if (received > limit)
                    throw new InvalidDataException(tooLarge);
                await output.WriteAsync(chunk.AsMemory(0, count), token).ConfigureAwait(false);
                if (progress != null && received * 100 / limit > percent)
                    progress.Report(percent = (int)(received * 100 / limit));
            }
            return;
        }
        throw new InvalidDataException("Too many GitHub redirects.");
    }
}
