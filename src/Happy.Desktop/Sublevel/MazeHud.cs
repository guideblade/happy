using System.Windows;
using System.Windows.Media;

namespace Happy.Desktop;

internal sealed partial class MazeView
{
    static readonly Brush Cream = Frozen(new SolidColorBrush(Color.FromRgb(238, 233, 215)));
    static readonly Brush Gold = Frozen(new SolidColorBrush(Color.FromRgb(255, 178, 102)));
    static readonly Brush Shade = Frozen(new SolidColorBrush(Color.FromArgb(205, 7, 14, 16)));
    static readonly Brush Edges = Frozen(
        new RadialGradientBrush
        {
            Center = new(.5, .44),
            GradientOrigin = new(.5, .44),
            RadiusX = .707,
            RadiusY = .707,
            GradientStops =
            {
                new GradientStop(Color.FromArgb(0, 1, 5, 7), .43),
                new GradientStop(Color.FromArgb(59, 1, 5, 7), .76),
                new GradientStop(Color.FromArgb(170, 0, 0, 0), 1.15),
            },
        }
    );
    static readonly Brush Borders = Frozen(
        new LinearGradientBrush
        {
            StartPoint = new(.5, 0),
            EndPoint = new(.5, 1),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(94, 2, 4, 7), 0),
                new GradientStop(Color.FromArgb(0, 2, 4, 7), .11),
                new GradientStop(Color.FromArgb(0, 1, 2, 4), .85),
                new GradientStop(Color.FromArgb(161, 1, 2, 4), 1),
            },
        }
    );
    static readonly Brush Lines = Frozen(
        new DrawingBrush(
            new GeometryDrawing(
                new SolidColorBrush(Color.FromArgb(18, 0, 0, 0)),
                null,
                new RectangleGeometry(new Rect(0, 2, 1, 1))
            )
        )
        {
            TileMode = TileMode.Tile,
            ViewboxUnits = BrushMappingMode.Absolute,
            ViewportUnits = BrushMappingMode.Absolute,
            Viewbox = new(0, 0, 1, 3),
            Viewport = new(0, 0, 1, 3),
        }
    );

    static Brush Frozen(Brush brush)
    {
        brush.Freeze();
        return brush;
    }

    readonly Dictionary<char, Geometry> glyphs = [];

    void MakeGlyphs(MazeLevel level)
    {
        // Match the original five-pixel HUD type, keeping physical key names unchanged.
        var letters = new Dictionary<char, byte[]>
        {
            ['А'] = [14, 17, 17, 31, 17, 17, 17],
            ['Б'] = [31, 16, 16, 30, 17, 17, 30],
            ['В'] = [30, 17, 17, 30, 17, 17, 30],
            ['Г'] = [31, 16, 16, 16, 16, 16, 16],
            ['Д'] = [6, 10, 10, 10, 10, 31, 17],
            ['Е'] = [31, 16, 16, 30, 16, 16, 31],
            ['З'] = [14, 17, 1, 6, 1, 17, 14],
            ['И'] = [17, 17, 19, 21, 25, 17, 17],
            ['К'] = [17, 18, 20, 24, 20, 18, 17],
            ['Л'] = [7, 9, 9, 9, 9, 9, 17],
            ['М'] = [17, 27, 21, 21, 17, 17, 17],
            ['О'] = [14, 17, 17, 17, 17, 17, 14],
            ['П'] = [31, 17, 17, 17, 17, 17, 17],
            ['Р'] = [30, 17, 17, 30, 16, 16, 16],
            ['С'] = [14, 17, 16, 16, 16, 17, 14],
            ['Т'] = [31, 4, 4, 4, 4, 4, 4],
            ['У'] = [17, 17, 17, 15, 1, 2, 28],
            ['Ф'] = [4, 14, 21, 21, 21, 14, 4],
            ['Х'] = [17, 17, 10, 4, 10, 17, 17],
            ['Ы'] = [17, 17, 17, 25, 21, 21, 25],
            ['Ь'] = [16, 16, 16, 30, 17, 17, 30],
            ['Я'] = [15, 17, 17, 15, 5, 9, 17],
        };
        foreach (var (key, rows) in level.Font.Concat(letters))
        {
            var pixels = new GeometryGroup();
            for (int y = 0; y < rows.Length; y++)
            for (int x = 0; x < 5; x++)
                if ((rows[y] & (16 >> x)) != 0)
                    pixels.Children.Add(new RectangleGeometry(new Rect(x, y, 1, 1)));
            pixels.Freeze();
            glyphs[key] = pixels;
        }
    }

    void Text(
        DrawingContext dc,
        string text,
        double x,
        double y,
        Brush brush,
        double scale = 1,
        bool shadow = true
    )
    {
        if (shadow)
            Text(dc, text, x + 1, y + 1, Shade, scale, false);
        dc.PushTransform(new MatrixTransform(scale, 0, 0, scale, x, y));
        foreach (var c in text)
        {
            if (glyphs.TryGetValue(c, out var shape))
                dc.DrawGeometry(brush, null, shape);
            dc.PushTransform(new TranslateTransform(6, 0));
        }
        for (int i = 0; i <= text.Length; i++)
            dc.Pop();
    }

    void Hint(DrawingContext dc, string caption, int x, bool active = false)
    {
        int w = caption.Length == 1 ? 14 : caption.Length * 6 + 11;
        dc.DrawRoundedRectangle(Shade, null, new Rect(x, 1, w, 15), 2, 2);
        dc.DrawRoundedRectangle(active ? Gold : Cream, null, new Rect(x, 0, w, 15), 2, 2);
        dc.DrawRoundedRectangle(active ? Gold : Shade, null, new Rect(x + 1, 1, w - 2, 13), 1, 1);
        Text(dc, caption, x + (caption.Length == 1 ? 4 : 6), 4, active ? Shade : Cream, 1, false);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var area = new Rect(RenderSize);
        dc.DrawRectangle(Brushes.Black, null, area);
        if (game == null || image == null)
            return;
        dc.DrawImage(image, area);
        dc.DrawRectangle(Edges, null, area);
        dc.DrawRectangle(Borders, null, area);
        dc.DrawRectangle(Lines, null, area);
        double mag = ActualWidth < 720 || ActualHeight < 465 ? 1 : 2;
        double w = ActualWidth / mag,
            h = ActualHeight / mag;
        double y = Math.Round(Math.Max(h * .047, 8)),
            right = Math.Round(w - Math.Max(w * .028, 9) - (35 + Tr("EXIT").Length * 6));
        exitArea = new Rect(
            (right - 3) * mag,
            (y - 3) * mag,
            (41 + Tr("EXIT").Length * 6) * mag,
            21 * mag
        );
        dc.PushTransform(new ScaleTransform(mag, mag));
        if (game.Seconds > 0)
            Text(
                dc,
                $"{game.Seconds / 60:00}:{game.Seconds % 60:00}",
                Math.Round(w / 2 - 29),
                y,
                Cream,
                2
            );
        dc.PushTransform(new TranslateTransform(right, y));
        Hint(dc, "ESC", 0);
        Text(dc, Tr("EXIT"), 36, 4, Cream);
        dc.Pop();
        if (last < noticeUntil)
            Text(
                dc,
                sound.Muted ? Tr("SOUND OFF") : Tr("SOUND ON"),
                Math.Round(w / 2 - 27),
                y + 24,
                Gold
            );
        if (stick != null || aim != null)
        {
            Text(
                dc,
                Tr("LEFT TO MOVE    DRAG RIGHT TO LOOK"),
                Math.Round(w / 2 - 3 * Tr("LEFT TO MOVE    DRAG RIGHT TO LOOK").Length),
                Math.Round(h - y - 11),
                Cream
            );
            if (stick != null)
            {
                var origin = new Point(stickOrigin.X / mag, stickOrigin.Y / mag);
                dc.DrawEllipse(Shade, null, origin, 42 / mag, 42 / mag);
                dc.DrawEllipse(
                    Cream,
                    null,
                    new Point(origin.X + movement.X * 34 / mag, origin.Y - movement.Y * 34 / mag),
                    12 / mag,
                    12 / mag
                );
            }
        }
        else
        {
            string action = IsMouseCaptured ? Tr("LOOK") : Tr("CLICK TO LOOK");
            dc.PushTransform(
                new TranslateTransform(
                    Math.Round(w / 2 - (215 + action.Length * 6) * .5),
                    Math.Round(h - y - 15)
                )
            );
            var keys = Keys();
            Hint(dc, "W", 0, (keys & MazeKeys.Forward) != 0);
            Hint(dc, "A", 16, (keys & MazeKeys.Left) != 0);
            Hint(dc, "S", 32, (keys & MazeKeys.Back) != 0);
            Hint(dc, "D", 48, (keys & MazeKeys.Right) != 0);
            Text(dc, Tr("MOVE"), 69, 4, Cream);
            Hint(dc, "SHIFT", 104, (keys & MazeKeys.Sprint) != 0);
            Text(dc, Tr("SPRINT"), 152, 4, Cream);
            dc.DrawRoundedRectangle(Cream, null, new Rect(199, 0, 10, 15), 2, 2);
            dc.DrawRoundedRectangle(Shade, null, new Rect(200, 1, 8, 13), 2, 2);
            dc.DrawRectangle(Gold, null, new Rect(203, 1, 2, 4));
            Text(dc, action, 216, 4, Cream);
            dc.Pop();
        }
        if (game.Finished)
        {
            dc.PushOpacity(game.Fade);
            dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, w, h));
            Text(dc, Tr("LIFT"), Math.Round(w / 2 - 12), h / 2 - 11, Gold);
            Text(
                dc,
                Tr("GOING UP"),
                Math.Round(w / 2 - 3 * Tr("GOING UP").Length),
                h / 2 + 4,
                Cream
            );
            dc.Pop();
        }
        dc.Pop();
    }
}
