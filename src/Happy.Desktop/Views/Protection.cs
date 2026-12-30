using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Happy.Desktop;

public partial class Shell
{
    void RefreshStartup()
    {
        var status = EditorStartup.Current.Status();
        OpenAtSignIn.IsChecked = status == StartupStatus.On;
        OpenAtSignIn.IsEnabled = status is StartupStatus.On or StartupStatus.Off;
        StartupHint.Text = status switch
        {
            StartupStatus.Conflict => Tr("Another startup entry already uses the name Happy."),
            StartupStatus.Unavailable => Tr(
                "Windows startup settings are unavailable for this account."
            ),
            _ => "",
        };
        StartupHint.Visibility =
            StartupHint.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    void ToggleStartup(object sender, RoutedEventArgs e)
    {
        try
        {
            EditorStartup.Current.SetEnabled(OpenAtSignIn.IsChecked == true);
        }
        catch (Exception ex)
            when (ex
                    is IOException
                        or UnauthorizedAccessException
                        or System.Security.SecurityException
            )
        {
            Say(
                Tr(
                    "Couldn’t change startup for this Windows account. Check Startup apps in Windows Settings."
                ),
                true
            );
        }
        RefreshStartup();
    }

    async void SwitchPower(object sender, RoutedEventArgs e)
    {
        if (busy)
            return;
        var s = Machine.State();
        if (s is { Mode: "ERROR", State: "7210" })
        {
            if (ConfirmPowerApproval(Machine.PowerApproval.Recovery))
                await Run("repair");
            return;
        }
        var action = Machine.ToggleAction(s.Mode);
        if (action == null)
        {
            ShowPage(SecurityTab);
            return;
        }
        if (action == "on")
        {
            if (!policy.CanStartRouting)
            {
                ShowPage(ProfilesTab);
                Say(Tr("Choose a default route before connecting."), true);
                SelectDefault(sender, e);
                return;
            }
        }
        else if (
            !Ask(
                Tr(
                    "Turning off Happy removes lockdown for the entire PC. All apps, including those assigned to a VPN, can use ordinary internet access."
                ),
                Tr("Turn off Happy"),
                true
            )
        )
            return;
        if (s.Mode != Machine.State().Mode)
        {
            Refresh();
            return;
        }
        await Run(action);
    }

    async void AccountControls(object sender, RoutedEventArgs e)
    {
        if (controls)
        {
            if (
                Ask(
                    Tr(
                        "Remove account access to the switch? Future actions will require Windows approval."
                    )
                )
            )
                await Run("revoke");
        }
        else if (
            Ask(
                Tr(
                    "Allow this Windows account to connect, disconnect, pause or resume with the approved settings?"
                )
            )
        )
            await Run("controls");
    }

    async void RuleControls(object sender, RoutedEventArgs e)
    {
        if (Machine.RulesEnabled)
        {
            if (Ask(Tr("Require Windows approval for routing changes again?")))
                await Run("revoke-rules");
        }
        else if (
            Ask(
                Tr(
                    "Allow this account to apply app, domain and IP rules and switch the default between approved routes or Block? Other programs running as you could also redirect traffic, including to Direct."
                )
            )
        )
            await Run("rule-controls");
    }

    internal enum BannerAction
    {
        None,
        Apply,
        Dns,
        Router,
    }

    BannerAction bannerAction;
    (bool UpdateAvailable, bool ScopedReady) routerStatus;

    // A newer editor can coexist with an older running service. Installing the
    // router must never imply approval of a new set of saved routes.
    internal static BannerAction NextAction(
        string mode,
        string state,
        bool pending,
        bool dns,
        bool olderRouter,
        bool requiresRouter,
        bool updating
    )
    {
        if (!CanApply(mode, state, pending, dns || olderRouter, updating))
            return BannerAction.None;
        if (mode == "ON" && olderRouter && (!pending || requiresRouter))
            return BannerAction.Router;
        if (mode == "ON" && state == "READY" && dns)
            return BannerAction.Dns;
        return pending ? BannerAction.Apply : BannerAction.None;
    }

    // Keep a single transition until the command confirms the new routes or
    // finishes rollback. A failed engine start can alternate ERROR and WAIT.
    internal sealed class ApplyProgress
    {
        internal string? Mode { get; private set; }
        internal bool Paused { get; private set; }
        internal bool Checking { get; private set; }

        internal bool Observe(string mode, string state)
        {
            if (mode is "ERROR" or "STALE" or "UNKNOWN")
            {
                Checking = true;
                return Mode != null;
            }
            if (mode is not ("ON" or "TRIAL") || state is not ("READY" or "DIRECT" or "WAIT"))
                return false;
            Mode = mode;
            if (state != "WAIT")
                Paused = state == "DIRECT";
            return true;
        }
    }

    ApplyProgress? applying;

    internal static bool CanApply(
        string mode,
        string state,
        bool pending,
        bool upgrade,
        bool updating = false
    ) =>
        !updating
        && mode is "ON" or "TRIAL"
        && state is "READY" or "DIRECT"
        && (pending || upgrade);

    void Refresh()
    {
        var s = Machine.State();
        bool running = s.Mode is "ON" or "TRIAL";
        bool idle = s.Mode is "NEW" or "IDLE" or "OFF";
        // A starting router has no confirmed revision to compare with the saved settings.
        bool stable = running && s.State is "READY" or "DIRECT" && s.Rev.Length != 0;
        bool pending = stable && s.Rev != id;
        routerStatus =
            !updatingRouter && stable && s.Mode == "ON"
                ? Machine.RouterStatus(plan.UserDefaults.Count > 0)
                : default;
        bool routerRequired =
            routerStatus.UpdateAvailable && plan.RequiresCurrentRouter && !routerStatus.ScopedReady;
        bool trial = s.Mode == "TRIAL";
        bool installed = Machine.Installed;
        var paused = running && s.State == "DIRECT";
        var ready = running && s.State == "READY";
        bool upgrade =
            s.Mode == "ON"
            && ready
            && s.Rev == legacyId
            && policy.Profiles.ContainsKey(policy.DefaultRoute);
        if (lastMode == "TRIAL" && idle)
            Say(Tr("The trial ended. Happy is off and its saved rules are inactive."));
        if (lastMode == "TRIAL" && s.Mode == "ON")
            Say(Tr("Lockdown will stay on after closing the app or restarting Windows."));
        if (running)
        {
            if (lastMode is not ("TRIAL" or "ON"))
                recent = null;
            if (s.Totals is { } totals)
            {
                if (totals.Missing > (recent?.Missing ?? 0))
                    Say(
                        Tr(
                            "An app reused an unknown address. Reopen the affected app to refresh its DNS. See Connection for details."
                        ),
                        true
                    );
                recent = totals;
            }
        }
        Diagnostics(running);
        if (SecurityPage.IsVisible)
            RefreshZapret();
        Hint.Text =
            recent?.Missing > 0
                ? Tr(
                    "An app used a temporary address the router could not identify. Close and reopen the affected app to request fresh addresses."
                )
                : "";
        Hint.Visibility = Hint.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Remember.IsEnabled = !busy;
        ClearMap.IsEnabled = !busy && idle && installed;
        lastMode = s.Mode;
        if (applying != null && !applying.Observe(s.Mode, s.State))
            applying = null;
        var bannerMode = applying?.Mode ?? s.Mode;
        var toggle = Machine.ToggleAction(bannerMode);
        // The action is the next state. Keep an unknown state centered for status checks.
        var alignment =
            toggle == "off" ? HorizontalAlignment.Right
            : toggle == "on" ? HorizontalAlignment.Left
            : HorizontalAlignment.Center;
        if (Knob.HorizontalAlignment != alignment)
        {
            Knob.HorizontalAlignment = alignment;
            if (toggle != null)
                Motion.SlideThumb(Knob);
        }
        PowerSwitch.IsEnabled = !busy;
        string action =
            s is { Mode: "ERROR", State: "7210" } ? Tr("Recover router")
            : toggle == null ? Tr("Check connection status")
            : toggle == "off" ? Tr("Turn off Happy and lockdown")
            : Tr("Connect and reconnect at Windows startup");
        string state = toggle == null ? action : Tr(toggle == "off" ? "On" : "Off");
        PowerSwitch.ToolTip = action;
        System.Windows.Automation.AutomationProperties.SetName(PowerSwitch, action);
        System.Windows.Automation.AutomationProperties.SetItemStatus(
            PowerSwitch,
            toggle == null ? "" : state
        );
        bool updating = applying != null || updatingRouter;
        bannerAction = NextAction(
            s.Mode,
            s.State,
            pending,
            upgrade,
            routerStatus.UpdateAvailable,
            routerRequired,
            updating
        );
        bool checking = applying?.Checking == true;
        bool bannerPaused = !checking && (applying?.Paused ?? paused);
        bool bannerReady = !checking && (ready || (updating && !bannerPaused));
        bool directDefault = !pending && !updating && policy.HasDirectDefault;
        Banner(bannerReady, idle, trial, bannerPaused, updating);
        StateTitle.Text =
            idle ? Tr("Disconnected")
            : updatingRouter ? Tr("Updating router…")
            : checking ? Tr("Checking connection…")
            : trial
                ? (Ru ? $"Тест · осталось {s.Seconds} с" : $"Temporary test · {s.Seconds}s left")
            : bannerPaused ? Tr("VPNs paused")
            : bannerReady && directDefault ? Tr("Routing on")
            : bannerReady ? Tr("Connected")
            : s.Mode is "ON" or "SEALED" ? Tr("Lockdown on")
            : s is { Mode: "ERROR", State: "7210" } ? Tr("Recover router")
            : s.Mode == "ERROR" ? Tr("Service error")
            : Tr("Status unavailable");
        StateDetail.Text =
            !running || updating || trial ? ""
            : bannerAction == BannerAction.Router ? Tr("Router update available")
            : upgrade ? Tr("DNS update available.")
            : pending ? Tr("Changes pending")
            : directDefault && ready && policy.Profiles.Count == 0 ? Tr("No VPN routes")
            : directDefault && ready && policy.DefaultRoute == "Direct"
                ? Tr("Global default · Direct")
            : directDefault && ready ? Tr("Account default · Direct")
            : "";
        StateDetail.Visibility =
            StateDetail.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        RefreshSession(bannerMode, ready && !checking, paused && !checking, directDefault);
        DefaultButton.IsEnabled = !busy;
        ObservePingConnection(s.Mode, s.State, s.Rev);
        ObserveRouteTimeouts(s.Totals?.Timeout);
        TrackConnection(s.Mode, s.State, s.Rev);
        bool ruleAccess = controls && Machine.RulesEnabled;
        ControlInfo.Text = controls
            ? ""
            : Tr(
                "Approve once to switch on, off, pause and resume across restarts without prompts."
            );
        ControlInfo.Visibility = controls ? Visibility.Collapsed : Visibility.Visible;
        AccountButton.Content = controls ? Tr("Remove account access") : Tr("Approve this account");
        RuleApproval.Visibility = controls ? Visibility.Visible : Visibility.Collapsed;
        RuleApproval.Content = ruleAccess ? Tr("Remove rule access") : Tr("Approve rule changes");
        RuleApproval.IsEnabled = !busy && installed;
        AccountButton.IsEnabled = !busy && installed;
        Start.Visibility = idle ? Visibility.Visible : Visibility.Collapsed;
        Keep.Visibility = trial ? Visibility.Visible : Visibility.Collapsed;
        Pause.Visibility = bannerMode == "ON" ? Visibility.Visible : Visibility.Collapsed;
        Setup.Visibility = installed ? Visibility.Collapsed : Visibility.Visible;
        Setup.IsEnabled = !busy && idle;
        Start.IsEnabled = !busy && idle && policy.CanStartRouting;
        Keep.IsEnabled = !busy && trial && !pending && s.State == "READY";
        LogUpdateRouter.IsEnabled = !busy && s.Mode == "ON" && s.State is "READY" or "DIRECT";
        bool applicable = bannerAction != BannerAction.None;
        Apply.Visibility = applicable ? Visibility.Visible : Visibility.Collapsed;
        Apply.IsEnabled = !busy && applicable;
        Apply.Content = bannerAction switch
        {
            BannerAction.Router => Tr("Update router"),
            BannerAction.Dns => Tr("Apply DNS update"),
            _ => Tr("Apply changes"),
        };
        Apply.ToolTip =
            bannerAction == BannerAction.Router
                ? Tr(
                    "Update the router without applying saved changes. Connections may briefly drop."
                )
                : Tr("Apply all saved changes. Connections may briefly drop.");
        Pause.IsEnabled =
            !busy
            && !updating
            && stable
            && !pending
            && (paused || policy.Profiles.Count > 0)
            && !(paused && routerRequired);
        Pause.Content = s.State == "DIRECT" ? Tr("Resume VPNs") : Tr("Pause VPNs");
        Unlock.IsEnabled = !idle && !busy && File.Exists(Path.Combine(Machine.Root, "Guard.exe"));
    }

    bool ConfirmPowerApproval(Machine.PowerApproval reason) =>
        Ask(
            reason switch
            {
                Machine.PowerApproval.ChangedSettings => Tr(
                    "The saved settings differ from those last approved. If you changed VPN servers while Happy was off, Windows needs administrator approval for the new server when you reconnect."
                ),
                Machine.PowerApproval.RouterUpdate => Tr(
                    "Happy needs to update the router on this PC before connecting. Windows will ask for administrator approval."
                ),
                Machine.PowerApproval.Recovery => Tr(
                    "Windows will ask for approval to recover an interrupted router update."
                ),
                _ => Tr(
                    "Windows will ask an administrator to allow Happy to turn on routing for this PC."
                ),
            },
            reason == Machine.PowerApproval.Recovery ? Tr("Recover router") : Tr("Turn on")
        );

    bool ConfirmApplyApproval(bool scopeChanged) =>
        Ask(
            policy.HasDirectDefault
                    ? Tr(
                        "Using Direct as a default route requires administrator approval. Traffic without a matching rule can bypass the VPN. Connections may briefly drop."
                    )
                : scopeChanged
                    ? Tr(
                        "These changes exceed the previous approval or the size limit for rule updates. Windows will ask for administrator approval. Connections may briefly drop."
                    )
                : Tr(
                    "Windows will ask for administrator approval to apply the saved routing settings on this PC. Connections may briefly drop."
                ),
            Tr("Apply changes")
        );

    async Task Run(string action)
    {
        if (busy)
            return;
        string previous =
            action == "apply" && logMonitor?.State == TrafficState.Live ? Machine.State().Rev : "";
        var started = logClock();
        busy = true;
        if (action is "apply" or "dns-update")
        {
            applying = new ApplyProgress();
            Motion.Dismiss(MessageBoxBar);
        }
        try
        {
            var review = ApplyReview.Required(action) ? Machine.Review(policy, id) : null;
            Refresh();
            if (
                action is "on" or "trial" or "apply" or "dns-update" or "rule-controls"
                && PolicyStore.HasChanged(policy)
            )
                throw new IOException(PolicyStore.ChangedMessage);
            if (Machine.Routine(action))
            {
                Say(
                    action switch
                    {
                        "on" => Tr("Connecting…"),
                        "off" => Tr("Disconnecting…"),
                        "pause" => Tr("Pausing VPNs…"),
                        _ => Tr("Resuming VPNs…"),
                    }
                );
                bool Confirm(Machine.PowerApproval reason)
                {
                    if (
                        (action == "on" || reason == Machine.PowerApproval.Recovery)
                        && !ConfirmPowerApproval(reason)
                    )
                        return false;
                    Say(Tr("Approve the Windows prompt to continue with the saved settings."));
                    return true;
                }
                if (!await Machine.Power(action, id, controls, Confirm))
                {
                    Motion.Dismiss(MessageBoxBar);
                    return;
                }
                Say(
                    action switch
                    {
                        "on" when policy.HasDirectDefault => Tr("Routing on"),
                        "on" => Tr("Connected."),
                        "off" => Tr("Happy is off. Ordinary Windows networking is available."),
                        "pause" => Tr("VPNs paused. Only Direct traffic can connect."),
                        _ => Tr("VPN routing resumed."),
                    }
                );
                return;
            }
            bool scopeChanged = false;
            if (action is "apply" or "trial" or "dns-update")
            {
                if (Engine.OtherTunnelActive())
                    throw new Exception(
                        Tr("Disconnect the other VPN first. Your current routing is unchanged.")
                    );
                if (action != "apply")
                    Say(Tr("Validating your configuration…"));
                var reviewed = plan;
                await Task.Run(() =>
                {
                    Engine.Check(Engine.Plan(reviewed));
                    Engine.Check(Engine.Plan(reviewed, true));
                });
                if (
                    action == "apply"
                    && controls
                    && Machine.RulesEnabled
                    && Machine.State().Mode == "ON"
                    && Machine.State().State is "READY" or "DIRECT"
                )
                {
                    if (await RuleClient.TryUpdate(policy, "apply", review, plan))
                    {
                        LogRulesApplied(previous, Machine.AppliedRevision(id), started);
                        Say(Tr("Rules applied. New connections use the updated routes."));
                        return;
                    }
                    scopeChanged = true;
                }
            }
            if (action == "apply" && !ConfirmApplyApproval(scopeChanged))
                return;
            string approval = Tr("Waiting for Windows administrator approval…");
            Say(
                action == "dns-update"
                    ? Tr(
                        "Approve the Windows prompt. Happy will check DNS and VPN access and restore the previous settings if needed."
                    )
                    : approval
            );
            await Machine.Request(action, review);
            if (action == "router-update")
            {
                Say(Tr("Router updated."));
                return;
            }
            if (action == "apply")
            {
                LogRulesApplied(previous, Machine.AppliedRevision(id), started);
                if (Notice.Text == approval)
                    Motion.Dismiss(MessageBoxBar);
                return;
            }
            if (action is "rule-controls" or "revoke-rules")
            {
                controls = Machine.ControlsEnabled();
                if (!controls || Machine.RulesEnabled != (action == "rule-controls"))
                    throw new Exception(Tr("Could not verify rule access."));
                Say(
                    Machine.RulesEnabled
                        ? Tr(
                            "Rule changes approved for this account. Current routing is unchanged."
                        )
                        : Tr("Rule access removed. Power switch access is unchanged.")
                );
                return;
            }
            if (action is "controls" or "revoke")
            {
                controls = Machine.ControlsEnabled();
                if (controls != (action == "controls"))
                    throw new Exception(
                        Tr("Could not verify switch access. Check Windows approval.")
                    );
                Say(
                    controls
                        ? Tr("Account approved. The power switch is ready.")
                        : Tr("Account access removed. Routing is unchanged.")
                );
                return;
            }
            if (action == "dns-update")
            {
                Say(
                    Tr(
                        "DNS update active. Reload affected pages. If images are still missing, close and reopen the browser."
                    )
                );
                return;
            }
            Say(
                action switch
                {
                    "clear-cache" => Tr(
                        "The address cache is empty. Restart open browsers before the next session."
                    ),
                    "rescue" => Tr("Happy disconnected. Apps can now connect directly."),
                    "install" => Tr("Service installed. Happy is still disconnected."),
                    "trial" => Tr(
                        "Test started. Check your network before choosing Stay connected."
                    ),
                    _ => Tr("Request submitted. Check the status above."),
                }
            );
        }
        catch (Exception ex)
        {
            Say(Problem(ex.Message), true);
        }
        finally
        {
            applying = null;
            busy = false;
            Refresh();
        }
    }

    async void StartTrial(object sender, RoutedEventArgs e)
    {
        if (Engine.OtherTunnelActive())
        {
            Say(Tr("Disconnect the other VPN before starting the test."), true);
            return;
        }
        if (
            Ask(
                Tr(
                    "Temporarily change networking for this entire PC? Internet and local network access may stop."
                )
            )
        )
            await Run("trial");
    }

    async void Install(object sender, RoutedEventArgs e) => await Run("install");

    async void ToggleCache(object sender, RoutedEventArgs e)
    {
        try
        {
            bool enabled = Remember.IsChecked == true;
            if (
                enabled
                && !Ask(
                    Tr(
                        "Save hostnames and temporary addresses between sessions on this PC? Local administrators can read this file."
                    )
                )
            )
                return;
            await ChangeAsync(q => q.RememberMappings = enabled);
        }
        catch (Exception ex)
        {
            Say(Problem(ex.Message), true);
        }
        finally
        {
            Remember.IsChecked = policy.RememberMappings;
        }
    }

    async void ClearCache(object sender, RoutedEventArgs e)
    {
        if (
            Ask(
                Tr("Delete Happy’s saved hostnames and temporary addresses for this PC?"),
                Tr("Clear address cache"),
                true
            )
        )
            await Run("clear-cache");
    }

    async void ApplyChanges(object sender, RoutedEventArgs e)
    {
        if (bannerAction == BannerAction.Router)
        {
            UpdateRouter(sender, e);
            return;
        }
        if (bannerAction == BannerAction.Dns)
        {
            if (
                Ask(
                    Tr(
                        "Reload the tunnel to fix public sites being treated as local? Connections will briefly drop. Happy checks DNS and the default VPN using Google's HTTPS connectivity test, then restores the previous settings if checks fail."
                    )
                )
            )
                await Run("dns-update");
            return;
        }
        if (bannerAction == BannerAction.Apply)
            await Run("apply");
    }

    async void PauseVpn(object sender, RoutedEventArgs e) =>
        await Run(Machine.State().State == "DIRECT" ? "resume" : "pause");

    async void KeepTrial(object sender, RoutedEventArgs e)
    {
        if (Ask(Tr("Keep lockdown across reboots?")))
            await Run("keep");
    }

    async void Emergency(object sender, RoutedEventArgs e)
    {
        if (
            Ask(
                Tr(
                    "Disconnect Happy on this PC? All apps will be able to connect directly, even those set to use a VPN."
                ),
                Tr("Emergency unlock"),
                true
            ) && Unlock.IsEnabled
        )
            await Run("rescue");
    }
}
