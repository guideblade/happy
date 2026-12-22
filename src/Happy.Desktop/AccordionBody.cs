using System.Windows;
using System.Windows.Controls;

namespace Happy.Desktop;

// Measure both sides of a switch against the same space for one open entry.
// A shrinking row must not reduce the next release's available reading height.
internal sealed class AccordionRows : Panel
{
    protected override Size MeasureOverride(Size available)
    {
        double headers = 0,
            height = 0,
            width = 0;
        foreach (Expander entry in InternalChildren)
            headers += BorderMetrics.AccordionHeaderHeight + entry.BorderThickness.Top;
        double body = Math.Max(0, available.Height - headers);
        foreach (Expander entry in InternalChildren)
        {
            var limit = BorderMetrics.AccordionHeaderHeight + entry.BorderThickness.Top + body;
            entry.Measure(new Size(available.Width, limit));
            height += entry.DesiredSize.Height;
            width = Math.Max(width, entry.DesiredSize.Width);
        }
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size size)
    {
        double top = 0;
        foreach (Expander entry in InternalChildren)
        {
            double height = entry.DesiredSize.Height;
            entry.Arrange(new Rect(0, top, size.Width, height));
            top += height;
        }
        return size;
    }
}

// Keep the notes at their reading width and height while the visible portion
// changes. Resizing the ScrollViewer on each frame would flash its scrollbar
// and cause wrapped lines to move during the transition.
public sealed class AccordionBody : Border
{
    public static readonly DependencyProperty IsOpenProperty = DependencyProperty.Register(
        nameof(IsOpen),
        typeof(bool),
        typeof(AccordionBody),
        new PropertyMetadata(false, (d, e) =>
            ((AccordionBody)d).SetOpen((bool)e.NewValue, Motion.Enabled)
        )
    );

    static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
        "Progress",
        typeof(double),
        typeof(AccordionBody),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsMeasure)
    );

    public bool IsOpen
    {
        get => (bool)GetValue(IsOpenProperty);
        set => SetValue(IsOpenProperty, value);
    }

    internal bool IsTransitioning { get; private set; }
    double fullHeight;

    public AccordionBody()
    {
        ClipToBounds = true;
        Visibility = Visibility.Collapsed;
    }

    internal void SetOpen(bool open, bool animate)
    {
        double from = (double)GetValue(ProgressProperty);
        double to = open ? 1 : 0;
        double opacity = IsVisible ? Opacity : Motion.RevealOpacity;
        IsHitTestVisible = open;
        IsTransitioning = animate && IsLoaded && from != to;
        Visibility = open || IsTransitioning ? Visibility.Visible : Visibility.Collapsed;
        SetValue(ProgressProperty, to);
        BeginAnimation(OpacityProperty, IsTransitioning ? Motion.Transition(opacity, to) : null);
        Motion.Play(
            this,
            ProgressProperty,
            IsTransitioning ? Motion.Transition(from, to) : null,
            () =>
            {
                IsTransitioning = false;
                if (!open)
                    Visibility = Visibility.Collapsed;
            }
        );
    }

    protected override Size MeasureOverride(Size constraint)
    {
        var size = base.MeasureOverride(constraint);
        fullHeight = size.Height;
        return new Size(size.Width, fullHeight * (double)GetValue(ProgressProperty));
    }

    protected override Size ArrangeOverride(Size size)
    {
        base.ArrangeOverride(new Size(size.Width, Math.Max(size.Height, fullHeight)));
        return size;
    }
}
