using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Happy.Desktop;

public partial class Shell
{
    void AddRule(object sender, RoutedEventArgs e) => RuleForm(null, false);

    void AddApp(object sender, RoutedEventArgs e) => RuleForm(null, false, true);

    void Bulk(object sender, RoutedEventArgs e) => RuleForm(null, true);

    void RuleForm(Rule? old, bool bulk, bool appOnly = false, Rule? draft = null)
    {
        var initial = old ?? draft;
        var (w, box) = Dialog(
            appOnly ? Tr("Add app rules")
            : bulk ? Tr("Import a list")
            : old == null ? Tr("Add routing rule")
            : Tr("Edit routing rule")
        );
        var type = new ChoiceBox
        {
            ItemsSource = Policy.Kinds.Select(key => new { Key = key, Label = Tr(key) }).ToArray(),
            DisplayMemberPath = "Label",
            SelectedValuePath = "Key",
            SelectedValue = appOnly ? "App" : initial?.Type ?? "Domain",
        };
        var selected = RuleScopeFor(initial?.UserSid);
        var scope = new ChoiceBox
        {
            ItemsSource = AppScope
                .Options.Where(s => s != AppScope.All && s != AppScope.Unknown)
                .Append(selected)
                .Distinct()
                .Select(s => new { Scope = s, Label = ScopeLabel(s) })
                .ToArray(),
            DisplayMemberPath = "Label",
            SelectedValuePath = "Scope",
            SelectedValue = selected,
        };
        string? Account() =>
            scope.SelectedValue is AppScope account
                ? account == AppScope.Global
                    ? null
                    : account.Id
                : throw new Exception(Tr("Choose a Windows account."));
        if (appOnly)
            Field(box, "RuleScope", Tr("Rule scope"), scope);
        else
        {
            var fields = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
            var kind = new StackPanel { Margin = new Thickness(0, 0, 6, 0) };
            var owner = new StackPanel { Margin = new Thickness(6, 0, 0, 0) };
            Field(kind, "MatchType", Tr("Match type"), type);
            Field(owner, "RuleScope", Tr("Rule scope"), scope);
            fields.Children.Add(kind);
            fields.Children.Add(owner);
            box.Children.Add(fields);
        }
        var input = new StackPanel();
        box.Children.Add(input);
        var match = new TextBox
        {
            Text = initial?.Type == "App" ? "" : initial?.Match ?? "",
            FontFamily = AppFonts.Technical,
            AcceptsReturn = bulk,
            Height = bulk ? 126 : 38,
            TextWrapping = TextWrapping.NoWrap,
            VerticalContentAlignment = bulk ? VerticalAlignment.Top : VerticalAlignment.Center,
        };
        Field(
            input,
            "Match",
            bulk ? Tr("One match per line") : Tr("Domain, address or network"),
            match
        );
        var tips = new TextBlock
        {
            Style = (Style)FindResource("Fine"),
            Margin = new Thickness(0, 6, 0, 0),
        };
        input.Children.Add(tips);
        AppPicker? picker = null;
        scope.SelectionChanged += (_, _) =>
        {
            if (picker != null)
                picker.RuleSid = Account();
        };
        var slot = new Border { Visibility = Visibility.Collapsed };
        box.Children.Add(slot);
        bool Picking() => !bulk && type.SelectedValue as string == "App";
        if (!bulk)
        {
            w.Width = Math.Min(612, SystemParameters.WorkArea.Width - 24);
            w.SizeChanged += (_, e) =>
            {
                if (
                    !w.IsVisible
                    || double.IsNaN(w.Top)
                    || Math.Abs(e.NewSize.Height - e.PreviousSize.Height) < 120
                )
                    return;
                var top = Top + (ActualHeight - w.ActualHeight) / 2;
                var area = SystemParameters.WorkArea;
                if (area.Contains(new Point(Left + ActualWidth / 2, Top + ActualHeight / 2)))
                    top = Math.Clamp(
                        top,
                        area.Top,
                        Math.Max(area.Top, area.Bottom - w.ActualHeight)
                    );
                w.Top = top;
            };
        }
        void Tip()
        {
            bool picking = Picking();
            if (picking != (slot.Visibility == Visibility.Visible))
            {
                input.Visibility = picking ? Visibility.Collapsed : Visibility.Visible;
                slot.Visibility = picking ? Visibility.Visible : Visibility.Collapsed;
                Motion.Reveal(picking ? slot : input);
            }
            if (picking)
            {
                if (picker == null)
                    slot.Child = picker = new AppPicker(
                        w,
                        policy,
                        initial?.Type == "App" ? initial.Match : null,
                        initial?.UserSid
                    )
                    {
                        RuleSid = Account(),
                    };
                picker.Activate();
            }
            tips.Text = type.SelectedIndex switch
            {
                0 => Tr("Enter example.org or .org to include all subdomains."),
                1 => Tr("IPv4, IPv6 or a network such as 10.12.0.0/16."),
                3 => Tr("Matches only the name you enter, such as portal.example.org."),
                _ => Tr("For Direct, use full .exe paths. Other routes can also use file names."),
            };
        }
        type.SelectionChanged += (_, _) => Tip();
        Tip();
        var via = RouteSelect(initial?.Via ?? policy.DefaultFor(Account()));
        var groups = new Dictionary<string, string> { { "", Tr("Auto · by route") } };
        foreach (var g in policy.Groups)
            groups[g.Id] = g.Enabled ? g.Name : g.Name + Tr(" · Off");
        var group = new ChoiceBox
        {
            ItemsSource = groups.ToList(),
            SelectedValuePath = "Key",
            Style = Theme("NamedChoice"),
            SelectedValue = old == null ? "" : policy.Folder(old),
        };
        if (policy.Groups.Count > 0)
        {
            var right = new StackPanel { Width = 216, Margin = new Thickness(12, 0, 0, 0) };
            Field(right, "Group", Tr("Group"), group);
            var left = new StackPanel();
            Field(left, "Route", Tr("Route through"), via);
            box.Children.Add(Row(left, right));
        }
        else
            Field(box, "Route", Tr("Route through"), via);
        Finish(
            w,
            box,
            () =>
                ChangeAsync(q =>
                {
                    int position = old == null ? q.Rules.Count : q.Rules.IndexOf(old);
                    if (old != null)
                        q.Forget(old);
                    var items = Picking()
                        ? picker!.Matches()
                        : match.Text.Split(
                            '\n',
                            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
                        );
                    if (items.Length == 0)
                        throw new Exception(Tr("Enter at least one match."));
                    foreach (var item in items)
                    {
                        var rule = new Rule(
                            (string)type.SelectedValue,
                            item,
                            (string)via.SelectedValue,
                            Account()
                        ).Clean();
                        if (
                            rule.Type == "App"
                            && q.Rules.FirstOrDefault(r =>
                                r.Type == "App"
                                && r.UserSid == rule.UserSid
                                && StringComparer.OrdinalIgnoreCase.Equals(r.Match, rule.Match)
                            )
                                is Rule existing
                        )
                            throw new Exception(
                                Path.GetFileName(rule.Match)
                                    + Tr(" already has a rule for ")
                                    + RouteLabel(q, existing.Via)
                                    + Tr(". Edit that rule or remove the file from your selection.")
                            );
                        q.Rules.Insert(position++, rule);
                        q.Assign(rule, group.SelectedValue as string ?? "");
                    }
                }),
            bulk ? Tr("Add rules") : Tr("Save")
        );
    }
}
