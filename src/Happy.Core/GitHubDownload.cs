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

    internal static async Task<byte[]> Get(
        Uri target,
        CancellationToken token,
        bool redirects = true
    )
    {
        try
        {
            return await Read(target, token, redirects).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException { StatusCode: null })
        {
            await Task.Delay(400, token).ConfigureAwait(false);
            return await Read(target, token, redirects).ConfigureAwait(false);
        }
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
    internal static async Task<Uri> Redirect(Uri target, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, target);
        request.Headers.UserAgent.ParseAdd("Happy");
        using var response = await client
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
            .ConfigureAwait(false);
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

    static async Task<byte[]> Read(Uri target, CancellationToken token, bool redirects)
    {
        using var buffer = new MemoryStream();
        await CopyTo(target, buffer, MaxBytes, token, redirects).ConfigureAwait(false);
        return buffer.ToArray();
    }

    internal static async Task CopyTo(
        Uri target,
        Stream output,
        long limit,
        CancellationToken token,
        bool redirects = true,
        IProgress<int>? progress = null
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
            using var response = await client
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);
            if (
                (int)response.StatusCode is 301 or 302 or 303 or 307 or 308
                && response.Headers.Location is Uri location
            )
            {
                target = new Uri(target, location);
                if (
                    !redirects
                    || target.Scheme != "https"
                    || !target.IsDefaultPort
                    || target.UserInfo != ""
                    || target.IdnHost
                        is not (
                            "github.com"
                            or "raw.githubusercontent.com"
                            or "release-assets.githubusercontent.com"
                            or "objects.githubusercontent.com"
                            or "github-releases.githubusercontent.com"
                        )
                )
                    throw new Exception("Unexpected download redirect. Nothing was saved.");
                continue;
            }
            if (
                target.IdnHost == "api.github.com"
                && GitHubRateLimitException.FromResponse(response, DateTimeOffset.UtcNow)
                    is { } limitError
            )
                throw limitError;
            response.EnsureSuccessStatusCode();
            long? length = response.Content.Headers.ContentLength;
            if (length > limit)
                throw new Exception(tooLarge);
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
                    throw new Exception(tooLarge);
                await output.WriteAsync(chunk.AsMemory(0, count), token).ConfigureAwait(false);
                if (progress != null && received * 100 / limit > percent)
                    progress.Report(percent = (int)(received * 100 / limit));
            }
            return;
        }
        throw new Exception("Too many GitHub redirects.");
    }
}
