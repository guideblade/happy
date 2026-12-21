using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;

namespace Happy.Desktop;

public partial class Shell
{
    const string FolderSymbol =
        "M2 7V5Q2 3 4 3H9L12 6H20Q22 6 22 8V19Q22 21 20 21H4Q2 21 2 19V7ZM2 10H22";
    const string ClosedSymbol = "M9 5L16 12L9 19";
    readonly HashSet<string> openGroups = [],
        searchClosed = [];
    readonly Dictionary<string, ToggleButton> groupSwitches = [];

    // Keep short groups inline. Longer ones only build rows near the viewport.
    const int InlineRuleLimit = 8;
    bool rulesDirty;
    RuleIndex? ruleIndex;
    Task<RuleIndex>? preparingRules;

    // A saved edit replaces the policy. Search and subscription status changes
    // can reuse its precedence calculation, sort order and decoded names.
    sealed class RuleIndex
    {
        internal readonly Policy Policy;
        internal readonly Dictionary<string, List<Rule>> Subscriptions;
        internal readonly ILookup<string, Rule> Groups;
        readonly Dictionary<string, RuleGroup> assigned;

        internal RuleGroup? Owner(Rule rule) => assigned.GetValueOrDefault(RuleGroup.Key(rule));

        readonly Dictionary<Rule, string> searchText = new(ReferenceEqualityComparer.Instance);

        internal RuleIndex(Policy policy)
        {
            Policy = policy;
            Subscriptions = policy.ListContributions();
            foreach (var list in policy.Lists.Where(list => !list.Enabled && !list.IsBlocking))
                Subscriptions[list.Id] = list.Rules().ToList();
            assigned = policy.GroupAssignments();
            Groups = policy
                .Rules.OrderByDescending(r => r.Rank)
                .ToLookup(r => Owner(r)?.Id ?? "auto-" + r.Via);
        }

        internal string Text(Rule rule)
        {
            if (!searchText.TryGetValue(rule, out var value))
                searchText[rule] = value = IndexText(Policy, rule);
            return value;
        }
    }

    static string Readable(Rule rule)
    {
        if (
            rule.Type is "Domain" or "Exact host"
            && rule.Match.Contains("xn--", StringComparison.OrdinalIgnoreCase)
        )
        {
            try
            {
                return new IdnMapping().GetUnicode(rule.Match);
            }
            catch { }
        }
        return rule.Match;
    }

    static string IndexText(Policy policy, Rule r) =>
        string.Join(' ', r.Type, Tr(r.Type), Readable(r), r.Match, RouteLabel(policy, r.Via));

    Border RouteBadge(string via, string? caption = null)
    {
        string label = caption ?? RouteLabel(policy, via);
        var badge = via switch
        {
            "Direct" => Chip(label, Paint("DirectText"), Color("#202C3F")),
            "Block" => Chip(label, Paint("DangerText"), Paint("DangerFill")),
            "" => Chip(caption ?? Tr("Mixed"), Color("#C7CBDB"), Color("#29292C")),
            _ => Chip(label, Paint("AccentText"), Paint("SelectedFill")),
        };
        TextElement.SetFontFamily(badge, RouteFont(via));
        if (policy.Names.ContainsKey(via))
            CountryFlags.SetText(badge.Child, label);
        badge.MaxWidth = 124;
        return badge;
    }

    ToggleButton GroupSwitch(
        string key,
        string name,
        bool enabled,
        Action<Policy, bool> update,
        Dictionary<string, ToggleButton>? switches = null,
        Func<bool>? confirmEnable = null
    )
    {
        switches ??= groupSwitches;
        var button = new ToggleButton
        {
            Style = Theme("GroupSwitch"),
            IsChecked = enabled,
            Margin = BorderMetrics.GroupSwitchMargin,
        };
        AutomationProperties.SetName(button, name);
        AutomationProperties.SetHelpText(
            button,
            enabled
                ? Tr(
                    "Turn off all rules in this group, including hidden matches. Other rules or your default route will apply."
                )
                : Tr("Turn on all rules in this group, including hidden matches.")
        );
        // Automation peers toggle the checked state without raising Click.
        void SaveSwitch(object sender, RoutedEventArgs e)
        {
            if (button.IsChecked == enabled)
                return;
            try
            {
                if (button.IsChecked == true && confirmEnable != null && !confirmEnable())
                {
                    button.IsChecked = false;
                    return;
                }
                Change(copy => update(copy, button.IsChecked == true));
                // Saving rebuilds the rows. Animate only the replacement for this switch.
                if (Motion.Enabled && switches.TryGetValue(key, out var replacement))
                    replacement.Loaded += Slide;
            }
            catch (Exception ex)
            {
                button.IsChecked = enabled;
                Say(Problem(ex.Message), true);
            }
        }
        static void Slide(object sender, RoutedEventArgs e)
        {
            var control = (ToggleButton)sender;
            control.Loaded -= Slide;
            if (control.Template.FindName("Thumb", control) is FrameworkElement thumb)
                Motion.SlideThumb(thumb);
        }
        button.Checked += SaveSwitch;
        button.Unchecked += SaveSwitch;
        switches.Add(key, button);
        return button;
    }

    void AddGroupRows(
        string key,
        string name,
        string note,
        string? via,
        bool subscription,
        ToggleButton enabled,
        StackPanel actions,
        Action<StackPanel>? populate = null,
        Rule[]? members = null,
        bool customName = true
    )
    {
        bool large = members is { Length: > InlineRuleLimit };
        bool filtering = !string.IsNullOrWhiteSpace(Search.Text);
        bool open = filtering ? !searchClosed.Contains(key) : openGroups.Contains(key);
        var body = new StackPanel();
        var rotation = new RotateTransform();
        var toggle = new Button
        {
            // Only disclosure responds on press. The adjacent switch saves a
            // policy change and retains normal release-to-confirm behavior.
            ClickMode = ClickMode.Press,
            Padding = new Thickness(BorderMetrics.RuleInset, 11, 0, 11),
            Style = Theme("BareButton"),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var heading = new DockPanel();
        if (via != null)
        {
            var badge = new Border
            {
                Width = BorderMetrics.RouteColumn.Value,
                Opacity = enabled.IsChecked == true ? 1 : .75,
                Margin = new Thickness(16, 0, 0, 0),
                Child = RouteBadge(via),
            };
            DockPanel.SetDock(badge, Dock.Right);
            heading.Children.Add(badge);
        }
        var arrow = Glyph(ClosedSymbol, 10, Paint("Muted"));
        arrow.RenderTransformOrigin = new Point(.5, .5);
        arrow.RenderTransform = rotation;
        var icon = new SmoothBorder
        {
            Width = 30,
            Height = 30,
            Background = subscription ? Paint("SelectedFill") : Color("#2B2B31"),
            CornerRadius = BorderMetrics.ControlCorner,
            Margin = new Thickness(0, 0, 12, 0),
            Child = Glyph(
                subscription ? Globe : FolderSymbol,
                17,
                subscription ? Paint("AccentIcon") : Color("#B9BAC5")
            ),
        };
        var caption = Info(name, note);
        caption.Margin = new Thickness(0);
        var title = (TextBlock)caption.Children[0];
        title.FontSize = 13;
        if (customName)
        {
            title.FontFamily = AppFonts.UserText;
            CountryFlags.SetText(title, name);
        }
        title.Foreground = Paint(enabled.IsChecked == true ? "Ink" : "Muted");
        var line = (TextBlock)caption.Children[1];
        line.FontSize = 12;
        line.Margin = new Thickness(0, 2, 0, 0);
        foreach (var t in new[] { title, line })
        {
            t.TextWrapping = TextWrapping.NoWrap;
            t.TextTrimming = TextTrimming.CharacterEllipsis;
            TooltipWhenTrimmed(t);
        }
        heading.Children.Add(arrow);
        heading.Children.Add(icon);
        heading.Children.Add(caption);
        toggle.Content = heading;
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(BorderMetrics.RuleActionsColumn());
        row.Children.Add(Row(toggle, enabled));
        Grid.SetColumn(actions, 1);
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        actions.Margin = new Thickness(0, 0, BorderMetrics.EndIcon(BorderMetrics.RuleInset), 0);
        row.Children.Add(actions);
        var panel = new Border
        {
            BorderBrush = Paint("Line"),
            BorderThickness = RulesList.Children.Count == 0 ? new Thickness() : BorderMetrics.Top,
            Padding = new Thickness(0, 0, 0, 1),
            Child = row,
        };
        Hover.SetKind(panel, HoverKind.Row);
        void Populate()
        {
            if (body.Children.Count != 0)
                return;
            FrameworkElement Create(Rule rule) => RuleRow(rule, Readable(rule));
            if (members == null)
                populate?.Invoke(body);
            else if (large)
                body.Children.Add(
                    new RuleRows(RulesScroll, members.Length, i => Create(members[i]))
                );
            else
                foreach (var rule in members)
                    body.Children.Add(Create(rule));
        }

        void ShowGroup()
        {
            if (open)
                Populate();
            AutomationProperties.SetName(toggle, (open ? Tr("Collapse ") : Tr("Expand ")) + name);
            panel.Background = open ? Paint("SelectedRow") : Brushes.Transparent;
            arrow.Margin = open ? new Thickness(0, 0, 12, 0) : BorderMetrics.LeadingNarrowIcon(12);
            Motion.Disclose(body, open, rotation);
        }

        RulesList.Children.Add(panel);
        RulesList.Children.Add(body);
        ShowGroup();
        toggle.Click += (_, _) =>
        {
            open = !open;
            var groups = filtering ? searchClosed : openGroups;
            if (open != filtering)
                groups.Add(key);
            else
                groups.Remove(key);
            ShowGroup();
        };
    }

    void RenderRules()
    {
        UpdateBanner();
        if (BlockingPage.Visibility == Visibility.Visible)
            RenderBlocking();
        if (RulesPage.Visibility == Visibility.Visible)
            BuildRuleTable();
        else
            rulesDirty = true;
    }

    void BuildRuleTable()
    {
        rulesDirty = false;
        var focus = groupSwitches.FirstOrDefault(pair => pair.Value.IsKeyboardFocused).Key;
        groupSwitches.Clear();
        RulesList.Children.Clear();
        // Never wait on an unfinished worker or install a previous policy's results.
        if (
            preparingRules is { IsCompletedSuccessfully: true }
            && preparingRules.Result.Policy == policy
        )
            ruleIndex = preparingRules.Result;
        preparingRules = null;
        if (ruleIndex?.Policy != policy)
            ruleIndex = new RuleIndex(policy);
        string query = Search.Text.Trim();
        bool Has(string s) => s.Contains(query, StringComparison.OrdinalIgnoreCase);
        int shown = 0,
            total = policy.Rules.Count;
        foreach (var list in policy.Lists.Where(l => !l.IsBlocking))
        {
            var entries = ruleIndex.Subscriptions[list.Id];
            total += entries.Count;
            bool all = Has(
                list.Name + " " + RouteLabel(policy, list.Via) + " " + string.Join(' ', list.Tags)
            );
            var found = all ? entries : entries.Where(r => Has(ruleIndex.Text(r))).ToList();
            if (!all && found.Count == 0)
                continue;
            shown += found.Count;
            var act = Line();
            if (Pending(list) != null)
            {
                var review = NavigationButton(Tr("Review"), () => ReviewUpdate(list), true);
                review.Margin = new Thickness(0);
                AutomationProperties.SetName(review, Tr("Review updates for ") + list.Name);
                act.Children.Add(review);
            }
            else if (list.Source != "")
            {
                var refresh = IconButton(Tr("Refresh ") + list.Name, RefreshSymbol, () =>
                    _ = CheckList(list, true)
                );
                refresh.IsEnabled = !checking.Contains(list.Id);
                act.Children.Add(refresh);
            }
            act.Children.Add(
                IconButton(
                    Tr("Manage ") + list.Name,
                    Edit,
                    () => ManageList(list),
                    navigation: true
                )
            );
            string status =
                list.Enabled ? RuleCountText(found.Count)
                : Ru ? $"Сохранено: {found.Count}"
                : found.Count.ToString("N0") + Tr(" saved");
            var enabled = GroupSwitch(list.Id, list.Name, list.Enabled, (copy, value) =>
                copy.Lists.Single(item => item.Id == list.Id).Enabled = value
            );
            AddGroupRows(
                list.Id,
                list.Name,
                Tr("Subscription   ·   ") + status + "   ·   " + ListStatus(list),
                list.Via,
                true,
                enabled,
                act,
                body =>
                {
                    body.Margin = new Thickness(
                        BorderMetrics.DetailInset,
                        0,
                        BorderMetrics.DetailInset,
                        0
                    );
                    var viewAll = NavigationButton(
                        string.Format(
                            Tr("View all {0}"),
                            Ru
                                ? list.Entries.Length.ToString("N0", DisplayCulture)
                                : DomainCount(list.Entries.Length)
                        ),
                        () => BrowseList(list)
                    );
                    viewAll.Margin = new Thickness();
                    var tools = Line(
                        viewAll,
                        NavigationButton(Tr("Manage"), () => ManageList(list))
                    );
                    tools.Margin = new Thickness(0, 8, 0, 8);
                    body.Children.Add(tools);
                    if (found.Count == 0)
                        return;
                    var rows = new ListBox
                    {
                        FontFamily = AppFonts.Technical,
                        ItemsSource = found
                            .Select(r =>
                                DomainEntry(
                                    Readable(r),
                                    r.Type == "Exact host" ? Tr("Exact") : null
                                )
                            )
                            .ToArray(),
                        MaxHeight = 215,
                        Margin = new Thickness(0, 0, 0, 12),
                        Background = Color("#131315"),
                    };
                    AutomationProperties.SetName(
                        rows,
                        Ru ? $"Сохранённые домены: {list.Name}" : list.Name + " saved domains"
                    );
                    AutomationProperties.SetAutomationId(rows, "Domains." + list.Id);
                    body.Children.Add(rows);
                }
            );
        }
        var rules = ruleIndex.Groups;
        void Personal(string id, string name, RuleGroup? group)
        {
            string key = group?.Id ?? "auto-" + id;
            var members = rules[key].ToArray();
            bool all = Has(name);
            var found = all ? members : members.Where(r => Has(ruleIndex.Text(r))).ToArray();
            if (!all && found.Length == 0)
                return;
            shown += found.Length;
            string? via =
                group == null ? id
                : members.Length == 0 ? null
                : members.All(r => r.Via == members[0].Via) ? members[0].Via
                : "";
            var actions = Line();
            ToggleButton enabled;
            if (group != null)
            {
                enabled = GroupSwitch(key, name, group.Enabled, (copy, value) =>
                    copy.Groups.Single(item => item.Id == group.Id).Enabled = value
                );
                actions.Children.Add(
                    IconButton(
                        Tr("Edit group ") + name,
                        Edit,
                        () => GroupForm(group),
                        navigation: true
                    )
                );
                actions.Children.Add(IconButton(Tr("Ungroup ") + name, Trash, () =>
                    {
                        if (AskAbout(Tr("Remove the group “"), name, Tr("”?"), Tr("Ungroup")))
                            Change(q => q.Groups.RemoveAll(g => g.Id == group.Id));
                    }));
            }
            else
            {
                enabled = GroupSwitch(
                    key,
                    name,
                    !policy.DisabledRouteGroups.Contains(id),
                    (copy, value) => copy.SetRouteGroupEnabled(id, value)
                );
            }
            string note =
                (group == null ? Tr("By route") : Tr("Custom group"))
                + "   ·   "
                + RuleCountText(found.Length);
            AddGroupRows(
                key,
                name,
                note,
                via,
                false,
                enabled,
                actions,
                members: found,
                customName: group != null || policy.Names.ContainsKey(id)
            );
        }
        foreach (var g in policy.Groups)
            Personal(g.Id, g.Name, g);
        // Keep an empty disabled route group reachable so its switch can be reset.
        var routes = rules
            .Where(block => block.Key.StartsWith("auto-", StringComparison.Ordinal))
            .Select(block => block.First().Via)
            .Union(policy.DisabledRouteGroups);
        foreach (var route in routes)
            Personal(route, RouteLabel(policy, route), null);
        RuleCount.Text = query.Length == 0 ? total.ToString() : shown + " / " + total;
        if (RulesList.Children.Count == 0)
        {
            var empty = Info(
                query == "" ? Tr("No exceptions yet") : Tr("No matching rules"),
                query == ""
                    ? Tr("Add a rule to override your default route.")
                    : Tr("Try a different app, domain or group name.")
            );
            empty.Margin = new Thickness();
            ((TextBlock)empty.Children[0]).FontSize = 14;
            RulesList.Children.Add(
                new Border
                {
                    Padding = new Thickness(
                        BorderMetrics.RuleInset,
                        12,
                        BorderMetrics.RuleInset,
                        13
                    ),
                    Child = empty,
                }
            );
        }
        if (focus != null && groupSwitches.TryGetValue(focus, out var replacement))
            replacement.Focus();
    }

    void AddGroup(object sender, RoutedEventArgs e) => GroupForm(null);

    void GroupForm(RuleGroup? group)
    {
        var (w, box) = Dialog(group == null ? Tr("New rule group") : Tr("Edit rule group"));
        w.Width = Math.Min(600, SystemParameters.WorkArea.Width - 24);
        var name = new TextBox { Text = group?.Name ?? "", MaxLength = 60 };
        Field(box, "GroupName", Tr("Group name"), name);
        w.ContentRendered += (_, _) => name.Focus();
        if (group == null)
        {
            Finish(w, box, () => Change(q => q.Organize(null, name.Text, [])), Tr("Create group"));
            return;
        }
        var details = new TextBlock
        {
            Style = Theme("Fine"),
            Text = Tr(
                "Checked rules move here. Unchecked members return to their route groups. Each rule follows its new group’s switch."
            ),
            Margin = new Thickness(0, 9, 0, 0),
        };
        box.Children.Add(details);
        var search = new TextBox();
        Field(box, "RuleSearch", Tr("Find existing rules"), search);
        var index = ruleIndex?.Policy == policy ? ruleIndex : new RuleIndex(policy);
        var selected = policy.Rules.Where(r => index.Owner(r) == group).ToHashSet();
        var count = new TextBlock { Foreground = Paint("AccentText"), FontSize = 13 };
        var rows = policy.Rules.OrderByDescending(selected.Contains).ToArray();
        var visible = rows;
        var panel = new RuleItems
        {
            Style = Theme("GroupMembers"),
            MaxHeight = 275,
            ItemsSource = rows,
        };
        panel.CreateRow = rule =>
        {
            var owner = index.Owner(rule)?.Name;
            var label = Readable(rule);
            var info = Info(rule.Type == "App" ? Path.GetFileName(label) : label, "");
            AppFonts.SetText(
                (TextBlock)info.Children[1],
                (Tr(rule.Type) + "    →    ", AppFonts.Body),
                (RouteLabel(policy, rule.Via), RouteFont(rule.Via)),
                (owner == null ? "" : "   ·   " + owner, AppFonts.UserText)
            );
            ((TextBlock)info.Children[0]).FontSize = 14;
            ((TextBlock)info.Children[0]).FontFamily = AppFonts.Technical;
            var cb = new ActionCheckBox
            {
                Content = info,
                IsChecked = selected.Contains(rule),
                Margin = new Thickness(4, 6, 2, 6),
            };
            AutomationProperties.SetName(cb, label);
            cb.Click += (_, _) =>
            {
                if (cb.IsChecked == true)
                    selected.Add(rule);
                else
                    selected.Remove(rule);
                count.Text = SelectedCount(selected.Count);
            };
            return cb;
        };
        void SelectVisible(bool yes)
        {
            if (yes)
                selected.UnionWith(visible);
            else
                selected.ExceptWith(visible);
            count.Text = SelectedCount(selected.Count);
            panel.Items.Refresh();
        }
        search.TextChanged += (_, _) =>
        {
            string query = search.Text.Trim();
            visible =
                query.Length == 0
                    ? rows
                    : rows.Where(rule =>
                            index.Text(rule).Contains(query, StringComparison.OrdinalIgnoreCase)
                            || index
                                .Owner(rule)
                                ?.Name.Contains(query, StringComparison.OrdinalIgnoreCase) == true
                        )
                        .ToArray();
            panel.ItemsSource = visible;
        };
        count.Text = SelectedCount(selected.Count);
        var toolbar = Row(
            count,
            Line(
                Btn(Tr("Select visible"), () => SelectVisible(true)),
                Btn(Tr("Clear visible"), () => SelectVisible(false))
            )
        );
        toolbar.Margin = new Thickness(0, 9, 0, 9);
        box.Children.Add(toolbar);
        box.Children.Add(
            new SmoothBorder
            {
                CornerRadius = BorderMetrics.ControlCorner,
                Background = Paint("Panel"),
                Padding = new Thickness(10, 4, 2, 4),
                Child = panel,
            }
        );
        Finish(
            w,
            box,
            () => Change(q => q.Organize(group.Id, name.Text, selected)),
            Tr("Save group")
        );
    }
}
