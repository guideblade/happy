using System.Security.Principal;

namespace Happy.Platform;

static partial class Machine
{
    // Called synchronously under Global\RouteLock.Configuration after checking
    // the pipe token again. Only the broker can supply the Windows identity.
    internal static int Execute(BrokerRequest request, WindowsIdentity caller)
    {
        if (!request.Valid())
            return 87;
        string action = request.Action;
        if (action == "revoke")
        {
            BrokerServer.Revoke();
            bool retired = RetireLegacySwitch();
            // An outstanding recovery journal covers logs.sid and rules.scope.
            // Do not invalidate its backups or restart the live VPN on revoke.
            if (!RecoveryPending())
            {
                if (File.Exists(LogOwner))
                    File.Delete(LogOwner);
                if (File.Exists(RuleMarker))
                    File.Delete(RuleMarker);
            }
            if (File.Exists(PingFile))
                File.Delete(PingFile);
            return retired ? 0 : 7212;
        }
        if (action is EarlyUpdatesOn or EarlyUpdatesOff)
        {
            using var machine = OpenMachineKey();
            SetEarlyUpdates(machine, action == EarlyUpdatesOn);
            return 0;
        }
        if (action == "off")
            return request.Expected == BrokerTarget.Capture(Heartbeat())
                ? RunGuard("rescue")
                : ReviewChanged;
        if (action == "verify")
        {
            var status = Heartbeat();
            return RuleUpdate.Hex(status.Revision, 16) && StoredRevisionMatches(status.Revision)
                ? 0
                : 5;
        }
        if (RecoveryPending())
            return 7210;
        if (ZapretAction(action))
            return ChangeZapret(action);
        if (action == "clear-cache")
            return ClearCache();
        if (action == "install")
        {
            if (ToggleAction(State().Mode) != "on")
                return 170;
            Secure();
            return ProvisionCold(ReadyFile, InstallCold, null);
        }
        if (request.Expected is { } target)
            return ChangeSession(action, target, caller.User!.Value);
        if (ApplyReview.Decode(request.Review) is not { } review)
            return ReviewChanged;

        // A controller can replace their files. Never open or create one as
        // SYSTEM, even when it has a known filename in a protected directory.
        if (!PolicyStore.VerifyRouting(PolicyStore.SharedHome, caller.User!))
            return 5;
        var snapshot = WindowsIdentity.RunImpersonated(caller.AccessToken, PolicyStore.Load);
        var plan = snapshot.Compile();
        if (Review(snapshot, plan.Revision) != review)
            return ReviewChanged;
        if (action is "trial" or "on")
            return ColdStart(action, caller, snapshot, plan, review);
        if (MissingScopedRouter(snapshot))
            return RuleUpdate.Invalid;
        if (action is "rules-apply" or "rules-dry" or "rules-stage")
            return ChangeRules(action, caller, snapshot, plan, review);
        if (Engine.OtherTunnelActive())
            return 170;
        return action switch
        {
            "dns-update" => UpdateDns(snapshot, plan, review, caller),
            "apply" when Ready(plan.Id) && plan.Profiles.ContainsKey(plan.DefaultRoute) =>
                UpdateDns(snapshot, plan, review, caller),
            "apply" => ApplyRoutes(snapshot, plan, review, caller),
            _ => 87,
        };
    }

    // Setup already removes the legacy service. If an older administrator
    // tool has since re-created it, withdraw that grant as part of revocation.
    static bool RetireLegacySwitch()
    {
        try
        {
            using var machine = OpenMachineKey();
            using var legacy = machine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Services\RouteLockSwitch"
            );
            if (legacy == null)
                return true;
            Engine.Verify(
                SwitchPath,
                Native.SwitchHash,
                [LocalSwitch132, .. PublishedRouters.Select(build => build.Switch)]
            );
            using var helper = Process.Start(
                new ProcessStartInfo(SwitchPath, "revoke")
                {
                    UseShellExecute = false,
                    WorkingDirectory = Root,
                    CreateNoWindow = true,
                }
            )!;
            return helper.WaitForExit(10000) && helper.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    static bool RecoveryPending()
    {
        try
        {
            File.GetAttributes(Path.Combine(Private, "router-upgrade.json"));
            return true;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
    }

    static IDisposable LockReviewed(WindowsIdentity caller, ApplyReview review)
    {
        var writer = WindowsIdentity.RunImpersonated(caller.AccessToken, () =>
            PolicyStore.LockReviewed(review.Token)
        );
        try
        {
            if (!BrokerServer.Authorized(caller, BrokerServer.ControllerSid()))
                throw new UnauthorizedAccessException();
            if (!review.Matches(review.Token, review.Target, Heartbeat()))
                throw new IOException(PolicyStore.ChangedMessage);
            return writer;
        }
        catch
        {
            writer.Dispose();
            throw;
        }
    }

    static int ColdStart(
        string action,
        WindowsIdentity caller,
        Policy snapshot,
        CompiledPolicy plan,
        ApplyReview review
    )
    {
        if (!snapshot.CanStartRouting)
            return 87;
        if (ToggleAction(State().Mode) != "on" || Engine.OtherTunnelActive())
            return 170;
        Secure();
        var encrypted = CompileConfig(plan, out var gateway, out var scope, provisioning: true);
        void Commit()
        {
            using var locked = LockReviewed(caller, review);
            if (ToggleAction(State().Mode) != "on" || Engine.OtherTunnelActive())
                throw new IOException(PolicyStore.ChangedMessage);
            string temp = Path.Combine(Private, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllBytes(temp, encrypted);
                File.Delete(RuleMarker);
                File.WriteAllText(LogOwner, caller.User!.Value, Encoding.ASCII);
                File.Move(temp, Config, true);
                SavePingGateway(gateway, caller);
                File.WriteAllText(ScopeFile, scope);
                File.WriteAllText(RuleMarker, "RouteLock rule access v1");
            }
            finally
            {
                File.Delete(temp);
            }
        }
        int result = ProvisionCold(ReadyFile, InstallCold, Commit);
        if (result != 0)
            return result;
        if (action == "on")
            return StartRouter(plan.Revision);
        File.Delete(Path.Combine(Private, "pause"));
        return RunGuard("trial");
    }

    static int ChangeSession(string action, BrokerTarget target, string sid)
    {
        if (target != BrokerTarget.Capture(Heartbeat()))
            return ReviewChanged;
        if (action == "router-update")
        {
            int result = UpgradeRouter(sid, target);
            if (result == 0)
                RefreshZapretPackage();
            return result;
        }
        string marker = Path.Combine(Private, "pause");
        bool paused = target.State == "DIRECT";
        if (
            !StoredRevisionMatches(target.Revision)
            || File.Exists(marker) != paused
            || target != BrokerTarget.Capture(Heartbeat())
        )
            return ReviewChanged;
        if (action == "keep")
        {
            int result = RunGuard("keep");
            if (result != 0)
                return result;
            for (int i = 0; i < 50; ++i)
            {
                if (Ready(target.Revision))
                    return 0;
                if (Heartbeat().Mode != "TRIAL")
                    break;
                Thread.Sleep(100);
            }
            return ReviewChanged;
        }
        if (action == "resume" && Engine.OtherTunnelActive())
            return 170;
        // Reload the protected plan without compiling, staging or reading a draft.
        void Pause(bool value)
        {
            if (value)
                File.WriteAllText(marker, "pause");
            else
                File.Delete(marker);
        }
        Pause(!paused);
        try
        {
            if (ReloadRoutes("ON", paused ? "READY" : "DIRECT", target.Revision))
                return 0;
        }
        catch
        { /* Restore the marker even after a failed service command. */
        }
        Pause(paused);
        return ReloadRoutes("ON", target.State, target.Revision) ? Restored : RecoveryUnverified;
    }

    static int ChangeRules(
        string action,
        WindowsIdentity caller,
        Policy snapshot,
        CompiledPolicy plan,
        ApplyReview review
    )
    {
        if (
            snapshot.HasDirectDefault
            || !RulesEnabled
            || !CurrentRuleWorker()
            || ReadMarker(ReadyFile) != Engine.Hash
        )
            return RuleClient.FullApprovalRequired;
        if (action == "rules-stage" ? review.Mode != "OFF" : review.Mode != "ON")
            return RuleUpdate.Stale;
        if (action == "rules-apply" && Engine.OtherTunnelActive())
            return 170;
        VerifyInstalledGuard();
        VerifyRouter(plan.RequiresCurrentRouter);
        foreach (var pair in RuleHashes.Files)
            Engine.Verify(Path.Combine(Private, pair.Key), pair.Value);
        var update = RuleClient.Prepare(plan, action["rules-".Length..], review.Active);
        if (action == "rules-apply" && review.Launch.Length > 0)
            update = update with { ExpectedLaunch = review.Launch, ExpectedState = review.State };
        if (action == "rules-dry")
            update = update with
            {
                Rules =
                [
                    .. update.Rules,
                    new Rule("Exact host", Guid.NewGuid().ToString("N") + ".invalid", "Block"),
                ],
            };
        using var locked = LockReviewed(caller, review);
        return RuleClient
            .Send(update, digest =>
            {
                var start = new ProcessStartInfo(Path.Combine(Private, "RuleHost.exe"))
                {
                    ArgumentList = { digest },
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = Private,
                };
                using var worker = Process.Start(start)!;
                // RuleHost owns bounded checks and rollback. Do not release either
                // lock while the worker may still be swapping the protected plan.
                worker.WaitForExit();
                return worker.ExitCode;
            })
            .GetAwaiter()
            .GetResult();
    }

    static int ClearCache()
    {
        if (State().Mode is not ("IDLE" or "OFF"))
            return 170;
        foreach (var db in new[] { Engine.MapPath, Engine.OldMapPath })
        {
            if (!File.Exists(db))
                continue;
            foreach (string path in new[] { Root, Private, db })
                if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                    return 87;
            File.Delete(db);
            if (File.Exists(db))
                return 5;
        }
        return 0;
    }
}
