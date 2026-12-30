namespace Happy.Tests;

internal static partial class Tests
{
    static void TestColdProvision()
    {
        var directory = Directory.CreateTempSubdirectory("happy-provision-");
        string marker = Path.Combine(directory.FullName, "ready.txt");
        try
        {
            File.WriteAllText(marker, Engine.Hash);
            int Install()
            {
                Expect(!File.Exists(marker), "invalidate old approval before replacing binaries");
                return 0;
            }
            bool committed = false;
            void Commit()
            {
                Expect(!File.Exists(marker), "new config and scope precede publication");
                committed = true;
            }
            Expect(
                Machine.ProvisionCold(marker, () => 170, Commit) == 170
                    && !committed
                    && !File.Exists(marker),
                "a failed service install cannot start an old plan"
            );
            Expect(
                Machine.ProvisionCold(marker, Install, null) == 0 && File.ReadAllText(marker) == "",
                "service-only setup is installed but still requires a reviewed plan"
            );
            Fails<IOException>(
                () =>
                    Machine.ProvisionCold(marker, Install, () =>
                        throw new IOException("scope write failed")
                    ),
                "propagate a failed final settings write"
            );
            Expect(!File.Exists(marker), "interrupted cold upgrade remains unavailable");
            Expect(
                Machine.ProvisionCold(marker, Install, Commit) == 0
                    && committed
                    && File.ReadAllText(marker) == Engine.Hash,
                "reviewed retry publishes a complete installation"
            );
            using var busy = File.OpenRead(marker);
            committed = false;
            Fails<IOException>(
                () => Machine.ProvisionCold(marker, Install, Commit),
                "abort before replacement if old approval is locked"
            );
            Expect(!committed && File.ReadAllText(marker) == Engine.Hash, "prior approval intact");
        }
        finally
        {
            directory.Delete(true);
        }
    }

    static void TestRouterUpgrade()
    {
        TestColdProvision();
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
        var gateway = SampleGateway;
        Expect(Machine.RequiresScopedRouter(policy), "global apps require Windows case matching");
        policy.SetRouteGroupEnabled("Direct", false);
        Expect(!Machine.RequiresScopedRouter(policy), "disabled apps need no matcher");
        var scoped = new Rule("App", SampleApplication, "Block", "S-1-5-21-1-2-3-1001");
        policy.Rules.Add(scoped);
        Expect(Machine.RequiresScopedRouter(policy), "an account override requires the new engine");
        policy.SetRouteGroupEnabled("Block", false, scoped.UserSid);
        Expect(!Machine.RequiresScopedRouter(policy), "disabled overrides do not force an upgrade");
        policy.SetRouteGroupEnabled("Block", true, scoped.UserSid);
        policy.Rules.Remove(scoped);
        policy.SetRouteGroupEnabled("Direct", true);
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
        var approval = RuleUpdate.Boundary.Inspect(previous).Stamp(policy.Scope);
        policy.Rules.Add(scoped);
        var edit = RuleClient.Prepare(policy, "apply", rev);
        Expect(
            RuleUpdate.Boundary.TryRead(approval, edit.Scope, out var boundary) && boundary != null,
            "an account edit after upgrade stays within the previously approved profile scope"
        );
        var edited = edit.Rewrite(updated, boundary).Split('\n', 4);
        Expect(
            edited[0] == edit.Revision
                && JsonNode.DeepEquals(
                    JsonNode.Parse(edited[1]),
                    JsonNode.Parse(Engine.Plan(policy, ping: gateway).Router)
                )
                && JsonNode.DeepEquals(
                    JsonNode.Parse(edited[2]),
                    JsonNode.Parse(Engine.Build(policy, true))
                )
                && edited[3] == compat,
            "the upgraded worker can apply account rules to both plans with the original approval"
        );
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

        TestInterruptedUpgrade(rev);
        foreach (
            var scenario in new[]
            {
                "success",
                "stop refused",
                "first file busy",
                "engine busy",
                "marker busy",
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
            string engine = Path.Combine(directory.FullName, Engine.CoreName);
            string worker = Path.Combine(directory.FullName, "RuleHost.dll");
            string ready = Path.Combine(directory.FullName, "ready.txt");
            string source = Path.Combine(directory.FullName, "incoming");
            string sid = Path.Combine(directory.FullName, "logs.sid");
            string config = Path.Combine(directory.FullName, "config.bin");
            bool oldSid = scenario == "prior SID";
            try
            {
                File.WriteAllText(guard, "old");
                File.WriteAllText(engine, "old-engine");
                File.WriteAllText(worker, "old-worker");
                File.WriteAllText(ready, RouterVersion.Zapret132);
                File.WriteAllText(source, "new-engine");
                using (var rejected = new Machine.RouterFiles())
                    Fails(
                        () => rejected.StageComponent(source, engine, Engine.Hash),
                        "reject an unverified engine before stopping the service"
                    );
                File.WriteAllText(config, "old-config");
                if (oldSid)
                    File.WriteAllText(sid, "previous account");
                bool Intact(bool next) =>
                    File.ReadAllText(guard) == (next ? "new" : "old")
                    && File.ReadAllText(engine) == (next ? "new-engine" : "old-engine")
                    && File.ReadAllText(worker) == (next ? "new-worker" : "old-worker")
                    && File.ReadAllText(ready) == (next ? Engine.Hash : RouterVersion.Zapret132)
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
                    files.StageComponent(
                        source,
                        engine,
                        Convert.ToHexString(SHA256.HashData("new-engine"u8))
                    );
                    files.Stage(worker, "new-worker"u8.ToArray());
                    files.Stage(sid, "current account"u8.ToArray());
                    files.Stage(config, "new-config"u8.ToArray());
                    files.Stage(ready, Encoding.ASCII.GetBytes(Engine.Hash));
                    Expect(Intact(false), "all staging before service stop");
                    using var locked =
                        scenario == "config busy" ? File.OpenRead(config)
                        : scenario == "first file busy" ? File.OpenRead(guard)
                        : scenario == "engine busy" ? File.OpenRead(engine)
                        : scenario == "marker busy" ? File.OpenRead(ready)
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
                    : scenario == "stop refused"
                    || scenario.EndsWith(" busy", StringComparison.Ordinal)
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

    static void TestInterruptedUpgrade(string revision)
    {
        for (int step = 0; step <= 6 + RuleHashes.Files.Count; step++)
        {
            var directory = Directory.CreateTempSubdirectory("happy-reconcile-");
            try
            {
                var root = directory.FullName;
                var folder = directory.CreateSubdirectory("Private").FullName;
                var manifest = Path.Combine(folder, "router-upgrade.json");
                var scope = Path.Combine(folder, "rules.scope");
                File.WriteAllText(scope, "approved");
                bool paused = step % 2 == 1;
                if (paused)
                    File.WriteAllText(Path.Combine(folder, "pause"), "pause");
                string[] paths =
                [
                    Path.Combine(root, "Guard.exe"),
                    Path.Combine(root, "Switch.exe"),
                    Path.Combine(folder, Engine.CoreName),
                    .. RuleHashes
                        .Files.Keys.Order(StringComparer.Ordinal)
                        .Select(name => Path.Combine(folder, name)),
                    Path.Combine(folder, "logs.sid"),
                    Path.Combine(folder, "config.bin"),
                    Path.Combine(root, "ready.txt"),
                ];
                string? Old(string path) =>
                    Path.GetFileName(path) == "logs.sid" ? null : "old-" + Path.GetFileName(path);
                bool Intact() =>
                    paths.All(path =>
                        Old(path) == null ? !File.Exists(path) : File.ReadAllText(path) == Old(path)
                    );
                // Leave the journal and files exactly as after an updater exits
                // between any two moves, including before final confirmation.
                using (var staged = new Machine.RouterFiles())
                {
                    foreach (var path in paths)
                    {
                        if (Old(path) is { } previous)
                            File.WriteAllText(path, previous);
                        staged.Stage(path, Encoding.UTF8.GetBytes("new-" + Path.GetFileName(path)));
                    }
                    staged.Begin(root, revision, paused, hasSwitch: true, hasWorker: true);
                    var transaction = JsonNode.Parse(File.ReadAllText(manifest))![
                        "Transaction"
                    ]!.ToString();
                    foreach (var path in paths.Take(step))
                        File.Move(path + "." + transaction, path, true);
                }
                bool unlocked = step == 4;
                int stops = 0,
                    starts = 0;
                int Recover() =>
                    Machine.RouterFiles.Recover(
                        root,
                        () => unlocked,
                        () =>
                        {
                            stops++;
                            return true;
                        },
                        (rev, pause) =>
                        {
                            starts++;
                            return rev == revision && pause == paused && Intact();
                        }
                    );
                if (step == 3)
                {
                    var data = File.ReadAllText(manifest);
                    var invalid = JsonNode.Parse(data)!;
                    invalid["Transaction"] = "..\\outside";
                    File.WriteAllText(manifest, invalid.ToJsonString());
                    Expect(
                        Recover() == Machine.RestoreFailed && stops == 0,
                        "invalid transaction retained"
                    );
                    File.WriteAllText(manifest, data);
                }
                if (step == 5)
                {
                    File.WriteAllText(scope, "changed");
                    Expect(
                        Recover() == Machine.RestoreFailed && stops == 0,
                        "changed approval refuses recovery"
                    );
                    File.WriteAllText(scope, "approved");
                }
                if (step == 7)
                {
                    var result = Machine.RouterFiles.Recover(
                        root,
                        () => false,
                        () => true,
                        (_, _) => false
                    );
                    Expect(
                        result == Machine.RecoveryUnverified && Intact() && File.Exists(manifest),
                        "interrupted confirmation leaves an idempotent recovery record"
                    );
                }
                Expect(
                    Recover() == Machine.Restored
                        && Intact()
                        && !File.Exists(manifest)
                        && Recover() == 0
                        && stops == (unlocked ? 0 : 1)
                        && starts == stops,
                    $"restore verified files after replacement {step}, preserve emergency unlock"
                );
            }
            finally
            {
                directory.Delete(true);
            }
        }
    }
}
