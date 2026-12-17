using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace Happy.Desktop;

// A decorative connection indicator. No packet sampling or network callbacks.
public sealed class SignalRibbon : FrameworkElement
{
    const int Steps = 14,
        Lines = 24;
    const double SecondsPerWidth = 30;
    readonly DispatcherTimer frames = new(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromMilliseconds(1000.0 / 30),
    };
    readonly Stopwatch elapsed = new();
    Pen[] pens = CreatePens();
    Window? host;
    bool connected;

    public SignalRibbon()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        frames.Tick += (_, _) => InvalidateVisual();
        Loaded += (_, _) =>
        {
            AccentTheme.Current.PropertyChanged += Recolor;
            Recolor();
            host = Window.GetWindow(this);
            if (host != null)
                host.StateChanged += Update;
            SystemParameters.StaticPropertyChanged += Update;
            Update();
        };
        IsVisibleChanged += (_, _) => Update();
        Unloaded += (_, _) =>
        {
            AccentTheme.Current.PropertyChanged -= Recolor;
            if (host != null)
                host.StateChanged -= Update;
            SystemParameters.StaticPropertyChanged -= Update;
            host = null;
            Update();
        };
    }

    internal void SetConnected(bool value)
    {
        connected = value;
        Update();
    }

    void Update(object? sender = null, EventArgs? args = null)
    {
        bool animate =
            connected
            && IsVisible
            && host != null
            && host.WindowState != WindowState.Minimized
            && SystemParameters.ClientAreaAnimation;
        if (animate == frames.IsEnabled)
            return;
        if (animate)
        {
            elapsed.Start();
            frames.Start();
        }
        else
        {
            frames.Stop();
            elapsed.Stop();
        }
    }

    void Recolor(object? sender = null, EventArgs? args = null)
    {
        pens = CreatePens();
        InvalidateVisual();
    }

    static Pen[] CreatePens() =>
        [
            Stroke(AccentTheme.Current.Tint(.23), .56, .78),
            Stroke(AccentTheme.Current.Icon, .55, .78),
            Stroke(AccentTheme.Current.Tint(.82), .65, .82),
        ];

    static Pen Stroke(Color ink, double opacity, double thickness)
    {
        var clear = Color.FromArgb(0, ink.R, ink.G, ink.B);
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 0),
            Opacity = opacity,
        };
        brush.GradientStops.Add(new(clear, 0));
        brush.GradientStops.Add(new(ink, .28));
        brush.GradientStops.Add(new(ink, .78));
        brush.GradientStops.Add(new(clear, 1));
        var pen = new Pen(brush, thickness);
        pen.Freeze();
        return pen;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double width = ActualWidth,
            h = ActualHeight;
        if (width < 1 || h < 1)
            return;
        double offset = elapsed.Elapsed.TotalSeconds / SecondsPerWidth;
        // Sample every strand at the same shifted position so the whole ribbon travels right.
        Span<double> mid = stackalloc double[Steps + 3],
            spread = stackalloc double[Steps + 3],
            bend = stackalloc double[Steps + 3];
        for (int i = 0; i < mid.Length; i++)
        {
            double a = Math.Tau * ((i - 1d) / Steps - offset);
            double twist = 1.26 * a + .47;
            mid[i] = h * (.5 + .135 * Math.Sin(1.37 * a - .88) + .058 * Math.Cos(2.3 * a));
            spread[i] = h * (.235 * Math.Cos(twist) + .055 * Math.Sin(a));
            bend[i] = h * .09 * Math.Sin(twist);
        }
        double dx = width / Steps;
        Span<double> y = stackalloc double[Steps + 3];
        for (int layer = 0; layer < pens.Length; layer++)
        {
            var mesh = new StreamGeometry();
            using (var path = mesh.Open())
            {
                for (int line = layer; line < Lines; line += pens.Length)
                {
                    double t = 2d * line / (Lines - 1) - 1;
                    for (int i = 0; i < y.Length; i++)
                        y[i] = mid[i] + t * spread[i] + (1 - t * t) * bend[i];
                    path.BeginFigure(new Point(0, y[1]), false, false);
                    for (int i = 1; i <= Steps; i++)
                    {
                        path.BezierTo(
                            new Point((i - 2d / 3) * dx, y[i] + (y[i + 1] - y[i - 1]) / 6),
                            new Point((i - 1d / 3) * dx, y[i + 1] - (y[i + 2] - y[i]) / 6),
                            new Point(i * dx, y[i + 1]),
                            true,
                            true
                        );
                    }
                }
            }
            mesh.Freeze();
            dc.DrawGeometry(null, pens[layer], mesh);
        }
    }
}
