using System.Windows;
using System.Windows.Controls;

namespace Happy.Desktop;

public partial class Shell
{
    ComboBox RefreshPicker(StackPanel box, Subscription feed)
    {
        var choices = new Dictionary<int, string>
        {
            [0] = Tr("Manual only"),
            [-1] = Tr("Provider schedule") + " · " + feed.ProviderInterval + (Ru ? " ч" : " h"),
        };
        foreach (var hours in new[] { 1, 3, 6, 12, 24, 48, 168 })
            choices[hours] = Ru
                ? hours == 1
                    ? "Каждый час"
                    : $"Каждые {hours} ч"
                : hours == 1
                    ? "Every hour"
                    : $"Every {hours} hours";
        var picker = new ChoiceBox
        {
            ItemsSource = choices,
            DisplayMemberPath = "Value",
            SelectedValuePath = "Key",
            SelectedValue = choices.ContainsKey(feed.RefreshHours) ? feed.RefreshHours : 0,
        };
        Field(box, "RefreshInterval", Tr("Automatic subscription refresh"), picker);
        return picker;
    }

    readonly Dictionary<string, DateTime> nextAttempt = [];
    bool refreshingFeeds;

    internal static bool CanRefreshSubscriptions(string mode, string state) =>
        mode is "OFF" or "NEW" or "IDLE" || (mode is "ON" or "TRIAL" && state == "READY");

    // Capture the launch as well as the route revision. A restart can load the same plan.
    readonly record struct RefreshRoute(
        string Mode,
        string State,
        string Revision,
        string Generation
    )
    {
        internal static RefreshRoute Current()
        {
            var s = Machine.RefreshStatus();
            return new(s.Mode, s.State, s.Revision, s.Launch);
        }

        internal bool CanRequest(Policy snapshot) =>
            Current() == this
            && !PolicyStore.HasChanged(snapshot)
            && !PolicyStore.HasCatalogChanges(snapshot);
    }

    async void RefreshDueFeeds()
    {
        var token = listStop.Token;
        bool Busy() => busy || token.IsCancellationRequested || OwnedWindows.Count > 0;
        var router = RefreshRoute.Current();
        if (refreshingFeeds || Busy() || !CanRefreshSubscriptions(router.Mode, router.State))
            return;
        refreshingFeeds = true;
        try
        {
            var now = DateTime.UtcNow;
            var snapshot = policy;
            var revision = id;
            var groups = snapshot
                .Feeds.Where(pair =>
                    pair.Value.Due(now) && now >= nextAttempt.GetValueOrDefault(pair.Key)
                )
                .GroupBy(pair => (pair.Value.Source, pair.Value.Registered))
                .ToArray();
            if (groups.Length == 0)
                return;
            var failures = new List<(string Key, string Reason)>();
            var unreachable = new List<string>();
            foreach (var group in groups)
            {
                if (Busy() || policy != snapshot || RefreshRoute.Current() != router)
                    return;
                // The preceding commit may have merged another editor's completed
                // refresh. Recheck the due keys against the merged catalog.
                var due = group
                    .Select(pair => pair.Key)
                    .Where(key => snapshot.Feeds[key].Due(now))
                    .ToArray();
                if (due.Length == 0)
                    continue;
                using var claim = PolicyStore.TryClaimRefresh(
                    group.Key.Source,
                    group.Key.Registered
                );
                if (claim == null)
                    continue;
                bool Ready() => router.CanRequest(snapshot);
                if (!Ready())
                    return;
                try
                {
                    var loaded = await Task.Run(
                        () =>
                            Subscription.Fetch(
                                group.Key.Source,
                                group.Key.Registered,
                                token,
                                Ready
                            ),
                        token
                    );
                    if (Busy() || policy != snapshot || RefreshRoute.Current() != router)
                        return;
                    var updates = new Dictionary<string, Subscription>();
                    foreach (var key in due)
                    {
                        var old = snapshot.Feeds[key];
                        var payload = snapshot.Profiles[key];
                        updates[key] = await Task.Run(
                            () => loaded.RefreshCatalog(old, payload),
                            token
                        );
                    }
                    if (Busy() || policy != snapshot || RefreshRoute.Current() != router)
                        return;
                    // The store compares the source, selection and generation under its
                    // writer lock. An unrelated edit can safely survive an in-flight fetch.
                    await PublishCatalogsAsync(snapshot, updates);
                    if (PolicyStore.ReviewToken(policy) != PolicyStore.ReviewToken(snapshot))
                        return;
                    snapshot = policy;
                    foreach (var key in updates.Keys)
                    {
                        nextAttempt.Remove(key);
                        ClearRefreshFailure(key);
                        if (failedRefresh == key)
                        {
                            failedRefresh = null;
                            Motion.Dismiss(MessageBoxBar);
                        }
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    if (Busy() || policy != snapshot || !Ready())
                        return;
                    // A background refresh cannot prompt for device registration or expose URLs.
                    var reason = ex switch
                    {
                        DeviceRequired => Tr("Refresh manually to approve device registration."),
                        ProviderNotice => Problem(ex.Message),
                        _ => Tr(
                            "Could not load subscription. Check the URL, provider and connection."
                        ),
                    };
                    foreach (var key in due)
                    {
                        failures.Add((key, reason));
                        nextAttempt[key] = DateTime.UtcNow.AddMinutes(30);
                    }
                    if (ex is ProviderNotice { ConnectionFailed: true })
                        unreachable.AddRange(due);
                }
            }
            if (Busy() || policy != snapshot)
                return;
            foreach (var key in unreachable)
                OfferRefreshRecovery(key, revision);
            if (failures.Count > 0)
            {
                Say(
                    Tr("Automatic refresh skipped for "),
                    RouteLabel(policy, failures[0].Key),
                    ". " + failures[0].Reason + Tr(" Previous servers kept."),
                    true
                );
                failedRefresh = failures[0].Key;
                RefreshEvidence(failedRefresh, router.Revision, CurrentAccount());
            }
        }
        catch (Exception)
        {
            if (!token.IsCancellationRequested)
            {
                Say(Tr("Automatic refresh failed. Try refreshing manually."), true);
            }
        }
        finally
        {
            refreshingFeeds = false;
        }
    }
}
