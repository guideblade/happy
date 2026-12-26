using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Happy.Desktop;

internal static class Motion
{
    internal const double RevealOpacity = .58;
    internal static readonly Duration Duration = new(TimeSpan.FromMilliseconds(110));
    internal static readonly CubicEase Ease = new() { EasingMode = EasingMode.EaseOut };

    internal static bool Enabled => SystemParameters.ClientAreaAnimation;

    internal static DoubleAnimation Transition(double from, double to) =>
        new(from, to, Duration) { EasingFunction = Ease, FillBehavior = FillBehavior.Stop };

    // Replacing a WPF animation doesn't stop its old clock from firing Completed.
    // Only the most recent transition can remove content or finish a dismissal.
    static readonly DependencyProperty PendingProperty = DependencyProperty.RegisterAttached(
        "Pending",
        typeof(DoubleAnimation),
        typeof(Motion)
    );

    internal static void Play(
        FrameworkElement element,
        DependencyProperty property,
        DoubleAnimation? animation,
        Action? completed = null
    )
    {
        element.ClearValue(PendingProperty);
        if (animation != null && completed != null)
        {
            element.SetValue(PendingProperty, animation);
            animation.Completed += (_, _) =>
            {
                if (element.GetValue(PendingProperty) != animation)
                    return;
                element.ClearValue(PendingProperty);
                completed();
            };
        }
        element.BeginAnimation(property, animation);
    }

    internal static void Reveal(FrameworkElement element)
    {
        Play(
            element,
            UIElement.OpacityProperty,
            Enabled && element.IsLoaded ? Transition(RevealOpacity, 1) : null
        );
    }

    internal static void Dismiss(FrameworkElement element)
    {
        if (element.GetValue(PendingProperty) != null)
            return;
        if (!Enabled || !element.IsVisible)
        {
            element.Visibility = Visibility.Collapsed;
            return;
        }
        var fade = Transition(element.Opacity, 0);
        Play(element, UIElement.OpacityProperty, fade, () =>
            element.Visibility = Visibility.Collapsed
        );
    }

    internal static void Show(FrameworkElement element)
    {
        if (element.Visibility == Visibility.Visible && element.GetValue(PendingProperty) == null)
            return;
        element.Visibility = Visibility.Visible;
        Reveal(element);
    }

    internal static void SlideThumb(FrameworkElement thumb)
    {
        if (!Enabled || !thumb.IsVisible || VisualTreeHelper.GetParent(thumb) is not Grid track)
            return;
        double distance = track.ActualWidth - thumb.ActualWidth;
        double from = thumb.HorizontalAlignment == HorizontalAlignment.Right ? -distance : distance;
        if (thumb.RenderTransform is TranslateTransform previous)
            from += previous.X;
        var offset = new TranslateTransform();
        thumb.RenderTransform = offset;
        offset.BeginAnimation(TranslateTransform.XProperty, Transition(from, 0));
    }

    internal static void Dialog(Window window, FrameworkElement content)
    {
        content.Loaded += (_, _) => Reveal(content);
        bool closing = false,
            finished = false;
        window.Closing += (_, e) =>
        {
            if (window is EditorDialog { Writing: true })
            {
                e.Cancel = true;
                return;
            }
            if (finished || !Enabled || !window.IsVisible || window.Dispatcher.HasShutdownStarted)
                return;
            e.Cancel = true;
            if (closing)
                return;
            closing = true;
            content.IsEnabled = false;
            var fade = Transition(content.Opacity, 0);
            fade.Completed += (_, _) =>
            {
                finished = true;
                if (window.IsVisible)
                    window.Close();
            };
            content.BeginAnimation(UIElement.OpacityProperty, fade);
        };
    }

    internal static void Disclose(StackPanel body, bool open, RotateTransform arrow)
    {
        // Group layout and its indicator change in the same frame. Animating the
        // height would remeasure the whole table on each tick, even for cached rows.
        arrow.Angle = open ? 90 : 0;
        body.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
    }
}
