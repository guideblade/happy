using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Happy.Desktop;

public partial class Shell
{
    TrafficMonitor? logMonitor;
    RouteSnapshot? logRoutes;
    Task<LogRecording>? pendingRecording;
    bool incompleteRecording;
    bool visibleGap;
    ObservedRevisions observedRevisions = new();
    readonly LogHistory logEntries = new();
    Func<DateTimeOffset> logClock = () => DateTimeOffset.UtcNow;
    DateTimeOffset? logAway;

    // Keep the user's start request across observer restarts and router changes.
    bool logRequested;
    bool logsPaused => logEntries.PausedAt.HasValue;
    bool LogVisible => LogsPage.IsVisible && WindowState != WindowState.Minimized;
    bool editingLogRule;
    TrafficEntry[] logSnapshot = [];
    (RouteSnapshot? Routes, bool Russian) logPresentation;
    (DateTimeOffset From, DateTimeOffset To)? displayedPeriod;
    readonly Dictionary<string, LogRow> logGroups = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<AppScope, StackPanel> logScopes = [];
    readonly HashSet<AppScope> foldedLogScopes = [];

    const int FirstLogPage = 12;

    readonly record struct LogProcess(int? Pid, DateTimeOffset? Started);

    readonly record struct LogBatch(
        TrafficEntry Latest,
        DateTimeOffset First,
        int Count,
        LogSeries Series
    )
    {
        public TrafficIdentity App => Latest.App;

        public static LogBatch From(LogSeries series) =>
            new(series.Latest, series.Events.Last!.Value.Entry.Seen, series.Events.Count, series);

        // Format only when the user actually opens the connection's route.
        public string? Times
        {
            get
            {
                if (Count == 1)
                    return null;
                const int limit = 12;
                var times = Series
                    .Events.Take(Count > limit ? limit - 1 : Count)
                    .Select(e => e.Entry.Seen.ToLocalTime().ToString("HH:mm:ss.fff"));
                if (Count > limit)
                    times = times.Append("…").Append(First.ToLocalTime().ToString("HH:mm:ss.fff"));
                return string.Join("\n", times);
            }
        }
    }

    static LogProcess ProcessOf(LogBatch entry) => new(entry.App.Pid, entry.App.Started);

    readonly record struct LogHeader(
        string Name,
        string Path,
        bool Open,
        TrafficIssue? Issue,
        bool Danger,
        bool Russian,
        RouteSnapshot? Routes
    );

    readonly record struct LogBadge(
        string Via,
        string Label,
        string Caption = "",
        string? Detail = null,
        bool Technical = false,
        (string Sid, RouteDecision Route)? AccountRule = null
    );

    sealed class LogRow(Button header, LogRow? parent, bool unidentified)
    {
        public Button Header => header;
        public LogRow? Parent => parent;
        public bool IsProcess => Parent != null;
        public bool Unidentified => unidentified;
        public int Depth { get; init; }
        public Border Frame => (Border)Panel.Children[0];
        public Grid Cells { get; } = Columns();
        public Grid Links { get; } = Columns();

        public static Grid Columns() =>
            new()
            {
                ColumnDefinitions =
                {
                    new() { Width = BorderMetrics.LogAppColumn },
                    new()
                    {
                        Width = BorderMetrics.LogRouteColumn,
                        MinWidth = BorderMetrics.LogRouteMinWidth,
                    },
                    new() { Width = BorderMetrics.LogTimeColumn },
                },
            };

        public Dictionary<LogProcess, LogRow> Processes { get; } = [];
        public Dictionary<LogSectionKey, LogSection> Sections { get; } = [];
        public StackPanel Panel { get; } = new() { Children = { new Border() } };
        public LogBatch[] Entries = [];
        public LogHeader? Displayed;
        public LogBadge[] Badges = [];
        public TextBlock? LastSeen;
        public StackPanel? Observed;
        public int VisibleDetails;

        // A collapsed row previews the page it will reveal on expansion.
        int Limit => VisibleDetails == 0 ? FirstLogPage : VisibleDetails;

        public int PageLimit(LogProcess key) =>
            IsProcess || Unidentified ? Limit
            : VisibleDetails != 0 && Processes.TryGetValue(key, out var child) ? child.Limit
            : FirstLogPage;

        public LogBatch[] Page()
        {
            if (Entries.Length <= FirstLogPage)
                return Entries;
            if (IsProcess || Unidentified)
                return Entries.Length <= Limit ? Entries : Entries[..Limit];

            // The app combines its process pages in connection order. Each PID
            // has its own limit, including the group with no recorded PID.
            var counts = new Dictionary<LogProcess, int>();
            return Entries
                .Where(entry =>
                {
                    var key = ProcessOf(entry);
                    int index = counts.GetValueOrDefault(key);
                    counts[key] = index + 1;
                    return index < PageLimit(key);
                })
                .ToArray();
        }
    }

    void UpdateLogSession()
    {
        if (updatingRouter)
            return;
        if (logRoutes == null && (LogVisible || recording.Mode == LogMode.Always))
        {
            logRoutes = plan.Routes;
            var now = logClock();
            var from = logEntries.Oldest(now) - LogHistory.Window;
            if (logEntries.ArchiveCutoff(now) is { } cutoff && from < cutoff)
                from = cutoff;
            // Queue the read before the first live append. The writer serializes
            // them so a live decision cannot enter the page a second time.
            pendingRecording = logArchive.ReadAsync(from, now);
        }
        PollLogs();
    }

    void RefreshLogRules()
    {
        if (logRoutes == null)
            return;
        EndLogRead();
        logRoutes = plan.Routes;
        logEntries.Review(logRoutes);
        displayedPeriod = null;
        UpdateLogSession();
    }

    void EndLogRead()
    {
        if (logMonitor == null)
            return;
        ReadLogBatch(logClock());
        logMonitor.Dispose();
        logMonitor = null;
    }

    void StopLogs()
    {
        EndLogRead();
        pendingRecording = null;
        incompleteRecording = false;
        logRoutes = null;
        logPresentation = default;
        logRequested = false;
        logAway = logEntries.PausedAt = null;
        logEntries.Clear();
        observedRevisions = new();
        visibleGap = false;
        displayedPeriod = null;
        logSnapshot = [];
        logSelection.Update(logSnapshot);
        LogPlot.Clear();
        logGroups.Clear();
        logScopes.Clear();
        LogRows.Children.Clear();
        LogSearch.Clear();
        LogScroll.ScrollToTop();
    }

    void PauseLogs(object sender, RoutedEventArgs e)
    {
        logEntries.PausedAt = logRequested && !logsPaused ? logClock() : null;
        logRequested = !logsPaused;
        UpdateLogSession();
    }

    void ClearLogs(object sender, RoutedEventArgs e)
    {
        var now = logClock();
        pendingRecording = null;
        incompleteRecording = false;
        ReadLogBatch(now);
        logEntries.Clear(now);
        observedRevisions = new();
        visibleGap = false;
        LogPlot.Clear();
        PollLogs();
    }

    void FilterLogs(object sender, RoutedEventArgs e)
    {
        if (LogRows == null)
            return;
        LogHint.Visibility = LogSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        LogScroll.ScrollToTop();
        RenderLogs();
    }

    void ReadLogBatch(DateTimeOffset now)
    {
        if (pendingRecording is { IsCompleted: true } pending)
        {
            pendingRecording = null;
            if (pending.IsCompletedSuccessfully)
            {
                var recording = pending.Result;
                incompleteRecording = recording.Incomplete;
                foreach (var time in recording.Landmarks)
                    logEntries.Applied(time);
                foreach (var update in recording.Updates)
                    logEntries.AppUpdated(update);
                logEntries.Update(now, recording.Entries);
                displayedPeriod = null;
                LogPlot.Restore(recording);
            }
            else
            {
                _ = pending.Exception;
                incompleteRecording = true;
            }
        }
        var batch = logMonitor?.Drain() ?? [];
        foreach (var entry in batch)
            if (observedRevisions.Observe(entry.Revision))
            {
                logEntries.Applied(entry.Seen);
                logArchive.Applied(entry.Seen);
            }
        if (
            displayedPeriod is { } range
            && batch.Any(e => e.Seen >= range.From && e.Seen <= range.To)
        )
            displayedPeriod = null;
        logArchive.Append(batch, policy.Names);
        logEntries.Update(now, batch);
        LogPlot.Record(now, logEntries.Oldest(now), logMonitor?.State == TrafficState.Live, batch);
    }

    void PollLogs()
    {
        var now = logClock();
        CleanupRecordings(now);
        if (logRoutes == null || updatingRouter)
            return;
        // Opening history in manual mode never starts collection. An explicit
        // pause survives navigation and changes to either recording setting.
        if (
            !logsPaused
            && (
                recording.Mode == LogMode.Always || (LogVisible && recording.Mode == LogMode.OnOpen)
            )
        )
            logRequested = true;
        int delay = recording.EffectiveDelay;
        if (LogVisible || !logRequested || delay == RecordingSettings.Never)
            logAway = null;
        else
        {
            logAway ??= now;
            if (now - logAway.Value >= TimeSpan.FromMinutes(delay))
                logRequested = false;
        }
        if (logRequested)
            logMonitor ??= new TrafficMonitor(logRoutes);
        else
            EndLogRead();

        ReadLogBatch(now);
        if (LogVisible)
            DisplayLogTime(now);
        else if (
            logSnapshot.Length != 0
            && logSnapshot[^1].Seen <= logEntries.Oldest(now) - LogHistory.Window
        )
        {
            // Drop hidden controls that still reference expired history.
            displayedPeriod = null;
            logSnapshot = [];
            logSelection.Update(logSnapshot);
            logGroups.Clear();
            logScopes.Clear();
            LogRows.Children.Clear();
        }
    }

    // The stream normally supplies the transition, even for a remote Apply.
    // A locally confirmed commit can precede the first observed connection.
    void LogRulesApplied(string previous, string target, DateTimeOffset started)
    {
        if (logMonitor == null || previous == target || previous.Length == 0)
            return;
        var now = logClock();
        ReadLogBatch(now);
        if (!observedRevisions.Commit(previous, target))
            return;
        // The new router may report traffic before the UI receives its reply.
        var at = logEntries
            .At(now)
            .Where(e => e.Seen >= started && e.Revision == target)
            .Select(e => e.Seen)
            .DefaultIfEmpty(now)
            .Min();
        logEntries.Applied(at);
        logArchive.Applied(at);
        if (LogVisible)
            DisplayLogTime(now);
    }

    void SelectLogTime(DateTimeOffset? time, DateTimeOffset? second = null)
    {
        var now = logClock();
        logEntries.Select(time, now, second);
        DisplayLogTime(now);
    }

    void FollowLogs(object sender, RoutedEventArgs e) => LogPlot.Follow();

    void DisplayLogTime(DateTimeOffset now)
    {
        var latest = logEntries.PausedAt ?? now;
        var period = logEntries.Period;
        var at = period?.To ?? logEntries.Marker ?? latest;
        // A pinned period can contain hours of decisions. Only rebuild it
        // for an endpoint change, a late arrival, a restore or a new policy.
        bool unchanged = period != null && displayedPeriod == period;
        var snapshot = unchanged ? logSnapshot : logEntries.At(at, logRoutes, period?.From);
        displayedPeriod = period;
        if (
            logPresentation != (logRoutes, Ru)
            || (!unchanged && !logSnapshot.AsSpan().SequenceEqual(snapshot))
        )
        {
            logSnapshot = snapshot;
            visibleGap = snapshot.Any(entry => entry.Missed != 0);
            RenderLogs();
        }
        else
            ShowLogState();
        int count = logSelection.AppCount;
        string LocalTime(DateTimeOffset time)
        {
            var local = time.ToLocalTime();
            return local.ToString(
                local.Date == now.ToLocalTime().Date ? "HH:mm" : "d MMM HH:mm",
                DisplayCulture
            );
        }
        LogAt.Text = period != null ? (Ru ? "В период с " : "From ") : (Ru ? "В " : "At ");
        LogTime.Text = LocalTime(period?.From ?? at);
        LogTo.Text =
            period == null ? ""
            : Ru ? " по "
            : " to ";
        LogEndTime.Text = period == null ? "" : LocalTime(at);
        if (snapshot.Length == 0 && !LogPlot.RecordedAt(at, period?.From))
        {
            LogVerb.Text = Ru ? " запись не велась" : " there was no recording";
            LogCount.Text = LogUnit.Text = "";
        }
        else
        {
            LogVerb.Text =
                Ru ? " было "
                : count == 1 ? " there was "
                : " there were ";
            LogCount.Text = count.ToString("N0", DisplayCulture);
            LogUnit.Text = LogAppUnit(count);
        }
        AutomationProperties.SetItemStatus(LogPlot, LogCaption.Text);
        LogPlot.Display(logEntries, now, latest);
    }

    void UpdateLogCaption()
    {
        LogLatest.IsEnabled = !LogPlot.Following;
        LogScale.Text = LogPlot.Minutes + (Ru ? " мин" : " min");
        if (LogPlot.Minutes < 15)
            LogScale.Text =
                $"{LogPlot.Start.ToLocalTime():HH:mm} – {LogPlot.End.ToLocalTime():HH:mm}   ·   "
                + LogScale.Text;
    }

    bool updatingRouter;

    async void UpdateRouter(object sender, RoutedEventArgs e)
    {
        if (
            busy
            || updatingRouter
            || (logMonitor?.State != TrafficState.UpdateRequired && !Machine.RouterUpdateAvailable)
        )
            return;
        var service = Machine.RefreshStatus();
        if (service.Mode != "ON" || service.State is not ("READY" or "DIRECT"))
            return;
        if (!ConfirmRouterUpdate() || busy || exiting)
            return;
        var now = Machine.RefreshStatus();
        if ((now with { Sequence = service.Sequence }) != service)
        {
            Refresh();
            return;
        }
        updatingRouter = true;
        EndLogRead();
        try
        {
            ShowLogState();
            await Run("router-update");
        }
        finally
        {
            updatingRouter = false;
            Refresh();
            UpdateLogSession();
        }
    }

    bool ConfirmRouterUpdate() =>
        Ask(
            Tr(
                "Happy will restart the router for all Windows accounts. Connections may briefly drop. Lockdown stays on. Saved changes will stay pending."
            ),
            Tr("Update router")
        );

    void ShowLogState()
    {
        var state = logMonitor?.State;
        if (updatingRouter)
            state = TrafficState.Connecting;
        bool available = !updatingRouter && routerStatus.UpdateAvailable;
        LogUpgradeTitle.Text =
            !available ? Tr("Update the router to view logs")
            : routerStatus.ScopedReady ? Tr("Router update available")
            : Tr("Update the router for app and account rules");
        LogUpgrade.Visibility =
            state == TrafficState.UpdateRequired || available
                ? Visibility.Visible
                : Visibility.Collapsed;
        LogScroll.Visibility =
            logEntries.Count == 0
            && state is TrafficState.UpdateRequired or TrafficState.TrialUpdate
                ? Visibility.Collapsed
                : Visibility.Visible;
        LogState.Text = updatingRouter
            ? Tr("Updating router…")
            : state switch
            {
                TrafficState.UpdateRequired or TrafficState.TrialUpdate => Tr("Update required"),
                TrafficState.Live => Tr("Recording"),
                TrafficState.Connecting => Tr("Connecting…"),
                TrafficState.Unavailable => Tr("Unavailable"),
                TrafficState.Offline => Tr("Disconnected"),
                _ => logsPaused ? Tr("Paused") : Tr("Recording stopped"),
            };
        LogState.Foreground = Paint(state == TrafficState.Live ? "AccentText" : "Muted");
        LogNotice.Text = state switch
        {
            TrafficState.Offline => Tr("Connect Happy to see new route selections."),
            TrafficState.Unavailable => Tr(
                "Logs are temporarily unavailable. Happy will retry automatically."
            ),
            TrafficState.TrialUpdate => Tr(
                "To update the router, first choose Stay connected in Connection to keep your test settings."
            ),
            _ => "",
        };
        LogPause.Content =
            logsPaused ? Tr("Resume")
            : logRequested ? Tr("Pause")
            : Tr("Start recording");
        LogPause.IsEnabled = !updatingRouter;
        if (logArchive.Failed && LogNotice.Text.Length == 0)
            LogNotice.Text = Tr(
                "Some recordings couldn’t be saved or cleaned up. Check the folder in Settings."
            );
        if (incompleteRecording && LogNotice.Text.Length == 0)
            LogNotice.Text = Tr("Some saved recordings couldn’t be loaded.");
        if (visibleGap && LogNotice.Text.Length == 0)
            LogNotice.Text = Tr("Some connections in this period were not recorded.");
        LogClear.IsEnabled =
            logEntries.Count != 0
            || logEntries.Landmarks.Count != 0
            || logEntries.Updates.Count != 0;
        LogChart.Visibility =
            LogClear.IsEnabled
            || logEntries.Marker != null
            || state == TrafficState.Live
            || logsPaused
                ? Visibility.Visible
                : Visibility.Collapsed;
        LogEmpty.Text =
            LogRows.Children.Count != 0 ? ""
            : logSnapshot.Length != 0 ? Tr("No matching connections")
            : pendingRecording != null ? Tr("Loading saved recordings…")
            : logEntries.Marker is { } marker
                ? (
                    LogPlot.RecordedAt(logEntries.Period?.To ?? marker, logEntries.Period?.From)
                        ? Tr("No connections at this time")
                        : Tr("No recording at this time")
                )
            : logsPaused ? Tr("Paused")
            : state == TrafficState.Live ? Tr("Waiting for new connections…")
            : LogState.Text;
    }

    string LogRoute(string via, bool fallback, string? recordedName = null)
    {
        var name =
            !string.IsNullOrWhiteSpace(recordedName) ? recordedName
            : via is "Direct" or "Block" || policy.Names.ContainsKey(via) ? RouteLabel(policy, via)
            : Tr("Unknown profile") + " " + via[..Math.Min(8, via.Length)];
        return fallback ? $"{Tr("Default")} ({name})" : name;
    }

    string Observed(TrafficEntry entry) =>
        LogRoute(entry.Via, entry.Fallback, entry.RecordedRouteName);

    string Expected(TrafficEntry entry) =>
        entry.Expected is { } route
            ? LogRoute(route.Via, route.Match == null && !entry.Protected && !entry.Paused)
            : Tr("Unknown");

    static bool RoutesDiffer(TrafficEntry e) =>
        e.Issue != TrafficIssue.SettingsChanged && e.Expected is { } saved && saved.Via != e.Via;

    static string LogIssue(TrafficIssue issue) =>
        issue switch
        {
            TrafficIssue.Mismatch => Tr("Routes differ"),
            TrafficIssue.Unidentified => Tr("Unidentified connections"),
            TrafficIssue.DifferentPath => Tr("Same file name, different path"),
            TrafficIssue.ParentRule => Tr("Parent has its own rule"),
            TrafficIssue.RouterIdentity => Tr("Router identified another process"),
            TrafficIssue.MissingIdentity => Tr("Router did not identify the process"),
            _ => "",
        };

    // The snapshot uses the saved list name to open the right editor. Only
    // localize its presentation, just as we do in Routing rules.
    string? LogListName(string? source) =>
        source == null ? null
        : policy.Lists.FirstOrDefault(list => list.Name == source) is { } list ? ListName(list)
        : source;

    bool LogMatches(TrafficEntry e, string query)
    {
        if (query.Length == 0)
            return true;
        var a = e.App;
        return string.Join(
                " ",
                a.Path,
                a.Name,
                ScopeLabel(AppScope.For(a.Path)),
                LogAccount(a.UserSid),
                a.Pid,
                a.Pid == null && a.Path.Length > 0 ? Tr("No PID recorded") : "",
                a.ParentPath,
                a.ParentPid,
                e.EnginePath,
                e.RelatedPath,
                e.Network,
                e.Destination,
                Observed(e),
                a.Path.Length == 0 ? "" : AppRoute(a.Path),
                a.UserSid == null ? "" : AppRoute(a.Path, a.UserSid),
                Expected(e),
                LogIssue(e.Issue),
                e.Expected?.Match?.Match,
                LogListName(e.Expected?.Source)
            )
            .Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    void RenderLogs(LogRow? toggled = null)
    {
        bool translate = logPresentation.Russian != Ru;
        logPresentation = (logRoutes, Ru);
        logSelection.Update(logSnapshot);
        string query = LogSearch.Text.Trim();
        var groups = logSelection
            .Pages(this, query)
            .ToLookup(batch => batch.App.Path, StringComparer.OrdinalIgnoreCase);
        bool changed = SyncLogRows(LogRows, logGroups, groups, ToggleLogRow, null, toggled);
        if (changed || translate)
            ArrangeLogScopes();
        ShowLogState();
    }

    StackPanel LogScopePanel(AppScope scope)
    {
        if (!logScopes.TryGetValue(scope, out var panel))
            logScopes.Add(scope, panel = new StackPanel());
        return panel;
    }

    void ToggleLogScope(AppScope scope)
    {
        if (!foldedLogScopes.Add(scope))
            foldedLogScopes.Remove(scope);
        ArrangeLogScopes();
    }

    // Keep headings and apps attached during live updates, even while folded.
    // The unidentified bucket belongs to Unknown but isn't a distinct app.
    void ArrangeLogScopes()
    {
        int unknownRows = logScopes.GetValueOrDefault(AppScope.Unknown)?.Children.Count ?? 0;
        int unknownApps = unknownRows - (logGroups.ContainsKey("") ? 1 : 0);
        if (unknownRows > 0)
            LogScopePanel(AppScope.Global);
        int index = 0;
        foreach (var scope in AppScope.Options)
        {
            if (!logScopes.TryGetValue(scope, out var panel))
                continue;
            var header = panel.Parent == LogRows ? (ScopeHeader)LogRows.Children[index] : null;
            if (panel.Children.Count == 0 && !(scope == AppScope.Global && unknownRows > 0))
            {
                if (header != null)
                    LogRows.Children.RemoveRange(index, 2);
                logScopes.Remove(scope);
                continue;
            }
            int count =
                scope == AppScope.Unknown
                    ? unknownApps
                    : panel.Children.Count + (scope == AppScope.Global ? unknownApps : 0);
            bool open = !foldedLogScopes.Contains(scope);
            bool hidden = scope == AppScope.Unknown && foldedLogScopes.Contains(AppScope.Global);
            if (header == null || header.Russian != Ru)
            {
                if (header != null)
                    LogRows.Children.RemoveAt(index);
                header = ScopeHeading(
                    scope,
                    index == 0,
                    count,
                    true,
                    () => ToggleLogScope(scope),
                    open
                );
                LogRows.Children.Insert(index, header);
                if (panel.Parent == null)
                    LogRows.Children.Insert(index + 1, panel);
            }
            else
                header.Update(index == 0, count);
            header.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
            panel.Visibility = hidden || !open ? Visibility.Collapsed : Visibility.Visible;
            index += 2;
        }
    }

    // Leave surviving rows in place, including their focus and disclosure state.
    bool SyncLogRows<TKey>(
        StackPanel panel,
        Dictionary<TKey, LogRow> rows,
        ILookup<TKey, LogBatch> groups,
        Action<TKey> toggle,
        LogRow? parent,
        LogRow? toggled
    )
        where TKey : notnull
    {
        bool changed = false;
        foreach (var key in rows.Keys.Where(key => !groups.Contains(key)).ToArray())
        {
            var old = rows[key].Panel;
            ((StackPanel)old.Parent).Children.Remove(old);
            rows.Remove(key);
            changed = true;
        }
        bool hasUnidentified = rows.Values.Any(row => row.Unidentified);
        foreach (var group in groups)
        {
            if (!rows.TryGetValue(group.Key, out var row))
            {
                var button = new Button
                {
                    Style = Theme("BareButton"),
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Padding = new Thickness(),
                    ClickMode = ClickMode.Press,
                };
                var key = group.Key;
                button.Click += (_, _) => toggle(key);
                var app = group.First().App;
                bool process = parent != null;
                bool unidentified = process ? app.Pid == null : app.Path.Length == 0;
                var scope = process ? null : AppScope.For(app.Path);
                row = new LogRow(button, parent, unidentified)
                {
                    Depth = (parent?.Depth ?? BorderMetrics.ScopeDepth(scope!)) + 1,
                };
                row.Frame.BorderBrush = Paint("Line");
                // The disclosure button spans the row underneath the clickable
                // route. Keep the button in place on each poll to retain focus.
                button.Content = row.Cells;
                row.Frame.Child = new Grid { Children = { button, row.Links } };
                button.Padding = row.Links.Margin = new Thickness(
                    BorderMetrics.TableInset,
                    process ? 8 : 11,
                    BorderMetrics.TableInset,
                    process ? 9 : 11
                );
                row.Cells.MinHeight = process ? 30 : 34;
                rows.Add(key, row);
                // Keep the single unassigned bucket last even as new apps and
                // PIDs arrive. Never move the rows the user is inspecting.
                var target = scope == null ? panel : LogScopePanel(scope);
                bool beforeLast = hasUnidentified && (process || scope == AppScope.Unknown);
                target.Children.Insert(target.Children.Count - (beforeLast ? 1 : 0), row.Panel);
                changed = true;
                hasUnidentified |= unidentified;
                row.Frame.BorderThickness = BorderMetrics.Top;
                Hover.SetKind(row.Frame, HoverKind.Row);
            }
            if (
                row != toggled
                && row != toggled?.Parent
                && row.Displayed?.Routes == logRoutes
                && row.Displayed?.Russian == Ru
                && row.Entries.SequenceEqual(group)
            )
                continue;
            row.Entries = group.ToArray();
            DrawLogRow(row, toggled);
        }
        return changed;
    }

    void ToggleLogRow(string path) => ToggleLogGroup(logGroups[path]);

    void ToggleLogProcess(string path, int? pid, DateTimeOffset? started = null)
    {
        var app = logGroups[path];
        var key = new LogProcess(
            pid,
            started ?? app.Entries.First(e => e.App.Pid == pid).App.Started
        );
        ToggleLogGroup(app.Processes[key]);
    }

    void ToggleLogGroup(LogRow row) => SetLogPage(row, row.VisibleDetails == 0 ? FirstLogPage : 0);

    void SetLogPage(LogRow row, int size)
    {
        row.VisibleDetails = size;
        RenderLogs(row);
    }

    TextBlock LogText(
        string text,
        string color = "Ink",
        bool wrap = false,
        bool showFullText = true
    )
    {
        var label = new TextBlock
        {
            FontFamily = AppFonts.UserText,
            Foreground = Paint(color),
            FontSize = color == "Ink" ? 13 : 12,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 1, 10, 1),
        };
        CountryFlags.SetText(label, text);
        if (!wrap && showFullText)
            TooltipWhenTrimmed(label);
        return label;
    }

    static string RouteSummary(string[] names) =>
        names.Length <= 2 ? string.Join(" + ", names) : $"{names[0]} +{names.Length - 1}";

    void DrawLogHeader(LogRow row, LogBatch[] page)
    {
        bool open = row.VisibleDetails != 0;
        var entries = page.Select(batch => batch.Latest).ToArray();
        var latest = entries[0];
        // A previous configuration is context for that connection only.
        // It must not label the whole group or hide a more recent issue.
        var issue = entries.FirstOrDefault(RoutesDiffer)
            ?? entries.FirstOrDefault(e =>
                e.Issue is not (TrafficIssue.None or TrafficIssue.SettingsChanged)
            );
        var app = latest.App;
        string name = row.Unidentified
            ? row.IsProcess
                ? Tr("No PID recorded")
                : Tr("Unidentified connections")
            : row.IsProcess
                ? Tr("Process ") + app.Pid
                : (entries.FirstOrDefault(e => e.App.Pid != null)?.App ?? app).Name;
        // A process shows its recorded routes. Only the app owns a rule.
        bool canLink = !row.IsProcess && app.Path.Length != 0;
        var saved = canLink ? logRoutes?.App(app.Path) : null;
        canLink &=
            saved != null
            || (
                Path.IsPathFullyQualified(app.Path)
                && !app.Path.StartsWith('\\')
                && app.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            );
        LogBadge[] badges = canLink
            ? AppExceptions(entries, saved).ToArray()
            : [RecordedBadge(entries)];
        var header = new LogHeader(
            name,
            app.Path,
            open,
            issue?.Issue,
            issue != null && RoutesDiffer(issue),
            Ru,
            logRoutes
        );
        string time = latest.Seen.ToLocalTime().ToString("HH:mm:ss");
        // A different set of decisions often produces the same header. Retain
        // its controls, link target, keyboard focus and shared column layout.
        if (header == row.Displayed)
        {
            if (row.LastSeen!.Text != time)
            {
                CountryFlags.SetText(row.LastSeen, time);
                row.LastSeen.ToolTip = time;
            }
            if (!row.Badges.AsSpan().SequenceEqual(badges))
                UpdateLogBadges(row, badges, canLink);
            return;
        }
        row.Displayed = header;
        var arrow = Glyph(ClosedSymbol, BorderMetrics.DisclosureSize, Paint("Muted"));
        arrow.Margin = BorderMetrics.DisclosureMargin(open);
        arrow.RenderTransformOrigin = new Point(.5, .5);
        arrow.RenderTransform = new RotateTransform(open ? 90 : 0);
        var identity = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
        identity.Margin = new Thickness(BorderMetrics.NestedOffset(row.Depth), 0, 0, 0);
        identity.Children.Add(arrow);
        var title = new StackPanel();
        var caption = LogText(name);
        caption.FontWeight = FontWeights.SemiBold;
        title.Children.Add(caption);
        if (row.Unidentified)
        {
            var clock = Glyph(TimeSymbol, 15, Paint("Muted"));
            clock.Margin = new Thickness(0, 0, 10, 0);
            identity.Children.Add(clock);
            caption.Foreground = Paint("Muted");
            title.Children.Add(
                LogText(
                    row.IsProcess
                        ? Tr("Only the app path was recorded")
                        : Tr("No app or process ID was recorded"),
                    "Muted"
                )
            );
        }
        else if (row.IsProcess && app.Started is { } started)
            title.Children.Add(
                LogText(
                    Tr("Started ") + started.ToLocalTime().ToString("g", DisplayCulture),
                    "Muted"
                )
            );
        else if (!row.IsProcess)
        {
            var file = LogText(Path.GetFileName(app.Path), "Muted");
            file.FontFamily = AppFonts.Technical;
            title.Children.Add(file);
        }
        identity.Children.Add(title);
        var observed = row.Observed = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (canLink)
            observed.Children.Add(LogRouteLine(Tr("App route"), RuleBadgeLink(latest, saved)));
        row.Badges = [];
        UpdateLogBadges(row, badges, canLink);
        if (issue != null && issue.Issue != TrafficIssue.Unidentified)
        {
            var note = LogText(LogIssue(issue.Issue), RoutesDiffer(issue) ? "DangerText" : "Muted");
            note.IsHitTestVisible = !canLink;
            observed.Children.Add(note);
        }
        var seen = row.LastSeen = LogText(time, "Muted");
        seen.FontFamily = AppFonts.Technical;
        seen.HorizontalAlignment = HorizontalAlignment.Right;
        seen.Margin = new Thickness();
        var cells = row.Cells.Children;
        cells.Clear();
        cells.Add(identity);
        Grid.SetColumn(observed, 1);
        observed.Margin = new Thickness(0, 0, 10, 0);
        row.Links.Children.Clear();
        (canLink ? row.Links.Children : cells).Add(observed);
        Grid.SetColumn(seen, 2);
        cells.Add(seen);
        AutomationProperties.SetName(row.Header, (open ? Tr("Collapse ") : Tr("Expand ")) + name);
        row.Frame.Background = open ? Paint("SelectedRow") : Brushes.Transparent;
    }

    void DrawLogRow(LogRow row, LogRow? toggled)
    {
        var page = row.Page();
        DrawLogHeader(row, page);
        bool open = row.VisibleDetails != 0;
        if (!row.IsProcess && !row.Unidentified && open)
        {
            var processes = row.Entries.ToLookup(ProcessOf);
            SyncLogRows(
                row.Panel,
                row.Processes,
                processes,
                key => ToggleLogGroup(row.Processes[key]),
                row,
                toggled
            );
            return;
        }
        row.Processes.Clear();
        if (!open)
        {
            row.Sections.Clear();
            if (row.Panel.Children.Count > 1)
                row.Panel.Children.RemoveRange(1, row.Panel.Children.Count - 1);
            return;
        }

        DrawLogSections(row, page);
        if (page.Length == row.Entries.Length)
            return;
        var more = new Button
        {
            Style = Theme("BareButton"),
            Padding = new Thickness(
                BorderMetrics.InlineInset(row.Depth + 1),
                10,
                BorderMetrics.TableInset,
                10
            ),
            Content = Tr("Show older connections"),
        };
        more.Click += (_, _) => SetLogPage(row, row.VisibleDetails + 24);
        var moreRow = new Border
        {
            BorderThickness = BorderMetrics.Top,
            BorderBrush = Paint("Line"),
            Child = more,
        };
        Hover.SetKind(moreRow, HoverKind.Row);
        row.Panel.Children.Add(moreRow);
    }

    string AppRoute(string path, string? userSid = null) =>
        logRoutes?.App(path, userSid) is { } rule
            ? LogRoute(rule.Via, false)
            : LogRoute(policy.DefaultFor(userSid), true);

    LogBadge RecordedBadge(TrafficEntry[] entries)
    {
        var names = entries
            .Select(RecordedRoute)
            .Distinct()
            .OrderBy(key => key.Order)
            .Select(SectionLabel)
            .ToArray();
        return new(names.Length == 1 ? entries[0].Via : "", RouteSummary(names));
    }

    // An inherited route already has a link on the global line. A personal
    // default only applies when no explicit app rule wins for this owner.
    internal static RouteDecision? LogAccountOverride(
        Policy policy,
        RouteSnapshot? routes,
        string path,
        string sid
    )
    {
        if (routes?.App(path, sid) is { } app)
            return app.Match?.UserSid == sid ? app : null;
        return policy.UserDefaults.ContainsKey(sid) ? routes?.DefaultFor(sid) : null;
    }

    IEnumerable<LogBadge> AppExceptions(TrafficEntry[] entries, RouteDecision? saved)
    {
        // A shared installation can have multiple active account overrides.
        // Keep the global link first, then one stable link per observed SID.
        var personal = new Dictionary<string, RouteDecision?>();
        foreach (var entry in entries)
        {
            if (entry.App.UserSid is not { } sid || personal.ContainsKey(sid))
                continue;
            personal.Add(sid, LogAccountOverride(policy, logRoutes, entry.App.Path, sid));
        }
        foreach (var (sid, decision) in personal.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (decision == null)
                continue;
            yield return new(
                decision.Via,
                LogRoute(decision.Via, decision.Match == null),
                ScopeLabel(RuleScopeFor(sid)),
                AccountRule: (sid, decision)
            );
        }

        bool IsException(TrafficEntry entry)
        {
            var effective = entry.App.UserSid is { } sid ? personal[sid] ?? saved : saved;
            return entry.Via != (effective?.Via ?? policy.DefaultRoute)
                || entry.Fallback != (effective?.Match == null)
                || (
                    entry.RecordedRouteName != null
                    && entry.RecordedRouteName != policy.Names.GetValueOrDefault(entry.Via)
                );
        }
        var exceptions = entries
            .Where(IsException)
            .GroupBy(RecordedRoute)
            .OrderBy(g => g.Key.Order)
            .ToArray();

        foreach (var group in exceptions)
        {
            var rules = group.Select(DestinationOverride).Distinct().ToArray();
            // Only name a cause when it explains every connection on this line.
            if (rules.Contains(null))
            {
                yield return new(group.Key.Via!, SectionLabel(group.Key), Tr("Recorded"));
                continue;
            }
            var rule = rules[0]!;
            bool single = rules.Length == 1 && exceptions.Length == 1;
            string label = single
                ? rule.Type switch
                {
                    "Domain" => Tr("By domain"),
                    "Exact host" => Tr("By host"),
                    _ => Tr("By IP"),
                }
                : Tr("Exceptions");
            yield return new(
                group.Key.Via!,
                SectionLabel(group.Key),
                label,
                single ? rule.Match : RuleCountText(rules.Length),
                single
            );
        }
    }

    void UpdateLogBadges(LogRow row, LogBadge[] badges, bool canLink)
    {
        var children = row.Observed!.Children;
        int offset = canLink ? 1 : 0;
        var old = row.Badges;
        row.Badges = badges;
        // Preserve the app rule button at the top and any issue note at the end.
        static string Caption(LogBadge[] items, int i) =>
            i > 0
            && items[i].AccountRule == null
            && items[i - 1].AccountRule == null
            && items[i - 1].Caption == items[i].Caption
                ? ""
                : items[i].Caption;
        if (old.Length > badges.Length)
            children.RemoveRange(offset + badges.Length, old.Length - badges.Length);
        for (int i = 0; i < badges.Length; i++)
        {
            var item = badges[i];
            if (i < old.Length)
            {
                if (old[i] == item && Caption(old, i) == Caption(badges, i))
                    continue;
                children.RemoveAt(offset + i);
            }
            FrameworkElement badge = item.AccountRule is { } account
                ? RuleBadgeLink(row.Entries[0].Latest, account.Route, account.Sid)
                : ObservedBadge(item.Via, item.Label);
            if (!canLink)
            {
                children.Insert(i, badge);
                continue;
            }
            badge.IsHitTestVisible = item.AccountRule != null;
            FrameworkElement detail = badge;
            if (item.Detail != null)
            {
                var match = LogText(item.Detail, "Muted");
                if (item.Technical)
                    match.FontFamily = AppFonts.Technical;
                match.VerticalAlignment = VerticalAlignment.Center;
                match.Margin = new Thickness(BorderMetrics.RelatedGap, 0, 0, 0);
                detail = new DockPanel { Children = { badge, match } };
            }
            var line = LogRouteLine(Caption(badges, i), detail, item.AccountRule != null);
            line.Margin = new Thickness(0, BorderMetrics.RelatedGap, 0, 0);
            children.Insert(offset + i, line);
        }
    }

    // A current rule cannot explain an older decision or a fallback just
    // because the destination or the route name happens to agree.
    static Rule? DestinationOverride(TrafficEntry entry) =>
        entry.Issue == TrafficIssue.None
        && !entry.Paused
        && !entry.Protected
        && !entry.Fallback
        && entry.Expected?.Match is { Type: "Domain" or "Exact host" or "IP / CIDR" } rule
        && entry.Via == rule.Via
            ? rule
            : null;

    // SharedSizeGroup remeasures every app each time an exception appears or
    // disappears. The set of captions is fixed per language. Measure it once
    // with the same typography as the rows and let WPF scale the DIPs.
    (bool Russian, GridLength Width)? logCaptionWidth;

    GridLength LogRouteCaption()
    {
        if (logCaptionWidth is { } cached && cached.Russian == Ru)
            return cached.Width;
        var sample = new TextBlock { Style = Theme("Meta"), FontFamily = AppFonts.Body };
        var available = new Size(double.PositiveInfinity, double.PositiveInfinity);
        double width = 0;
        foreach (
            string caption in new[]
            {
                "App route",
                "Recorded",
                "By domain",
                "By host",
                "By IP",
                "Exceptions",
            }
        )
        {
            sample.Text = Tr(caption);
            sample.Measure(available);
            width = Math.Max(width, sample.DesiredSize.Width);
        }
        var column = new GridLength(Math.Ceiling(width) + BorderMetrics.RelatedGap);
        logCaptionWidth = (Ru, column);
        return column;
    }

    Grid LogRouteLine(string label, FrameworkElement value, bool account = false)
    {
        var caption = new TextBlock
        {
            Style = Theme("Meta"),
            Text = label,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, BorderMetrics.RelatedGap, 0),
            IsHitTestVisible = account,
        };
        if (account)
        {
            caption.FontFamily = AppFonts.UserText;
            caption.TextWrapping = TextWrapping.NoWrap;
            caption.TextTrimming = TextTrimming.CharacterEllipsis;
            TooltipWhenTrimmed(caption);
        }
        Grid.SetColumn(value, 1);
        return new Grid
        {
            ColumnDefinitions =
            {
                new() { Width = LogRouteCaption() },
                new(),
            },
            Children = { caption, value },
        };
    }

    Border ObservedBadge(string via, string label)
    {
        var badge = RouteBadge(via, label);
        badge.MaxWidth = double.PositiveInfinity;
        TooltipWhenTrimmed((TextBlock)badge.Child);
        return badge;
    }

    Button RuleBadgeLink(TrafficEntry entry, RouteDecision? saved, string? userSid = null)
    {
        // Edit an existing disabled app rule rather than duplicating its path.
        var rule = saved?.Match
            ?? policy
                .Rules.Where(r =>
                    r.Type == "App" && r.UserSid == userSid && r.Fits(entry.App.Path, "", userSid)
                )
                .OrderByDescending(r => r.Rank)
                .FirstOrDefault();
        var source = saved?.Source;
        // Pausing a VPN can change the decision without changing the rule.
        var via = saved?.Match?.Via ?? saved?.Via ?? policy.DefaultFor(userSid);
        var label = LogRoute(via, saved?.Match == null);
        string hint =
            source != null ? Tr("Manage list") + " · " + LogListName(source)
            : rule != null ? Tr("Edit rule") + " · " + rule.Match
            : Tr("Add a rule for this app. The default stays unchanged.") + "\n" + entry.App.Path;
        if ((rule?.UserSid ?? userSid) is { } sid)
            hint += " · " + ScopeLabel(RuleScopeFor(sid));
        var badge = RouteBadge(via, label);
        badge.MaxWidth = double.PositiveInfinity;
        var button = new Button
        {
            Style = Theme("BareButton"),
            MinHeight = 0,
            Padding = new Thickness(),
            HorizontalAlignment = HorizontalAlignment.Left,
            Cursor = System.Windows.Input.Cursors.Hand,
            Content = badge,
            ToolTip = hint + "\n" + label,
        };
        AutomationProperties.SetName(button, label + " · " + hint);
        button.Click += (_, _) => OpenLogRule(entry, rule, source, userSid);
        return button;
    }

    WrapPanel? ConnectionRule(TrafficEntry entry)
    {
        // The group heading owns the recorded route. A rule saved later can
        // have the same route without having caused the original decision.
        if (entry.Expected?.Match is not { Type: not "App" } destination)
            return null;

        string? source = LogListName(entry.Expected.Source);
        var text = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Style = Theme("Meta"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, BorderMetrics.RelatedGap, 0),
        };
        AppFonts.SetText(
            text,
            (DestinationOverride(entry) == null ? Tr("Current rule") + " · " : "", AppFonts.Body),
            (Tr(destination.Type) + " · ", AppFonts.Body),
            (destination.Match, AppFonts.Technical),
            (source == null ? "" : " · " + source, AppFonts.UserText),
            (" →", AppFonts.Body)
        );
        return new WrapPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 2, 0, 2),
            Children = { text, RuleBadgeLink(entry, entry.Expected) },
        };
    }

    void OpenLogRule(TrafficEntry entry, Rule? rule, string? source, string? userSid)
    {
        if (busy || editingLogRule)
            return;
        editingLogRule = true;
        double offset = LogScroll.VerticalOffset;
        try
        {
            ShowPage(RulesTab);
            if (source != null)
            {
                var contributions = plan.Contributions;
                var owner = policy.Lists.First(l =>
                    l.Name == source && contributions[l.Id].Contains(rule!)
                );
                ManageList(owner);
            }
            else if (rule != null)
            {
                var existing = policy.Rules.First(r => r.Clean() == rule.Clean());
                RuleForm(existing, false);
            }
            else
            {
                var draft = new Rule("App", entry.App.Path, policy.DefaultFor(userSid), userSid);
                RuleForm(null, false, draft: draft);
            }
        }
        catch (Exception ex)
        {
            Say(Problem(ex.Message), true);
        }
        finally
        {
            editingLogRule = false;
            ShowPage(LogsTab);
            LogScroll.ScrollToVerticalOffset(offset);
        }
    }
}
