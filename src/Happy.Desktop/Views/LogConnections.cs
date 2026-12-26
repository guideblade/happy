using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace Happy.Desktop;

public partial class Shell
{
    // A default and an explicit route can point to the same VPN. Also keep
    // historical names separate, just as they appear in the process summary.
    // Translated captions must never be part of a disclosure's identity.
    readonly record struct LogSectionKey(string? Via, bool Fallback, string? Name)
    {
        public int Order =>
            Fallback
                ? 3
                : Via switch
                {
                    "Direct" => 0,
                    "Block" => 1,
                    _ => 2,
                };
    }

    LogSectionKey RecordedRoute(TrafficEntry entry) =>
        new(
            entry.Via,
            entry.Fallback,
            entry.RecordedRouteName ?? policy.Names.GetValueOrDefault(entry.Via)
        );

    string SectionLabel(LogSectionKey key) =>
        key.Via is { } via ? LogRoute(via, key.Fallback, key.Name) : Tr(key.Name!);

    sealed class LogSection
    {
        public StackPanel Panel { get; } = new();
        public StackPanel Body { get; } = new();
        public TextBlock Note { get; } = new();
        public required Button Toggle { get; init; }
        Action<StackPanel>? populate;
        RouteSnapshot? routes;
        public bool Russian { get; } = Ru;

        public void Refresh(
            LogSectionKey key,
            string note,
            Action<StackPanel> fill,
            RouteSnapshot? snapshot
        )
        {
            if (Note.Text != note)
            {
                Note.Text = note;
                AutomationProperties.SetItemStatus(Toggle, note);
            }
            populate = fill;
            bool open = Body.Visibility == Visibility.Visible;
            if (!open || key.Via == null || routes != snapshot)
                Body.Children.Clear();
            routes = snapshot;
            if (open)
                fill(Body);
        }

        public void Populate()
        {
            if (Body.Children.Count == 0)
                populate?.Invoke(Body);
        }
    }

    LogSection NewLogSection(LogSectionKey key, int depth, bool? expanded = null)
    {
        bool route = key.Via != null;
        var label = SectionLabel(key);
        var toggle = new Button
        {
            Style = Theme("BareButton"),
            ClickMode = ClickMode.Press,
            Padding = new Thickness(
                BorderMetrics.InlineInset(depth),
                9,
                BorderMetrics.TableInset,
                9
            ),
        };
        var section = new LogSection { Toggle = toggle };
        var frame = new Border
        {
            BorderBrush = Paint("Line"),
            BorderThickness = BorderMetrics.Top,
            Background = Paint(route ? "Panel" : "Field"),
            Child = toggle,
        };
        Hover.SetKind(frame, HoverKind.Row);
        var arrow = Glyph(ClosedSymbol, BorderMetrics.DisclosureSize, Paint("Muted"));
        var rotation = new RotateTransform();
        arrow.RenderTransformOrigin = new Point(.5, .5);
        arrow.RenderTransform = rotation;
        section.Note.Style = Theme("Meta");
        section.Note.VerticalAlignment = VerticalAlignment.Center;
        section.Note.Margin = new Thickness(BorderMetrics.RelatedGap, 0, 0, 0);
        var heading = new DockPanel { Children = { arrow } };
        if (key.Via is { } via)
            heading.Children.Add(ObservedBadge(via, label));
        else
        {
            var title = LogText(label);
            title.FontWeight = FontWeights.SemiBold;
            heading.Children.Add(title);
        }
        toggle.Content = Row(heading, section.Note);
        section.Panel.Children.Add(frame);
        section.Panel.Children.Add(section.Body);
        void Show(bool open)
        {
            arrow.Margin = BorderMetrics.DisclosureMargin(open);
            AutomationProperties.SetName(toggle, (open ? Tr("Collapse ") : Tr("Expand ")) + label);
            Motion.Disclose(section.Body, open, rotation);
        }
        Show(expanded ?? route);
        toggle.Click += (_, _) =>
        {
            bool open = section.Body.Visibility == Visibility.Collapsed;
            if (open)
                section.Populate();
            Show(open);
        };
        return section;
    }

    static string LogConnectionCount(int count)
    {
        var unit =
            Ru ? Plural(count, "соединение", "соединения", "соединений")
            : count == 1 ? "connection"
            : "connections";
        return $"{count} {unit}";
    }

    void DrawLogSections(LogRow row, LogBatch[] page)
    {
        // Keep surviving disclosure buttons attached during live updates, so
        // their focus and the user's choice of open groups survive each poll.
        var children = row.Panel.Children;
        int sectionDepth = row.Depth + 1;
        int next = 1;
        var used = new HashSet<LogSectionKey>();
        LogSection Add(LogSectionKey key, string note, Action<StackPanel> populate)
        {
            used.Add(key);
            if (!row.Sections.TryGetValue(key, out var section))
                row.Sections.Add(key, section = NewLogSection(key, sectionDepth));
            else if (section.Russian != Ru)
                row.Sections[key] = section = NewLogSection(
                    key,
                    sectionDepth,
                    section.Body.Visibility == Visibility.Visible
                );
            if (next >= children.Count || children[next] != section.Panel)
            {
                children.Remove(section.Panel);
                children.Insert(next, section.Panel);
            }
            next++;
            section.Refresh(key, note, populate, logRoutes);
            return section;
        }

        int detailDepth = sectionDepth + 1;
        double inset = BorderMetrics.InlineInset(detailDepth);
        var app = page[0].App;
        bool sharedOwner = page.All(batch => batch.App.UserSid == app.UserSid);
        string router = page[0].Latest.EnginePath;
        bool sharedRouter = page.All(e =>
            StringComparer.OrdinalIgnoreCase.Equals(router, e.Latest.EnginePath)
        );
        bool sharedParent = page.All(e =>
            app.ParentPid == e.App.ParentPid
            && StringComparer.OrdinalIgnoreCase.Equals(app.ParentPath, e.App.ParentPath)
        );
        LogSection? info = null;
        if (row.IsProcess)
        {
            bool same = sharedRouter && StringComparer.OrdinalIgnoreCase.Equals(app.Path, router);
            string title = app.Pid == null ? "App details" : "Process details";
            string source =
                app.Pid == null ? Tr("Router")
                : same ? Tr("Windows + router")
                : "Windows";
            info = Add(new(null, false, title), source, body =>
            {
                body.Background = Paint("Field");
                body.Children.Add(
                    new Border
                    {
                        Style = Theme("Divider"),
                        Margin = new Thickness(0, 0, 0, BorderMetrics.RelatedGap),
                    }
                );
                body.Children.Add(
                    LogPath(
                        inset,
                        app.Pid == null ? Tr("Application") : Tr("Process"),
                        app.Path,
                        app.Pid
                    )
                );
                if (sharedOwner && app.UserSid != null)
                    body.Children.Add(LogAccountDetail(inset, app.UserSid));
                if (sharedRouter && !same && router.Length > 0)
                    body.Children.Add(LogPath(inset, Tr("Router process"), router, null));
                if (sharedParent && (app.ParentPath != null || app.ParentPid != null))
                    body.Children.Add(
                        LogPath(inset, Tr("Parent process"), app.ParentPath, app.ParentPid)
                    );
            });
        }

        // Page first, then group by the decision captured at connection time.
        // GroupBy preserves newest-first connection order within each route.
        var groups = page.GroupBy(batch => RecordedRoute(batch.Latest)).OrderBy(g => g.Key.Order);
        foreach (var group in groups)
        {
            var count = LogConnectionCount(group.Sum(batch => batch.Count));
            Add(group.Key, count, body =>
            {
                // The same batch keeps its relative order as a time range grows or
                // shrinks. Remove expired rows first so surviving links retain focus.
                // Rebuild the optional path lines against the current details toggle.
                var items = body.Children;
                if (items.Count != 0)
                {
                    var remaining = group.ToHashSet();
                    for (int i = items.Count - 1; i >= 0; i--)
                        if (items[i] is not ConnectionRow old || !remaining.Contains(old.Batch))
                            items.RemoveAt(i);
                }
                int index = 0;
                foreach (var batch in group)
                {
                    if (index >= items.Count || ((ConnectionRow)items[index]).Batch != batch)
                        items.Insert(index, LogConnection(batch, detailDepth));
                    index++;
                    var entry = batch.Latest;
                    // The path-only bucket can include several Windows accounts.
                    // Keep differing evidence next to its own connection.
                    if (info == null)
                        continue;
                    if (!sharedOwner && entry.App.UserSid is { } sid)
                        items.Insert(index++, LogAccountDetail(inset, sid, info));
                    if (!sharedRouter && entry.EnginePath.Length > 0)
                        items.Insert(
                            index++,
                            LogPath(inset, Tr("Router process"), entry.EnginePath, null, info)
                        );
                    if (
                        !sharedParent
                        && (entry.App.ParentPath != null || entry.App.ParentPid != null)
                    )
                        items.Insert(
                            index++,
                            LogPath(
                                inset,
                                Tr("Parent process"),
                                entry.App.ParentPath,
                                entry.App.ParentPid,
                                info
                            )
                        );
                }
                if (items.Count > index)
                    items.RemoveRange(index, items.Count - index);
            });
        }
        if (children.Count > next)
            children.RemoveRange(next, children.Count - next);
        foreach (var key in row.Sections.Keys.Where(key => !used.Contains(key)).ToArray())
            row.Sections.Remove(key);
    }

    static string LogAccount(string? sid) => sid == null ? "" : ScopeLabel(RuleScopeFor(sid));

    FrameworkElement LogAccountDetail(double inset, string sid, LogSection? info = null)
    {
        var account = LogText(LogAccount(sid), wrap: true);
        if (account.Text == sid)
            account.FontFamily = AppFonts.Technical;
        return LogDetail(inset, Tr("Windows account"), account, info);
    }

    FrameworkElement LogDetail(
        double inset,
        string caption,
        FrameworkElement value,
        LogSection? info
    )
    {
        var label = new TextBlock
        {
            Style = Theme("Meta"),
            Text = caption,
            TextWrapping = TextWrapping.Wrap,
            Width = 146,
            Margin = new Thickness(0, 2, BorderMetrics.RelatedGap, 0),
        };
        var row = new DockPanel
        {
            Margin = new Thickness(inset, 0, BorderMetrics.TableInset, BorderMetrics.RelatedGap),
            Children = { label, value },
        };
        if (info != null)
            row.SetBinding(
                VisibilityProperty,
                new Binding(nameof(Visibility)) { Source = info.Body }
            );
        return row;
    }

    FrameworkElement LogPath(
        double inset,
        string caption,
        string? path,
        int? pid,
        LogSection? info = null
    )
    {
        var data = new StackPanel();
        var heading = new WrapPanel();
        if (!string.IsNullOrEmpty(path))
        {
            var file = LogText(Path.GetFileName(path));
            file.FontWeight = FontWeights.SemiBold;
            heading.Children.Add(file);
        }
        if (pid is { } number)
            heading.Children.Add(LogText($"PID {number}", "Muted"));
        data.Children.Add(heading);
        if (!string.IsNullOrEmpty(path))
        {
            var location = LogText(path, "Muted", true);
            location.FontFamily = AppFonts.Technical;
            data.Children.Add(location);
        }
        return LogDetail(inset, caption, data, info);
    }

    FrameworkElement LogStamp(LogBatch batch)
    {
        var latest = batch.Latest.Seen.ToLocalTime();
        var protocol = LogText(batch.Latest.Network.ToUpperInvariant(), "Muted");
        protocol.FontFamily = AppFonts.Technical;
        protocol.VerticalAlignment = VerticalAlignment.Center;
        var value = new TextBlock
        {
            MinWidth = BorderMetrics.LogTimeColumn.Value,
            TextAlignment = TextAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var top = Row(protocol, value);
        var stamp = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(BorderMetrics.RelatedGap, 0, 0, 0),
            Children = { top },
        };
        if (batch.Count == 1)
        {
            value.Text = latest.ToString("HH:mm:ss.fff");
            value.Foreground = Paint("Muted");
            value.FontFamily = AppFonts.Technical;
            value.FontSize = 12;
            return stamp;
        }
        value.Style = Theme("Meta");
        value.Text = LogConnectionCount(batch.Count);
        var first = batch.First.ToLocalTime();
        var range = new TextBlock
        {
            Text =
                first.ToUnixTimeSeconds() == latest.ToUnixTimeSeconds()
                    ? latest.ToString("HH:mm:ss")
                    : $"{first:HH:mm:ss}–{latest:HH:mm:ss}",
            FontFamily = AppFonts.Technical,
            FontSize = 12,
            Foreground = Paint("Muted"),
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        stamp.Children.Add(range);
        stamp.Background = Brushes.Transparent;
        stamp.ToolTip = Tr("Connection times") + "\n" + batch.Times;
        return stamp;
    }

    sealed class ConnectionRow(LogBatch batch) : Border
    {
        public LogBatch Batch => batch;
    }

    Border LogConnection(LogBatch batch, int depth)
    {
        var entry = batch.Latest;
        var cells = LogRow.Columns();
        var destination = LogText(entry.Destination, showFullText: false);
        destination.FontFamily = AppFonts.Technical;
        destination.FontWeight = FontWeights.SemiBold;
        var stamp = LogStamp(batch);
        var evidence = new List<string>
        {
            Tr("Recorded") + " · " + Observed(entry),
            entry.Destination,
        };
        if (entry.App.UserSid is { } sid)
            evidence.Add(Tr("Windows account") + " · " + LogAccount(sid));
        evidence.Add(
            Tr("Router revision")
                + " · "
                + (entry.Revision.Length == 0 ? Tr("Unknown") : entry.Revision)
        );
        if (entry.RuleIndex is uint index)
            evidence.Add(Tr("Engine rule index") + " · " + index);
        if (entry.Launch.Length != 0)
            evidence.Add(Tr("Router session") + " · " + entry.Launch[..8] + " / " + entry.Sequence);
        if (entry.Expected != null)
            evidence.Add(Tr("Saved rule prediction") + " · " + Expected(entry));
        if (entry.Missed != 0)
            evidence.Add(Tr("Missed connections") + " · " + entry.Missed);
        var details = string.Join("\n", evidence);
        System.Windows.Automation.AutomationProperties.SetHelpText(destination, details);
        double offset = BorderMetrics.NestedOffset(depth);
        destination.Margin = new Thickness(offset, 0, 10, 0);
        destination.VerticalAlignment = VerticalAlignment.Center;
        var rule = ConnectionRule(entry);
        if (rule == null)
        {
            var address = Row(destination, stamp);
            Grid.SetColumnSpan(address, 3);
            cells.Children.Add(address);
        }
        else
        {
            cells.Children.Add(destination);
            var match = Row(rule, stamp);
            Grid.SetColumn(match, 1);
            Grid.SetColumnSpan(match, 2);
            cells.Children.Add(match);
        }
        var body = new StackPanel
        {
            Children = { cells },
            ToolTip = details,
            Background = Brushes.Transparent,
        };
        void Note(string text, string color = "Muted")
        {
            var note = LogText(text, color, true);
            note.Margin = new Thickness(offset, 4, 0, 0);
            body.Children.Add(note);
        }
        if (entry.Protected)
            Note(Tr("Blocked by built-in protection"));
        else if (entry.Paused)
            Note(Tr("VPN paused"));
        if (
            entry.Issue
            is not (TrafficIssue.None or TrafficIssue.Unidentified or TrafficIssue.SettingsChanged)
        )
        {
            string issue = LogIssue(entry.Issue);
            if (
                entry.RelatedPath != null
                && !StringComparer.OrdinalIgnoreCase.Equals(entry.RelatedPath, entry.App.ParentPath)
            )
                issue += " · " + entry.RelatedPath;
            Note(issue, RoutesDiffer(entry) ? "DangerText" : "Muted");
        }
        return new ConnectionRow(batch)
        {
            BorderBrush = Paint("Line"),
            BorderThickness = BorderMetrics.Top,
            Background = Paint("Field"),
            Padding = new Thickness(BorderMetrics.TableInset, 9, BorderMetrics.TableInset, 9),
            Child = body,
        };
    }
}
