using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace Happy.Desktop;

// One input mode for the editor, its modal windows and dropdowns. Never change
// the actual focus, tab order, caret or selection when the input device changes.
internal sealed class FocusCues
{
    // A surface that handles keys itself can opt out without losing keyboard focus.
    internal static readonly DependencyProperty SuppressRingProperty =
        DependencyProperty.RegisterAttached(
            "SuppressRing",
            typeof(bool),
            typeof(FocusCues),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits)
        );

    bool keyboard;
    Point? pointer;
    AdornerLayer? layer;
    Ring? ring;

    internal FocusCues()
    {
        var input = InputManager.Current;
        input.PreProcessInput += BeforeInput;
        input.PostProcessInput += AfterInput;
        Application.Current.Deactivated += (_, _) => Hide();
        // WPF can route touch events directly, without a promoted mouse click.
        EventManager.RegisterClassHandler(
            typeof(Window),
            UIElement.PreviewTouchDownEvent,
            new EventHandler<TouchEventArgs>((_, _) => Hide()),
            true
        );
    }

    void BeforeInput(object sender, PreProcessInputEventArgs e)
    {
        var input = e.StagingItem.Input;
        if (input is KeyEventArgs key && key.RoutedEvent == Keyboard.PreviewKeyDownEvent)
        {
            var modifiers = Keyboard.Modifiers;
            bool shortcut =
                key.InputSource?.RootVisual is Shell shell
                && (
                    shell.IsIpShortcut(key.Key, modifiers)
                    || shell.IsSidebarShortcut(key.Key, modifiers)
                    || shell.IsEarlyUpdatesKey(key.Key, modifiers, Keyboard.FocusedElement)
                );
            PreviewKey(Keyboard.FocusedElement, key.Key, shortcut);
        }
        else if (
            input.RoutedEvent == Mouse.PreviewMouseDownEvent
            || input.RoutedEvent == Mouse.PreviewMouseWheelEvent
            || input.RoutedEvent == Stylus.PreviewStylusDownEvent
            || input.RoutedEvent == UIElement.PreviewTouchDownEvent
        )
        {
            Hide();
        }
        else if (
            keyboard
            && input.RoutedEvent == Mouse.PreviewMouseMoveEvent
            && PointerPosition() is Point now
        )
        {
            // WPF replays MouseMove during layout and when a dialog appears.
            // Only an actual change of screen coordinates switches input mode.
            if (pointer != now)
                Hide();
            pointer = now;
        }
    }

    internal void PreviewKey(IInputElement? focus, Key key, bool shortcut)
    {
        // Page shortcuts preserve the existing focus and any genuine tab cue.
        if (
            keyboard
            || shortcut
            || key
                is Key.LeftShift
                    or Key.RightShift
                    or Key.LeftCtrl
                    or Key.RightCtrl
                    or Key.LWin
                    or Key.RWin
        )
            return;
        ShowForKeyboard(focus);
    }

    internal static Point? PointerPosition()
    {
        if (
            Mouse.PrimaryDevice.ActiveSource?.RootVisual is not UIElement root
            || PresentationSource.FromVisual(root) == null
        )
            return null;
        return root.PointToScreen(Mouse.GetPosition(root));
    }

    void Hide()
    {
        keyboard = false;
        Update(null);
    }

    void AfterInput(object sender, ProcessInputEventArgs e)
    {
        var input = e.StagingItem.Input;
        if (
            keyboard
            && (
                input.RoutedEvent == Keyboard.GotKeyboardFocusEvent
                || input.RoutedEvent == Keyboard.LostKeyboardFocusEvent
            )
        )
            ShowForKeyboard(Keyboard.FocusedElement);
    }

    internal void ShowForKeyboard(IInputElement? focus)
    {
        if (focus is DependencyObject target && (bool)target.GetValue(SuppressRingProperty))
        {
            Hide();
            return;
        }

        if (!keyboard)
        {
            keyboard = true;
            pointer = PointerPosition();
        }
        Update(focus);
    }

    void Update(IInputElement? focus)
    {
        if (ring != null)
        {
            if (ReferenceEquals(ring.AdornedElement, focus))
                return;
            layer!.Remove(ring);
            ring = null;
            layer = null;
        }
        if (focus is not FrameworkElement target || target is Window || !target.IsVisible)
            return;
        layer = AdornerLayer.GetAdornerLayer(target);
        if (layer == null)
            return;
        ring = new Ring(target);
        layer.Add(ring);
    }

    sealed class Ring : Adorner
    {
        readonly Pen stroke;

        public Ring(FrameworkElement element)
            : base(element)
        {
            var brush =
                element.TryFindResource("AccentText") as Brush ?? SystemColors.HighlightBrush;
            stroke = new Pen(brush, BorderMetrics.Width);
            IsHitTestVisible = false;
            IsClipEnabled = true;
            Focusable = false;
        }

        protected override void OnRender(DrawingContext dc)
        {
            var target = BorderMetrics.OutlineTarget((FrameworkElement)AdornedElement);
            var rect = new Rect(
                target.TranslatePoint(new Point(), AdornedElement),
                target.RenderSize
            );
            if (rect.Width <= stroke.Thickness || rect.Height <= stroke.Thickness)
                return;
            double inset = stroke.Thickness / 2;
            if (target is ToggleButton)
            {
                rect.Inflate(-inset, -inset);
                dc.DrawRoundedRectangle(null, stroke, rect, rect.Height / 2, rect.Height / 2);
                return;
            }
            dc.DrawGeometry(
                null,
                stroke,
                SmoothBorder.Outline(rect, BorderMetrics.OutlineRadius(target), inset)
            );
        }
    }
}
