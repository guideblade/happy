using System.Windows;
using System.Windows.Controls;

namespace Happy.Desktop;

// Keep selection in the group editor's model, including matches scrolled out of view.
// Only create checkboxes for rules requested by the virtualizing panel.
public sealed class RuleItems : ItemsControl
{
    internal Func<Rule, FrameworkElement> CreateRow { get; set; } = null!;

    protected override void PrepareContainerForItemOverride(DependencyObject element, object item)
    {
        if (item is Rule rule)
            ((ContentPresenter)element).Content = CreateRow(rule);
        else
            base.PrepareContainerForItemOverride(element, item);
    }

    protected override void ClearContainerForItemOverride(DependencyObject element, object item)
    {
        if (item is Rule)
            ((ContentPresenter)element).Content = null;
        else
            base.ClearContainerForItemOverride(element, item);
    }
}
