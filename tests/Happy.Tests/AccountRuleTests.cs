namespace Happy.Tests;

internal static partial class Tests
{
    static void TestAccountRules()
    {
        TestDefaultUpdates();
        TestDirectDefaults();
        const string alice = "S-1-5-21-1-2-3-1001";
        const string bob = "S-1-12-1-4294967295-200-300-400";
        CheckSubscriptionRouting(alice, bob);
        const string app = @"C:\Program Files\Editor\editor.exe";
        const string helper = @"C:\Program Files\Editor\helper.exe";
        var global = new Rule("App", app, "Block");
        var mine = new Rule("App", app, "Direct", alice);
        var theirs = new Rule("App", app, "Block", bob);

        // Before account support, Rank was part of the serialized policy fingerprint.
        var legacy = new Policy { Rules = [new("Domain", "legacy.test", "Direct")] };
        Expect(
            legacy.Id == "AC725A2447EC79D9"
                && Engine.Revision(legacy) == "03AED4E3FEF67673"
                && !Encoding.UTF8.GetString(legacy.Serialize()).Contains("UserSid")
                && RuleGroup.Key(global) == "App:" + app,
            "global rules preserve old JSON, membership keys and running revisions"
        );
        foreach (
            var sid in new[]
            {
                "",
                "Alice",
                "S-1-5-18",
                "S-1-5-32-544",
                "S-1-5-21-1-2-3",
                "S-1-5-21-1-2-3-01",
                "S-1-12-1-1-2-3-4294967296",
                alice + "-1",
                alice + " ",
                alice + "\0",
            }
        )
            Fails(() => (mine with { UserSid = sid }).Clean(), "invalid rule account " + sid);
        Expect(mine.Clean() == mine && theirs.Clean() == theirs, "local and cloud account SIDs");
        Fails(
            () => new Rule("App", "editor.exe", "Direct", alice).Clean(),
            "scoped Direct needs a path"
        );

        var policy = new Policy { Rules = [global, mine, theirs] };
        policy.Organize(null, "Alice", [mine]);
        var group = policy.Groups.Single();
        policy.Validate();
        Expect(
            policy.Folder(global) == ""
                && policy.Folder(mine) == group.Id
                && policy.Folder(theirs) == "",
            "assigning one account leaves other copies outside the group"
        );
        var original = policy.Id;
        var workerScope = policy.Scope;
        Expect(
            policy.Resolve(app.ToUpperInvariant(), "", alice).Match == mine
                && policy.Resolve(app, "", bob).Match == theirs
                && policy.Resolve(app, "").Match == global
                && policy.Resolve(app, "", "S-1-5-21-1-2-3-1003").Match == global,
            "known owners override only their own shared executable"
        );
        group.Enabled = false;
        Expect(
            policy.Id != original
                && policy.Scope == workerScope
                && policy.Resolve(app, "", alice).Match == global
                && new RouteSnapshot(policy).App(app, alice)?.Match == global
                && !RuleClient.Prepare(policy, "dry", "0000000000000000").Rules.Contains(mine),
            "disabled overrides fall back to global and stay out of updates"
        );
        var copy = JsonSerializer.Deserialize<Policy>(policy.Serialize())!;
        copy.Validate();
        Expect(
            copy.Rules.SequenceEqual(policy.Rules)
                && copy.Folder(mine) == group.Id
                && !copy.Groups.Single().Enabled
                && copy.Id == policy.Id,
            "account-specific membership and disabled state round trip"
        );
        copy.Rules.Add(mine with { Match = app.ToUpperInvariant(), Via = "Block" });
        Fails(copy.Validate, "hidden account rules still reserve their match");
        group.Enabled = true;
        Expect(policy.Id == original, "restoring the account group restores the revision");
        policy.SetRouteGroupEnabled("Block", false, bob);
        policy.SetRouteGroupEnabled("Direct", false, alice);
        var switches = JsonSerializer.Deserialize<Policy>(policy.Serialize())!;
        switches.Validate();
        Expect(
            switches.Resolve(app, "", bob).Match == global
                && switches.Resolve(app, "", alice).Match == mine
                && !switches.Ordered.Contains(theirs),
            "account switches affect only unassigned rules for that account"
        );
        switches.SetRouteGroupEnabled("Block", true, bob);
        switches.SetRouteGroupEnabled("Block", false);
        Expect(
            switches.Resolve(app, "", bob).Match == theirs
                && switches.Resolve(app, "").Match == null,
            "global switch leaves the same account route enabled"
        );
        switches.SetRouteGroupEnabled("Block", false, "S-1-5-18");
        Fails(switches.Validate, "disabled account group requires a valid account SID");
        policy.SetRouteGroupEnabled("Block", true, bob);
        policy.SetRouteGroupEnabled("Direct", true, alice);
        policy.Forget(theirs);
        Expect(
            policy.Folder(mine) == group.Id && policy.Resolve(app, "", bob).Match == global,
            "forgetting one account preserves the other accounts and global fallback"
        );

        var list = new DomainList
        {
            Name = "Shared",
            Via = "Block",
            Entries = ["shared.test", "=single.test", "cdn.shared.test", "=assets.shared.test"],
        };
        policy.Lists.Add(list);
        policy.Rules.AddRange([
            new("App", "editor.exe", "Block", alice),
            new("App", "editor.exe", "Block", bob),
            new("App", helper, "Direct", alice),
            new("Domain", "shared.test", "Direct", alice),
            new("Exact host", "single.test", "Direct", alice),
            new("Exact host", "locked.shared.test", "Block"),
            new("Exact host", "destination.test", "Block"),
            new("IP / CIDR", "192.0.2.0/24", "Block"),
            new("IP / CIDR", "192.0.2.0/24", "Direct", alice),
            new("IP / CIDR", "192.0.2.8/32", "Block"),
        ]);
        policy.Validate();
        var compiled = policy.Compile();
        var snapshot = compiled.Routes;
        Expect(
            compiled.Id == policy.Id
                && compiled.Scope == policy.Scope
                && compiled.Revision == Engine.Revision(policy)
                && compiled.RequiresCurrentRouter
                && ReferenceEquals(snapshot, compiled.Routes),
            "one compiled snapshot supplies all identities and a reusable comparison index"
        );
        void Check(string destination, string? sid, string via, string? source = null)
        {
            var decision = policy.Resolve(app, destination, sid);
            Expect(
                decision.Via == via
                    && decision.Match is { Type: not "App" }
                    && decision.Source == source
                    && snapshot.Compare(app, destination, 443, false, sid) == decision,
                $"matching policy and snapshot for {destination}, {sid ?? "unknown"}"
            );
        }
        foreach (
            string host in new[]
            {
                "shared.test",
                "single.test",
                "cdn.shared.test",
                "assets.shared.test",
            }
        )
        {
            Check(host, alice, "Direct");
            Check(host, bob, "Block", list.Name);
            Check(host, null, "Block", list.Name);
        }
        Check("locked.shared.test", alice, "Direct");
        Check("locked.shared.test", bob, "Block");
        Check("destination.test", alice, "Block");
        Check("api.cdn.shared.test", alice, "Direct");
        Check("api.cdn.shared.test", bob, "Block", list.Name);
        Check("192.0.2.7", alice, "Direct");
        Check("192.0.2.7", bob, "Block");
        Check("192.0.2.8", alice, "Direct");
        Expect(
            snapshot.App(app, bob)?.Match is { UserSid: bob, Match: "editor.exe" }
                && snapshot.App(app, bob) == policy.Resolve(app, "", bob)
                && snapshot.App(app, alice)?.Match == mine,
            "account name beats global path, while account path beats account name"
        );
        Expect(
            snapshot.Compare("", "elsewhere.test", 443, false) == null
                && snapshot.Compare("", "192.0.2.7", 443, false)?.Via == "Block"
                && snapshot.App(app)?.Match == global
                && snapshot.App(helper) == null
                && snapshot.Compare(app, "elsewhere.test", 853, false, alice)?.Via == "Block",
            "limited owner evidence never attributes another account or bypasses protected DNS"
        );

        TrafficEntry Review(string path, string? owner, string via, string? parent = null) =>
            new TrafficEntry(
                DateTimeOffset.UtcNow,
                new(path, "Editor", 41, parent, null, UserSid: owner),
                path,
                "tcp",
                "elsewhere.test:443",
                via,
                false,
                null,
                TrafficIssue.None,
                Revision: snapshot.Revision
            ).Review(snapshot);
        Expect(
            Review(app, alice, "Direct")
                is { Issue: TrafficIssue.None, Expected.Match.UserSid: alice }
                && Review(app, bob, "Direct")
                    is { Issue: TrafficIssue.Mismatch, Via: "Direct", Expected.Match.UserSid: bob }
                && Review(app, null, "Block").Expected?.Match == global,
            "traffic review retains observed routes and uses the recorded process account"
        );
        const string moved = @"D:\Portable\helper.exe";
        Expect(
            Review(moved, alice, "Block").RelatedPath == helper
                && Review(moved, bob, "Block").Issue == TrafficIssue.None
                && Review(@"D:\child.exe", alice, "Block", helper).Issue == TrafficIssue.ParentRule
                && Review(@"D:\child.exe", null, "Block", helper).Issue == TrafficIssue.None,
            "path and parent hints stay within the owner's visible rules"
        );

        var active = Engine.Plan(compiled);
        var paused = Engine.Plan(compiled, true);
        policy.Rules.Clear();
        policy.Groups.Clear();
        policy.DefaultRoute = "Direct";
        list.Name = "Edited";
        list.Entries = ["changed.test"];
        Expect(
            compiled.Routes.Resolve(app, "cdn.shared.test", bob).Source == "Shared"
                && compiled.Routes.Resolve(app, "", alice).Match == mine
                && Engine.Plan(compiled).Router == active.Router
                && Engine.Plan(compiled, true).Router == paused.Router
                && policy.Compile().Revision != compiled.Revision,
            "editing the next document leaves in-flight decisions, attribution and plans intact"
        );
        string trusted = string.Join(
            '\n',
            snapshot.Revision,
            active.Router,
            paused.Router,
            active.Compatibility
        );
        var update = RuleClient.Prepare(compiled, "apply", snapshot.Revision);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(update, RuleUpdate.Options);
        var request = RuleUpdate.Decode(bytes, Convert.ToHexString(SHA256.HashData(bytes)));
        var boundary = new RuleUpdate.Boundary(active.EditableStart, paused.EditableStart);
        var stamp = boundary.Stamp(compiled.Scope);
        Expect(
            RuleUpdate.Boundary.TryRead(stamp, compiled.Scope, out var marker)
                && marker == boundary
                && RuleUpdate.Boundary.Inspect(trusted) == boundary
                && request.Rewrite(trusted, marker) == trusted
                && RuleUpdate.Boundary.TryRead(compiled.Scope, compiled.Scope, out var oldLayout)
                && oldLayout == null
                && !RuleUpdate.Boundary.TryRead(stamp.Replace("v1|", "v2|"), compiled.Scope, out _)
                && !RuleUpdate.Boundary.TryRead(stamp, new string('0', 64), out _),
            "protected scope binds both plans to the approved layout and reads legacy scopes"
        );
        Fails<InvalidDataException>(
            () => request.Rewrite(trusted, boundary with { Paused = boundary.Paused + 1 }),
            "a shifted protected boundary cannot erase a future system rule"
        );
        Expect(
            request.Rules.SequenceEqual(update.Rules) && request.Rewrite(trusted) == trusted,
            "worker and full builds produce identical active and paused account routes"
        );
        foreach (var router in new[] { active.Router, paused.Router })
        {
            var rules = JsonNode.Parse(router)!["route"]!["rules"]!.AsArray();
            var ordered = rules.Select(node => node!.AsObject()).ToList();
            int personal = ordered.FindIndex(r =>
                r["domain_suffix"]?.ToString() == "shared.test" && r["user"]?.ToString() == alice
            );
            Expect(
                personal >= 0
                    && ordered.FindIndex(r => r["domain_suffix"]?.ToString() == "cdn.shared.test")
                        > personal
                    && ordered.FindIndex(r => r["domain"]?.ToString() == "assets.shared.test")
                        > personal,
                "scoped personal domain precedes both kinds of shared list child"
            );
            var matches = rules.Where(x => x!["process_path"]?.ToString() == app).ToArray();
            Expect(
                matches.Length == 2
                    && matches[0]!["user"]?.ToString() == alice
                    && matches[0]!["outbound"]?.ToString() == "Direct"
                    && matches[1]!["user"] == null
                    && matches[1]!["action"]?.ToString() == "reject"
                    && rules[^1]!["user"] == null,
                "account condition precedes global fallback without constraining other users"
            );
        }
        var duplicate = request with
        {
            Rules = [mine, mine with { Match = app.ToUpperInvariant(), Via = "Block" }],
        };
        Fails<InvalidDataException>(
            () => duplicate.Rewrite(trusted),
            "duplicate account identity in update"
        );
        var invalid = request with { Rules = [mine with { UserSid = "S-1-5-18" }] };
        Fails(() => invalid.Rewrite(trusted), "worker rejects invalid account SID");
    }

    static void CheckSubscriptionRouting(string alice, string bob)
    {
        const string app = @"C:\Program Files\Happy\Happy.exe";
        const string payload =
            "vless://00000000-0000-4000-8000-000000000001@127.0.0.1:443?security=tls&sni=example.com";
        var policy = new Policy();
        string key = policy.Put(null, "Main", payload);
        string sibling = policy.Put(null, "Sibling", payload);
        string other = policy.Put(null, "Alternate", payload);
        var feed = policy.Feeds[key] = new Subscription
        {
            Source = "https://Provider.test:8443/catalog?token=private",
        };
        policy.Feeds[sibling] = new Subscription { Source = feed.Source };
        policy.Feeds[other] = new Subscription
        {
            Source = "https://provider.test:8443/catalog?token=other",
        };
        policy.UserDefaults[bob] = "Direct";
        string? Circular(string sid) => SubscriptionRouting.Circular(policy, key, app, sid);
        Rule ExceptionFor(string via) =>
            SubscriptionRouting.ExceptionFor(policy, key, app, alice, via);
        Expect(
            Circular(alice) == key && Circular(bob) == null,
            "the active account's default determines subscription routing"
        );
        policy.Rules.Add(new Rule("App", app, "Direct", alice));
        policy.Rules.Add(new Rule("Exact host", "provider.test", sibling));
        Expect(
            Circular(alice) == sibling,
            "a destination rule wins over the app and identifies a second route from the same subscription"
        );
        Fails(
            () => ExceptionFor(sibling),
            "a sibling from the same feed cannot break the dependency"
        );
        var rule = ExceptionFor(other);
        Expect(
            rule == new Rule("Exact host", "provider.test", other, alice)
                && policy.Rules.Count == 2,
            "preview isolates the exact host without saving a rule or exposing the subscription URL"
        );
        policy.SetRouteGroupEnabled("Direct", false, alice);
        Fails(() => ExceptionFor("Direct"), "a disabled exception cannot fix the refresh");
        policy.Rules.Add(rule with { Via = "Direct" });
        Fails(() => ExceptionFor(other), "a disabled exact rule still reserves the account match");
        policy.SetRouteGroupEnabled("Direct", true, alice);
        Expect(
            Circular(alice) == null && Circular(bob) == sibling,
            "an account exception leaves other accounts alone"
        );

        policy.Rules.Clear();
        feed.Source = "https://192.0.2.15/catalog";
        Expect(
            ExceptionFor("Direct").Match == "192.0.2.15/32",
            "only a single provider IPv4 address"
        );
        feed.Source = "https://[2001:db8::1]/catalog";
        Expect(
            ExceptionFor("Direct").Match == "2001:db8::1/128",
            "only a single provider IPv6 address"
        );
        foreach (
            string source in new[]
            {
                "https://127.0.0.1/",
                "https://example.test:853/",
                "http://example.test/",
            }
        )
        {
            feed.Source = source;
            Expect(
                Circular(alice) == null,
                "do not propose exceptions for loopback, protected ports or insecure feeds"
            );
        }
    }

    static void TestDefaultUpdates()
    {
        const string alice = "S-1-5-21-1-2-3-1001";
        const string bob = "S-1-5-21-1-2-3-1002";
        const string endpoint =
            "vless://00000000-0000-4000-8000-000000000001@127.0.0.1:443?security=tls&sni=example.com";
        var policy = new Policy();
        string global = policy.Put(null, "Global VPN", endpoint);
        string personal = policy.Put(null, "Alice VPN", endpoint);
        string Config() =>
            string.Join(
                '\n',
                Engine.Revision(policy),
                Engine.Build(policy),
                Engine.Build(policy, true),
                ""
            );
        var before = Config();
        var previous = Engine.Revision(policy);
        var old = RuleClient.Prepare(policy, "apply", previous);
        Expect(
            !JsonSerializer.Serialize(old, RuleUpdate.Options).Contains("UserDefaults"),
            "no new worker fields when all accounts inherit"
        );
        policy.UserDefaults[bob] = "Block";
        policy.UserDefaults[alice] = personal;
        Expect(Machine.RequiresScopedRouter(policy), "a default alone requires SID support");
        var update = RuleClient.Prepare(policy, "apply", previous);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(update, RuleUpdate.Options);
        var decoded = RuleUpdate.Decode(bytes, Convert.ToHexString(SHA256.HashData(bytes)));
        var after = decoded.Rewrite(before);
        Expect(
            decoded.Rules.Length == 0 && after == Config(),
            "worker matches full active and paused plans without any explicit rules"
        );
        static JsonArray Routes(string json) => JsonNode.Parse(json)!["route"]!["rules"]!.AsArray();
        var plans = after.Split('\n', 4);
        var active = Routes(plans[1]);
        var paused = Routes(plans[2]);
        Expect(
            active[^3]!["user"]?.ToString() == alice
                && active[^3]!["outbound"]?.ToString() == personal
                && active[^2]!["user"]?.ToString() == bob
                && active[^2]!["action"]?.ToString() == "reject"
                && active[^1]!["user"] == null
                && active[^1]!["outbound"]?.ToString() == global
                && paused[^3]!["user"]?.ToString() == alice
                && paused[^2]!["user"]?.ToString() == bob
                && paused.TakeLast(3).All(r => r!["action"]?.ToString() == "reject"),
            "account defaults precede global fallback and block with the VPN paused"
        );
        var probe = Routes(Engine.Build(policy, local: SampleInbound(), only: global));
        Expect(
            probe.All(r => r!["user"] == null) && probe[^1]!["outbound"]?.ToString() == global,
            "isolated profile probes ignore per-account defaults"
        );
        foreach (
            var (sid, via) in new[]
            {
                ("S-1-5-18", personal),
                (alice, "Direct"),
                (alice, "direct"),
                (bob, Guid.NewGuid().ToString("N")),
            }
        )
        {
            var invalid = decoded with { UserDefaults = new() { [sid] = via } };
            Fails<InvalidDataException>(
                () => invalid.Rewrite(before),
                "invalid account default in worker request"
            );
        }
        policy.UserDefaults.Clear();
        Expect(
            old.Rewrite(after) == before && !Machine.RequiresScopedRouter(policy),
            "restoring inheritance removes account fallbacks from both plans"
        );
    }

    static void TestDirectDefaults()
    {
        const string alice = "S-1-5-21-1-2-3-1001";
        var policy = new Policy();
        string Config() =>
            string.Join(
                '\n',
                Engine.Revision(policy),
                Engine.Build(policy),
                Engine.Build(policy, true),
                ""
            );
        var blocked = Config();
        var previous = Engine.Revision(policy);
        policy.DefaultRoute = "Direct";
        policy.UserDefaults[alice] = "Block";
        policy.Rules.Add(new("Domain", "blocked.test", "Block"));
        var snapshot = new RouteSnapshot(policy);
        Expect(
            policy.Profiles.Count == 0
                && snapshot.Compare(SampleApplication, "public.test", 443, false)?.Via == "Direct"
                && snapshot.Compare(SampleApplication, "public.test", 443, true, alice)?.Via
                    == "Block"
                && snapshot.Compare(SampleApplication, "blocked.test", 443, false)?.Via == "Block"
                && snapshot.Compare(SampleApplication, "public.test", 853, false)?.Via == "Block"
                && snapshot.Compare(SampleApplication, "198.18.0.1", 443, false)?.Via == "Block",
            "Direct without a VPN preserves account, destination and protected blocks"
        );
        void RequiresApproval()
        {
            Expect(policy.HasDirectDefault, "detected a Direct default");
            foreach (var operation in new[] { "apply", "stage" })
                Expect(
                    !RuleClient.TryUpdate(policy, operation).GetAwaiter().GetResult(),
                    "Direct defaults use the full approval path"
                );
            var request = RuleClient.Prepare(policy, "apply", previous);
            Fails<InvalidDataException>(
                () => request.Rewrite(blocked),
                "worker cannot introduce Direct defaults"
            );
        }
        RequiresApproval();
        JsonArray DirectRules()
        {
            var plan = Engine.Build(policy);
            Expect(Engine.Build(policy, true) == plan, "pause leaves a VPN-free plan unchanged");
            Engine.Check(plan, true);
            return JsonNode.Parse(plan)!["route"]!["rules"]!.AsArray();
        }
        var rules = DirectRules();
        Expect(
            rules[0]!["action"]?.ToString() == "reject"
                && rules[0]!["ip_cidr"] is JsonArray
                && rules[1]!["action"]?.ToString() == "hijack-dns"
                && rules[1]!["port"]?.ToString() == "53"
                && rules[2]!["action"]?.ToString() == "reject"
                && rules[2]!["port"]?.ToString() == "853"
                && rules[^1]!["outbound"]?.ToString() == "Direct",
            "protected DNS and stale address guards precede Direct"
        );
        policy.DefaultRoute = "Block";
        policy.UserDefaults[alice] = "Direct";
        RequiresApproval();
        rules = DirectRules();
        Expect(
            rules[^2]!["user"]?.ToString() == alice
                && rules[^2]!["outbound"]?.ToString() == "Direct"
                && rules[^1]!["action"]?.ToString() == "reject",
            "only the selected SID uses Direct when Global blocks unmatched traffic"
        );
        var vpn = policy.Put(
            null,
            "Office",
            "vless://00000000-0000-4000-8000-000000000001@127.0.0.1:443?security=tls&sni=example.com"
        );
        policy.DefaultRoute = vpn;
        policy.Rules.Add(new("Domain", "private.test", vpn));
        var routes = new RouteSnapshot(policy);
        Expect(
            routes.Compare(SampleApplication, "public.test", 443, true, alice)?.Via == "Direct"
                && routes.Compare(SampleApplication, "private.test", 443, true, alice)?.Via
                    == "Block"
                && routes.Compare(SampleApplication, "public.test", 443, true)?.Via == "Block",
            "pause never redirects a VPN-bound connection to the Direct fallback"
        );
    }
}
