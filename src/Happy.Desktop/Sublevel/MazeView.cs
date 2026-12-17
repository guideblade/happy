using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Happy.Desktop;

internal sealed partial class MazeView : FrameworkElement, IDisposable
{
    readonly Window owner;
    readonly Action<MazeView, Exception?> close;
    readonly Stopwatch clock = new();
    readonly HashSet<Key> pressed = [];
    readonly MazeSound sound = new();
    MazePlay? game;
    MazeRenderer? renderer;
    WriteableBitmap? image;
    bool busy,
        disposed;
    Vector2 look;
    double last,
        noticeUntil;
    Point center,
        savedPointer,
        stickOrigin,
        previousTouch;
    TouchDevice? stick,
        aim;
    Vector2 movement;
    Rect exitArea;

    internal MazeView(Window owner, Action<MazeView, Exception?> close)
    {
        this.owner = owner;
        this.close = close;
        Cursor = Cursors.Cross;
        Focusable = true;
        ClipToBounds = true;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);
        owner.PreviewKeyDown += KeyPressed;
        owner.PreviewKeyUp += KeyReleased;
    }

    internal async Task StartAsync()
    {
        var level = await Task.Run(MazeLevel.Load);
        if (disposed)
            return;
        game = new MazePlay(level);
        MakeGlyphs(level);
        clock.Start();
        CompositionTarget.Rendering += Frame;
    }

    // Keep one render in flight. Only the dispatcher touches the presentation bitmap.
    async void Frame(object? sender, EventArgs args)
    {
        if (disposed || busy || game == null || ActualWidth < 1 || ActualHeight < 1)
            return;
        if (!IsVisible || owner.WindowState == WindowState.Minimized || !owner.IsActive)
        {
            ReleaseInput();
            return;
        }
        if (!clock.IsRunning)
            clock.Start();
        double now = clock.Elapsed.TotalSeconds;
        if (now - last < .014)
            return;
        busy = true;
        try
        {
            float aspect = (float)(ActualWidth / ActualHeight);
            int height = Math.Clamp((int)Math.Round(ActualHeight * .46), 260, 380);
            int width = Math.Clamp((int)Math.Round(aspect * height), 1, 896);
            var input = Keys();
            game.Advance(now - last, input, look, aspect, movement);
            last = now;
            look = default;
            if (game.Done)
            {
                close(this, null);
                return;
            }
            sound.Update(game);
            var scene = game;
            var target = renderer;
            if (target == null || target.Width != width || target.Height != height)
            {
                image = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgr32, null);
                target = null;
            }
            var drawn = await Task.Run(() =>
            {
                var frame = target ?? new MazeRenderer(scene.Level, width, height);
                frame.Draw(scene, DateTime.Now);
                return frame;
            });
            if (disposed)
                return;
            renderer = drawn;
            image!.WritePixels(new Int32Rect(0, 0, width, height), drawn.Pixels, width * 4, 0);
            InvalidateVisual();
        }
        catch (Exception ex)
        {
            if (!disposed)
                close(this, ex);
        }
        finally
        {
            busy = false;
        }
    }

    MazeKeys Keys()
    {
        var keys = MazeKeys.None;
        foreach (var key in pressed)
            keys |= key switch
            {
                Key.W or Key.Up => MazeKeys.Forward,
                Key.S or Key.Down => MazeKeys.Back,
                Key.A => MazeKeys.Left,
                Key.D => MazeKeys.Right,
                Key.Left => MazeKeys.TurnLeft,
                Key.Right => MazeKeys.TurnRight,
                Key.LeftShift or Key.RightShift => MazeKeys.Sprint,
                _ => MazeKeys.None,
            };
        return keys;
    }

    void KeyPressed(object sender, KeyEventArgs e)
    {
        if (e.Handled || e.Key == Key.System || Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            return;
        e.Handled = true;
        if (e.IsRepeat)
            return;
        if (e.Key == Key.M)
        {
            sound.Muted = !sound.Muted;
            noticeUntil = last + 2;
        }
        pressed.Add(e.Key);
    }

    void KeyReleased(object sender, KeyEventArgs e) => pressed.Remove(e.Key);

    protected override void OnTouchDown(TouchEventArgs e)
    {
        e.Handled = true;
        var p = e.GetTouchPoint(this).Position;
        if (exitArea.Contains(p))
        {
            close(this, null);
            return;
        }
        if (p.X < ActualWidth * .45 && stick == null && CaptureTouch(e.TouchDevice))
        {
            stick = e.TouchDevice;
            stickOrigin = p;
        }
        else if (aim == null && CaptureTouch(e.TouchDevice))
        {
            aim = e.TouchDevice;
            previousTouch = p;
        }
    }

    protected override void OnTouchMove(TouchEventArgs e)
    {
        e.Handled = true;
        var p = e.GetTouchPoint(this).Position;
        if (e.TouchDevice == stick)
        {
            var delta = p - stickOrigin;
            movement =
                new Vector2((float)delta.X, -(float)delta.Y) / Math.Max(38, (float)delta.Length);
        }
        if (e.TouchDevice == aim)
        {
            var delta = p - previousTouch;
            look += new Vector2((float)delta.X, -(float)delta.Y) * .005f;
            previousTouch = p;
        }
    }

    protected override void OnTouchUp(TouchEventArgs e)
    {
        e.Handled = true;
        if (e.TouchDevice.Captured == this)
            ReleaseTouchCapture(e.TouchDevice);
    }

    protected override void OnLostTouchCapture(TouchEventArgs e)
    {
        if (e.TouchDevice == stick)
        {
            stick = null;
            movement = default;
        }
        if (e.TouchDevice == aim)
            aim = null;
        base.OnLostTouchCapture(e);
    }

    [DllImport("user32.dll")]
    static extern bool SetCursorPos(int x, int y);

    bool CenterMouse()
    {
        center = PointToScreen(new Point(ActualWidth * .5, ActualHeight * .5));
        center = new Point(Math.Round(center.X), Math.Round(center.Y));
        return SetCursorPos((int)center.X, (int)center.Y);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (IsMouseCaptured || disposed)
            return;
        var pos = e.GetPosition(this);
        if (exitArea.Contains(pos))
        {
            close(this, null);
            return;
        }
        if (!owner.IsActive || !CaptureMouse())
            return;
        savedPointer = PointToScreen(pos);
        Cursor = Cursors.None;
        if (!CenterMouse())
            ReleaseMouseCapture();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!IsMouseCaptured || !owner.IsActive || disposed)
            return;
        var delta = PointToScreen(e.GetPosition(this)) - center;
        if (delta.LengthSquared < .5)
            return;
        look += new Vector2((float)delta.X, -(float)delta.Y) * .00225f;
        if (!CenterMouse())
            ReleaseMouseCapture();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        Cursor = Cursors.Cross;
        base.OnLostMouseCapture(e);
    }

    internal void ReleaseInput()
    {
        if (stick != null || aim != null)
            ReleaseAllTouchCaptures();
        pressed.Clear();
        look = default;
        clock.Stop();
        sound.Paused = true;
        if (IsMouseCaptured)
        {
            ReleaseMouseCapture();
            if (owner.IsActive && owner.IsVisible)
                SetCursorPos((int)savedPointer.X, (int)savedPointer.Y);
        }
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        CompositionTarget.Rendering -= Frame;
        owner.PreviewKeyDown -= KeyPressed;
        owner.PreviewKeyUp -= KeyReleased;
        ReleaseInput();
        sound.Dispose();
        image = null;
        renderer = null;
        game = null;
    }
}
