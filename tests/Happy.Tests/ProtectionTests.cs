using System.Net.Http;
using Happy.Desktop;

namespace Happy.Tests;

internal static partial class Tests
{
    private static void TestApplyProgress()
    {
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
        int polls = 0;
        Expect(
            Machine.ConfirmReload(expected, () =>
                (++polls) switch
                {
                    <= 3 => ("ON", "READY", "old"),
                    <= 7 => expected,
                    8 => ("ON", "WAIT", "new"),
                    _ => expected,
                }
            ) && polls == 14,
            "ignore the old revision and require sustained readiness after a restart"
        );
        Expect(
            !Machine.ConfirmReload(expected, () => ("ON", "DIRECT", "new"))
                && Machine.ConfirmReload(("ON", "DIRECT", "new"), () => ("ON", "DIRECT", "new")),
            "paused and active reloads cannot confirm each other"
        );
        polls = 0;
        Expect(
            !Machine.ConfirmReload(expected, () => ++polls == 1 ? ("OFF", "", "") : expected)
                && polls == 1,
            "stop verification immediately on an emergency disconnect"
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
                var scenario in new[] { "restart loop", "recovery failed", "gateway failure", "success" }
            )
            {
                File.WriteAllText(config, "old");
                File.WriteAllText(scope, "old-scope");
                string gateway = "old";
                var attempts = new List<string>();
                polls = 0;
                var result = Machine.SwapRoutes(
                    config,
                    "new"u8.ToArray(),
                    scope,
                    "new-scope",
                    updated =>
                    {
                        var revision = File.ReadAllText(config);
                        attempts.Add(revision);
                        return Machine.ConfirmReload(("ON", "READY", updated ? "new" : "old"), () =>
                        {
                            if (scenario == "recovery failed")
                                return ("ON", "WAIT", revision);
                            if (updated && scenario == "restart loop")
                                return ++polls % 2 == 0
                                    ? ("ON", "WAIT", revision)
                                    : ("ERROR", "1067", "");
                            return ("ON", "READY", revision);
                        });
                    },
                    () =>
                    {
                        if (scenario == "gateway failure")
                            throw new IOException();
                        gateway = "new";
                    }
                );
                bool success = scenario == "success";
                int expectedResult = success ? 0
                    : scenario == "recovery failed" ? Machine.RecoveryUnverified
                    : Machine.Restored;
                Expect(
                    result == expectedResult
                        && attempts.SequenceEqual(success ? ["new"] : new[] { "new", "old" })
                        && File.ReadAllText(config) == (success ? "new" : "old")
                        && File.ReadAllText(scope) == (success ? "new-scope" : "old-scope")
                        && gateway == (success ? "new" : "old")
                        && (scenario != "restart loop" || polls is > 0 and <= 42),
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
        var path = Path.Combine(
            Path.GetTempPath(),
            "RouteLock-test-" + Guid.NewGuid().ToString("N") + ".bin"
        );
        try
        {
            foreach (
                var scenario in new[]
                {
                    "success",
                    "failed health check",
                    "reload failed",
                    "failed recovery check",
                }
            )
            {
                var previous = RandomNumberGenerator.GetBytes(64);
                var updated = RandomNumberGenerator.GetBytes(64);
                File.WriteAllBytes(path, previous);
                var attempts = new List<bool>();
                bool valid = true;
                int status = Machine.SwapAndVerify(path, updated, applying =>
                {
                    attempts.Add(applying);
                    valid &= File.ReadAllBytes(path).SequenceEqual(applying ? updated : previous);
                    if (applying && scenario == "reload failed")
                        throw new IOException();
                    return applying ? scenario == "success" : scenario != "failed recovery check";
                });
                bool ok = scenario == "success";
                Expect(
                    valid && attempts.SequenceEqual(ok ? [true] : new[] { true, false }),
                    "reload sequence " + scenario
                );
                Expect(
                    status
                        == (
                            ok ? 0
                            : scenario == "failed recovery check" ? Machine.RecoveryUnverified
                            : Machine.Restored
                        ),
                    "rollback result " + scenario
                );
                Expect(
                    File.ReadAllBytes(path).SequenceEqual(ok ? updated : previous),
                    "saved configuration " + scenario
                );
            }
        }
        finally
        {
            File.Delete(path);
        }
    }
}
