using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Happy.Desktop;

namespace Happy.Tests;

internal static partial class Tests
{
    static void TestServerPing()
    {
        CheckNetworkTools();
        ServerPingLoopback().GetAwaiter().GetResult();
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
        var stream = incoming.GetStream();
        byte[] header = new byte[5];
        await stream.ReadExactlyAsync(header, cancel.Token);
        Expect(header[0] == 22, "latency request starts a TLS handshake");
        byte[] record = new byte[(header[3] << 8) + header[4]];
        await stream.ReadExactlyAsync(record, cancel.Token);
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
        first.Start();
        second.Start();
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
                    .Plan(policy, local: Engine.Local().inbound, ping: gateway)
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
        using var process = Engine.Run(router.ToJsonString(), false);
        // The service configuration emits per-connection decisions. Drain both
        // handles just as Guard does so the router never waits on a full pipe.
        process.BeginErrorReadLine();
        process.BeginOutputReadLine();
        try
        {
            using var client = new TcpClient();
            // Connecting before the Windows listener binds can stall for seconds.
            var endpoint = new IPEndPoint(IPAddress.Loopback, gateway.Port);
            using (var startup = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                startup.CancelAfter(TimeSpan.FromSeconds(8));
                var network = IPGlobalProperties.GetIPGlobalProperties();
                while (!network.GetActiveTcpListeners().Contains(endpoint))
                {
                    if (process.HasExited)
                        throw new Exception($"Ping gateway exited with code {process.ExitCode}.");
                    await Task.Delay(25, startup.Token);
                }
                await client.ConnectAsync(endpoint, startup.Token);
            }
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
            var plan = Engine.Plan(
                policy,
                local: Engine.Local().inbound,
                only: key,
                probeVia: gateway
            );
            Engine.Check(plan.Router, true);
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
