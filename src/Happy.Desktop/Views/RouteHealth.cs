using System.Net.NetworkInformation;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Happy.Desktop;

// Router counters cover the entire PC. A burst can request a check of the
// current account's default, but cannot by itself mark any route as failing.
internal sealed class RouteTimeouts
{
    readonly Queue<DateTimeOffset> recent = new();
    uint? previous;
    DateTimeOffset lastSample;
    DateTimeOffset nextCheck;

    internal bool Observe(uint? total, DateTimeOffset now)
    {
        var prior = previous;
        previous = total;
        var gap = now - lastSample;
        lastSample = now;
        if (
            total == null
            || prior == null
            || total < prior
            || now < nextCheck
            || gap < TimeSpan.Zero
            || gap > TimeSpan.FromMinutes(1)
        )
        {
            recent.Clear();
            return false;
        }
        while (recent.TryPeek(out var time) && now - time > TimeSpan.FromMinutes(1))
            recent.Dequeue();
        uint added = total.Value - prior.Value;
        if (added >= 3 - recent.Count)
        {
            recent.Clear();
            nextCheck = now.AddMinutes(15);
            return true;
        }
        // At most two observations survive, even if the counter jumps.
        for (int i = 0; i < added; i++)
            recent.Enqueue(now);
        return false;
    }
}

// A single burst per signal. A successful ping always wins over an earlier
// failure, including when it arrives during the confirmation delay.
internal sealed class RouteHealth(string payload)
{
    internal string Payload => payload;
    internal DateTimeOffset? Due { get; private set; }
    internal bool Failing => failures >= 3;
    int failures;
    DateTimeOffset lastFailure;
    DateTime? staleCatalog;

    internal static bool Applied(string mode, string state, string revision, string expected) =>
        mode is "ON" or "TRIAL" && state == "READY" && revision.Length > 0 && revision == expected;

    internal static IEnumerable<string> Active(Policy policy)
    {
        if (policy.Feeds.Count == 0)
            yield break;
        var used = policy.UserDefaults.Values.Append(policy.DefaultRoute).ToHashSet();
        if (policy.Feeds.Keys.Any(key => !used.Contains(key)))
            used.UnionWith(policy.EffectiveRules().Select(rule => rule.Via));
        foreach (var key in policy.Feeds.Keys)
            if (
                used.Contains(key)
                && policy.Profiles.TryGetValue(key, out var data)
                && Profile.Kind(data) == "VLESS"
            )
                yield return key;
    }

    internal void Catalog(Subscription feed, DateTimeOffset now)
    {
        DateTime? stale = feed.Selected(payload) == null ? feed.Updated : null;
        if (stale != staleCatalog && (stale != null || Failing))
            Request(now);
        staleCatalog = stale;
    }

    internal void Request(DateTimeOffset now) => Due ??= now.AddSeconds(10);

    internal void Reset()
    {
        Due = null;
        failures = 0;
        staleCatalog = null;
    }

    internal void Observe(ServerPing.Result result, DateTimeOffset now)
    {
        Due = null;
        if (result.Elapsed.HasValue)
        {
            failures = 0;
            return;
        }
        // DNS, local connectivity, probe startup, and an unexpected HTTPS
        // response do not establish that a different server would help.
        if (
            result.Reason
            is not (
                ServerPing.Failure.TimedOut
                or ServerPing.Failure.TunnelFailed
                or ServerPing.Failure.Refused
            )
        )
        {
            if (!Failing)
                failures = 0;
            return;
        }
        if (Failing)
            return;
        if (now - lastFailure > TimeSpan.FromMinutes(5))
            failures = 0;
        if (failures == 0 || now >= lastFailure.AddSeconds(30))
        {
            failures++;
            lastFailure = now;
        }
        if (!Failing)
            Due = lastFailure.AddSeconds(30);
    }
}

public partial class Shell
{
    Dictionary<string, RouteHealth> routeHealth = [];
    readonly RouteTimeouts routeTimeouts = new();
    CancellationTokenSource? routeProbe;
    RouteHealth? probing;
    DateTimeOffset nextRouteProbe;

    internal static Node? SuggestedServer(Subscription feed, string payload)
    {
        if (
            feed.Selected(payload) != null
            || feed.RoutingBaseline is not { } baseline
            || baseline.Selected(payload) is not { } saved
            || string.IsNullOrWhiteSpace(saved.Name)
            || baseline.Nodes.Any(n => n != saved && n.Name == saved.Name)
        )
            return null;
        // Subscription.Parse labels unnamed entries by position. A matching
        // position after a provider reorder is not evidence of identity.
        if (saved.Name == "Server " + (baseline.Nodes.IndexOf(saved) + 1))
            return null;
        // A label is only a suggestion for the user to review. Never replace
        // the saved profile or probe this unapproved destination.
        var matches = feed.Nodes.Where(n => n.Name == saved.Name).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    bool RouteFailing(string key) => routeHealth.GetValueOrDefault(key)?.Failing == true;

    readonly Dictionary<string, Action> healthRows = [];

    void RouteHealthChanged(string key) => healthRows.GetValueOrDefault(key)?.Invoke();

    void AddRouteHealth(
        StackPanel group,
        string key,
        Subscription feed,
        string payload,
        double inset,
        double end
    )
    {
        // Keep the existing profile and its manual Ping result mounted when a
        // background check completes. A healthy route contributes no spacing.
        var slot = new StackPanel();
        group.Children.Add(slot);
        healthRows[key] = Show;
        Show();

        void Show()
        {
            slot.Children.Clear();
            void Add(StackPanel message, Button action)
            {
                ((TextBlock)message.Children[0]).Foreground = Paint("AccentText");
                var notice = Row(message, action);
                notice.Margin = new Thickness(inset + 27, 12, end, 12);
                slot.Children.Add(new Border { Style = Theme("Divider") });
                slot.Children.Add(notice);
            }
            if (refreshFailures.GetValueOrDefault(key) == (id, feed.Source))
            {
                var refresh = NavigationButton(
                    Tr("Choose route"),
                    () => ChooseRefreshRoute(key),
                    true
                );
                AutomationProperties.SetAutomationId(refresh, "RefreshRoute." + key);
                AutomationProperties.SetName(
                    refresh,
                    Tr("Choose route") + " · " + RouteLabel(policy, key)
                );
                Add(
                    Info(
                        Tr("Subscription refresh failed"),
                        Tr("This server list is fetched through a VPN that depends on it.")
                    ),
                    refresh
                );
            }
            if (!RouteFailing(key))
                return;
            var message =
                SuggestedServer(feed, payload) != null
                    ? Info(
                        Tr("Server settings changed"),
                        Tr(
                            "Connection checks failed. Your provider lists new settings under the same server name."
                        )
                    )
                    : Info(
                        Tr("Connection checks failed"),
                        feed.Selected(payload) == null
                            ? Tr("The saved settings no longer match the list. Try another server.")
                            : Tr("Check your network or try another server.")
                    );
            var review = NavigationButton(Tr("Choose server"), () => ChooseServer(key), true);
            AutomationProperties.SetAutomationId(review, "ReviewServer." + key);
            AutomationProperties.SetName(
                review,
                Tr("Choose server") + " · " + RouteLabel(policy, key)
            );
            Add(message, review);
        }
    }

    bool RouteHealthReady =>
        RouteHealth.Applied(pingConnection.Mode, pingConnection.State, pingConnection.Revision, id);

    void SyncRouteHealth()
    {
        var next = new Dictionary<string, RouteHealth>();
        foreach (string key in RouteHealth.Active(policy))
        {
            var payload = policy.Profiles[key];
            var state = routeHealth.GetValueOrDefault(key);
            if (state == null || state.Payload != payload)
                state = new(payload);
            state.Catalog(policy.Feeds[key], DateTimeOffset.UtcNow);
            next.Add(key, state);
        }
        routeHealth = next;
        if (probing != null && !routeHealth.ContainsValue(probing))
            routeProbe?.Cancel();
    }

    void ResetRouteHealth()
    {
        routeTimeouts.Observe(null, DateTimeOffset.UtcNow);
        routeProbe?.Cancel();
        foreach (var (key, state) in routeHealth)
        {
            bool wasFailing = state.Failing;
            state.Reset();
            if (RouteHealthReady && policy.Feeds.TryGetValue(key, out var feed))
                state.Catalog(feed, DateTimeOffset.UtcNow);
            if (wasFailing)
                RouteHealthChanged(key);
        }
    }

    void RequestRouteCheck(string key)
    {
        if (RouteHealthReady)
            routeHealth.GetValueOrDefault(key)?.Request(DateTimeOffset.UtcNow);
    }

    void ObserveRouteTimeouts(uint? total)
    {
        bool ready =
            updatesStarted && RouteHealthReady && applying == null && routeHealth.Count > 0;
        if (routeTimeouts.Observe(ready ? total : null, DateTimeOffset.UtcNow))
            RequestRouteCheck(policy.DefaultFor(CurrentAccount()));
    }

    void RecordRoutePing(string key, string payload, ServerPing.Result result)
    {
        if (
            !RouteHealthReady
            || !routeHealth.TryGetValue(key, out var state)
            || state.Payload != payload
        )
            return;
        if (probing == state)
            routeProbe?.Cancel();
        bool before = state.Failing;
        state.Observe(result, DateTimeOffset.UtcNow);
        if (before != state.Failing)
            RouteHealthChanged(key);
    }

    async void TickRouteHealth()
    {
        if (
            !updatesStarted
            || exiting
            || busy
            || applying != null
            || !RouteHealthReady
            || listStop.IsCancellationRequested
        )
        {
            routeProbe?.Cancel();
            return;
        }
        var now = DateTimeOffset.UtcNow;
        if (routeProbe != null || now < nextRouteProbe)
            return;
        var (key, state) = routeHealth.FirstOrDefault(pair => pair.Value.Due <= now);
        if (state == null)
            return;
        nextRouteProbe = now.AddSeconds(15);
        using var request = CancellationTokenSource.CreateLinkedTokenSource(listStop.Token);
        routeProbe = request;
        probing = state;
        string revision = id;
        ServerPing.Result result = default;
        try
        {
            result = await Task.Run(
                () => ProbeSavedRoute(key, state.Payload, revision, request.Token),
                request.Token
            );
        }
        catch (Exception)
        {
            // A failed local check is inconclusive. Never display raw errors.
        }
        finally
        {
            probing = null;
            routeProbe = null;
        }
        if (
            !request.IsCancellationRequested
            && !exiting
            && !busy
            && id == revision
            && routeHealth.GetValueOrDefault(key) == state
        )
            RecordRoutePing(key, state.Payload, result);
    }

    static async Task<ServerPing.Result> ProbeSavedRoute(
        string key,
        string payload,
        string revision,
        CancellationToken token
    )
    {
        if (
            !NetworkInterface
                .GetAllNetworkInterfaces()
                .Any(n =>
                    n.OperationalStatus == OperationalStatus.Up
                    && n.NetworkInterfaceType
                        is NetworkInterfaceType.Ethernet
                            or NetworkInterfaceType.Wireless80211
                    && n.GetIPProperties().GatewayAddresses.Count > 0
                )
        )
            return default;
        var router = Machine.State();
        if (
            !RouteHealth.Applied(router.Mode, router.State, router.Rev, revision)
            || Machine.ReadPingGateway() is not { } gateway
        )
            return default;
        // Pin the approved gateway: Session.Open could switch to a direct
        // probe if the user disconnects between scheduling and execution.
        bool StillApplied()
        {
            var current = Machine.State();
            return current.Mode == router.Mode
                && current.State == router.State
                && current.Rev == revision;
        }
        if (!StillApplied())
            return default;
        var session = new ServerPing.Session(router.Mode, router.State, gateway, false);
        var result = await ServerPing.MeasureAsync(key, payload, session, token);
        return StillApplied() ? result : default;
    }
}
