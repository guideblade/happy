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
    readonly HashSet<string> collapsedRuleScopes = [];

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
        internal readonly Dictionary<string, IReadOnlyList<Rule>> Subscriptions;
        internal readonly ILookup<string, Rule> Groups;
        readonly Dictionary<string, RuleGroup> assigned;

        internal RuleGroup? Owner(Rule rule) => assigned.GetValueOrDefault(RuleGroup.Key(rule));

        readonly Dictionary<Rule, string> searchText = new(ReferenceEqualityComparer.Instance);

        internal RuleIndex(Policy policy, CompiledPolicy plan)
        {
            Policy = policy;
            Subscriptions = new(plan.Contributions);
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
        string.Join(
            ' ',
            r.Type,
            Tr(r.Type),
            Readable(r),
            r.Match,
            RouteLabel(policy, r.Via),
            ScopeLabel(RuleDisplayScope(r))
        );

    static AppScope RuleDisplayScope(Rule rule) =>
        rule.UserSid != null ? RuleScopeFor(rule.UserSid)
        : rule.Type == "App" && AppScope.For(rule.Match) == AppScope.Unknown ? AppScope.Unknown
        : AppScope.Global;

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
        async void SaveSwitch(object sender, RoutedEventArgs e)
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
                bool next = button.IsChecked == true;
                await ChangeAsync(copy => update(copy, next));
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
        StackPanel container,
        AppScope scope,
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
        int depth = BorderMetrics.ScopeDepth(scope) + 1;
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
            Padding = new Thickness(BorderMetrics.InlineInset(depth), 11, 0, 11),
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
        var arrow = Glyph(ClosedSymbol, BorderMetrics.DisclosureSize, Paint("Muted"));
        arrow.RenderTransformOrigin = new Point(.5, .5);
        arrow.RenderTransform = rotation;
        var icon = Glyph(
            subscription ? Globe : FolderSymbol,
            17,
            subscription ? Paint("AccentIcon") : Color("#B9BAC5")
        );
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
        AddRuleName(
            heading,
            icon,
            caption,
            arrow,
            subscription ? Paint("SelectedFill") : Color("#2B2B31")
        );
        toggle.Content = heading;
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(BorderMetrics.RuleActionsColumn());
        row.Children.Add(Row(toggle, enabled));
        Grid.SetColumn(actions, 1);
        row.Children.Add(actions);
        var panel = new Border
        {
            BorderBrush = Paint("Line"),
            BorderThickness = BorderMetrics.Top,
            Padding = new Thickness(0, 0, 0, 1),
            Child = row,
        };
        Hover.SetKind(panel, HoverKind.Row);
        void Populate()
        {
            if (body.Children.Count != 0)
                return;
            FrameworkElement Create(Rule rule) => RuleRow(rule, Readable(rule), depth + 1);
            if (members == null)
            {
                body.Margin = new Thickness(
                    BorderMetrics.InlineInset(depth + 1),
                    0,
                    BorderMetrics.TableInset,
                    0
                );
                populate?.Invoke(body);
            }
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
            arrow.Margin = BorderMetrics.DisclosureMargin(open);
            Motion.Disclose(body, open, rotation);
        }

        container.Children.Add(panel);
        container.Children.Add(body);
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

    void PreviewDomainTooltip(object sender, ToolTipEventArgs e)
    {
        var domain = (TextBlock)sender;
        e.Handled = !IsTrimmed(domain, domain.Text);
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
            ruleIndex = new RuleIndex(policy, plan);
        string query = Search.Text.Trim();
        bool Has(string s) => s.Contains(query, StringComparison.OrdinalIgnoreCase);
        int shown = 0,
            total = policy.Rules.Count;
        var sections = new Dictionary<AppScope, (StackPanel Body, int Count)>();
        var defaultScopes = AppScope
            .Options.Where(scope => scope != AppScope.All && scope != AppScope.Unknown)
            .Concat(policy.UserDefaults.Keys.Select(RuleScopeFor))
            .ToHashSet();
        StackPanel SectionFor(AppScope scope, int matches)
        {
            if (!sections.TryGetValue(scope, out var section))
                section = (new StackPanel(), 0);
            sections[scope] = (section.Body, section.Count + matches);
            return section.Body;
        }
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
            Button? secondary = null;
            if (Pending(list) != null)
            {
                var review = NavigationButton(Tr("Review"), () => ReviewUpdate(list), true);
                review.Margin = new Thickness(0);
                AutomationProperties.SetName(review, Tr("Review updates for ") + list.Name);
                secondary = review;
            }
            else if (list.Source != "")
            {
                var refresh = IconButton(Tr("Refresh ") + list.Name, RefreshSymbol, () =>
                    _ = CheckList(list, true)
                );
                refresh.IsEnabled = !checking.Contains(list.Id);
                secondary = refresh;
            }
            var act = RuleRowActions(
                IconButton(
                    Tr("Manage ") + list.Name,
                    Edit,
                    () => ManageList(list),
                    navigation: true
                ),
                secondary
            );
            string status =
                list.Enabled ? RuleCountText(found.Count)
                : Ru ? $"Сохранено: {found.Count}"
                : found.Count.ToString("N0") + Tr(" saved");
            var enabled = GroupSwitch(list.Id, list.Name, list.Enabled, (copy, value) =>
                copy.Lists.Single(item => item.Id == list.Id).Enabled = value
            );
            AddGroupRows(
                SectionFor(AppScope.Global, found.Count),
                AppScope.Global,
                list.Id,
                list.Name,
                Tr("Subscription   ·   ") + status + "   ·   " + ListStatus(list),
                list.Via,
                true,
                enabled,
                act,
                body =>
                {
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
                        Style = Theme("DomainPreview"),
                        FontFamily = AppFonts.Technical,
                        ItemsSource = found
                            .Select(r =>
                                DomainEntry(
                                    Readable(r),
                                    r.Type == "Exact host" ? Tr("Exact") : null
                                )
                            )
                            .ToArray(),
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
        void Personal(
            string id,
            string name,
            RuleGroup? group,
            bool empty = false,
            string? emptySid = null
        )
        {
            string baseKey = group?.Id ?? "auto-" + id;
            var buckets = rules[baseKey].GroupBy(RuleDisplayScope).ToArray();
            if (buckets.Length == 0 || empty)
                AddPersonal(RuleScopeFor(emptySid), [], false);
            if (empty)
                return;
            foreach (var bucket in buckets)
                AddPersonal(
                    bucket.Key,
                    bucket.ToArray(),
                    bucket.Key == AppScope.Unknown && buckets.Any(b => b.Key == AppScope.Global)
                );

            void AddPersonal(AppScope scope, Rule[] members, bool separateUnknown)
            {
                if (scope != AppScope.Unknown)
                    defaultScopes.Add(scope);
                var sid = scope == AppScope.Global || scope == AppScope.Unknown ? null : scope.Id;
                string key =
                    sid != null ? sid + "/" + baseKey
                    : separateUnknown ? "unknown/" + baseKey
                    : baseKey;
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
                StackPanel actions;
                ToggleButton enabled;
                if (group != null)
                {
                    enabled = GroupSwitch(key, name, group.Enabled, (copy, value) =>
                        copy.Groups.Single(item => item.Id == group.Id).Enabled = value
                    );
                    actions = RuleRowActions(
                        IconButton(
                            Tr("Edit group ") + name,
                            Edit,
                            () => GroupForm(group),
                            navigation: true
                        ),
                        IconButton(Tr("Ungroup ") + name, Trash, () =>
                        {
                            if (AskAbout(Tr("Remove the group “"), name, Tr("”?"), Tr("Ungroup")))
                                Change(q => q.Groups.RemoveAll(g => g.Id == group.Id));
                        })
                    );
                }
                else
                {
                    actions = RuleRowActions();
                    enabled = GroupSwitch(
                        key,
                        name,
                        !policy.DisabledRouteGroups.Contains(Policy.RouteGroup(id, sid)),
                        (copy, value) => copy.SetRouteGroupEnabled(id, value, sid)
                    );
                }
                string label =
                    group != null ? (buckets.Length > 1 ? Tr("Shared group") : Tr("Custom group"))
                    : sid == null
                    && buckets.Any(b => b.Key == AppScope.Unknown)
                    && buckets.Any(b => b.Key == AppScope.Global)
                        ? Tr("Global and Unknown")
                    : Tr("By route");
                string note = label + "   ·   " + RuleCountText(found.Length);
                AddGroupRows(
                    SectionFor(scope, found.Length),
                    scope,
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
        }
        foreach (var g in policy.Groups)
            Personal(g.Id, g.Name, g);
        // Keep an empty disabled route group reachable so its switch can be reset.
        var routes = rules
            .Where(block => block.Key.StartsWith("auto-", StringComparison.Ordinal))
            .Select(block => block.First().Via)
            .Distinct();
        foreach (var route in routes)
            Personal(route, RouteLabel(policy, route), null);
        foreach (var disabled in policy.DisabledRouteGroups)
        {
            var slash = disabled.IndexOf('/');
            var route = disabled[(slash + 1)..];
            var sid = slash < 0 ? null : disabled[..slash];
            if (!rules["auto-" + route].Any(r => r.UserSid == sid))
                Personal(route, RouteLabel(policy, route), null, true, sid);
        }
        void ShowScope(StackPanel parent, AppScope scope, int extra = 0)
        {
            var (body, count) = sections[scope];
            var closed = collapsedRuleScopes.Contains(scope.Id) && query.Length == 0;
            body.Visibility = closed ? Visibility.Collapsed : Visibility.Visible;
            parent.Children.Add(
                ScopeHeading(
                    scope,
                    parent == RulesList && parent.Children.Count == 0,
                    count + extra,
                    false,
                    () =>
                    {
                        closed = !closed;
                        if (closed)
                            collapsedRuleScopes.Add(scope.Id);
                        else
                            collapsedRuleScopes.Remove(scope.Id);
                        body.Visibility = closed ? Visibility.Collapsed : Visibility.Visible;
                    },
                    !closed
                )
            );
            parent.Children.Add(body);
        }
        // Count one permanent default for every account and Global. Unknown
        // shares Global's default, even when it is the only matching subgroup.
        total += defaultScopes.Count;
        foreach (var scope in defaultScopes)
        {
            var route = policy.DefaultFor(scope == AppScope.Global ? null : scope.Id);
            if (
                query == ""
                || sections.ContainsKey(scope)
                || (scope == AppScope.Global && sections.ContainsKey(AppScope.Unknown))
                || Has(Tr("Default"))
                || Has(ScopeLabel(scope))
                || Has(DefaultRouteDetail(scope))
                || Has(RouteLabel(policy, route))
            )
            {
                SectionFor(scope, 1).Children.Insert(0, DefaultRouteRow(scope));
                shown++;
            }
        }
        if (sections.ContainsKey(AppScope.Unknown))
            ShowScope(SectionFor(AppScope.Global, 0), AppScope.Unknown);
        if (sections.ContainsKey(AppScope.Global))
            ShowScope(
                RulesList,
                AppScope.Global,
                sections.GetValueOrDefault(AppScope.Unknown).Count
            );
        foreach (
            var user in sections
                .Keys.Where(s => s != AppScope.Global && s != AppScope.Unknown)
                .OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)
        )
            ShowScope(RulesList, user);
        RuleCount.Text = query.Length == 0 ? total.ToString() : shown + " / " + total;
        if (RulesList.Children.Count == 0)
        {
            var empty = Info(
                Tr("No matching rules"),
                Tr("Try a different app, domain or group name.")
            );
            empty.Margin = new Thickness();
            ((TextBlock)empty.Children[0]).FontSize = 14;
            RulesList.Children.Add(
                new Border
                {
                    Padding = new Thickness(
                        BorderMetrics.TableInset,
                        12,
                        BorderMetrics.TableInset,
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
            Finish(
                w,
                box,
                () => ChangeAsync(q => q.Organize(null, name.Text, [])),
                Tr("Create group")
            );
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
        var index = ruleIndex?.Policy == policy ? ruleIndex : new RuleIndex(policy, plan);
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
                (owner == null ? "" : "   ·   " + owner, AppFonts.UserText),
                ("   ·   " + ScopeLabel(RuleDisplayScope(rule)), AppFonts.UserText)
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
            () => ChangeAsync(q => q.Organize(group.Id, name.Text, selected)),
            Tr("Save group")
        );
    }
}
