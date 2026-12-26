using System.Security.Principal;

namespace Happy.Tests;

internal static class ScopedRoutingTests
{
    internal static async Task Run()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var sid = identity.User!.Value;
        var executable = Environment.ProcessPath!;
        var otherSid = sid == "S-1-5-21-1-2-3-1001" ? "S-1-5-21-1-2-3-1002" : "S-1-5-21-1-2-3-1001";
        var otherPath = Path.Combine(
            Path.GetDirectoryName(executable)!,
            "Other",
            Path.GetFileName(executable)
        );

        // Vary the rule, never the account running the test. A shared rule is
        // deliberately entered first. The default cannot satisfy either probe.
        Task App(string scenario, string path, string owner, bool scoped) =>
            Check(scenario, (policy, vpn) =>
            {
                policy.DefaultRoute = "Block";
                policy.Rules = [new("App", executable, "Direct"), new("App", path, vpn, owner)];
                return scoped ? vpn : "Direct";
            });
        await App("matching SID and path", executable, sid, true);
        await App("same path, other SID", executable, otherSid, false);
        await App("same SID and filename, different path", otherPath, sid, false);
        await ExecutableCases(executable, sid);
        // No process or destination condition should be needed to resolve
        // the connection's Windows account, including without observation.
        await Check("account VPN without explicit rules", (policy, vpn) =>
        {
            policy.DefaultRoute = "Block";
            policy.UserDefaults[sid] = vpn;
            return vpn;
        });
        await Check("other account's block leaves global VPN", (policy, vpn) =>
        {
            policy.UserDefaults[otherSid] = "Block";
            return vpn;
        });
        await Check("account block without explicit rules", (policy, _) =>
        {
            policy.UserDefaults[sid] = "Block";
            return "Block";
        });
        await Check("global app rule before account default", (policy, vpn) =>
        {
            policy.UserDefaults[sid] = vpn;
            policy.Rules.Add(new("App", executable, "Direct"));
            return "Direct";
        });
        await Check("global Direct without any VPN profiles", (policy, vpn) =>
        {
            policy.Remove(vpn);
            policy.DefaultRoute = "Direct";
            return "Direct";
        });
        await Check("account Direct without any VPN profiles", (policy, vpn) =>
        {
            policy.Remove(vpn);
            policy.UserDefaults[sid] = "Direct";
            return "Direct";
        });
        await Check("explicit Block before account Direct", (policy, _) =>
        {
            policy.UserDefaults[sid] = "Direct";
            policy.Rules.Add(new("Domain", "scope.test", "Block"));
            return "Block";
        });
        await Check("VPN app override before global Direct", (policy, vpn) =>
        {
            policy.DefaultRoute = "Direct";
            policy.Rules.Add(new("App", executable, vpn));
            return vpn;
        });
    }

    static async Task Check(string scenario, Func<Policy, string, string> configure)
    {
        var duration = Stopwatch.StartNew();
        var policy = new Policy();
        var vpn = policy.Put(
            null,
            "Scoped",
            "vless://00000000-0000-4000-8000-000000000001@127.0.0.1:443?security=tls&sni=example.com"
        );
        string expected = configure(policy, vpn);
        Tests.Passed(scenario, duration, await Probe(policy, scenario, expected));
    }

    static async Task ExecutableCases(string executable, string sid)
    {
        var duration = Stopwatch.StartNew();
        var name = Path.GetFileName(executable);
        var changed = name.ToUpperInvariant();
        if (changed == name)
            changed = name.ToLowerInvariant();
        var changedPath = Path.Combine(Path.GetDirectoryName(executable)!, changed);
        int count = 0;
        // The exact-case controls also catch environments without owner lookup.
        foreach (var match in new[] { name, changed, executable, changedPath })
        {
            var policy = new Policy
            {
                DefaultRoute = "Direct",
                Rules = [new("App", match, "Block")],
            };
            count += await Probe(policy, "app Block before Direct", "Block");
        }

        // Invert the fallback. An unknown owner must not acquire the exception.
        var scoped = new Policy { Rules = [new("App", changedPath, "Direct", sid)] };
        if (scoped.Lookup(executable, "scope.test") != "Block")
            throw new InvalidOperationException("Missing owner inherited an app exception.");
        var revision = Engine.Revision(scoped);
        string config = string.Join(
            '\n',
            revision,
            Engine.Build(scoped),
            Engine.Build(scoped, true),
            ""
        );
        if (RuleClient.Prepare(scoped, "dry", revision).Rewrite(config) != config)
            throw new InvalidOperationException("Delegated app rules differ from the full plans.");
        count += await Probe(scoped, "account app before Block", "Direct");
        count += await Probe(scoped, "paused account app before Block", "Direct", paused: true);
        Tests.Passed("Windows app name and path casing", duration, count);
    }

    static async Task<int> Probe(
        Policy policy,
        string scenario,
        string expected,
        bool paused = false
    )
    {
        using var account = WindowsIdentity.GetCurrent();
        var sid = account.User!.Value;
        var executable = Environment.ProcessPath!;
        if (
            policy.Lookup(executable, "scope.test", sid) != expected
            || new RouteSnapshot(policy).Compare(executable, "scope.test", 443, paused, sid)?.Via
                != expected
        )
            throw new InvalidOperationException($"Unexpected preview for {scenario}.");
        var local = Engine.Local();
        var config = JsonNode.Parse(Engine.Build(policy, paused, local.inbound))!.AsObject();
        config.Remove("dns");
        config["route"]!.AsObject().Remove("default_domain_resolver");
        var probe = new LoopbackProbe(local.proxy.Port, local.auth, scenario, policy);
        using (probe)
        {
            await probe.Start(config);
            await probe.Check("scope.test", "scope.test", expected);
        }
        return probe.Count;
    }
}
