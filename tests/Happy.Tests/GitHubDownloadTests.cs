using System.Net.Http;

namespace Happy.Tests;

internal static partial class Tests
{
    sealed class GitHubHandler(Func<int, HttpResponseMessage> respond) : HttpMessageHandler
    {
        internal int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            Expect(
                request.Method == HttpMethod.Get && request.RequestUri?.IdnHost == "api.github.com",
                "only fetch the original metadata URL"
            );
            return Task.FromResult(respond(++Requests));
        }
    }

    static void TestGitHubDownload()
    {
        TestReleaseRefs();
        static byte[] Read(GitHubHandler handler, CancellationToken token = default)
        {
            using var client = new HttpClient(handler);
            return GitHubDownload
                .Get(new Uri("https://api.github.com/metadata"), token, limit: 4, transport: client)
                .GetAwaiter()
                .GetResult();
        }

        var brief = new GitHubHandler(n =>
            n == 1
                ? new(HttpStatusCode.BadGateway)
                : new() { Content = new ByteArrayContent([1, 2, 3, 4]) }
        );
        Expect(
            Read(brief).SequenceEqual(new byte[] { 1, 2, 3, 4 }) && brief.Requests == 2,
            "recover from a transient GitHub outage and accept the exact byte limit"
        );

        var down = new GitHubHandler(_ => new(HttpStatusCode.ServiceUnavailable));
        var error = Fails<HttpRequestException>(() => Read(down), "persistent GitHub outage");
        Expect(
            down.Requests == 2 && error.StatusCode == HttpStatusCode.ServiceUnavailable,
            "preserve the failure after one retry"
        );

        static void Reject<T>(Func<HttpResponseMessage> reply, string reason)
            where T : Exception
        {
            var handler = new GitHubHandler(_ => reply());
            Fails<T>(() => Read(handler), reason);
            Expect(handler.Requests == 1, "no retry after " + reason);
        }

        Reject<GitHubRateLimitException>(() => new(HttpStatusCode.TooManyRequests), "API quota");
        Reject<HttpRequestException>(() => new(HttpStatusCode.Forbidden), "access denied");
        Reject<HttpRequestException>(
            () =>
                new(HttpStatusCode.ServiceUnavailable)
                {
                    Headers = { RetryAfter = new(TimeSpan.FromMinutes(1)) },
                },
            "server requested a delay"
        );
        Reject<HttpRequestException>(
            () => throw new HttpRequestException(HttpRequestError.SecureConnectionError, "TLS"),
            "TLS failure"
        );
        Reject<InvalidDataException>(
            () =>
                new(HttpStatusCode.Redirect)
                {
                    Headers = { Location = new Uri("https://example.test/metadata") },
                },
            "unexpected redirect"
        );
        Reject<InvalidDataException>(
            () => new() { Content = new ByteArrayContent(new byte[5]) },
            "oversized metadata"
        );
        Reject<InvalidDataException>(
            () =>
                new()
                {
                    Content = new ByteArrayContent(new byte[5])
                    {
                        Headers = { ContentLength = null },
                    },
                },
            "oversized response without Content-Length"
        );

        using var stop = new CancellationTokenSource();
        var interrupted = new GitHubHandler(_ =>
        {
            stop.Cancel();
            return new(HttpStatusCode.GatewayTimeout);
        });
        Fails<OperationCanceledException>(() => Read(interrupted, stop.Token), "cancel retry");
        Expect(interrupted.Requests == 1, "cancellation stops the next attempt");
    }
}
