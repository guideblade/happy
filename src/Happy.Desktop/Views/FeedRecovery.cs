using System.Security.Principal;
using System.Windows;
using System.Windows.Controls;

namespace Happy.Desktop;

public partial class Shell
{
    readonly Dictionary<string, (string Revision, string Source)> refreshFailures = [];

    static string CurrentAccount()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.User?.Value ?? "";
    }

    static bool HasAppliedRoutes(string revision)
    {
        var state = Machine.State();
        return RouteHealth.Applied(state.Mode, state.State, state.Rev, revision);
    }

    void OfferRefreshRecovery(string key, string revision)
    {
        if (revision != id || !HasAppliedRoutes(revision))
            return;
        if (
            SubscriptionRouting.Circular(policy, key, Environment.ProcessPath!, CurrentAccount())
            is not { } via
        )
            return;
        refreshFailures[key] = (revision, policy.Feeds[key].Source);
        RouteHealthChanged(key);
        RequestRouteCheck(via);
    }

    void ClearRefreshFailure(string key)
    {
        if (refreshFailures.Remove(key))
            RouteHealthChanged(key);
    }

    void ClearRefreshRecovery()
    {
        foreach (string key in refreshFailures.Keys.ToArray())
            ClearRefreshFailure(key);
    }

    sealed record RefreshPath(string Revision, string? Vpn = null);

    // Do not turn a prediction into an observation. Several refreshes may use
    // the same provider host. Never put the subscription URI into diagnostics.
    void RefreshEvidence(string key, string active, string sid, string? requested = null)
    {
        if (
            !policy.Feeds.TryGetValue(key, out var feed)
            || !Uri.TryCreate(feed.Source, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
        )
            return;
        var route = plan.Routes.Compare(
            Environment.ProcessPath!,
            uri.IdnHost,
            uri.Port,
            false,
            sid
        );
        var lines = new List<string>
        {
            Tr("Windows account") + " · " + LogAccount(sid),
            Tr("Router revision") + " · " + (active == "" ? Tr("Unknown") : active),
        };
        if (requested != null)
            lines.Add(Tr("Requested route") + " · " + RouteLabel(policy, requested));
        else if (route != null)
        {
            var cause = route.Match == null ? Tr("Default") : Tr(route.Match.Type);
            if (route.Match?.UserSid is { } owner)
                cause += " · " + LogAccount(owner);
            else if (route.Match != null)
                cause += " · " + Tr("Global");
            lines.Add(
                Tr("Saved rule prediction") + " · " + RouteLabel(policy, route.Via) + " · " + cause
            );
        }
        if (active != id)
            lines.Add(Tr("The saved routes are not active."));
        string text = string.Join("\n", lines);
        Notice.ToolTip = text;
        System.Windows.Automation.AutomationProperties.SetHelpText(Notice, text);
    }

    async Task<Subscription> FetchThroughVpn(
        string url,
        bool registered,
        string via,
        Func<bool> ready
    )
    {
        var payload = policy.Profiles[via];
        var token = listStop.Token;
        return await Task.Run(
            async () =>
            {
                if (!ready() || Machine.ReadPingGateway() is not { } gateway)
                    throw new Exception("Routing changed. Try refreshing again.");
                var loaded = await Subscription.FetchVia(
                    url,
                    registered,
                    via,
                    payload,
                    gateway,
                    token,
                    ready
                );
                if (!ready())
                    throw new Exception("Routing changed. Try refreshing again.");
                return loaded;
            },
            token
        );
    }

    async void ChooseRefreshRoute(string key)
    {
        if (busy || applying != null || !policy.Feeds.TryGetValue(key, out var feed))
            return;
        try
        {
            var snapshot = policy;
            var revision = id;
            var sid = CurrentAccount();
            string app = Environment.ProcessPath!;
            void CheckRoute()
            {
                if (
                    busy
                    || exiting
                    || snapshot != policy
                    || revision != id
                    || refreshFailures.GetValueOrDefault(key) != (id, feed.Source)
                    || !HasAppliedRoutes(revision)
                    || SubscriptionRouting.Circular(policy, key, app, sid) == null
                )
                    throw new Exception("Routing changed. Try refreshing again.");
            }
            CheckRoute();
            var (w, box) = Dialog(Tr("Refresh subscription"));
            var choices = policy
                .Names.Where(pair =>
                    SubscriptionRouting.Alternative(policy, key, pair.Key)
                    && !RouteFailing(pair.Key)
                )
                .OrderBy(pair => pair.Value, StringComparer.CurrentCultureIgnoreCase)
                .Append(new KeyValuePair<string, string>("Direct", Tr("Direct  ·  no VPN")))
                .ToList();
            var picker = new ChoiceBox
            {
                ItemsSource = choices,
                SelectedValuePath = "Key",
                Style = Theme("NamedChoice"),
                SelectedIndex = choices.Count == 1 ? -1 : 0,
            };
            var host = new Uri(feed.Source).IdnHost.TrimEnd('.');
            box.Children.Add(
                new TextBlock
                {
                    Style = Theme("Fine"),
                    Text = host,
                    FontFamily = AppFonts.Technical,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 6, 0, 0),
                }
            );
            Field(box, "RefreshRoute", Tr("Refresh through"), picker);
            var detail = new TextBlock
            {
                Style = Theme("Fine"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 10, 0, 0),
            };
            box.Children.Add(detail);
            bool gatewayAvailable = Machine.ReadPingGateway() != null;
            bool Once(string via) =>
                via != "Direct"
                && gatewayAvailable
                && Profile.Kind(snapshot.Profiles[via]) == "VLESS";
            string? chosen = null;
            Finish(
                w,
                box,
                async () =>
                {
                    CheckRoute();
                    if (picker.SelectedValue is not string via)
                        return;
                    if (!Once(via))
                    {
                        var rule = SubscriptionRouting.ExceptionFor(snapshot, key, app, sid, via);
                        await ChangeAsync(copy => copy.Rules.Add(rule));
                    }
                    chosen = via;
                },
                Tr("Refresh once"),
                button =>
                {
                    void Explain()
                    {
                        var via = picker.SelectedValue as string;
                        button.IsEnabled = via != null;
                        bool rule = via != null && !Once(via);
                        button.Content = rule ? Tr("Save rule and refresh") : Tr("Refresh once");
                        detail.Foreground = via == "Direct" ? Color("#F7BF81") : Paint("Muted");
                        detail.Text =
                            via == null ? Tr("Choose a route to refresh the server list.")
                            : !rule ? Tr("Use this VPN once. Your routing rules stay the same.")
                            : (
                                via == "Direct"
                                    ? Tr("Direct lets the provider see your public IP address.")
                                        + " "
                                    : ""
                            )
                                + Tr(
                                    "Happy will save and apply a rule for this host. All apps on this Windows account will use the selected route for this host until you remove the rule."
                                );
                    }
                    picker.SelectionChanged += (_, _) => Explain();
                    Explain();
                }
            );
            if (chosen == null || exiting)
                return;
            if (Once(chosen))
            {
                UpdateFeed(key, new(revision, chosen));
                return;
            }
            // A rule is saved even if Windows approval is cancelled. Never
            // retry against the old policy or while the router is offline.
            var saved = policy;
            await Run("apply");
            if (!exiting && policy == saved && HasAppliedRoutes(id))
                UpdateFeed(key, new(id));
        }
        catch (Exception ex)
        {
            if (!exiting)
                Say(Problem(ex.Message), true);
        }
    }
}
