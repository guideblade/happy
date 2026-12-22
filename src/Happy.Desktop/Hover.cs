using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace Happy.Desktop;

public enum HoverKind
{
    None,
    Item,
    Row,
    Check,
    Switch,
    Thumb,
    Swatch,
}

// Each hovered item owns its highlight until its exit animation completes.
// A neighboring item can light up immediately while the previous one fades.
public sealed class Hover
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.RegisterAttached(
        "Kind",
        typeof(HoverKind),
        typeof(Hover),
        new PropertyMetadata(HoverKind.None)
    );

    public static HoverKind GetKind(DependencyObject item) =>
        (HoverKind)item.GetValue(KindProperty);

    public static void SetKind(DependencyObject item, HoverKind kind) =>
        item.SetValue(KindProperty, kind);

    readonly Dictionary<FrameworkElement, Highlight> highlights = [];
    bool canHover;
    Point? contact;

    internal Hover()
    {
        InputManager.Current.PreProcessInput += BeforeInput;
        EventManager.RegisterClassHandler(
            typeof(Window),
            UIElement.PreviewTouchDownEvent,
            new EventHandler<TouchEventArgs>((_, _) => Contact()),
            true
        );
        EventManager.RegisterClassHandler(
            typeof(FrameworkElement),
            Mouse.MouseEnterEvent,
            new MouseEventHandler(Enter),
            true
        );
        EventManager.RegisterClassHandler(
            typeof(FrameworkElement),
            Mouse.MouseLeaveEvent,
            new MouseEventHandler(Leave),
            true
        );
        EventManager.RegisterClassHandler(
            typeof(ScrollViewer),
            ScrollViewer.ScrollChangedEvent,
            new ScrollChangedEventHandler(Scrolled),
            true
        );
        Application.Current.Deactivated += (_, _) => Clear();
    }

    void BeforeInput(object sender, PreProcessInputEventArgs e)
    {
        var input = e.StagingItem.Input;
        // WPF promotes pen and touch input to mouse events on hybrid devices.
        // Only an in-air pen or an actual mouse/trackpad should leave a hover.
        if (
            input is TouchEventArgs
            || input is StylusEventArgs { StylusDevice.InAir: false }
            || input.RoutedEvent == Stylus.StylusOutOfRangeEvent
        )
        {
            Contact();
            return;
        }
        if (input is not MouseEventArgs mouse)
            return;
        if (
            mouse.StylusDevice is { } stylus
            && (!stylus.InAir || stylus.TabletDevice.Type == TabletDeviceType.Touch)
        )
        {
            Contact();
            return;
        }
        if (
            !canHover
            && (
                mouse.RoutedEvent == Mouse.PreviewMouseMoveEvent
                || mouse.RoutedEvent == Mouse.PreviewMouseDownEvent
                || mouse.RoutedEvent == Mouse.PreviewMouseWheelEvent
            )
        )
        {
            if (
                contact != null
                && contact == FocusCues.PointerPosition()
                && mouse.RoutedEvent == Mouse.PreviewMouseMoveEvent
            )
                return;
            contact = null;
            canHover = true;
            Refresh();
        }
    }

    void Contact()
    {
        contact = FocusCues.PointerPosition();
        canHover = false;
        Clear();
    }

    void Scrolled(object sender, ScrollChangedEventArgs e)
    {
        if (
            canHover
            && sender == e.OriginalSource
            && (e.HorizontalChange != 0 || e.VerticalChange != 0)
        )
            Refresh((ScrollViewer)sender);
    }

    void Refresh(ScrollViewer? scrolled = null)
    {
        if (Mouse.PrimaryDevice.ActiveSource?.RootVisual is UIElement root)
            UpdateAt(root, Mouse.GetPosition(root), scrolled);
    }

    // Scrolling can change the hit target without moving the pointer. Use the
    // new layout straight away, before WPF replays its mouse enter/leave events.
    internal void UpdateAt(UIElement root, Point point, ScrollViewer? scrolled = null)
    {
        var hit = root.InputHitTest(point) as DependencyObject;
        while (hit is FrameworkContentElement text)
            hit = text.Parent;
        if (hit is Visual child && (scrolled == null || scrolled.IsAncestorOf(child)))
        {
            for (
                var node = hit;
                node is Visual visual && node != scrolled;
                node = VisualTreeHelper.GetParent(visual)
            )
                if (visual is FrameworkElement item)
                    Show(item);
        }
        if (scrolled == null)
            return;
        // Scrolling moves or recycles the elements beneath a stationary pointer.
        // Don't carry an old row's hover onto its replacement.
        foreach (var item in highlights.Keys.ToArray())
        {
            if (!scrolled.IsAncestorOf(item))
                continue;
            if (hit is Visual current && (item == current || item.IsAncestorOf(current)))
                continue;
            Remove(item);
        }
    }

    void Enter(object sender, MouseEventArgs e)
    {
        if (canHover)
            Show((FrameworkElement)sender);
    }

    void Show(FrameworkElement item)
    {
        var kind = GetKind(item);
        if (kind == HoverKind.None || !item.IsEnabled || !item.IsVisible)
            return;
        if (highlights.TryGetValue(item, out var existing))
        {
            existing.Enter();
            return;
        }
        var layer = AdornerLayer.GetAdornerLayer(item);
        if (layer == null)
            return;
        highlights.Add(item, new Highlight(item, kind, layer));
        item.IsVisibleChanged += VisibilityChanged;
    }

    void VisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is false)
            Remove((FrameworkElement)sender);
    }

    void Leave(object sender, MouseEventArgs e)
    {
        var item = (FrameworkElement)sender;
        if (highlights.TryGetValue(item, out var band))
            band.Exit(() => Remove(item));
    }

    void Clear()
    {
        foreach (var item in highlights.Keys.ToArray())
            Remove(item);
    }

    void Remove(FrameworkElement item)
    {
        if (highlights.Remove(item, out var band))
        {
            item.IsVisibleChanged -= VisibilityChanged;
            band.Detach();
        }
    }

    internal sealed class Highlight : Adorner
    {
        static readonly Brush Fill = new SolidColorBrush(Color.FromArgb(19, 255, 255, 255));
        static readonly Pen SwatchRing = new(
            new SolidColorBrush(Color.FromRgb(0x77, 0x77, 0x7F)),
            BorderMetrics.Width
        );
        readonly AdornerLayer layer;
        readonly HoverKind kind;

        internal Highlight(FrameworkElement item, HoverKind kind, AdornerLayer layer)
            : base(item)
        {
            this.kind = kind;
            this.layer = layer;
            IsHitTestVisible = false;
            IsClipEnabled = true;
            layer.Add(this);
        }

        internal void Enter()
        {
            // Cancel only this item's pending removal and reveal its full base opacity.
            if (HasAnimatedProperties)
                Motion.Play(this, OpacityProperty, null);
        }

        internal void Exit(Action remove)
        {
            if (!Motion.Enabled)
                remove();
            else if (!HasAnimatedProperties)
                Motion.Play(this, OpacityProperty, Motion.Transition(1, 0), remove);
        }

        internal void Detach()
        {
            Motion.Play(this, OpacityProperty, null);
            layer.Remove(this);
        }

        protected override void OnRender(DrawingContext dc)
        {
            var outline = BorderMetrics.OutlineTarget((FrameworkElement)AdornedElement);
            var rect = new Rect(
                outline.TranslatePoint(new Point(), AdornedElement),
                outline.RenderSize
            );
            // Paint the interior, including its padding. A row can gain or lose
            // a divider when filtering changes which row is first.
            var edge = outline switch
            {
                Border border => border.BorderThickness,
                Control control => control.BorderThickness,
                _ => default,
            };
            if (rect.Width <= edge.Left + edge.Right || rect.Height <= edge.Top + edge.Bottom)
                return;
            // Uniform rounded frames use the same inset curve as SmoothBorder.
            double inset = 0;
            if (kind is (HoverKind.Item or HoverKind.Check) && edge == new Thickness(edge.Left))
                inset = edge.Left;
            else if (edge != default)
                rect = new Rect(
                    rect.Left + edge.Left,
                    rect.Top + edge.Top,
                    rect.Width - edge.Left - edge.Right,
                    rect.Height - edge.Top - edge.Bottom
                );
            if (kind == HoverKind.Swatch)
            {
                double r = (Math.Min(rect.Width, rect.Height) - SwatchRing.Thickness) / 2;
                if (r > 0)
                    dc.DrawEllipse(
                        null,
                        SwatchRing,
                        new Point(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2),
                        r,
                        r
                    );
                return;
            }
            if (kind is HoverKind.Item or HoverKind.Check)
            {
                dc.DrawGeometry(
                    Fill,
                    null,
                    SmoothBorder.Outline(rect, BorderMetrics.OutlineRadius(outline), inset)
                );
                return;
            }
            // Switches and scrollbar thumbs stay pill-shaped. Table rows meet the frame.
            double radius = kind == HoverKind.Row ? 0 : Math.Min(rect.Width, rect.Height) / 2;
            dc.DrawRoundedRectangle(Fill, null, rect, radius, radius);
        }
    }
}
