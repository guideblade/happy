using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Happy.Desktop;

public partial class Shell
{
    string DefaultRouteDetail(AppScope scope) =>
        scope == AppScope.Global ? Tr("When no routing rule matches")
        : policy.UserDefaults.ContainsKey(scope.Id) ? Tr("Account override")
        : Tr("Inherited from Global");

    Border DefaultRouteRow(AppScope scope)
    {
        string route = policy.DefaultFor(scope == AppScope.Global ? null : scope.Id);
        string detail = DefaultRouteDetail(scope);
        var info = Info(Tr("Default"), detail);
        info.Margin = new Thickness();
        var title = (TextBlock)info.Children[0];
        var note = (TextBlock)info.Children[1];
        title.FontSize = 13;
        title.Foreground = Paint("Ink");
        note.FontSize = 12;
        note.Margin = new Thickness(0, 2, 0, 0);
        foreach (var label in new[] { title, note })
        {
            label.TextWrapping = TextWrapping.NoWrap;
            label.TextTrimming = TextTrimming.CharacterEllipsis;
            TooltipWhenTrimmed(label);
        }
        var symbol = Glyph(Network, 17, Paint("Muted"));
        var description = new DockPanel { Margin = new Thickness(0, 0, 16, 0) };
        AddRuleName(description, symbol, info);
        var badge = RouteBadge(route);
        TooltipWhenTrimmed((TextBlock)badge.Child);
        var edit = IconButton(
            Tr("Edit default route") + " · " + ScopeLabel(scope),
            Edit,
            () => EditDefaultRoute(scope),
            navigation: true
        );
        AutomationProperties.SetAutomationId(edit, "EditDefaultRoute." + scope.Id);
        AutomationProperties.SetItemStatus(edit, detail + " · " + RouteLabel(policy, route));
        var actions = RuleRowActions(edit);
        Grid.SetColumn(badge, 1);
        Grid.SetColumn(actions, 3);
        var cells = new Grid
        {
            ColumnDefinitions =
            {
                new(),
                new() { Width = BorderMetrics.RouteColumn },
                new() { Width = BorderMetrics.EnabledColumn },
                BorderMetrics.RuleActionsColumn(),
            },
            Children = { description, badge, actions },
        };
        var row = new Border
        {
            BorderBrush = Paint("Line"),
            BorderThickness = BorderMetrics.Top,
            Padding = new Thickness(
                BorderMetrics.InlineInset(BorderMetrics.ScopeDepth(scope) + 1),
                9,
                0,
                9
            ),
            Child = cells,
            Background = Brushes.Transparent,
        };
        Hover.SetKind(row, HoverKind.Row);
        return row;
    }
}
