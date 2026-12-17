namespace Happy.Tests;

internal static partial class Tests
{
    private static void TestRouting()
    {
        TestPreviewDestinations();
        Policy p = new();
        string profile =
            "vless://00000000-0000-4000-8000-000000000001@192.0.2.1:443?security=reality&sni=example.com&pbk="
            + new string('a', 43)
            + "&sid=12345678&flow=xtls-rprx-vision";
        string a = p.Put(null, "Personal", profile),
            b = p.Put(null, "Corporate", profile),
            c = p.Put(null, "Client", profile);
        string extra = p.Put(null, "Research", profile);
        p.Rules =
        [
            new("App", "browser.exe", a),
            new("App", SampleApplication, "Direct"),
            new("Domain", ".example", "Direct"),
            new("Domain", "bücher.test", "Direct"),
            new("Domain", "team.example", b),
            new("Domain", "private.team.example", c),
            new("IP / CIDR", "10.0.0.0/8", b),
            new("IP / CIDR", "10.2.2.2", c),
            new("IP / CIDR", "2001:db8::/32", extra),
            new("Domain", "deny.test", "Block"),
        ];
        Expect(p.Lookup("browser.exe", "public.example") == "Direct", "suffix");
        Expect(p.Lookup("browser.exe", "ftp.team.example") == b, "specific");
        Expect(p.Lookup("browser.exe", "private.team.example") == c, "nested");
        Expect(p.Lookup("", "evilteam.example") == "Direct", "boundary");
        Expect(p.Lookup("", "unmatched.test") == a, "unmatched");
        Expect(p.Lookup("", "bücher.test") == "Direct", "idn");
        Expect(p.Lookup("", "10.2.2.2") == c, "single ip");
        Expect(p.Lookup("", "10.2.2.3") == b, "prefix");
        Expect(p.Lookup("", "2001:db8:0::12") == extra, "v6");
        Expect(p.Lookup(SampleApplication, "") == "Direct", "explicit application");
        Expect(p.Lookup("player.exe", "") == a, "path safety");
        Expect(p.Lookup("", "deny.test") == "Block", "block");
        p.Rules.Add(new("Exact host", "mail.example.test", b));
        Expect(p.Lookup("browser.exe", "MAIL.EXAMPLE.TEST.") == b, "exact host normalization");
        Expect(
            p.Lookup("browser.exe", "sub.mail.example.test") == a,
            "exact host excludes children"
        );
        Expect(
            p.Lookup("browser.exe", "one.two.three.four.five.team.example") == b,
            "unlimited depth"
        );
        Fails(() => new Rule("Exact host", "*.example.test", b).Clean(), "wildcard on exact host");
        Fails(() => new Rule("App", "browser.exe", "Direct").Clean(), "unsafe direct");
        Fails(() => p.Put(null, "Research", profile), "duplicates");
        Fails(() => p.Put(null, "fake", "https://example.com"), "bad data");
        Fails(() => Rule.Domain("*"), "star");
        Fails(() => Rule.Net("10.2.3.4/12"), "bad network");
        p.Put(b, "Work", profile);
        Expect(p.Lookup("", "team.example") == b, "rename");
        var format =
            profile
            + "&fm="
            + Uri.EscapeDataString(
                """{"tcp":[{"type":"fragment","settings":{"lengths":["1"],"delays":["1"]}}]}"""
            );
        var mixed = new Policy
        {
            Profiles = new()
            {
                { a, profile },
                { b, format },
                { c, format },
            },
            DefaultRoute = a,
            Rules = [new("Domain", "corp.test", b), new("Domain", "client.test", c)],
        };
        var active = Engine.Plan(mixed);
        var disabled = Engine.Plan(mixed, true);
        string trusted =
            Engine.Revision(mixed)
            + "\n"
            + active.Router
            + "\n"
            + disabled.Router
            + "\n"
            + active.Compatibility;
        var update = RuleClient.Prepare(mixed, "apply", Engine.Revision(mixed));
        Expect(
            update.Rewrite(trusted) == trusted,
            "unchanged route update preserves trusted bytes"
        );
        var testUpdate = update with
        {
            Rules =
            [
                new("Domain", "example", "Direct"),
                new("Domain", "team.example", b),
                new("Exact host", "internal.team.example", c),
                new("App", SampleApplication, "Direct"),
                new("IP / CIDR", "192.0.2.0/24", b),
                new("Domain", "bücher.test", "Block"),
            ],
        };
        var result = testUpdate.Rewrite(trusted).Split('\n', 4);
        var normal = JsonNode.Parse(result[1])!;
        var routes = normal["route"]!["rules"]!.AsArray();
        var pausedRoutes = JsonNode.Parse(result[2])!["route"]!["rules"]!.AsArray();
        // These profiles each compile to one route per rule plus a fallback.
        // Compare the entire remaining configuration, including the gateway and DNS guards.
        static JsonNode ProtectedSettings(string config, int ruleCount)
        {
            var router = JsonNode.Parse(config)!;
            var rules = router["route"]!["rules"]!.AsArray();
            for (int i = 0; i < ruleCount + 1; i++)
                rules.RemoveAt(rules.Count - 1);
            return router;
        }
        Expect(
            JsonNode.DeepEquals(
                ProtectedSettings(active.Router, mixed.Rules.Count),
                ProtectedSettings(result[1], testUpdate.Rules.Length)
            ),
            "active update only changes user routes"
        );
        Expect(
            JsonNode.DeepEquals(
                ProtectedSettings(disabled.Router, mixed.Rules.Count),
                ProtectedSettings(result[2], testUpdate.Rules.Length)
            ),
            "paused update only changes user routes"
        );
        Expect(result[3] == active.Compatibility, "Xray credentials unchanged");
        var targets = routes
            .Where(x => x!["domain_suffix"] != null)
            .Select(x => x!["domain_suffix"]!.ToString())
            .ToArray();
        int specific = Array.IndexOf(targets, "team.example");
        Expect(
            specific >= 0 && specific < Array.IndexOf(targets, "example"),
            "specific suffix present before its parent"
        );
        Expect(
            pausedRoutes
                .Single(x => x!["domain_suffix"]?.ToString() == "team.example")!["action"]
                ?.ToString() == "reject"
                && pausedRoutes
                    .Single(x => x!["domain_suffix"]?.ToString() == "example")!["outbound"]
                    ?.ToString() == "Direct"
                && pausedRoutes[^1]!["action"]?.ToString() == "reject"
                && pausedRoutes.All(x =>
                    x!["outbound"] == null || x!["outbound"]!.ToString() == "Direct"
                ),
            "paused update blocks VPN rules and the fallback while retaining Direct"
        );
        Engine.Check(result[1], true);
        Engine.Check(result[2], true);
        var payload = JsonSerializer.SerializeToUtf8Bytes(testUpdate);
        Expect(
            !Encoding.UTF8.GetString(payload).Contains("vless://")
                && !Encoding.UTF8.GetString(payload).Contains("Profiles"),
            "only rules over pipe"
        );
        string digest = Convert.ToHexString(SHA256.HashData(payload));
        Expect(
            RuleUpdate.Decode(payload, digest).Rewrite(trusted) == testUpdate.Rewrite(trusted),
            "verified payload"
        );
        Fails<InvalidDataException>(
            () => RuleUpdate.Decode(payload, new string('0', 64)),
            "wrong payload digest"
        );
        var badJson = JsonNode.Parse(payload)!.AsObject();
        badJson["outbounds"] = new JsonArray();
        var unexpected = JsonSerializer.SerializeToUtf8Bytes(badJson);
        Fails<JsonException>(
            () => RuleUpdate.Decode(unexpected, Convert.ToHexString(SHA256.HashData(unexpected))),
            "unexpected engine fields"
        );
        Fails<InvalidDataException>(
            () => (update with { DefaultRoute = "Direct" }).Rewrite(trusted),
            "direct default forbidden"
        );
        Fails<InvalidDataException>(
            () =>
                (
                    update with
                    {
                        Rules = [new("Domain", "a.test", Guid.NewGuid().ToString("N"))],
                    }
                ).Rewrite(trusted),
            "unknown route"
        );
        Fails(
            () => (update with { Rules = [new("App", "browser.exe", "Direct")] }).Rewrite(trusted),
            "unsafe Direct app"
        );
        Fails<InvalidDataException>(
            () =>
                (
                    update with
                    {
                        Rules =
                        [
                            new("Domain", "a.test", "Direct"),
                            new("Domain", ".A.TEST", "Block"),
                        ],
                    }
                ).Rewrite(trusted),
            "duplicate rule"
        );
        Fails(
            () => (update with { Rules = [new("process_regex", "a", "Direct")] }).Rewrite(trusted),
            "unknown match type"
        );
        Fails<InvalidDataException>(
            () => update.Rewrite(trusted.Replace("hijack-dns", "unknown")),
            "protected prefix missing"
        );
        var scope = mixed.Scope;
        mixed.Rules.Add(new("Domain", "extra.test", "Block"));
        mixed.DefaultRoute = c;
        Expect(scope == mixed.Scope, "default and rule edits allowed");
        mixed.RememberMappings = true;
        Expect(scope != mixed.Scope, "cache setting needs approval");
        mixed.RememberMappings = false;
        mixed.Rules.RemoveAt(mixed.Rules.Count - 1);
        mixed.DefaultRoute = a;
        var main = JsonNode.Parse(active.Router)!;
        var side = JsonNode.Parse(active.Compatibility!)!;
        Expect(
            disabled.Compatibility == null && !disabled.Router.Contains("gateway-"),
            "no helper on pause"
        );
        Expect(Engine.Plan(p).Compatibility == null, "ordinary profiles do not start helper");
        var helperInputs = side["inbounds"]!.AsArray();
        var helperOutputs = side["outbounds"]!.AsArray();
        Expect(
            helperOutputs[0]!["protocol"]!.ToString() == "blackhole",
            "helper defaults to block"
        );
        Expect(
            helperInputs.Count == 2
                && helperInputs.All(i => i!["listen"]!.ToString() == "127.0.0.1"),
            "local compatibility sockets"
        );
        Expect(
            side["routing"]!["rules"]!
                .AsArray()
                .Select(i => i!["outboundTag"]!.ToString())
                .SequenceEqual(new[] { b, c }),
            "multiple profile routes"
        );
        var inbound = main["inbounds"]!.AsArray();
        Expect(
            inbound.Count(i => i!["type"]!.ToString() == "tun") == 1
                && inbound.Count(i => i!["listen"]?.ToString() == "127.0.0.1") == 2,
            "only one TUN"
        );
        var ports = inbound
            .Select(i => i!["listen_port"]?.ToString())
            .Where(i => i != null)
            .Concat(helperInputs.Select(i => i!["port"]!.ToString()));
        Expect(ports.Distinct().Count() == 4, "unique ports");
        foreach (var tag in new[] { b, c })
        {
            var lookup = main["route"]!["rules"]!
                .AsArray()
                .Where(i => i!["inbound"]?.ToString() == "gateway-" + tag)
                .ToArray();
            Expect(
                lookup.Length == 2
                    && lookup[0]!["network"]!.ToString() == "tcp"
                    && lookup[0]!["ip_cidr"]!.ToString() == "192.0.2.1"
                    && lookup[0]!["port"]!.GetValue<int>() == 443
                    && lookup[1]!["action"]!.ToString() == "reject",
                "only the authorized gateway"
            );
            Expect(
                main["outbounds"]!
                    .AsArray()
                    .Any(i =>
                        i!["tag"]!.ToString() == tag
                        && i["type"]!.ToString() == "shadowsocks"
                        && i["server"]!.ToString() == "127.0.0.1"
                    ),
                "loopback relay"
            );
        }
        Expect(
            main["outbounds"]!
                .AsArray()
                .Any(i => i!["tag"]!.ToString() == a && i["type"]!.ToString() == "vless"),
            "unaffected default"
        );
        Expect(
            Engine.Plan(mixed, false, Engine.Local().inbound, a).Compatibility == null,
            "unrelated profile isolated"
        );
        Expect(
            Engine.Plan(mixed, false, Engine.Local().inbound, c).Compatibility != null,
            "profile probe uses compatibility engine"
        );
        Fails<FormatException>(
            () =>
                Xray.Setting(
                    profile
                        + "&fm="
                        + Uri.EscapeDataString("""{"tcp":[{"type":"other","settings":{}}]}""")
                ),
            "unsupported provider options"
        );
        Engine.Check(active.Router, true);
        Engine.Check(disabled.Router, true);
        Xray.Check(active.Compatibility);
        Expect(
            JsonNode.Parse(Engine.Build(p))!["experimental"] == null,
            "no persistent mappings by default"
        );
        var revision = Engine.Revision(p);
        Expect(revision != p.Id, "legacy configuration requires an upgrade");
        var restored = JsonSerializer.Deserialize<Policy>(p.Serialize())!;
        Expect(Engine.Revision(restored) == revision, "reload preserves the routing revision");
        restored.Rules.Add(new("Domain", "added.test", "Block"));
        Expect(
            Engine.Revision(restored) != revision,
            "new routing decision invalidates the old revision"
        );
        foreach (bool paused in new[] { true, false })
        {
            var cfg = JsonNode.Parse(Engine.Build(p, paused))!;
            var pool = cfg["dns"]!["servers"]!
                .AsArray()
                .Single(s => s!["type"]!.ToString() == "fakeip")!;
            Expect(
                pool["inet4_range"]!.ToString() == "198.19.0.0/16"
                    && pool["inet6_range"]!.ToString() == "2001:2:0:726c::/64",
                "browser compatible address pools"
            );
            Expect(
                cfg["route"]!["rules"]![0]!["action"]!.ToString() == "reject",
                "retired addresses take precedence"
            );
        }
        p.RememberMappings = true;
        Expect(
            JsonSerializer.Deserialize<Policy>(p.Serialize())!.RememberMappings,
            "mapping preference retained"
        );
        var cache = JsonNode.Parse(Engine.Build(p))!["experimental"]!["cache_file"]!;
        Expect(
            cache["store_fakeip"]!.GetValue<bool>() && !cache["store_dns"]!.GetValue<bool>(),
            "only address mappings"
        );
        Expect(
            Path.IsPathFullyQualified(Engine.MapPath)
                && cache["path"]!.GetValue<string>() == Engine.MapPath,
            "private cache path"
        );
        Expect(
            JsonNode.DeepEquals(
                cache,
                JsonNode.Parse(Engine.Build(p, true))!["experimental"]!["cache_file"]
            ),
            "pause and resume share address identities"
        );
        Expect(
            JsonNode.Parse(Engine.Build(p, false, Engine.Local().inbound))!["experimental"] == null,
            "local probes isolated"
        );
        Engine.Check(Engine.Build(p), true);
        Engine.Check(Engine.Build(p, true), true);
        string wire =
            "[Interface]\nAddress = 10.77.0.1/32\nPrivateKey = "
            + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            + "\nDNS = 10.77.0.2\n[Peer]\nPublicKey = "
            + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            + "\nAllowedIPs = 0.0.0.0/0, ::/0\nEndpoint = 192.0.2.2:51820";
        p.Put(c, "Client", wire);
        Engine.Check(Engine.Build(p), true);
        var wireRequest = RuleClient.Prepare(p, "stage", "");
        var wireConfig =
            Engine.Revision(p) + "\n" + Engine.Build(p) + "\n" + Engine.Build(p, true) + "\n";
        Expect(
            wireRequest.Rewrite(wireConfig) == wireConfig,
            "approved WireGuard resolver and cache preserved"
        );
        p.Remove(b);
        Expect(p.Lookup("", "team.example") == "Block", "deleted profile");
        p.Remove(a);
        Expect(p.Lookup("", "unmatched.test") == "Block", "deleted default");
        Engine.Check(Engine.Build(p), true);
    }

    private static void TestPreviewDestinations()
    {
        var policy = new Policy
        {
            Rules =
            [
                new("Exact host", "portal.example.org", "Direct"),
                new("Domain", "bücher.test", "Direct"),
                new("IP / CIDR", "192.0.2.0/24", "Direct"),
                new("IP / CIDR", "2001:db8::/32", "Direct"),
            ],
        };
        foreach (
            var (input, expected) in new (string, string)[]
            {
                ("portal.example.org", "portal.example.org"),
                ("  HtTpS://PORTAL.Example.org.:8443/a/b?x=2#fragment  ", "portal.example.org"),
                ("http://portal.example.org///", "portal.example.org"),
                ("portal.example.org:80/a path?q=@user", "portal.example.org"),
                ("//portal.example.org?next=https://another.test", "portal.example.org"),
                ("portal.example.org/#/details", "portal.example.org"),
                ("https://bücher.test/", "xn--bcher-kva.test"),
                ("192.0.2.5/", "192.0.2.5"),
                ("http://192.0.2.10:8080/home", "192.0.2.10"),
                ("2001:db8::8", "2001:db8::8"),
                ("https://[2001:db8::a]:443/docs", "2001:db8::a"),
            }
        )
        {
            Expect(
                PreviewDestination.TryParse(input, out var host) && host == expected,
                "preview host " + expected
            );
            Expect(policy.Lookup("", host) == "Direct", "normalized host matches stored rule");
        }
        foreach (
            var bad in new[]
            {
                "",
                "https://",
                "/",
                "ftp://store.test",
                "file:///tmp",
                "http:/host",
                "https://name@store.test/",
                "https://bad host/",
                "example.org:99999",
                "a.test\nb.test",
                @"C:\Apps\browser.exe",
            }
        )
            Expect(!PreviewDestination.TryParse(bad, out _), "invalid preview input");
        Fails(
            () => Rule.Host("https://example.org/"),
            "profile hosts still require plain hostnames"
        );
        Fails(
            () => new Rule("Domain", "https://example.org/", "Direct").Clean(),
            "URL input does not broaden saved rules"
        );
    }
}
