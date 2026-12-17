using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Happy.Desktop;

internal sealed class LogoClicks
{
    readonly Queue<long> times = new();
    long last;

    internal void Reset() => times.Clear();

    internal bool Record(long now)
    {
        if (now - last > 1200)
            Reset();
        last = now;
        while (times.TryPeek(out long first) && now - first > 20000)
            times.Dequeue();
        times.Enqueue(now);
        if (times.Count < 67)
            return false;
        Reset();
        return true;
    }
}

internal sealed class SublevelHost
{
    readonly Window owner;
    readonly Image face;
    readonly Border overlay;
    readonly FrameworkElement[] panes;
    readonly LogoClicks clicks = new();
    IInputElement? previousFocus;
    MazeView? current;

    internal SublevelHost(Window owner, Image face, Border overlay, params FrameworkElement[] panes)
    {
        this.owner = owner;
        this.face = face;
        this.overlay = overlay;
        overlay.SetValue(FocusCues.SuppressRingProperty, true);
        this.panes = panes;

        owner.PreviewMouseDown += (_, e) =>
        {
            if (e.OriginalSource != face || e.ChangedButton != MouseButton.Left)
                clicks.Reset();
        };
        face.MouseLeftButtonDown += (_, e) =>
        {
            if (OnFace(e))
                e.Handled = face.CaptureMouse();
            else
                clicks.Reset();
        };
        face.MouseLeftButtonUp += Released;
        owner.Deactivated += (_, _) =>
        {
            clicks.Reset();
            current?.ReleaseInput();
        };
        owner.PreviewKeyDown += (_, e) =>
        {
            if (current is { } view && e.Key == Key.Escape)
            {
                e.Handled = true;
                Close(view);
            }
        };
        owner.IsVisibleChanged += (_, _) =>
        {
            if (!owner.IsVisible && current is { } view)
                Close(view);
        };
        owner.Closed += (_, _) =>
        {
            if (current is { } view)
                Close(view);
        };
    }

    bool OnFace(MouseEventArgs e)
    {
        var p = e.GetPosition(face);
        double x = p.X / face.ActualWidth - .5,
            y = p.Y / face.ActualHeight - .5;
        return x * x + y * y <= .25;
    }

    async void Released(object sender, MouseButtonEventArgs e)
    {
        if (!face.IsMouseCaptured)
            return;
        e.Handled = true;
        face.ReleaseMouseCapture();
        if (!OnFace(e))
        {
            clicks.Reset();
            return;
        }
        await ClickAsync(Environment.TickCount64);
    }

    internal async Task ClickAsync(long now)
    {
        if (current != null || !clicks.Record(now))
            return;

        previousFocus = Keyboard.FocusedElement;
        overlay.Visibility = Visibility.Visible;
        overlay.Focus();
        // Keep layout, selection, scroll positions and all page instances alive.
        foreach (var pane in panes)
            pane.Visibility = Visibility.Hidden;

        var view = new MazeView(owner, Close);
        current = view;
        try
        {
            overlay.Child = view;
            await view.StartAsync();
            if (current == view && owner.IsActive)
                view.Focus();
        }
        catch (Exception error)
        {
            Close(view, error);
        }
    }

    void Close(MazeView view, Exception? error = null)
    {
        if (current != view)
            return;
        current = null;
        view.Dispose();
        overlay.Child = null;
        overlay.Visibility = Visibility.Collapsed;
        foreach (var pane in panes)
            pane.Visibility = Visibility.Visible;
        if (
            previousFocus is UIElement { IsVisible: true, IsEnabled: true } target
            && owner.IsActive
        )
            target.Focus();
        previousFocus = null;
        if (error != null && owner.IsVisible)
            MessageBox.Show(
                owner,
                Ru
                    ? $"Не удалось отобразить сцену ({error.GetType().Name}, 0x{error.HResult:X8})."
                    : $"Could not display the scene ({error.GetType().Name}, 0x{error.HResult:X8}).",
                "Happy"
            );
    }
}
