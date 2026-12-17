using System.Net.Http;
using Happy.Desktop;

namespace Happy.Tests;

internal static partial class Tests
{
    sealed class StubIpHandler(string body, HttpStatusCode status = HttpStatusCode.OK)
        : HttpMessageHandler
    {
        internal int Calls;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken token
        )
        {
            Calls++;
            Expect(
                request.Method == HttpMethod.Get
                    && request.Content == null
                    && request.RequestUri
                        is { Scheme: "https", Host: "ipwho.is", AbsolutePath: "/" } url
                    && url.Query
                        == "?fields=success,ip,country,region,city,postal,latitude,longitude,timezone.id,connection.asn,connection.isp,connection.org",
                "fixed public lookup with no local parameters"
            );
            token.ThrowIfCancellationRequested();
            return Task.FromResult(
                new HttpResponseMessage(status) { Content = new StringContent(body) }
            );
        }
    }

    static void TestIpLookupSession(IpInfo first, IpInfo second)
    {
        var session = new IpLookupSession();
        var start = DateTimeOffset.UnixEpoch;
        var expiry = start.AddMinutes(15);
        session.Observe("ON", "READY", "a", start);
        void Store(IpInfo info, DateTimeOffset at)
        {
            using var check = session.Begin();
            Expect(session.Complete(check, info, at), "accept the current IP check");
        }

        Store(first, start);
        session.Cancel(); // Leaving the tool releases pending work only.
        Expect(
            !session.Observe("ON", "READY", "a", expiry.AddTicks(-1))
                && session.Cached?.Info == first
                && session.Cached.CheckedAt == start,
            "returning before expiry reuses the result and original time"
        );
        Expect(
            session.Observe("ON", "READY", "a", expiry) && session.Cached == null,
            "the check expires at exactly fifteen minutes"
        );

        Store(first, start);
        using (var failed = session.Begin())
            session.Complete(failed, null, start.AddMinutes(5));
        Expect(session.Cached?.CheckedAt == start, "a failed refresh never extends the cache");
        using (var refresh = session.Begin())
        {
            session.Observe("ON", "READY", "a", expiry);
            Expect(
                session.Cached == null && !refresh.IsCancellationRequested,
                "expiry leaves a fresh request in progress"
            );
            session.Complete(refresh, second, expiry);
        }
        Expect(
            session.Cached?.Info == second && session.Cached.CheckedAt == expiry,
            "successful refresh replaces the result and timestamp"
        );

        foreach (
            var (mode, state, revision) in new[]
            {
                ("ON", "READY", "b"),
                ("ON", "DIRECT", "b"),
                ("OFF", "DIRECT", "b"),
            }
        )
        {
            using var pending = session.Begin();
            Expect(
                session.Observe(mode, state, revision, expiry)
                    && session.Cached == null
                    && pending.IsCancellationRequested,
                "route, state and mode changes invalidate visible or hidden results"
            );
            Store(second, expiry);
            Expect(
                !session.Complete(pending, first, expiry) && session.Cached?.Info == second,
                "a late response cannot replace a newer result"
            );
        }
        session.Invalidate();
        Expect(session.Cached == null, "server or network changes forget the last IP");
        using var retry = session.Begin();
        session.Complete(retry, null, expiry);
        Expect(session.Cached == null && !session.Checking, "failed checks are not cached");
    }

    static void TestIpInfo()
    {
        const string payload = """
            {"ip":"198.51.100.10","success":true,"country":"Netherlands","region":"North Holland","city":"Amsterdam",
             "postal":"1096","latitude":52.3385,"longitude":4.9168,"timezone":{"id":"Europe/Amsterdam"},
             "connection":{"asn":64512,"isp":"Example Network","org":"Example Organization"}}
            """;
        var handler = new StubIpHandler(payload);
        var info = IpInfo.LookupAsync(default, handler).GetAwaiter().GetResult();
        Expect(
            handler.Calls == 1 && info.Address == "198.51.100.10" && !info.IsV6,
            "single explicit IPv4 check"
        );
        Expect(
            info.Location == "Netherlands, North Holland, Amsterdam, ZIP: 1096"
                && info.Coordinates == "52.3385, 4.9168",
            "location and invariant coordinates"
        );
        Expect(
            IpInfo
                .Parse("""{"success":true,"ip":"192.0.2.2","city":"Example","postal":"00123"}""")
                .Location == "Example, ZIP: 00123",
            "partial locations keep postal leading zeros"
        );
        Expect(
            IpInfo
                .Parse(
                    """{"success":true,"ip":"192.0.2.3","region":"Example","city":"Example","postal":12345}"""
                )
                .Location == "Example, ZIP: 12345",
            "numeric postal codes and repeated place names"
        );
        Expect(
            IpInfo
                .Parse("""{"success":true,"ip":"192.0.2.4","city":"Example","postal":null}""")
                .Location == "Example",
            "no empty postal label when the provider omits the code"
        );
        Expect(
            info.Timezone == "Europe/Amsterdam"
                && info.Asn == "AS64512"
                && info.Provider == "Example Network"
                && info.Organization == "Example Organization",
            "network info"
        );
        var v6 = IpInfo.Parse(
            """{"success":true,"ip":"2001:db8::8","latitude":0,"longitude":-3}"""
        );
        Expect(
            v6.IsV6
                && v6.Address == "2001:db8::8"
                && v6.Coordinates == "0.0, -3.0"
                && v6.Asn == ""
                && v6.Location == "",
            "IPv6 and absent metadata"
        );
        TestIpLookupSession(info, v6);
        var partial = IpInfo.Parse(
            """{"success":true,"ip":"192.0.2.1","latitude":95,"longitude":0,"timezone":"?","connection":{"org":"bogus\nvalue"}}"""
        );
        Expect(
            partial.Coordinates == "" && partial.Timezone == "" && partial.Organization == "",
            "malformed metadata"
        );
        Fails<JsonException>(() => IpInfo.Parse("invalid"), "malformed IP response");
        foreach (
            var bad in new[]
            {
                "{}",
                """{"success":false,"ip":"192.0.2.1"}""",
                """{"success":true,"ip":"?"}""",
                """{"success":true,"ip":"127.0.0.1"}""",
                """{"success":true,"ip":"123"}""",
            }
        )
            Fails<InvalidDataException>(() => IpInfo.Parse(bad), $"invalid IP response {bad}");
        foreach (
            var code in new[]
            {
                HttpStatusCode.TooManyRequests,
                HttpStatusCode.Redirect,
                HttpStatusCode.BadGateway,
            }
        )
        {
            var error = new StubIpHandler(payload, code);
            var failure = Fails<HttpRequestException>(
                () => IpInfo.LookupAsync(default, error).GetAwaiter().GetResult(),
                "reject failed lookup"
            );
            Expect(failure.StatusCode == code, $"report provider status {code}");
            Expect(error.Calls == 1, "no retries or fallback");
        }
        Fails<HttpRequestException>(
            () =>
                IpInfo
                    .LookupAsync(default, new StubIpHandler(payload + new string(' ', 32769)))
                    .GetAwaiter()
                    .GetResult(),
            "bounded IP response"
        );
        Fails<OperationCanceledException>(
            () =>
                IpInfo
                    .LookupAsync(new CancellationToken(true), new StubIpHandler(payload))
                    .GetAwaiter()
                    .GetResult(),
            "cancel IP lookup"
        );
    }
}
