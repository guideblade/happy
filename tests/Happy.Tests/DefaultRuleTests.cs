namespace Happy.Tests;

internal static partial class Tests
{
    static void TestDefaultRules()
    {
        const string alice = "S-1-5-21-1-2-3-1001";
        const string bob = "S-1-12-1-100-200-300-400";
        const string app = @"C:\Program Files\Demo\example.exe";
        const string endpoint =
            "vless://00000000-0000-4000-8000-000000000001@127.0.0.1:443?security=tls&sni=example.com";
        var policy = new Policy();
        string first = policy.Put(null, "First", endpoint);
        string second = policy.Put(null, "Second", endpoint);
        var old = JsonNode.Parse(policy.Serialize())!.AsObject();
        old.Remove("UserDefaults");
        policy = old.Deserialize<Policy>()!;
        policy.Validate();
        string baseline = policy.Id,
            scope = policy.Scope;
        Expect(
            policy.DefaultFor(alice) == first && policy.DefaultFor(null) == first,
            "saved policies start with all accounts inheriting the current VPN"
        );
        policy.UserDefaults[alice] = first;
        Expect(
            policy.Id != baseline && policy.Scope == scope,
            "pinning the same VPN is distinct from inheritance and is a routing edit"
        );
        policy.DefaultRoute = second;
        var saved = JsonSerializer.Deserialize<Policy>(policy.Serialize())!;
        saved.Validate();
        var snapshot = new RouteSnapshot(saved);
        Expect(
            saved.Id == policy.Id
                && saved.Lookup(app, "test.example", alice) == first
                && saved.Lookup(app, "test.example", bob) == second
                && saved.Lookup(app, "test.example") == second
                && snapshot.Compare(app, "test.example", 443, false, alice)
                    == new RouteDecision(first)
                && snapshot.Compare(app, "test.example", 443, true, alice)?.Via == "Block",
            "only inherited defaults track Global, unknown owners use Global, pause blocks both VPNs"
        );
        saved.UserDefaults.Remove(alice);
        Expect(
            saved.DefaultFor(alice) == second && snapshot.DefaultFor(alice).Via == first,
            "reset uses today's Global without rewriting a historical snapshot"
        );
        saved.DefaultRoute = first;
        Expect(saved.Id == baseline, "reset restores the original revision");
        policy.UserDefaults[bob] = "Block";
        string revision = policy.Id;
        policy.UserDefaults = new() { [bob] = "Block", [alice] = first };
        Expect(policy.Id == revision, "order of account edits is irrelevant");
        policy.Rules = [new("App", app, "Direct"), new("Domain", "secure.test", second)];
        policy.SetRouteGroupEnabled("Block", false, bob);
        policy.Validate();
        Expect(
            policy.Lookup(app, "secure.test", bob) == second
                && policy.Lookup(app, "test.example", bob) == "Direct"
                && policy.Lookup("other.exe", "test.example", bob) == "Block"
                && new RouteSnapshot(policy).Compare(app, "test.example", 443, false, bob)?.Via
                    == "Direct",
            "explicit rules precede account defaults and ordinary group switches cannot disable a default"
        );
        policy.Remove(first);
        policy.Validate();
        Expect(
            policy.DefaultFor(alice) == "Block" && policy.DefaultFor(null) == second,
            "deleting an override VPN blocks its users without changing Global"
        );
        foreach (var bad in new[] { "direct", first, "", "Inherit" })
        {
            policy.UserDefaults[alice] = bad;
            Fails(policy.Validate, "reject invalid account default " + bad);
        }
        policy.UserDefaults = new() { ["S-1-5-18"] = "Block" };
        Fails(policy.Validate, "system identity cannot override Global");

        var direct = new Policy();
        Expect(
            !direct.CanStartRouting && direct.DefaultFor(null) == "Block",
            "no automatic Direct on first run"
        );
        direct.UserDefaults[alice] = "Direct";
        direct.Validate();
        Expect(
            direct.CanStartRouting
                && direct.HasDirectDefault
                && direct.Lookup(app, "test.example", alice) == "Direct"
                && direct.Lookup(app, "test.example", bob) == "Block"
                && direct.Lookup(app, "test.example") == "Block",
            "a Direct account can run alone, while unknown accounts remain blocked"
        );
        direct.DefaultRoute = "Direct";
        direct.UserDefaults[alice] = "Block";
        direct.Validate();
        var routed = new RouteSnapshot(direct);
        Expect(
            routed.Compare(app, "test.example", 443, true, bob)?.Via == "Direct"
                && routed.Compare(app, "test.example", 443, false, alice)?.Via == "Block"
                && routed.Compare(app, "test.example", 443, false)?.Via == "Direct",
            "Global Direct includes unknown owners and respects a known account block"
        );
        direct.Put(null, "My VPN", endpoint);
        Expect(
            direct.DefaultRoute == "Direct",
            "adding a first VPN preserves an explicit Direct choice"
        );
    }
}
