using System.Net.Http;
using Happy.Desktop;

namespace Happy.Tests;

internal static partial class Tests
{
    private static void TestApplyProgress()
    {
        var builds = Machine.PublishedRouters;
        Expect(
            builds.Length > 0
                && builds.Select(b => b.Version).Distinct().Count() == builds.Length
                && builds.All(b =>
                    Version.TryParse(b.Version, out _)
                    && RuleUpdate.Hex(b.Installer, 64)
                    && RuleUpdate.Hex(b.Guard, 64)
                    && RuleUpdate.Hex(b.Switch, 64)
                    && b.Guard != b.Switch
                ),
            "each compatible published build has an unambiguous pair of Windows components"
        );
        Expect(
            Machine.CanReuseRouter((false, true))
                && !Machine.CanReuseRouter((true, true))
                && !Machine.CanReuseRouter((true, false))
                && !Machine.CanReuseRouter(default),
            "a new connection must provision the LAN-aware Guard even when scoped edits still work"
        );
        var published130 = builds.Single(b => b.Version == "1.3.0");
        var published131 = builds.Single(b => b.Version == "1.3.1");
        var published132 = builds.Single(b => b.Version == "1.3.2");
        foreach (
            var guard in new[]
            {
                Native.Hash,
                Machine.LocalObserver140,
                Machine.LocalObserver132,
                Machine.LocalObserver131,
                Machine.LocalObserverDualStack,
                Machine.LocalObserverLan,
                Machine.LocalObserver130,
                published130.Guard,
                published131.Guard,
                published132.Guard,
            }
        )
        {
            // An editor-only release can reproduce a previous Guard byte for byte.
            bool updateAvailable = guard != Native.Hash;
            Expect(
                Machine.RouterSupport(guard, Engine.Hash, true) == (updateAvailable, true)
                    && Machine.RouterSupport(guard, Engine.Hash, false) == (updateAvailable, true)
                    && Machine.RouterSupport(guard, RouterVersion.PreviousHash, true)
                        == (true, false),
                "compatible Guards retain account defaults and only differing binaries need an update"
            );
            foreach (var engine in new[] { RouterVersion.Zapret132, RouterVersion.BeforeZapret })
                Expect(
                    Machine.RouterSupport(guard, engine, true) == (true, true)
                        && Machine.RouterSupport(guard, engine, false) == (true, true),
                    "older scoped engines need an update even when Guard is unchanged"
                );
        }
        Expect(
            Machine.RouterSupport(Native.Hash, "", false) == (true, false)
                && Machine.RouterSupport(new string('0', 64), Engine.Hash, true) == (false, false)
                && builds.All(b =>
                    Machine.RouterSupport(b.Guard, Engine.LegacyHash, false) == (true, false)
                ),
            "only recognized builds can upgrade and both Guard and the engine must be current"
        );
        foreach (var state in new[] { "READY", "DIRECT" })
        {
            Shell.BannerAction Next(
                bool older,
                bool pending,
                bool requiresRouter = true,
                bool updating = false
            ) => Shell.NextAction("ON", state, pending, false, older, requiresRouter, updating);
            Expect(
                Next(true, false) == Shell.BannerAction.Router
                    && Next(false, false) == Shell.BannerAction.None,
                "an editor-only update must not invent a policy edit"
            );
            Expect(
                Next(true, true) == Shell.BannerAction.Router
                    && Next(false, true) == Shell.BannerAction.Apply,
                "updating an older engine leaves edits pending for separate approval"
            );
            Expect(
                Next(true, false, false) == Shell.BannerAction.Router
                    && Next(true, true, false) == Shell.BannerAction.Apply
                    && Next(true, true, true, true) == Shell.BannerAction.None,
                "compatible rules can be applied without a duplicate update prompt"
            );
        }
        Expect(
            Shell.NextAction("TRIAL", "READY", false, false, true, true, false)
                == Shell.BannerAction.None
                && Shell.NextAction("ON", "WAIT", true, false, true, true, false)
                    == Shell.BannerAction.None
                && Shell.NextAction("ON", "READY", true, true, false, true, false)
                    == Shell.BannerAction.Dns,
            "only stable persistent sessions offer a router update and DNS migration remains distinct"
        );
        var apply = new Shell.ApplyProgress();
        Expect(apply.Observe("ON", "READY"), "fade during validation");
        Expect(!Shell.CanApply("ON", "READY", true, false, true), "hide duplicate apply");
        Expect(!Shell.CanApply("ON", "READY", false, true, true), "hide DNS update during reload");
        Expect(apply.Observe("ON", "WAIT") && !apply.Checking, "normal restart stays dimmed");
        foreach (var mode in new[] { "ERROR", "ON", "STALE", "ON", "UNKNOWN" })
            Expect(
                apply.Observe(mode, mode == "ON" ? "WAIT" : "")
                    && apply.Mode == "ON"
                    && apply.Checking,
                "use one checking state throughout failed reload and rollback"
            );
        Expect(!apply.Observe("OFF", ""), "immediate disconnect wins over apply");
        Expect(!apply.Observe("SEALED", ""), "report stopped service immediately");
        var paused = new Shell.ApplyProgress();
        Expect(paused.Observe("ON", "DIRECT"), "begin paused");
        Expect(paused.Observe("ON", "WAIT") && paused.Paused, "hold paused appearance");
        Expect(!new Shell.ApplyProgress().Observe("ERROR", ""), "never mask initial failure");
    }

    private static void TestRouteReload()
    {
        var expected = ("ON", "READY", "new");
        var previous = new RouterHeartbeat("ON", "READY", "old", "old-launch", 12);
        int polls = 0;
        RouterHeartbeat Sample(string mode, string state, string rev) =>
            new(mode, state, rev, "new-launch", ++polls);
        Expect(
            RouterHeartbeat.Confirm(expected, previous, () =>
                polls switch
                {
                    < 2 => Sample("ON", "READY", "old"),
                    4 => Sample("ON", "WAIT", "new"),
                    _ => Sample("ON", "READY", "new"),
                }
            )
                && polls == 8,
            "a wait resets sustained readiness"
        );
        var frozen = Sample("ON", "READY", "new");
        Expect(
            !RouterHeartbeat.Confirm(expected, previous, () => frozen)
                && !RouterHeartbeat.Confirm(expected, previous, () =>
                    frozen with
                    {
                        Launch = previous.Launch,
                        Sequence = ++polls,
                    }
                )
                && !RouterHeartbeat.Confirm(expected, previous, () =>
                    frozen with
                    {
                        Launch = (++polls).ToString(),
                    }
                ),
            "repeated reads, old launches and restart loops cannot confirm"
        );
        Expect(
            !RouterHeartbeat.Confirm(expected, previous, () => Sample("ON", "DIRECT", "new"))
                && RouterHeartbeat.Confirm(("ON", "DIRECT", "new"), previous, () =>
                    Sample("ON", "DIRECT", "new")
                ),
            "paused and active reloads cannot confirm each other"
        );
        polls = 0;
        Expect(
            !RouterHeartbeat.Confirm(expected, previous, () => Sample("OFF", "", "")) && polls == 1,
            "stop verification immediately on emergency disconnect"
        );

        var active = new RouterHeartbeat(
            "ON",
            "READY",
            new string('A', 16),
            new string('B', 32),
            1
        );
        var review = ApplyReview.Capture(new string('C', 64), new string('D', 16), active);
        Expect(
            ApplyReview.Decode(review.Encode()) == review
                && ApplyReview.Decode(review.Encode() + ".extra") == null
                && review.Matches(review.Token, review.Target, active with { Sequence = 2 })
                && !review.Matches(new string('E', 64), review.Target, active)
                && !review.Matches(
                    review.Token,
                    review.Target,
                    active with
                    {
                        Launch = new string('F', 32),
                    }
                )
                && !review.Matches(review.Token, review.Target, active with { State = "DIRECT" }),
            "review binds saved contents, active launch and pause state across elevation"
        );

        using var udp = new System.Net.Sockets.UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)udp.Client.LocalEndPoint!).Port;
        Expect(!Xray.UdpAvailable(port), "skip loopback ports already used for UDP");

        // Simulate a contiguous exclusion larger than the retry budget.
        int? first = null;
        int outside = Xray.FindPort(candidate =>
        {
            first ??= candidate;
            return Math.Abs(candidate - first.Value) > 256 && Xray.UdpAvailable(candidate);
        });
        Expect(
            first.HasValue && Math.Abs(outside - first.Value) > 256,
            "escape a block of TCP ports unavailable for UDP"
        );

        var config = Path.GetTempFileName();
        var scope = Path.GetTempFileName();
        try
        {
            foreach (
                var scenario in new[]
                {
                    "restart loop",
                    "recovery failed",
                    "gateway failure",
                    "success",
                }
            )
            {
                File.WriteAllText(config, "old");
                File.WriteAllText(scope, "old-scope");
                string gateway = "old";
                var attempts = new List<(bool Applying, string Revision)>();
                int replacementPolls = 0;
                polls = 0;
                var result = Machine.SwapRoutes(
                    config,
                    "new"u8.ToArray(),
                    scope,
                    "new-scope",
                    updated =>
                    {
                        var revision = Encoding.UTF8.GetString(File.ReadAllBytes(config));
                        attempts.Add((updated, revision));
                        return RouterHeartbeat.Confirm(
                            ("ON", "READY", updated ? "new" : "old"),
                            previous,
                            () =>
                            {
                                if (updated)
                                    ++replacementPolls;
                                if (scenario == "recovery failed")
                                    return Sample("ON", "WAIT", revision);
                                if (updated && scenario == "restart loop")
                                    return polls % 2 == 0
                                        ? Sample("ON", "WAIT", revision)
                                        : Sample("ERROR", "1067", "");
                                return Sample("ON", "READY", revision);
                            }
                        );
                    },
                    () =>
                    {
                        if (scenario == "gateway failure")
                            throw new IOException();
                        gateway = "new";
                    }
                );
                bool success = scenario == "success";
                (bool, string)[] sequence = success
                    ? [(true, "new")]
                    : [(true, "new"), (false, "old")];
                int expectedResult =
                    success ? 0
                    : scenario == "recovery failed" ? Machine.RecoveryUnverified
                    : Machine.Restored;
                Expect(
                    result == expectedResult
                        && attempts.SequenceEqual(sequence)
                        && File.ReadAllBytes(config)
                            .AsSpan()
                            .SequenceEqual(success ? "new"u8 : "old"u8)
                        && File.ReadAllText(scope) == (success ? "new-scope" : "old-scope")
                        && gateway == (success ? "new" : "old")
                        && (scenario != "restart loop" || replacementPolls is > 0 and <= 42),
                    "bounded route reload with matching scope and ping gateway: " + scenario
                );
            }
        }
        finally
        {
            File.Delete(scope);
            File.Delete(config);
        }
    }

    private static void TestProtection()
    {
        TestApplyProgress();
        TestRouteReload();
        foreach (var mode in new[] { "NEW", "IDLE", "OFF" })
            Expect(Machine.ToggleAction(mode) == "on", "persistent on from " + mode);
        foreach (var mode in new[] { "ON", "SEALED", "TRIAL" })
            Expect(Machine.ToggleAction(mode) == "off", "off from " + mode);
        foreach (var mode in new[] { "UNKNOWN", "STALE", "ERROR", "" })
            Expect(Machine.ToggleAction(mode) == null, "no blind toggle " + mode);
        foreach (var action in new[] { "on", "off", "pause", "resume" })
            Expect(Machine.Routine(action), "account command " + action);
        foreach (
            var action in new[]
            {
                "install",
                "controls",
                "revoke",
                "apply",
                "rescue",
                "trial",
                "keep",
                "dns-update",
                "clear-cache",
                "on extra",
                "",
            }
        )
            Expect(!Machine.Routine(action), "requires separate approval " + action);
        Expect(Machine.Reached("on", "ON", "READY", "new", "new"), "on acknowledged");
        Expect(!Machine.Reached("on", "TRIAL", "READY", "new", "new"), "a test is not permanent");
        Expect(!Machine.Reached("on", "ON", "WAIT", "new", "new"), "waiting is not ready");
        Expect(
            !Machine.Reached("on", "ON", "READY", "old", "new"),
            "previous revision is not applied"
        );
        Expect(
            Machine.Reached("off", "OFF", "", "", "new")
                && !Machine.Reached("off", "SEALED", "", "", "new"),
            "off confirmation"
        );
        Expect(
            Machine.Reached("pause", "ON", "DIRECT", "new", "new")
                && !Machine.Reached("pause", "ON", "READY", "new", "new"),
            "pause confirmation"
        );
        Expect(
            Machine.Reached("resume", "ON", "READY", "new", "new")
                && !Machine.Reached("resume", "ON", "DIRECT", "new", "new"),
            "resume confirmation"
        );
        int probes = 0,
            delays = 0;
        Expect(
            Machine.Preflight(() => true, () => ++probes == 2, () => delays++)
                && probes == 2
                && delays == 1,
            "retry one connection reset"
        );
        probes = delays = 0;
        Expect(
            !Machine.Preflight(() => true, () => ++probes > 3, () => delays++)
                && probes == 3
                && delays == 2,
            "bounded connectivity retries"
        );
        probes = delays = 0;
        Expect(
            !Machine.Preflight(() => delays == 0, () => ++probes > 1, () => delays++)
                && probes == 1,
            "stop if router changed"
        );
        IPAddress[] oldDns = [IPAddress.Parse("198.18.0.10"), IPAddress.Parse("fc00:726c::a")];
        IPAddress[] newDns = [IPAddress.Parse("198.19.0.10"), IPAddress.Parse("2001:2:0:726c::a")];
        Expect(
            Machine.PoolsMatch(oldDns, false) && !Machine.PoolsMatch(oldDns, true),
            "previous address pools"
        );
        Expect(
            Machine.PoolsMatch(newDns, true) && !Machine.PoolsMatch(newDns, false),
            "new address pools"
        );
        Expect(!Machine.PoolsMatch([newDns[0], oldDns[1]], true), "mixed cached addresses");
        Expect(
            !Machine.PoolsMatch([.. newDns, IPAddress.Loopback], true),
            "unexpected DNS address"
        );
        Expect(
            !Machine.PoolsMatch([newDns[1]], true) && !Machine.PoolsMatch([newDns[0]], true),
            "incomplete DNS result"
        );
        Expect(
            oldDns.All(ip => Engine.IsRetired(ip.ToString()))
                && newDns.All(ip => !Engine.IsRetired(ip.ToString()))
                && !Engine.IsRetired("images.example.com"),
            "old IP route preview"
        );
    }
}
