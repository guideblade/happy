using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Happy.Desktop;

// A single pixel scroller contains headers, disclosures and fixed two-line rows.
// Reserve the full height of each long group so opening a tall subscription
// never changes the estimated height of the other groups while scrolling.
internal sealed class RuleRows : Panel
{
    const int Overscan = 3;
    readonly ScrollViewer viewer;
    readonly int count;
    readonly Func<int, FrameworkElement> create;
    readonly List<int> indices = [];
    double rowHeight;

    internal RuleRows(ScrollViewer viewer, int count, Func<int, FrameworkElement> create)
    {
        this.viewer = viewer;
        this.count = count;
        this.create = create;
        Loaded += (_, _) =>
        {
            viewer.ScrollChanged += OnScroll;
            UpdateRows();
        };
        Unloaded += (_, _) => viewer.ScrollChanged -= OnScroll;

        Insert(0, 0);
    }

    void Insert(int slot, int index)
    {
        indices.Insert(slot, index);
        Children.Insert(slot, create(index));
    }

    void OnScroll(object sender, ScrollChangedEventArgs e)
    {
        if (e.OriginalSource == viewer)
            UpdateRows();
    }

    void UpdateRows()
    {
        if (
            !IsVisible
            || rowHeight <= 0
            || viewer.Content is not Visual content
            || !content.IsAncestorOf(this)
        )
            return;

        double top = viewer.VerticalOffset - TransformToAncestor(content).Transform(new Point()).Y;
        // Keep one measured row even when the whole group is outside the viewport.
        int first = Math.Clamp((int)Math.Floor(top / rowHeight) - Overscan, 0, count - 1);
        int last = Math.Clamp(
            (int)Math.Ceiling((top + viewer.ViewportHeight) / rowHeight) + Overscan,
            1,
            count
        );
        for (int i = indices.Count - 1; i >= 0; i--)
        {
            if ((indices[i] < first || indices[i] >= last) && !Children[i].IsKeyboardFocusWithin)
            {
                indices.RemoveAt(i);
                Children.RemoveAt(i);
            }
        }
        int slot = 0;
        for (int index = first; index < last; index++)
        {
            while (slot < indices.Count && indices[slot] < index)
                slot++;
            if (slot == indices.Count || indices[slot] != index)
                Insert(slot, index);
            slot++;
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (UIElement row in Children)
            row.Measure(availableSize);
        rowHeight = Children[0].DesiredSize.Height;
        return new Size(Children[0].DesiredSize.Width, count * rowHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        for (int i = 0; i < indices.Count; i++)
            Children[i].Arrange(new Rect(0, indices[i] * rowHeight, finalSize.Width, rowHeight));
        return finalSize;
    }
}
