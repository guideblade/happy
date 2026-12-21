using System.Net.Sockets;
using Happy.Tests;

Tests.Run();
var policy = new Policy();
string example =
    "vless://00000000-0000-4000-8000-000000000001@192.0.2.1:443?security=tls&sni=example.com";
var p1 = policy.Put(null, "Primary", example);
var p2 = policy.Put(null, "Work", example);
var p3 = policy.Put(null, "Client", example);
var p4 = policy.Put(null, "Research", example);
policy.Rules =
[
    new("Domain", "example", "Direct"),
    new("Domain", "team.example", p2),
    new("Domain", "client.team.example", p3),
    new("Domain", "deny.example", "Block"),
    new("IP / CIDR", "192.0.2.0/24", p4),
    new("IP / CIDR", "192.0.2.42", p2),
    new("IP / CIDR", "2001:db8::/32", p3),
    new("Exact host", "portal.service.test", p2),
    new("Exact host", "client.service.test", p2),
    new("Exact host", "single.team.example", p4),
];
string feed = Convert.ToBase64String(
    Encoding.UTF8.GetBytes(example + "#One\n" + example + "&type=ws&path=%2Fx#Two")
);
var nodes = Subscription.Parse(feed);
policy.Feeds[p2] = nodes;
var restored = JsonSerializer.Deserialize<Policy>(policy.Serialize())!.Feeds[p2].Nodes;
if (!restored.Select(node => node.Name).SequenceEqual(["One", "Two"]))
    throw new InvalidDataException("Subscription lost the server names or their order.");
var websocket = Profile.Parse(restored[1].Data, p2)["transport"];
if (websocket?["type"]?.ToString() != "ws" || websocket["path"]?.ToString() != "/x")
    throw new InvalidDataException(
        "Subscription did not preserve the WebSocket transport and path."
    );
Console.WriteLine("Base64 VLESS + WS and subscription persistence passed");
var community = new DomainList
{
    Name = "Community",
    Via = "Direct",
    Source = DomainSources.Community,
};
community.Tags = ["demo"];
community.Entries =
[
    "assets.test",
    "cdn.test",
    "=only.list.test",
    "ftp.team.example",
    "=deny.example",
];
policy.Lists.Add(community);
policy.Organize(null, "Custom rules", policy.Rules.Take(3));
policy.Validate();
var pipeQuery = RuleClient.Prepare(policy, "dry", Engine.Revision(policy));
int code = await RuleClient.Send(pipeQuery, digest =>
{
    using var client = new System.IO.Pipes.NamedPipeClientStream(
        ".",
        "RouteLock.rules." + digest,
        System.IO.Pipes.PipeDirection.In,
        System.IO.Pipes.PipeOptions.Asynchronous,
        System.Security.Principal.TokenImpersonationLevel.Anonymous
    );
    client.Connect(4000);
    using var reader = new BinaryReader(client);
    var received = RuleUpdate.Decode(reader.ReadBytes(reader.ReadInt32()), digest);
    return
        received.Rules.SequenceEqual(pipeQuery.Rules)
        && received.DefaultRoute == policy.DefaultRoute
        ? 0
        : 1;
});
if (code != 0)
    throw new Exception("Rule pipe verification failed");
// A worker can exit successfully before it has ever read the request.
if (await RuleClient.Send(pipeQuery, _ => 0) != RuleUpdate.Timeout)
    throw new Exception("An unconnected worker must not acknowledge a rule update.");
Console.WriteLine("Local rule transport passed");
var baseline = new Dictionary<string, string>
{
    ["store.example"] = "Direct",
    ["assets.test"] = "Direct",
    ["static.cdn.test"] = "Direct",
    ["only.list.test"] = "Direct",
    ["sub.only.list.test"] = p1,
    ["noassets.test"] = p1,
    ["www.anywhere.test"] = p1,
    ["public.example"] = "Direct",
    ["team.example"] = p2,
    ["ftp.team.example"] = p2,
    ["private.client.team.example"] = p3,
    ["evilteam.example"] = "Direct",
    ["deny.example"] = "Block",
    ["192.0.2.1"] = p4,
    ["192.0.2.42"] = p2,
    ["2001:db8::9"] = p3,
    ["portal.service.test"] = p2,
    ["client.service.test"] = p2,
    ["extra.portal.service.test"] = p1,
    ["single.team.example"] = p4,
    ["deep.host.single.team.example"] = p2,
    ["one.two.three.four.five.team.example"] = p2,
    ["www.store.example"] = "Direct",
    ["198.18.0.4"] = "Block",
    ["fc00:726c::5"] = "Block",
};
var cachePath = Path.Combine(
    Path.GetTempPath(),
    "RouteLock-test-" + Guid.NewGuid().ToString("N") + ".db"
);
var addresses = new Dictionary<string, string>();
try
{
    await CheckRoutes("initial routes", baseline, populateCache: true);
    await CheckRoutes(
        "pause",
        new()
        {
            ["store.example"] = "Direct",
            ["assets.test"] = "Direct",
            ["team.example"] = "Block",
            ["private.client.team.example"] = "Block",
            ["portal.service.test"] = "Block",
            ["www.anywhere.test"] = "Block",
            ["192.0.2.42"] = "Block",
            ["2001:db8::9"] = "Block",
            ["198.18.0.4"] = "Block",
            ["fc00:726c::5"] = "Block",
        },
        paused: true
    );

    policy.Rules.Add(new("Exact host", "public.example", p2));
    policy.Rules.Add(new("Exact host", "ftp.team.example", "Direct"));
    await CheckRoutes(
        "resume with exact overrides",
        new()
        {
            ["public.example"] = p2,
            ["ftp.team.example"] = "Direct",
            ["team.example"] = p2,
            ["store.example"] = "Direct",
            ["www.anywhere.test"] = p1,
        }
    );

    policy.Rules.RemoveAll(r => r.Match == "public.example");
    policy.Rules.Add(new("Exact host", "public.example", "Block"));
    await CheckRoutes(
        "replace a VPN override with Block",
        new()
        {
            ["public.example"] = "Block",
            ["store.example"] = "Direct",
            ["team.example"] = p2,
        }
    );

    SetGroups(false);
    var disabled = new Dictionary<string, string>
    {
        ["assets.test"] = p1,
        ["only.list.test"] = p1,
        ["store.example"] = p1,
        ["team.example"] = p1,
        ["private.client.team.example"] = p1,
        ["deny.example"] = p1,
        ["public.example"] = p1,
        // These exact overrides belong to separate route groups.
        ["single.team.example"] = p4,
        ["ftp.team.example"] = "Direct",
        ["192.0.2.42"] = p2,
    };
    await CheckRoutes("disable folder, subscription and Block group", disabled);

    SetGroups(true);
    var enabled = disabled.Keys.ToDictionary(host => host, host => baseline[host]);
    enabled["public.example"] = "Block";
    enabled["ftp.team.example"] = "Direct";
    await CheckRoutes("restore groups with edited rules", enabled);

    policy.DefaultRoute = "Block";
    await CheckRoutes(
        "block unmatched traffic",
        new()
        {
            ["www.anywhere.test"] = "Block",
            ["203.0.113.7"] = "Block",
            ["3fff::7"] = "Block",
            ["store.example"] = "Direct",
            ["team.example"] = p2,
        }
    );

    policy.DefaultRoute = p1;
    File.Delete(cachePath);
    await CheckRoutes(
        "discard stale mappings",
        new()
        {
            ["store.example"] = "Direct",
            ["team.example"] = p2,
            ["www.anywhere.test"] = p1,
        },
        cleared: true
    );
}
finally
{
    File.Delete(cachePath);
}

void SetGroups(bool enabled)
{
    policy.Groups.Single().Enabled = enabled;
    community.Enabled = enabled;
    policy.SetRouteGroupEnabled("Block", enabled);
}

async Task CheckRoutes(
    string phase,
    Dictionary<string, string> expectedRoutes,
    bool paused = false,
    bool populateCache = false,
    bool cleared = false
)
{
    var local = Engine.Local();
    var cfg = JsonNode.Parse(Engine.Build(policy, paused, local.inbound))!.AsObject();
    cfg["experimental"] = Engine.MappingCache(cachePath);
    int dnsPort;
    using (var u = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
        dnsPort = ((IPEndPoint)u.Client.LocalEndPoint!).Port;
    cfg["inbounds"]!
        .AsArray()
        .Add(
            new JsonObject
            {
                ["type"] = "direct",
                ["tag"] = "test-dns",
                ["listen"] = "127.0.0.1",
                ["listen_port"] = dnsPort,
                ["network"] = "udp",
            }
        );
    cfg["route"]!["rules"]!
        .AsArray()
        .Insert(0, new JsonObject { ["inbound"] = "test-dns", ["action"] = "hijack-dns" });
    Dictionary<string, TcpListener> destinations = [];
    foreach (var item in cfg["outbounds"]!.AsArray())
    {
        string tag = item!["tag"]!.ToString();
        var dest = new TcpListener(IPAddress.Loopback, 0);
        dest.Start();
        destinations.Add(tag, dest);
        var obj = item.AsObject();
        obj.Clear();
        obj["type"] = "http";
        obj["tag"] = tag;
        obj["server"] = "127.0.0.1";
        obj["server_port"] = ((IPEndPoint)dest.LocalEndpoint).Port;
    }
    using var engine = Engine.Run(cfg.ToJsonString(), false);
    engine.BeginOutputReadLine();
    engine.BeginErrorReadLine();
    try
    {
        for (int i = 0; i < 60; i++)
        {
            if (engine.HasExited)
                throw new Exception("Engine exited");
            try
            {
                using var client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, local.proxy.Port);
                break;
            }
            catch (SocketException) when (i < 59)
            {
                await Task.Delay(60);
            }
        }
        if (populateCache)
        {
            using var dns = new UdpClient(AddressFamily.InterNetwork);
            dns.Connect(IPAddress.Loopback, dnsPort);
            // Exercise both address families for each kind of change across restarts.
            // Suffix boundaries, exact matches and literal IPs are covered by the named probes.
            string[] mappedHosts =
            [
                "assets.test", // subscription
                "private.client.team.example", // nested domain in a folder
                "deny.example", // Block group
                "public.example", // Direct → VPN → Block
                "ftp.team.example", // VPN → Direct
                "www.anywhere.test", // default route
            ];
            foreach (var host in mappedHosts)
            foreach (bool ipv6 in new[] { false, true })
                addresses.Add(await QueryMapping(dns, host, ipv6), host);
        }
        // A restart must preserve address identities without preserving obsolete routes.
        var probe = new LoopbackProbe(local.proxy.Port, local.auth, destinations);
        foreach (var (host, expected) in expectedRoutes)
            await Verify(host, host, expected);
        foreach (var (address, host) in addresses)
        {
            if (cleared)
                await Verify(address, host, "Block");
            else if (expectedRoutes.TryGetValue(host, out var route))
                await Verify(address, host, route);
        }
        Console.WriteLine($"Loopback: {phase} passed");

        async Task Verify(string address, string host, string expected)
        {
            try
            {
                await probe.Check(address, host, expected);
                if (engine.HasExited)
                    throw new InvalidOperationException("Engine exited during the probe.");
                if (destinations.Values.Any(listener => listener.Pending()))
                    throw new InvalidOperationException("Unexpected outbound connection.");
            }
            catch (Exception error)
            {
                var other = destinations.FirstOrDefault(pair => pair.Value.Pending()).Key;
                var actual = other == null ? "" : $", reached {policy.Label(other)}";
                var target = address == host ? host : $"{host} ({address})";
                throw new InvalidOperationException(
                    $"Loopback {phase}: {target} expected {policy.Label(expected)}{actual}.",
                    error
                );
            }
        }
    }
    finally
    {
        if (!engine.HasExited)
            engine.Kill();
        engine.WaitForExit(3000);
        foreach (var dest in destinations.Values)
            dest.Stop();
    }
}

// Query only the isolated DNS inbound. Each synthetic response has one A or AAAA answer.
static async Task<string> QueryMapping(UdpClient dns, string host, bool ipv6)
{
    byte type = ipv6 ? (byte)28 : (byte)1;
    List<byte> query = [0xe9, 0x01, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0];
    foreach (string label in host.Split('.'))
    {
        query.Add((byte)label.Length);
        query.AddRange(Encoding.ASCII.GetBytes(label));
    }
    query.AddRange([0, 0, type, 0, 1]);
    var request = query.ToArray();
    await dns.SendAsync(request);
    var response = (await dns.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(2))).Buffer;
    int size = ipv6 ? 16 : 4;
    // Check the response ID, flags, counts, echoed question and resource record before reading the address.
    if (
        response.Length < request.Length + 12 + size
        || !response.AsSpan(0, 2).SequenceEqual(request.AsSpan(0, 2))
        || (response[2] & 0x82) != 0x80
        || (response[3] & 15) != 0
        || !response.AsSpan(4, 8).SequenceEqual<byte>([0, 1, 0, 1, 0, 0, 0, 0])
        || !response.AsSpan(12, request.Length - 12).SequenceEqual(request.AsSpan(12))
        || !response.AsSpan(response.Length - size - 10, 4).SequenceEqual<byte>([0, type, 0, 1])
        || response[^(size + 2)] != 0
        || response[^(size + 1)] != size
    )
        throw new InvalidDataException($"Invalid DNS response for {host} (type {type}).");
    var address = new IPAddress(response[^size..]);
    if (
        !System
            .Net.IPNetwork.Parse(ipv6 ? Engine.SyntheticV6 : Engine.SyntheticV4)
            .Contains(address)
    )
        throw new InvalidDataException($"Unexpected DNS address {address} for {host}.");
    return address.ToString();
}
