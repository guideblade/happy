namespace Happy.Tests;

internal static partial class Tests
{
    static void TestRuleGroups()
    {
        var policy = new Policy();
        const string endpoint =
            "vless://00000000-0000-4000-8000-000000000001@192.0.2.1:443?security=tls&sni=example.com";
        var primary = policy.Put(null, "Default", endpoint);
        var office = policy.Put(null, "Office", endpoint);
        Rule site = new("Domain", "example.org", office);
        Rule app = new("App", SampleApplication, "Direct");
        Rule network = new("IP / CIDR", "192.0.2.0/24", office);
        Rule local = new("Exact host", "local.test", "Direct");
        Rule deny = new("Domain", "deny.test", "Block");
        policy.Rules = [site, app, network, local, deny];
        policy.Organize(null, "Team", []);
        policy.Validate();
        var team = policy.Groups.Single();
        Expect(team.Members.Count == 0, "creating a group leaves existing rules in place");
        policy.Assign(site, team.Id);
        policy.Assign(app, team.Id);
        var feed = new DomainList
        {
            Name = "Shared",
            Via = "Direct",
            Entries = ["cdn.example.org", "deny.test", "shared.test"],
        };
        policy.Lists.Add(feed);
        policy.Validate();
        string all = policy.Id;
        string scope = policy.Scope;
        var original = policy.EffectiveRules().ToArray();
        const string cdn = "cdn.example.org";
        Expect(policy.Lookup("", cdn) == office, "custom rule takes priority over a feed");
        var legacy = JsonNode.Parse(policy.Serialize())!.AsObject();
        legacy.Remove("DisabledRouteGroups");
        legacy["Groups"]![0]!.AsObject().Remove("Enabled");
        var loaded = legacy.Deserialize<Policy>()!;
        loaded.Validate();
        Expect(
            loaded.Groups.Single().Enabled && loaded.Id == all,
            "existing groups start on without a revision change"
        );

        team.Enabled = false;
        policy.Organize(team.Id, "Renamed", [site, app]);
        Expect(!team.Enabled && policy.Id != all, "rename keeps the group off");
        Expect(
            policy.Resolve("", cdn) == new RouteDecision("Direct", feed.Rules().First(), feed.Name),
            "disabled personal rules uncover subscription matches"
        );
        Expect(
            policy.Lookup(SampleApplication, "elsewhere.test") == primary,
            "app falls through to default"
        );
        Expect(policy.Lookup("", "192.0.2.2") == office, "unassigned rules are independent");
        Expect(
            policy.ListContributions()[feed.Id].Count == 2,
            "only active exceptions mask a feed"
        );
        feed.Enabled = false;
        Expect(policy.Lookup("", cdn) == primary, "disabled subscription falls through");
        policy.SetRouteGroupEnabled("Direct", false);
        policy.SetRouteGroupEnabled(office, false);
        Expect(policy.Lookup("", "local.test") == primary, "automatic Direct group is off");
        Expect(policy.Lookup("", "192.0.2.2") == primary, "automatic profile group is off");
        Expect(policy.Ordered.SequenceEqual([deny]), "only enabled rules reach the engine");
        var request = RuleClient.Prepare(policy, "dry", all);
        Expect(
            request.Rules.SequenceEqual([deny]) && request.Scope == scope,
            "rule updates use the same enabled set"
        );
        policy.SetRouteGroupEnabled("Block", false);
        policy.Validate();
        Expect(
            !policy.EffectiveRules().Any() && policy.Lookup("", "deny.test") == primary,
            "all groups can be off"
        );
        var saved = JsonSerializer.Deserialize<Policy>(policy.Serialize())!;
        saved.Validate();
        Expect(
            saved.Id == policy.Id
                && saved.Rules.Count == 5
                && saved.Lists.Single().Entries.Length == 3,
            "disabled entries survive a save"
        );
        Expect(
            saved.DisabledRouteGroups.SetEquals(["Direct", "Block", office])
                && !saved.Groups.Single().Enabled
                && !saved.Lists.Single().Enabled,
            "all switches persist"
        );
        saved.Groups.Single().Enabled = true;
        saved.Lists.Single().Enabled = true;
        Expect(
            saved.Lookup("", cdn) == office
                && saved.Lookup(SampleApplication, "elsewhere.test") == "Direct",
            "automatic switches leave custom rules alone"
        );
        Expect(
            saved.Lookup("", "deny.test") == "Direct",
            "an automatic switch leaves subscriptions alone"
        );
        saved.SetRouteGroupEnabled(primary, false);
        Expect(
            saved.Lookup("", "elsewhere.test") == primary,
            "switch leaves the default profile available"
        );
        saved.Assign(network, team.Id);
        Expect(
            saved.Lookup("", "192.0.2.2") == office,
            "moving into an enabled group activates a rule"
        );
        saved.Assign(network, "");
        Expect(
            saved.Lookup("", "192.0.2.2") == primary,
            "returning to an off route group skips the rule"
        );
        saved.DisabledRouteGroups.Clear();
        Expect(
            saved.Id == all && saved.EffectiveRules().SequenceEqual(original),
            "re-enabling restores the original order and revision"
        );

        policy.Rules.Add(new("Domain", "EXAMPLE.ORG", "Block"));
        Fails(policy.Validate, "disabled matches remain reserved");
        policy.Rules.RemoveAt(policy.Rules.Count - 1);
        policy.Rules.Add(new("App", "invalid.exe", "Direct"));
        Fails(policy.Validate, "invalid disabled app rules are rejected");
        policy.Rules.RemoveAt(policy.Rules.Count - 1);
        policy.SetRouteGroupEnabled(office, true);
        Fails(
            () => policy.Remove(office),
            "a disabled Block group cannot silently absorb active rules"
        );
        policy.SetRouteGroupEnabled(office, false);
        policy.Remove(office);
        policy.Validate();
        Expect(
            !policy.DisabledRouteGroups.Contains(office),
            "deleting a profile removes its switch"
        );
        policy.SetRouteGroupEnabled(office, false);
        Fails(policy.Validate, "unknown route group rejected");
    }
}
