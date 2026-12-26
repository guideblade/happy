using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Happy.Desktop;

namespace Happy.Tests;

internal static partial class Tests
{
    // Port numbers for JSON-only checks. Live loopback probes still request OS-assigned ports.
    static readonly PingGateway SampleGateway = new(49152, new string('0', 64));

    static JsonObject SampleInbound() => Engine.Local(49153).inbound;

    static void TestServerPing()
    {
        CheckBusyLoopback();
        CheckNetworkTools();
        CheckRouteHealth();
        ServerPingLoopback().GetAwaiter().GetResult();
    }

    static void CheckBusyLoopback()
    {
        int requests = 0;
        int Unavailable()
        {
            requests++;
            throw new SocketException((int)SocketError.NoBufferSpaceAvailable);
        }
        using var probe = new VpnLatency(null, Unavailable);
        Expect(requests == 0, "empty ping batches reserve no listener");
        string key = Guid.NewGuid().ToString("N");
        string data = $"vless://{Guid.NewGuid()}@one.example.com:443?security=tls#Sample";
        for (int i = 0; i < 2; ++i)
            Fails<SocketException>(() => probe.Add(key, data, true), "surface a failed local bind");
        Expect(requests == 1, "do not retry exhausted local ports for every endpoint");
    }

    static void CheckRouteHealth()
    {
        Expect(
            RouteHealth.Applied("ON", "READY", "current", "current")
                && !RouteHealth.Applied("ON", "DIRECT", "current", "current")
                && !RouteHealth.Applied("OFF", "READY", "current", "current")
                && !RouteHealth.Applied("ON", "READY", "old", "current"),
            "only probe a connected router with the selected configuration applied"
        );
        const string saved =
            "vless://00000000-0000-4000-8000-000000000001@one.example.com:443?security=tls#London";
        string replacement = saved.Replace("one.example", "two.example");
        var original = Subscription.Parse(saved);
        Subscription Refresh(string text) =>
            Subscription.Parse(text).RefreshCatalog(original, saved);
        var changed = Refresh(replacement);
        var anonymous = saved.Split('#')[0];
        var reordered = Subscription
            .Parse(replacement.Split('#')[0])
            .RefreshCatalog(Subscription.Parse(anonymous), anonymous);
        Expect(
            Shell.SuggestedServer(reordered, anonymous) == null,
            "do not identify a server by list position"
        );
        Expect(
            Shell.SuggestedServer(changed, saved)?.Data == replacement
                && changed.Selected(saved) == null
                && changed.RoutingBaseline?.Selected(saved) != null,
            "a unique namesake is a suggestion only"
        );
        Expect(
            Shell.SuggestedServer(
                Refresh(replacement + "\n" + replacement.Replace("two.", "three.")),
                saved
            ) == null
                && Shell.SuggestedServer(Refresh(replacement.Replace("London", "Paris")), saved)
                    == null
                && Shell.SuggestedServer(Refresh(saved.Replace("London", "Paris")), saved) == null,
            "ambiguous or missing names and harmless renames never suggest a replacement"
        );
        var policy = new Policy();
        string main = policy.Put(null, "Main", saved);
        string other = policy.Put(null, "Other", replacement);
        policy.Feeds[main] = changed;
        policy.Feeds[other] = Subscription.Parse(replacement);
        policy.Rules.Add(new("Domain", "test.example", other));
        policy.SetRouteGroupEnabled(other, false, null);
        Expect(
            RouteHealth.Active(policy).SequenceEqual([main]),
            "skip unused subscriptions and disabled rules"
        );
        policy.SetRouteGroupEnabled(other, true, null);
        Expect(
            RouteHealth.Active(policy).Contains(other),
            "include subscriptions used by enabled rules"
        );

        var now = DateTimeOffset.UnixEpoch;
        var timeouts = new RouteTimeouts();
        bool Trigger(uint? total, int seconds) => timeouts.Observe(total, now.AddSeconds(seconds));
        Expect(
            !Trigger(50, 0)
                && !Trigger(51, 1)
                && !Trigger(52, 40)
                && !Trigger(53, 62)
                && Trigger(54, 65)
                && !Trigger(60, 66)
                && !Trigger(null, 950)
                && !Trigger(100, 970)
                && Trigger(103, 971),
            "only fresh timeout bursts trigger a default-route check after the cooldown"
        );
        var state = new RouteHealth(saved);
        state.Catalog(original, now);
        Expect(state.Due == null, "no routine health checks on a matching catalog");
        state.Catalog(changed, now);
        Expect(state.Due > now, "a changed server schedules one delayed check");
        state.Observe(new(TimeSpan.FromMilliseconds(90)), now.AddSeconds(10));
        state.Catalog(changed, now.AddMinutes(1));
        Expect(state.Due == null, "rendering the same catalog cannot restart checks");

        void Fail(int seconds) =>
            state.Observe(new(null, ServerPing.Failure.TimedOut), now.AddSeconds(seconds));
        Fail(90);
        Fail(91);
        Fail(120);
        Expect(
            !state.Failing && state.Due == now.AddSeconds(150),
            "rapid clicks cannot establish repeated failure"
        );
        state.Observe(new(null, ServerPing.Failure.Offline), now.AddSeconds(150));
        Expect(!state.Failing && state.Due == null, "a local outage stops confirmation");
        Fail(180);
        Expect(!state.Failing, "do not carry failures across a local outage");
        Fail(210);
        Fail(240);
        Expect(state.Failing && state.Due == null, "three spaced failures warn and stop probing");
        state.Observe(new(TimeSpan.FromMilliseconds(75)), now.AddSeconds(241));
        Expect(!state.Failing && state.Due == null, "successful retry clears the warning");
        state.Request(now.AddMinutes(5));
        state.Reset();
        Expect(state.Due == null, "disconnect cancels pending probes");
    }

    sealed class BatchReport(int size) : IProgress<(int Index, ServerPing.Result Result)>
    {
        public readonly ServerPing.Result[] Results = new ServerPing.Result[size];

        public void Report((int Index, ServerPing.Result Result) value) =>
            Results[value.Index] = value.Result;
    }

    static void CheckNetworkTools()
    {
        var now = DateTime.UtcNow;
        var payload = $"vless://{Guid.NewGuid()}@example.com:443?security=tls#sample";
        var feed = Subscription.Parse(payload);
        var p = new Policy();
        var key = p.Put(null, "Test", payload);
        p.Feeds[key] = feed;
        feed.Updated = now.AddHours(-2);
        Expect(
            feed.RefreshHours == -1 && !feed.Due(now) && feed.Due(now.AddHours(22)),
            "new imports refresh daily by default"
        );
        feed.Details = new SubscriptionInfo { IntervalHours = 2 };
        Expect(feed.Due(now), "new imports follow the provider interval");
        feed.Details = null;
        feed.RefreshHours = 0;
        var manual = JsonSerializer.Deserialize<Policy>(p.Serialize())!.Feeds[key];
        Expect(
            !manual.Due(now.AddDays(10))
                && Subscription.Parse(payload).Refreshed(manual).Interval == 0,
            "manual and legacy settings stay manual across restarts and downloads"
        );
        var scope = p.Scope;
        var revision = Engine.Revision(p);
        feed.RefreshHours = 3;
        Expect(!feed.Due(now) && feed.Due(now.AddHours(1)), "fixed refresh interval");
        feed.RefreshHours = -1;
        feed.Details = new SubscriptionInfo { IntervalHours = 1 };
        Expect(
            feed.Due(now) && p.Scope == scope && Engine.Revision(p) == revision,
            "schedules stay outside the approved routing configuration"
        );
        var copy = JsonSerializer.Deserialize<Policy>(p.Serialize())!.Feeds[key];
        var checkedFeed = Subscription.Parse(payload).Refreshed(copy);
        Expect(
            checkedFeed.RefreshHours == -1
                && !checkedFeed.Due(now)
                && checkedFeed.Updated == feed.Updated
                && checkedFeed.LastChecked != null,
            "persist schedule and base next check on last successful refresh"
        );
        var changed = payload.Replace("example.com", "different.example.com");
        Expect(
            checkedFeed.Match(payload, "sample") != null
                && checkedFeed.Match(changed, "sample") == null,
            "never switch to a namesake endpoint on refresh"
        );
        var ambiguous = Subscription.Parse(payload + "a\n" + payload + "a");
        Expect(
            ambiguous.Match(payload, "samplea") == null,
            "ambiguous entries need manual selection"
        );
        var before = new TrafficSample("a", 1000, 2000, 0);
        var current = new TrafficSample("a", 5000, 3000, 2 * Stopwatch.Frequency);
        Expect(
            current.Rates(before) == (2000d, 500d)
                && current.Rates(null) == null
                && current.Rates(before with { Id = "b" }) == null
                && current.Rates(before with { Sent = 3100 }) == null
                && (current with { Timestamp = 8 * Stopwatch.Frequency }).Rates(before) == null,
            "traffic rates use elapsed time and reset on new sessions and counters"
        );
        Expect(
            Shell.SiteOrigin("https://Example.org/a?token=private#link")?.AbsoluteUri
                == "https://example.org/"
                && Shell.SiteOrigin("localhost") == null
                && Shell.SiteOrigin("192.168.1.1") == null
                && Shell.SiteOrigin("https://u:p@host.example/") == null
                && Shell.SiteOrigin("https://host.local/test") == null,
            "live checks send the HTTPS origin only"
        );
    }

    sealed class TestResponse(HttpStatusCode status) : HttpMessageHandler
    {
        public TimeSpan HeaderWait { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken token
        )
        {
            Expect(
                request.Method == HttpMethod.Get
                    && request.RequestUri?.AbsoluteUri == "https://www.gstatic.com/generate_204",
                "fixed HTTPS latency target"
            );
            if (status == HttpStatusCode.NoContent)
            {
                var start = Stopwatch.GetTimestamp();
                // The successful request must include measurable time waiting for headers.
                await Task.Delay(10, token);
                HeaderWait = Stopwatch.GetElapsedTime(start);
            }
            return new HttpResponseMessage(status);
        }
    }

    static async Task<string> ReadHello(TcpListener server, CancellationToken token)
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
        cancel.CancelAfter(TimeSpan.FromSeconds(8));
        using var incoming = await server.AcceptTcpClientAsync(cancel.Token);
        return await ReadHello(incoming, cancel.Token);
    }

    static async Task<string> ReadHello(TcpClient incoming, CancellationToken token)
    {
        var stream = incoming.GetStream();
        byte[] header = new byte[5];
        await stream.ReadExactlyAsync(header, token);
        Expect(header[0] == 22, "latency request starts a TLS handshake");
        byte[] record = new byte[(header[3] << 8) + header[4]];
        await stream.ReadExactlyAsync(record, token);
        return Encoding.ASCII.GetString(record);
    }

    static async Task ServerPingLoopback()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = limit.Token;
        foreach (
            var status in new[]
            {
                HttpStatusCode.NoContent,
                HttpStatusCode.Redirect,
                HttpStatusCode.OK,
                HttpStatusCode.BadGateway,
            }
        )
        {
            var handler = new TestResponse(status);
            using var client = new HttpClient(handler);
            var elapsed = await VpnLatency.Request(client, token);
            Expect(
                status == HttpStatusCode.NoContent
                    ? elapsed > TimeSpan.Zero && elapsed >= handler.HeaderWait
                    : elapsed == null,
                $"only a 204 scores the full wait for HTTP headers ({status})"
            );
        }
        using var first = new TcpListener(IPAddress.Loopback, 0);
        using var second = new TcpListener(IPAddress.Loopback, 0);
        using var approved = new TcpListener(IPAddress.Loopback, 0);
        first.Start();
        second.Start();
        approved.Start();
        int port = ((IPEndPoint)first.LocalEndpoint).Port;
        int otherPort = ((IPEndPoint)second.LocalEndpoint).Port;
        string Payload(int number) =>
            $"vless://{Guid.NewGuid()}@127.0.0.1:{number}?security=tls&sni=ping.test";
        Policy policy = new();
        string key = policy.Put(null, "First", Payload(port));
        string other = policy.Put(null, "Second", Payload(otherPort));
        var targetData = policy.Profiles[key];
        var target = Profile.Parse(targetData, key);
        var another = policy.Profiles[other];
        var feed = new Subscription
        {
            Nodes =
            [
                new Node { Data = targetData },
                new Node { Data = targetData.Replace("ping.test", "second.test") },
                new Node { Data = another },
                new Node { Data = another },
            ],
        };
        policy.Feeds[key] = feed;
        var gateway = PingGateway.Create();
        var active = Engine.Plan(policy, ping: gateway);
        var paused = Engine.Plan(policy, true, ping: gateway);
        Engine.Check(active.Router, true);
        Expect(
            !paused.Router.Contains(gateway.Password)
                && !Engine
                    .Plan(policy, local: SampleInbound(), ping: gateway)
                    .Router.Contains(gateway.Password),
            "no ping listener in paused or isolated configurations"
        );
        var revision = Engine.Revision(policy);
        string trusted = string.Join('\n', revision, active.Router, paused.Router, "");
        var update = RuleClient.Prepare(policy, "apply", revision);
        var changed = (
            update with
            {
                Rules = [new Rule("Domain", "example.org", "Direct")],
            }
        ).Rewrite(trusted);
        var router = JsonNode.Parse(changed.Split('\n')[1])!.AsObject();
        var rules = router["route"]!["rules"]!.AsArray();
        Expect(
            rules.Count(x => x!["inbound"]?.ToString() == PingGateway.Tag) == 5
                && rules[4]!["action"]!.ToString() == "reject",
            "keep endpoint restrictions before user rules after an update"
        );

        // Exercise the pinned engine without creating a system TUN or external connections.
        var inputs = router["inbounds"]!.AsArray();
        inputs.Remove(inputs.Single(x => x!["type"]!.ToString() == "tun"));
        var input = inputs.Single()!;
        Expect(
            input["listen"]!.ToString() == "127.0.0.1" && input["users"]!.AsArray().Count == 4,
            "only an authenticated loopback socket"
        );
        // Only the authenticated gateway knows this test port. A direct dial
        // or a feed-alternative login would reach the original second listener.
        var selectedUser = PingGateway.User(Profile.Parse(another, other));
        var selectedRule = rules.Single(x => x!["auth_user"]?.ToString() == selectedUser)!;
        selectedRule["override_port"] = ((IPEndPoint)approved.LocalEndpoint).Port;
        using var process = await LoopbackProbe.StartEngine(router);
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, gateway.Port, token);
            var ready = new ServerPing.Session("ON", "READY", gateway, false);
            Task<ServerPing.Result> Ping(string payload, string state = "READY") =>
                ServerPing.MeasureAsync(key, payload, ready with { State = state }, token);
            Expect(
                (await Ping(targetData, "DIRECT")).Reason == ServerPing.Failure.Paused,
                "no direct fallback while paused"
            );
            Expect(
                (await Ping(targetData, "WAIT")).Reason == ServerPing.Failure.Connecting,
                "no direct fallback while waiting"
            );
            var missing = ready with { Gateway = null };
            Expect(
                (await ServerPing.MeasureAsync(key, targetData, missing, token)).Reason
                    == ServerPing.Failure.ApplyFirst,
                "missing listener never measures a local tunnel"
            );
            // Even with valid authentication a caller cannot supply an arbitrary destination.
            var stream = client.GetStream();
            var response = new byte[2];
            await stream.WriteAsync(new byte[] { 5, 1, 2 }, token);
            await stream.ReadExactlyAsync(response, token);
            Expect(response[1] == 2, "require authentication");
            await stream.WriteAsync(
                new byte[] { 1, 64 }
                    .Concat(Encoding.ASCII.GetBytes(PingGateway.User(target)))
                    .Append((byte)64)
                    .Concat(Encoding.ASCII.GetBytes(gateway.Password))
                    .ToArray(),
                token
            );
            await stream.ReadExactlyAsync(response, token);
            Expect(response[1] == 0, "authorize the profile token");
            await stream.WriteAsync(
                new byte[] { 5, 1, 0, 1, 127, 0, 0, 1, (byte)(otherPort >> 8), (byte)otherPort },
                token
            );
            try
            {
                await stream.ReadExactlyAsync(response, token);
                Expect(response[1] != 0, "reject override of fixed ping destination");
            }
            catch (IOException) { }
            Expect(!first.Pending() && !second.Pending(), "unapproved requests did not dial");
            Expect(
                (await Ping(Payload(otherPort))).Elapsed == null && !second.Pending(),
                "a server switch cannot use a stale selected identity"
            );
            var single = Ping(targetData);
            Expect(
                (await ReadHello(first, token)).Contains("ping.test") && !second.Pending(),
                "single ping uses the selected VPN"
            );
            Expect(
                (await single).Elapsed == null,
                "a TCP listener without a tunnel cannot return a ping"
            );
            var reports = new BatchReport(feed.Nodes.Count);
            var batch = ServerPing.MeasureAll(key, feed.Nodes, targetData, ready, reports, token);
            var hellos = await Task.WhenAll(
                ReadHello(first, token),
                ReadHello(first, token),
                ReadHello(second, token)
            );
            Expect(
                hellos.Take(2).Count(x => x.Contains("ping.test")) == 1
                    && hellos.Take(2).Count(x => x.Contains("second.test")) == 1
                    && hellos[2].Contains("ping.test"),
                "different VPN configurations on the same port each keep their own SNI"
            );
            await batch;
            Expect(
                reports.Results.All(result =>
                    result.Elapsed == null && result.Reason == ServerPing.Failure.TunnelFailed
                ),
                "batch rejects incomplete VPN handshakes"
            );
            Expect(
                !second.Pending() && !first.Pending(),
                "only identical configurations are combined"
            );
            // The selected profile must send TLS to its fixed endpoint. No external
            // website or VPN is contacted, and no certificate is trusted for the test.
            using (var check = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                check.CancelAfter(TimeSpan.FromSeconds(6));
                var attempt = Engine.ProbeWebsite(
                    policy,
                    key,
                    new Uri("https://site.invalid/"),
                    gateway,
                    check.Token
                );
                using var connection = await first.AcceptTcpClientAsync(check.Token);
                byte[] firstByte = new byte[1];
                Expect(
                    await connection.GetStream().ReadAsync(firstByte, check.Token) == 1
                        && firstByte[0] == 22
                        && !second.Pending(),
                    "website check negotiates TLS over selected approved VPN transport"
                );
                check.Cancel();
                // Keep the peer open so only cancellation can unblock the probe.
                try
                {
                    await attempt;
                    throw new Exception("cancelled probe unexpectedly succeeded");
                }
                catch (OperationCanceledException e) when (e.CancellationToken == check.Token) { }
            }
            // Keep the alternate VPN peer open until cancellation. The
            // provider request must not use the default profile or real DNS.
            using (var refresh = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                refresh.CancelAfter(TimeSpan.FromSeconds(8));
                var attempt = Subscription.FetchVia(
                    "https://provider.invalid:8443/subscription?access=private-token",
                    false,
                    other,
                    another,
                    gateway,
                    refresh.Token
                );
                using var connection = await approved.AcceptTcpClientAsync(refresh.Token);
                var hello = await ReadHello(connection, refresh.Token);
                Expect(
                    hello.Contains("ping.test")
                        && !hello.Contains("private-token")
                        && !first.Pending()
                        && !second.Pending(),
                    "subscription refresh uses the selected VPN's authenticated gateway route"
                );
                refresh.Cancel();
                try
                {
                    await attempt;
                    throw new Exception("cancelled subscription refresh unexpectedly succeeded");
                }
                catch (OperationCanceledException e) when (e.CancellationToken == refresh.Token) { }
            }
            first.Stop();
            Expect(
                (await Ping(targetData)).Elapsed == null,
                "local acceptance cannot mask a refused connection"
            );
            using var canceled = new CancellationTokenSource();
            var cancelBatch = ServerPing.MeasureAll(
                key,
                [new Node { Data = another }],
                null,
                ready,
                new BatchReport(1),
                canceled.Token
            );
            using var pending = await second.AcceptTcpClientAsync(token);
            canceled.Cancel();
            try
            {
                await cancelBatch;
                throw new InvalidOperationException("cancelled ping returned a result");
            }
            catch (OperationCanceledException) when (canceled.IsCancellationRequested) { }
        }
        finally
        {
            if (!process.HasExited)
                process.Kill();
            process.WaitForExit(3000);
        }
        var virtualAdapter = (NetworkInterfaceType)53;
        Expect(
            Engine.IsOtherTunnel(virtualAdapter, "Sample", true)
                && Engine.IsOtherTunnel(NetworkInterfaceType.Tunnel, "Sample", true)
                && !Engine.IsOtherTunnel(virtualAdapter, Engine.TunnelName, true)
                && !Engine.IsOtherTunnel(virtualAdapter, "Private overlay", false)
                && !Engine.IsOtherTunnel(NetworkInterfaceType.Ethernet, "Ethernet", true),
            "distinguish another VPN gateway from local and private interfaces"
        );
        var off = new ServerPing.Session("OFF", "", null, false);
        var conflict = off with { OtherTunnel = true };
        Expect(
            (await ServerPing.MeasureAsync(other, another, conflict, token)).Reason
                == ServerPing.Failure.OtherTunnel
                && !second.Pending(),
            "identify a conflicting tunnel before dialing"
        );
        var directPing = ServerPing.MeasureAsync(other, another, off, token);
        Expect(
            (await ReadHello(second, token)).Contains("ping.test"),
            "also use the VPN configuration when disconnected"
        );
        Expect((await directPing).Elapsed == null, "never substitute TCP time while disconnected");
        string testKey = Convert.ToBase64String(new byte[32]);
        string wire = $"""
            [Interface]
            PrivateKey = {testKey}
            Address = 10.0.0.1/32
            [Peer]
            PublicKey = {testKey}
            Endpoint = 127.0.0.1:{port}
            AllowedIPs = 0.0.0.0/0
            """;
        Expect(
            (await ServerPing.MeasureAsync(key, wire, off, token)).Elapsed != null,
            "WireGuard uses ICMP"
        );
    }
}
