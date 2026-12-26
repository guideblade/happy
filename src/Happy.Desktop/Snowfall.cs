using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace Happy.Desktop;

internal sealed class Snowfall : FrameworkElement
{
    const int Limit = 240;

    readonly record struct Flake(double X, double Offset, double Phase);

    readonly ContainerVisual layer = new();
    readonly DrawingVisual?[] sprites = new DrawingVisual?[Limit];
    readonly double[] positions = new double[Limit];
    int count;
    double lastFrame;
    Sway sway;

    // A damped spring driven by horizontal window acceleration. Each change in
    // position contributes a short lag and a smaller rebound. Integrate the
    // decay analytically so varying frame times cannot amplify the motion.
    internal struct Sway
    {
        const double Damping = 5,
            Frequency = 6,
            Response = .105,
            MaxShift = 18;
        double? previous;
        double offset;
        double rebound;

        internal double Step(double left, double deltaSeconds)
        {
            double dx = left - (previous ?? left);
            previous = double.IsFinite(left) ? left : null;
            if (!double.IsFinite(dx) || Math.Abs(dx) > 300 || deltaSeconds > .25)
                return offset = rebound = 0;

            if (Math.Abs(offset) + Math.Abs(rebound) < .005)
                offset = rebound = 0;
            else
            {
                var (sin, cos) = Math.SinCos(Frequency * deltaSeconds);
                double decay = Math.Exp(-Damping * deltaSeconds);
                (offset, rebound) = (
                    decay * (offset * cos + rebound * sin),
                    decay * (rebound * cos - offset * sin)
                );
            }

            offset = Math.Clamp(offset - Response * dx, -MaxShift, MaxShift);
            rebound = Math.Clamp(
                rebound + Response * dx * Damping / Frequency,
                -MaxShift,
                MaxShift
            );
            return offset;
        }
    }

    static readonly Brush[] Ice = [Tint(56), Tint(87), Tint(117)];

    // One arm per Python Turtle design. Build each sixfold brush only once.
    static readonly Brush[] Crystals =
    [
        Crystal("M0,0L8.66,5M4.68,2.7L8.44,1.33M4.68,2.7L5.37,6.64", 82),
        Crystal(
            "M0,0L9.78,2.08M3.62,0.77L5.67,-0.83M3.62,0.77L4.84,3.06M6.65,1.41L8.86,-0.31M6.65,1.41L7.97,3.89",
            96
        ),
        Crystal(
            "M0,0L6.69,7.43M2.88,3.2L7.67,3.03M2.88,3.2L2.21,7.95M5.09,5.65L7.08,5.58M5.09,5.65L4.81,7.63",
            110
        ),
    ];

    static Brush Crystal(string arm, byte alpha)
    {
        var shape = new GeometryGroup();
        for (int angle = 0; angle < 360; angle += 60)
        {
            var branch = Geometry.Parse(arm).Clone();
            branch.Transform = new RotateTransform(angle);
            shape.Children.Add(branch);
        }
        var pen = new Pen(Tint(alpha), 1.4)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
        };
        var brush = new DrawingBrush(new GeometryDrawing(null, pen, shape))
        {
            ViewboxUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(-12, -12, 24, 24),
        };
        brush.Freeze();
        return brush;
    }

    readonly Flake[] flakes = new Flake[Limit];
    readonly Stopwatch elapsed = new();
    readonly DispatcherTimer timer = new(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromMilliseconds(33),
    };
    Window? owner;

    public Snowfall()
    {
        AddVisualChild(layer);
        IsHitTestVisible = false;
        ClipToBounds = true;
        timer.Tick += (_, _) => Advance();
        IsVisibleChanged += (_, _) => Refresh();
        Loaded += (_, _) =>
        {
            owner = Window.GetWindow(this);
            if (owner != null)
                owner.StateChanged += StateChanged;
            SystemParameters.StaticPropertyChanged += PreferenceChanged;
            Refresh();
        };
        Unloaded += (_, _) =>
        {
            SystemParameters.StaticPropertyChanged -= PreferenceChanged;
            if (owner != null)
                owner.StateChanged -= StateChanged;
            owner = null;
            Stop();
        };
    }

    static Brush Tint(byte alpha)
    {
        var brush = new SolidColorBrush(Color.FromArgb(alpha, 239, 246, 255));
        brush.Freeze();
        return brush;
    }

    void StateChanged(object? sender, EventArgs e)
    {
        sway = default;
        Refresh();
    }

    void PreferenceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.ClientAreaAnimation))
            Refresh();
    }

    internal bool IsRunning => timer.IsEnabled;
    internal bool Preference { get; private set; } = true;
    double drainStart;
    internal bool IsDraining => !Preference && IsRunning;

    internal void SetEnabled(bool value)
    {
        if (Preference == value)
            return;
        Preference = value;
        if (IsDraining)
            drainStart = elapsed.Elapsed.TotalSeconds;
        Refresh();
    }

    internal static double? FallPosition(
        double origin,
        double distance,
        double height,
        bool draining
    )
    {
        if (draining && origin < 0)
            return null;
        double y = origin + distance;
        if (y < 0)
            return null;
        if (y < height)
            return y;
        return draining ? null : y % height;
    }

    internal Func<DateTime> LocalNow { get; set; } = () => DateTime.Now;

    internal static bool InSeason(DateTime localTime) =>
        localTime is { Month: 12, Day: >= 22 } or { Month: 1, Day: <= 12 };

    internal static bool ShouldAnimate(
        bool visible,
        WindowState state,
        bool motion,
        DateTime localTime
    ) => visible && state != WindowState.Minimized && motion && InSeason(localTime);

    internal void Refresh()
    {
        bool active = ShouldAnimate(
            IsLoaded && IsVisible,
            owner?.WindowState ?? WindowState.Normal,
            Motion.Enabled,
            LocalNow()
        );
        if (!Preference && !IsDraining)
            return;
        if (active == IsRunning)
            return;
        if (active)
        {
            elapsed.Start();
            timer.Start();
        }
        else
            Stop();
    }

    void Stop()
    {
        timer.Stop();
        elapsed.Reset();
        lastFrame = 0;
        sway = default;
        count = 0;
        layer.Children.Clear();
    }

    static double Speed(int index) => 15 + 9 * (index % Ice.Length);

    protected override int VisualChildrenCount => 1;

    protected override Visual GetVisualChild(int index) =>
        index == 0 ? layer : throw new ArgumentOutOfRangeException(nameof(index));

    // Record the shape once. Changing its offset neither invalidates layout nor redraws the layer.
    static DrawingVisual CreateSprite(int index)
    {
        var sprite = new DrawingVisual();
        using var drawing = sprite.RenderOpen();
        int depth = index % Ice.Length;
        if (index % 5 == 0)
        {
            double half = 12 * (.65 + .15 * depth);
            drawing.DrawRectangle(
                Crystals[depth],
                null,
                new Rect(-half, -half, 2 * half, 2 * half)
            );
        }
        else
        {
            double radius = .85 + .52 * depth;
            drawing.DrawEllipse(Ice[depth], null, new Point(), radius, radius);
        }
        return sprite;
    }

    void HideSprite(int index)
    {
        if (sprites[index] is { Parent: not null } sprite)
            layer.Children.Remove(sprite);
    }

    void Advance()
    {
        if (!IsRunning)
            return;

        double seconds = elapsed.Elapsed.TotalSeconds;
        double width = ActualWidth,
            viewportHeight = ActualHeight;

        bool draining = IsDraining;
        double delta = seconds - lastFrame;
        lastFrame = seconds;
        double shift = sway.Step(owner?.Left ?? 0, delta);
        if (!draining)
        {
            // New flakes wait above the window, including after a resize.
            int target = Math.Min(Limit, (int)(width * viewportHeight / 8950));
            for (int i = count; i < target; i++)
            {
                flakes[i] = new(
                    Random.Shared.NextDouble(),
                    Random.Shared.NextDouble(),
                    Random.Shared.NextDouble() * Math.Tau
                );
                positions[i] = i < 3 ? -i * 2 : -flakes[i].Offset * viewportHeight;
            }
            for (int i = target; i < count; i++)
                HideSprite(i);
            count = target;
        }
        double tail = draining ? seconds - drainStart : 0;
        bool drawn = false;
        for (int i = 0; i < count; i++)
        {
            var flake = flakes[i];
            bool crystal = i % 5 == 0;
            double margin = crystal ? 12 : 4;
            double height = viewportHeight + 2 * margin;
            double distance = delta * Speed(i);
            // Accelerate the last fall so even the slowest flakes clear within six seconds.
            if (draining)
                distance += height * tail * delta / 18;
            double origin = positions[i];
            if (FallPosition(origin, distance, height, draining) is not double position)
            {
                HideSprite(i);
                if (!draining)
                    positions[i] += distance;
                else if (origin >= 0)
                    positions[i] = -Math.Max(1, flake.Offset * height);
                continue;
            }
            positions[i] = position;
            drawn = true;
            double x =
                flake.X * width
                + 12 * Math.Sin(seconds * .6 + flake.Phase)
                + shift * (.6 + .2 * (i % Ice.Length));
            double y = position - margin;
            var sprite = sprites[i] ??= CreateSprite(i);
            sprite.Offset = new Vector(x, y);
            if (sprite.Parent == null)
                layer.Children.Add(sprite);
        }
        if (draining && !drawn)
            Stop();
    }
}
