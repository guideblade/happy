using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Happy.Desktop;

// Uses Border's layout and brushes. CornerRadius describes the outside of the frame.
public sealed class SmoothBorder : Border
{
    protected override void OnRender(DrawingContext dc)
    {
        double width = BorderThickness.Left;
        double radius = CornerRadius.TopLeft;
        if (
            BorderThickness != new Thickness(width)
            || CornerRadius != new CornerRadius(radius)
            || radius == 0
        )
        {
            base.OnRender(dc);
            return;
        }

        var bounds = new Rect(RenderSize);
        if (width > 0 && BorderBrush != null)
        {
            var pen = new Pen(BorderBrush, width);
            var stroke = Outline(bounds, radius, width / 2);
            // An opaque stroke hides the edge of the fill. With translucent
            // borders the fill must stop at the inner edge or a second line shows.
            if (BorderBrush is SolidColorBrush { Color.A: 255, Opacity: 1 })
            {
                dc.DrawGeometry(Background, pen, stroke);
                return;
            }
            dc.DrawGeometry(null, pen, stroke);
        }
        if (Background != null)
            dc.DrawGeometry(Background, null, Outline(bounds, radius, width));
    }

    // Two mirrored cubics per corner. The first two controls lie on the straight
    // edge, so curvature starts at zero. The halves share a 45 degree tangent.
    internal static Geometry Outline(Rect bounds, double radius, double inset = 0)
    {
        if (Math.Min(bounds.Width, bounds.Height) <= 2 * inset)
            return Geometry.Empty;

        // Each corner extends 1.5 radii along both edges. Short controls meet
        // in the middle. Inset the diagonal along its normal to keep rings aligned.
        double reach = Math.Min(1.5 * radius, Math.Min(bounds.Width, bounds.Height) / 2);
        double unit = reach / 6 - inset * (1 - Math.Sqrt(.5));
        bounds.Inflate(-inset, -inset);
        if (unit <= 0)
            return new RectangleGeometry(bounds);

        var x = new Vector(unit, 0);
        var y = new Vector(0, unit);
        var shape = new StreamGeometry();
        using (var path = shape.Open())
        {
            void Corner(Point tip, Vector incoming, Vector outgoing)
            {
                path.LineTo(tip + 6 * incoming, true, true);
                path.BezierTo(
                    tip + 4 * incoming,
                    tip + 2 * incoming,
                    tip + incoming + outgoing,
                    true,
                    true
                );
                path.BezierTo(
                    tip + 2 * outgoing,
                    tip + 4 * outgoing,
                    tip + 6 * outgoing,
                    true,
                    true
                );
            }

            path.BeginFigure(bounds.TopLeft + 6 * x, true, true);
            Corner(bounds.TopRight, -x, y);
            Corner(bounds.BottomRight, -y, -x);
            Corner(bounds.BottomLeft, x, -y);
            Corner(bounds.TopLeft, y, x);
        }
        shape.Freeze();
        return shape;
    }
}
