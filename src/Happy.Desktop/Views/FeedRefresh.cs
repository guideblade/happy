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

    async void RefreshDueFeeds()
    {
        var token = listStop.Token;
        bool Busy() => busy || token.IsCancellationRequested || OwnedWindows.Count > 0;
        var router = Machine.State();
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
            var updates = new Dictionary<string, Subscription>();
            var failures = new List<(string Key, string Reason)>();
            var unreachable = new List<string>();
            foreach (var group in groups)
            {
                if (Busy() || policy != snapshot)
                    return;
                try
                {
                    var loaded = await Task.Run(
                        () => Subscription.Fetch(group.Key.Source, group.Key.Registered, token),
                        token
                    );
                    if (Busy() || policy != snapshot)
                        return;
                    foreach (var (key, old) in group)
                    {
                        var payload = snapshot.Profiles[key];
                        updates[key] = await Task.Run(
                            () => loaded.RefreshCatalog(old, payload),
                            token
                        );
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    // A background refresh cannot prompt for device registration or expose URLs.
                    var reason = ex switch
                    {
                        DeviceRequired => Tr("Refresh manually to approve device registration."),
                        ProviderNotice => Problem(ex.Message),
                        _ => Tr(
                            "Could not load subscription. Check the URL, provider and connection."
                        ),
                    };
                    failures.AddRange(group.Select(pair => (pair.Key, reason)));
                    if (ex is ProviderNotice { ConnectionFailed: true })
                        unreachable.AddRange(group.Select(pair => pair.Key));
                }
            }
            if (Busy() || policy != snapshot)
                return;
            if (updates.Count > 0)
                Change(
                    copy =>
                    {
                        foreach (var (key, update) in updates)
                            copy.Feeds[key] = update;
                    },
                    background: true
                );
            foreach (var key in updates.Keys)
            {
                nextAttempt.Remove(key);
                ClearRefreshFailure(key);
            }
            foreach (var key in unreachable)
                OfferRefreshRecovery(key, revision);
            foreach (var (key, _) in failures)
                nextAttempt[key] = DateTime.UtcNow.AddMinutes(30);
            if (failures.Count > 0)
            {
                Say(
                    Tr("Automatic refresh skipped for "),
                    RouteLabel(policy, failures[0].Key),
                    ". " + failures[0].Reason + Tr(" Previous servers kept."),
                    true
                );
                failedRefresh = failures[0].Key;
            }
            else if (failedRefresh != null && updates.ContainsKey(failedRefresh))
            {
                failedRefresh = null;
                Motion.Dismiss(MessageBoxBar);
            }
        }
        catch (Exception)
        {
            if (!token.IsCancellationRequested)
            {
                foreach (var key in policy.Feeds.Keys)
                    nextAttempt[key] = DateTime.UtcNow.AddMinutes(30);
                Say(Tr("Automatic refresh failed. Try refreshing manually."), true);
            }
        }
        finally
        {
            refreshingFeeds = false;
        }
    }
}
