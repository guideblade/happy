using System.Net.Http;
using Happy.Desktop;

namespace Happy.Tests;

internal static partial class Tests
{
    sealed class SubscriptionHandler(params HttpResponseMessage[] replies) : HttpMessageHandler
    {
        internal int Requests { get; private set; }
        internal HttpRequestError? FirstFailure { get; init; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            Expect(
                request.RequestUri?.AbsoluteUri == "https://example.test/servers"
                    && request.Method == HttpMethod.Get,
                "retry only the subscription URL"
            );
            int index = Requests++;
            if (index == 0 && FirstFailure is { } failure)
                throw new HttpRequestException(failure, "https://example.test/secret");
            return Task.FromResult(replies[FirstFailure == null ? index : index - 1]);
        }
    }

    static void TestSubscriptionRetry(string server)
    {
        static HttpResponseMessage Busy(int seconds)
        {
            var message = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            message.Headers.RetryAfter = new(TimeSpan.FromSeconds(seconds));
            return message;
        }
        static Subscription Fetch(SubscriptionHandler handler, Func<bool>? routeReady = null)
        {
            using var client = new HttpClient(handler);
            return Subscription
                .Download(
                    client,
                    new Uri("https://example.test/servers"),
                    false,
                    routeReady: routeReady
                )
                .GetAwaiter()
                .GetResult();
        }

        var ok = new HttpResponseMessage { Content = new StringContent(server) };
        ok.Headers.Add("subscription-userinfo", "download=80; total=100");
        var temporary = new SubscriptionHandler(Busy(0), ok);
        Expect(
            Fetch(temporary).Details?.UsedBytes == 80 && temporary.Requests == 2,
            "503 retry loads the successful response"
        );
        var persistent = new SubscriptionHandler(Busy(0), Busy(0));
        var changed = new SubscriptionHandler(Busy(0));
        var cancelled = Fails<ProviderNotice>(
            () => Fetch(changed, () => changed.Requests == 0),
            "route lost during retry"
        );
        Expect(
            changed.Requests == 1 && !cancelled.ConnectionFailed,
            "never resend after losing the selected route"
        );
        var failure = Fails<ProviderNotice>(() => Fetch(persistent), "persistent 503");
        Expect(persistent.Requests == 2 && failure.Message.Contains("503"), "at most one retry");
        var later = new SubscriptionHandler(Busy(90));
        Fails<ProviderNotice>(() => Fetch(later), "respect long Retry-After");
        Expect(later.Requests == 1, "no early retry");
        var blocked = Busy(0);
        blocked.Headers.Add("x-hwid-not-supported", "true");
        var registration = new SubscriptionHandler(blocked);
        Fails<DeviceRequired>(() => Fetch(registration), "device consent comes before a retry");
        var forbidden = new SubscriptionHandler(new HttpResponseMessage(HttpStatusCode.Forbidden));
        Fails<HttpRequestException>(() => Fetch(forbidden), "do not retry access errors");
        var redirect = new HttpResponseMessage(HttpStatusCode.Redirect);
        redirect.Headers.Location = new Uri("https://example.test:8443/servers");
        var changedPort = new SubscriptionHandler(redirect);
        Fails<InvalidDataException>(
            () => Fetch(changedPort),
            "never forward a subscription to another origin"
        );
        Expect(changedPort.Requests == 1, "a redirected port gets no request");
        var transient = new SubscriptionHandler(
            new HttpResponseMessage { Content = new StringContent(server) }
        )
        {
            FirstFailure = HttpRequestError.ConnectionError,
        };
        Expect(
            Fetch(transient).Nodes.Count == 1 && transient.Requests == 2,
            "retry a transient connection error once on the original provider"
        );
        var tls = new SubscriptionHandler { FirstFailure = HttpRequestError.SecureConnectionError };
        var error = Fails<HttpRequestException>(() => Fetch(tls), "do not retry failed TLS");
        Expect(
            tls.Requests == 1
                && Subscription.RequestFailure(error)
                    == "Couldn’t establish a secure connection to the subscription provider.",
            "the error identifies TLS without echoing a private URL"
        );
        Expect(
            Shell.CanRefreshSubscriptions("ON", "READY")
                && Shell.CanRefreshSubscriptions("OFF", "")
                && !Shell.CanRefreshSubscriptions("ON", "DIRECT")
                && !Shell.CanRefreshSubscriptions("ON", "WAIT")
                && !Shell.CanRefreshSubscriptions("STALE", ""),
            "scheduled refresh works through the connected VPN and waits for the tunnel to settle"
        );
    }

    static void TestSubscriptionInfo()
    {
        const string server =
            "vless://00000000-0000-4000-8000-000000000001@192.0.2.1:443?security=tls&sni=example.com#Sample";
        static string Encode(string value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(value));

        TestSubscriptionRetry(server);
        using var response = new HttpResponseMessage();
        response.Headers.Add(
            "Subscription-Userinfo",
            "download=536870912; UPLOAD = 3145728; total=0; expire=1828656000"
        );
        response.Headers.Add("profile-update-interval", "1");
        response.Headers.Add("profile-title", "base64:" + Encode("Example VPN 🌅").TrimEnd('='));
        response.Headers.Add("announce", "base64:" + Encode("⚡ Быстрый\r\n🏳 Через CDN"));
        response.Headers.Add("support-url", "https://support.example.test/help");
        var fresh = Subscription.Parse(
            Encode("#profile-title: Ignored\n" + server),
            response.Headers
        );
        Expect(
            fresh.Details
                is {
                    UsedBytes: 515L * 1024 * 1024,
                    TotalBytes: 0,
                    IntervalHours: 1,
                    Title: "Example VPN 🌅",
                    Notice: "⚡ Быстрый\n🏳 Через CDN",
                    Support.Host: "support.example.test"
                }
                && fresh.Details.Expires?.ToUnixTimeSeconds() == 1828656000,
            "provider headers, unlimited usage, expiry and UTF-8"
        );

        var policy = new Policy();
        string key = policy.Put(null, "Personal", server);
        var previous = Subscription.Parse(server);
        previous.Updated = DateTime.UnixEpoch;
        policy.Feeds[key] = previous;
        Expect(
            previous.Details == null
                && !Encoding.UTF8.GetString(policy.Serialize()).Contains("LastChecked"),
            "no placeholders in legacy profiles"
        );
        var revision = policy.Id;
        var scope = policy.Scope;
        var received = fresh.Updated;
        fresh.PreserveUnchangedList(previous);
        policy.Feeds[key] = fresh;
        var saved = JsonSerializer.Deserialize<Policy>(policy.Serialize())!;
        Expect(
            saved.Feeds[key].Details == fresh.Details
                && saved.Feeds[key].LastChecked == received
                && saved.Names[key] == "Personal"
                && !saved.Feeds[key].Registered,
            "details round-trip separately from profile name and device permission"
        );
        Expect(
            saved.Id == revision && saved.Scope == scope,
            "new counters alone do not require a router reload"
        );
        saved.Feeds[key].Nodes[0].Data += "2";
        Expect(saved.Id != revision && saved.Scope != scope, "server changes are still detected");

        var body = Subscription.Parse(
            "#profile-web-page-url: https://account.example.test/\n"
                + Encode(
                    "#subscription-userinfo: download=0; total=1024; expire=0\n#sub-info-text: Привет\u202e!\n"
                        + server
                        + "\n#profile-update-interval: 6"
                )
        );
        Expect(
            body.Details
                is {
                    UsedBytes: 0,
                    TotalBytes: 1024,
                    Expires: null,
                    IntervalHours: 6,
                    Notice: "Привет!",
                    Website.Host: "account.example.test"
                }
                && body.Skipped == 0,
            "comments inside and outside base64 lists"
        );
        var invalid = Subscription.Parse(
            "#support-url: file:///C:/bad\n#profile-web-page-url: https://user@example.test/private\n#profile-title: base64:!!\n"
                + "#subscription-userinfo: download=9223372036854775807; upload=1; total=-5; expire=99999999999999\n"
                + "#profile-update-interval: -2\n"
                + server
        );
        Expect(
            invalid.Details == null && invalid.Nodes.Count == 1,
            "invalid metadata cannot break a valid list"
        );
        Expect(
            Subscription
                .Parse("#announce: " + new string('a', 300) + "\n" + server)
                .Details?.Notice?.Length == 200,
            "bounded announcement length"
        );
        Expect(
            Subscription.Parse("#support-url: https://localhost/test\n" + server).Details == null,
            "skip loopback links"
        );
    }
}
