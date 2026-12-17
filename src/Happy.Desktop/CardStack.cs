using System.Windows;
using System.Windows.Controls;

namespace Happy.Desktop;

// Only separate populated cards. A nested stack or an empty async slot
// must not add space at either end of the page.
public sealed class CardStack : Panel
{
    protected override Size MeasureOverride(Size availableSize)
    {
        var constraint = new Size(availableSize.Width, double.PositiveInfinity);
        double width = 0,
            height = 0;
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(constraint);
            var size = child.DesiredSize;
            width = Math.Max(width, size.Width);
            if (size.Height > 0)
                height += (height > 0 ? BorderMetrics.CardGap : 0) + size.Height;
        }
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double y = 0;
        foreach (UIElement child in InternalChildren)
        {
            double height = child.DesiredSize.Height;
            if (y > 0 && height > 0)
                y += BorderMetrics.CardGap;
            child.Arrange(new Rect(0, y, finalSize.Width, height));
            y += height;
        }
        return finalSize;
    }
}
