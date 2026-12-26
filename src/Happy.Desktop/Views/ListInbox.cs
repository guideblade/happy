using System.Windows;
using System.Windows.Threading;

namespace Happy.Desktop;

public partial class Shell
{
    readonly DispatcherTimer listClock = new() { Interval = TimeSpan.FromMinutes(10) };
    readonly CancellationTokenSource listStop = new();
    Dictionary<string, ListResult> inbox = [];
    readonly HashSet<string> checking = [];
    readonly Dictionary<string, DateTime> failed = [];
    bool scanning;

    void StartSubscriptions()
    {
        var feedClock = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        feedClock.Tick += (_, _) => RefreshDueFeeds();
        listClock.Tick += (_, _) => CheckDaily();
        listClock.Start();
        feedClock.Start();
        RefreshDueFeeds();
        CheckDaily();
        Closed += (_, _) =>
        {
            feedClock.Stop();
            listClock.Stop();
            listStop.Cancel();
        };
    }

    void SaveInbox()
    {
        inbox = inbox
            .Where(kv => policy.Lists.Any(s => s.Id == kv.Key && kv.Value.Matches(s)))
            .ToDictionary();
        try
        {
            ListInbox.Save(inbox);
        }
        catch
        {
            Say(Tr("The list check could not be remembered after closing Happy."), true);
        }
    }

    ListResult? Latest(DomainList list) =>
        inbox.TryGetValue(list.Id, out var r) && r.Matches(list) ? r : null;

    ListResult? Pending(DomainList list) => Latest(list) is { Changes: not null } r ? r : null;

    string ListStatus(DomainList list)
    {
        if (checking.Contains(list.Id))
            return Tr("Checking…");
        if (Pending(list) != null)
            return Tr("Review available");
        if (failed.ContainsKey(list.Id))
            return Tr("Check failed");
        if (list.Source == "")
            return Tr("Local snapshot");
        var when = Latest(list)?.Checked ?? list.Fetched;
        return (list.TrustUpdates ? Tr("Trusted") + " · " : "")
            + (
                !list.Enabled ? Tr("Checks paused")
                : list.Daily ? Tr("Daily")
                : Tr("Manual")
            )
            + " · "
            + when.ToLocalTime().ToString(Ru ? "d MMM, HH:mm" : "MMM d, HH:mm", DisplayCulture);
    }

    void UpdateBanner()
    {
        var items = policy.Lists.Where(l => l.Enabled && Pending(l) != null).ToArray();
        if (items.Length == 0)
        {
            if (ListBanner.Visibility == Visibility.Visible)
                Motion.Dismiss(ListBanner);
            return;
        }
        if (items.Length == 1)
            AppFonts.SetText(
                ListNotice,
                (ListName(items[0]), AppFonts.UserText),
                (Tr(" has an update. Review changes before applying."), AppFonts.Body)
            );
        else
            ListNotice.Text = Ru
                ? $"Списков с обновлениями для проверки: {items.Length}"
                : items.Length + " domain lists have updates to review.";
        Motion.Show(ListBanner);
    }

    void OpenInbox(object sender, RoutedEventArgs e)
    {
        var list = policy.Lists.FirstOrDefault(l => l.Enabled && Pending(l) != null);
        ShowPage(list?.IsBlocking == true ? BlockingTab : RulesTab);
        if (list != null)
            ReviewUpdate(list);
    }

    async void CheckDaily()
    {
        if (scanning || busy || exiting || OwnedWindows.Count > 0)
            return;
        scanning = true;
        try
        {
            foreach (var key in policy.Lists.Select(list => list.Id).ToArray())
            {
                if (listStop.IsCancellationRequested)
                    return;
                // Another group may have been switched off while a download was in progress.
                var list = policy.Lists.FirstOrDefault(item => item.Id == key);
                if (list == null)
                    continue;
                if (DateTime.UtcNow - failed.GetValueOrDefault(list.Id) < TimeSpan.FromHours(1))
                    continue;
                if (ListResult.Due(list, Latest(list), DateTime.UtcNow))
                    await CheckList(list, false);
            }
        }
        finally
        {
            scanning = false;
        }
    }

    async Task CheckList(DomainList list, bool manual)
    {
        if (list.Source == "" || !checking.Add(list.Id))
            return;
        RenderRules();
        bool review = false;
        try
        {
            var next = JsonSerializer.Deserialize<DomainList>(
                JsonSerializer.SerializeToUtf8Bytes(list)
            )!;
            await DomainSources.Fetch(next, listStop.Token);
            var currentList = policy.Lists.FirstOrDefault(l => l.Id == list.Id);
            if (
                listStop.IsCancellationRequested
                || currentList == null
                || currentList.Hash != list.Hash
                || currentList.Source != list.Source
                || (!manual && (!currentList.Enabled || !currentList.Daily))
            )
                return;
            failed.Remove(list.Id);
            var result = ListResult.Compare(list, next, DateTime.UtcNow);
            if (!manual && Latest(list)?.SkippedHash == next.Hash)
                result = result with { Changes = null, SkippedHash = next.Hash };
            if (result.CanAcceptAutomatically(currentList))
            {
                // Don't replace a policy while an editor or connection action is
                // using it. Leave a due check due so the timer can try again.
                if (busy || OwnedWindows.Count > 0)
                    return;
                await ChangeAsync(
                    q =>
                    {
                        int index = q.Lists.FindIndex(l => l.Id == list.Id);
                        q.Lists[index] = result.Approved(q.Lists[index]);
                    },
                    background: !manual
                );
                SaveInbox();
                return;
            }
            inbox[list.Id] = result;
            SaveInbox();
            if (manual && result.Changes == null)
                Say("", ListName(list), Tr(" is up to date."));
            review = manual && result.Changes != null;
        }
        catch (Exception ex)
        {
            if (listStop.IsCancellationRequested)
                return;
            failed[list.Id] = DateTime.UtcNow;
            Say(
                "",
                ListName(list),
                Tr(" could not refresh. Previous routes kept. ") + ListError(ex),
                true
            );
        }
        finally
        {
            checking.Remove(list.Id);
            if (!listStop.IsCancellationRequested)
                RenderRules();
        }
        if (
            review
            && IsActive
            && policy.Lists.FirstOrDefault(x => x.Id == list.Id) is DomainList current
        )
            ReviewUpdate(current);
    }
}
