namespace Happy.Tests;

internal static partial class Tests
{
    static void TestRouterUpgrade()
    {
        const string rev = "1234567890ABCDEF";
        Expect(!Machine.Routine("router-update"), "router replacement requires Windows approval");
        Expect(
            Machine.CanUpgradeRouter("ON", "READY", rev, false)
                && Machine.CanUpgradeRouter("ON", "DIRECT", rev, true)
                && !Machine.CanUpgradeRouter("ON", "DIRECT", rev, false)
                && !Machine.CanUpgradeRouter("ON", "READY", rev, true)
                && !Machine.CanUpgradeRouter("ON", "WAIT", rev, false)
                && !Machine.CanUpgradeRouter("ON", "READY", "invalid", false),
            "only upgrade stable active and paused sessions"
        );
        foreach (var mode in new[] { "TRIAL", "OFF", "STALE", "ERROR", "IDLE", "SEALED" })
            Expect(
                !Machine.CanUpgradeRouter(mode, "READY", rev, false),
                "refuse upgrade in " + mode
            );

        var policy = new Policy();
        var profile = policy.Put(
            null,
            "North",
            "vless://00000000-0000-4000-8000-000000000001@192.0.2.1:443?security=tls&sni=example.com"
        );
        policy.Rules =
        [
            new("Domain", "vpn.example", profile),
            new("App", SampleApplication, "Direct"),
        ];
        var gateway = PingGateway.Create();
        var active = Engine.Plan(policy, ping: gateway, observeTraffic: false);
        var paused = Engine.Plan(policy, true, observeTraffic: false);
        const string compat = "{\"marker\":\"compatibility engine\"}";
        var previous = string.Join('\n', rev, active.Router, paused.Router, compat);
        var updated = Machine.EnableObservation(previous, rev);
        var parts = updated.Split('\n');
        Expect(
            parts.Length == 4 && parts[0] == rev && parts[3] == compat,
            "preserve active revision and helper settings"
        );
        foreach (var index in new[] { 1, 2 })
        {
            var plan = JsonNode.Parse(parts[index])!;
            Expect(
                plan["route"]!["find_process"]!.GetValue<bool>()
                    && plan["log"]!["level"]!.ToString() == "debug",
                "enable observation in both plans"
            );
            Engine.Check(parts[index]);
            plan["log"]!["level"] = "error";
            plan["route"]!.AsObject().Remove("find_process");
            Expect(
                JsonNode.DeepEquals(
                    plan,
                    JsonNode.Parse(index == 1 ? active.Router : paused.Router)
                ),
                "preserve every routing, gateway and DNS setting"
            );
        }
        Fails<InvalidDataException>(
            () => Machine.EnableObservation(previous, "ABCDEF1234567890"),
            "refuse changed revision"
        );
        Fails<InvalidDataException>(
            () =>
                Machine.EnableObservation(
                    previous.Replace(
                        "\"level\":\"error\"",
                        "\"level\":\"error\",\"output\":\"file\""
                    ),
                    rev
                ),
            "do not enable diagnostics on file loggers"
        );
        Fails<InvalidDataException>(
            () => Machine.EnableObservation(previous.Replace("tun-in", "probe"), rev),
            "refuse unexpected protected engine"
        );

        foreach (
            var scenario in new[]
            {
                "success",
                "stop refused",
                "first file busy",
                "config busy",
                "new service failed",
                "pipe failed",
                "prior SID",
                "both failed",
                "rollback stop refused",
            }
        )
        {
            var directory = Directory.CreateTempSubdirectory("happy-upgrade-");
            string guard = Path.Combine(directory.FullName, "Guard.exe");
            string sid = Path.Combine(directory.FullName, "logs.sid");
            string config = Path.Combine(directory.FullName, "config.bin");
            bool oldSid = scenario == "prior SID";
            try
            {
                File.WriteAllText(guard, "old");
                File.WriteAllText(config, "old-config");
                if (oldSid)
                    File.WriteAllText(sid, "previous account");
                bool Intact(bool next) =>
                    File.ReadAllText(guard) == (next ? "new" : "old")
                    && File.ReadAllText(config) == (next ? "new-config" : "old-config")
                    && (
                        next ? File.ReadAllText(sid) == "current account"
                        : oldSid ? File.ReadAllText(sid) == "previous account"
                        : !File.Exists(sid)
                    );
                List<string> events = [];
                int code;
                using (var files = new Machine.RouterFiles())
                {
                    files.Stage(guard, "new"u8.ToArray());
                    files.Stage(sid, "current account"u8.ToArray());
                    files.Stage(config, "new-config"u8.ToArray());
                    Expect(Intact(false), "all staging before service stop");
                    using var locked =
                        scenario == "config busy" ? File.OpenRead(config)
                        : scenario == "first file busy" ? File.OpenRead(guard)
                        : null;
                    code = files.Activate(
                        () =>
                        {
                            events.Add("stop");
                            return scenario != "stop refused"
                                && (scenario != "rollback stop refused" || events.Count == 1);
                        },
                        next =>
                        {
                            events.Add((next ? "new" : "old") + (Intact(next) ? "" : "-mixed"));
                            if (next && scenario == "pipe failed")
                                throw new IOException();
                            return next ? scenario == "success" : scenario != "both failed";
                        }
                    );
                }
                bool success = scenario == "success",
                    blocked = scenario == "rollback stop refused";
                int expected =
                    success ? 0
                    : blocked || scenario == "both failed" ? Machine.RecoveryUnverified
                    : Machine.Restored;
                string[] order =
                    success ? ["stop", "new"]
                    : blocked ? ["stop", "new", "stop"]
                    : scenario is "stop refused" or "first file busy" or "config busy"
                        ? ["stop", "old"]
                    : ["stop", "new", "stop", "old"];
                Expect(
                    code == expected && events.SequenceEqual(order) && Intact(success || blocked),
                    "checked update and rollback order: " + scenario
                );
                Expect(
                    directory.GetFiles("*.previous").Any() == blocked,
                    "retain rollback copies on failed stop: " + scenario
                );
            }
            finally
            {
                directory.Delete(true);
            }
        }
    }
}
