using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Happy.Desktop;

public partial class Shell
{
    static string LogAppUnit(int count) =>
        Ru ? Plural(count, " приложение", " приложения", " приложений")
        : count == 1 ? " app"
        : " apps";

    sealed class ScopeHeader(bool apps) : Border
    {
        public bool Russian { get; } = Ru;
        public TextBlock Count { get; } = new();

        public void Update(bool first, int count)
        {
            BorderThickness = first ? new Thickness() : BorderMetrics.Top;
            Count.Text = apps
                ? count.ToString("N0", DisplayCulture) + LogAppUnit(count)
                : RuleCountText(count);
            AutomationProperties.SetItemStatus(Child, Count.Text);
        }
    }

    ScopeHeader ScopeHeading(
        AppScope scope,
        bool first,
        int count,
        bool apps,
        Action? toggle = null,
        bool expanded = true
    )
    {
        var frame = new ScopeHeader(apps) { BorderBrush = Paint("Line") };
        var cells = apps
            ? LogRow.Columns()
            : new Grid
            {
                ColumnDefinitions =
                {
                    new(),
                    new() { Width = BorderMetrics.RouteColumn },
                    new() { Width = BorderMetrics.EnabledColumn },
                    BorderMetrics.RuleActionsColumn(),
                },
            };
        string name = ScopeLabel(scope);
        var label = LogText(name);
        label.FontWeight = FontWeights.SemiBold;
        label.FontSize = 14;
        if (scope == AppScope.Global || scope == AppScope.Unknown)
            label.FontFamily = AppFonts.Body;
        var heading = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
        heading.Margin = new Thickness(
            BorderMetrics.NestedOffset(BorderMetrics.ScopeDepth(scope)),
            0,
            0,
            0
        );
        cells.Children.Add(heading);
        frame.Count.Style = Theme("Meta");
        frame.Count.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(frame.Count, 1);
        cells.Children.Add(frame.Count);
        cells.MinHeight = 42;
        cells.Margin = new Thickness(
            BorderMetrics.TableInset,
            0,
            apps ? BorderMetrics.TableInset : 0,
            0
        );
        if (toggle == null)
            frame.Child = cells;
        else
        {
            var button = new Button
            {
                Style = Theme("BareButton"),
                ClickMode = ClickMode.Press,
                Padding = new Thickness(),
                Content = cells,
            };
            var arrow = Glyph(ClosedSymbol, BorderMetrics.DisclosureSize, Paint("Muted"));
            arrow.RenderTransformOrigin = new Point(.5, .5);
            heading.Children.Add(arrow);
            void Show()
            {
                arrow.RenderTransform = new RotateTransform(expanded ? 90 : 0);
                arrow.Margin = BorderMetrics.DisclosureMargin(expanded);
                AutomationProperties.SetName(
                    button,
                    (expanded ? Tr("Collapse ") : Tr("Expand ")) + name
                );
            }
            Show();
            button.Click += (_, _) =>
            {
                expanded = !expanded;
                Show();
                toggle();
            };
            frame.Child = button;
            Hover.SetKind(frame, HoverKind.Row);
        }
        heading.Children.Add(label);
        frame.Update(first, count);
        return frame;
    }
}
