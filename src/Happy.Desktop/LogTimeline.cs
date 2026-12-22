using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Happy.Desktop;

// The viewport can be scrolled independently of the selected instant or period.
// A null right edge follows the clock. Pinning freezes both the time and view.
public sealed class LogTimeline : FrameworkElement
{
    const double Left = 34,
        Right = 30;
    const int ScrollSteps = 6,
        DefaultMinutes = 30;
    DateTimeOffset earliest,
        latest;
    DateTimeOffset? marker,
        second,
        right;
    DateTimeOffset previousStart;
    static readonly DependencyProperty PanProgressProperty = DependencyProperty.Register(
        "PanProgress",
        typeof(double),
        typeof(LogTimeline),
        new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsRender)
    );
    DateTimeOffset? dragAnchor;
    double dragPosition;
    bool extending;
    double? hover;
    readonly List<(DateTimeOffset From, DateTimeOffset To)> recorded = [];
    IReadOnlyList<LogLevel> activity = [];
    PlotCurves? curves;
    IReadOnlyList<DateTimeOffset> landmarks = [];
    IReadOnlyList<LogAppUpdate> updates = [];
    internal event Action<DateTimeOffset?, DateTimeOffset?>? Selected;
    internal event Action? ViewChanged;
    static readonly int[] Spans = [1, 2, 5, 10, 15, 30, 60];
    TimeSpan requested = TimeSpan.FromMinutes(DefaultMinutes);

    // Retention and marker protection can extend the scroll range. Only a
    // zoom gesture changes the requested width of the visible time slice.
    bool Fits => requested >= latest - earliest;
    TimeSpan Span => Fits && latest > earliest ? latest - earliest : requested;
    internal int Minutes => (int)Math.Ceiling(Span.TotalMinutes);
    internal bool Following => marker == null && right == null;
    internal DateTimeOffset End => right ?? latest;
    internal DateTimeOffset Start => End - Span;
    double WidthOfPlot => Math.Max(1, ActualWidth - Left - Right);

    protected override AutomationPeer OnCreateAutomationPeer() => new TimelinePeer(this);

    sealed class TimelinePeer(LogTimeline owner)
        : FrameworkElementAutomationPeer(owner),
            IRangeValueProvider
    {
        LogTimeline Plot => (LogTimeline)Owner;

        protected override string GetClassNameCore() => nameof(LogTimeline);

        protected override AutomationControlType GetAutomationControlTypeCore() =>
            AutomationControlType.Slider;

        public override object? GetPattern(PatternInterface patternInterface) =>
            patternInterface == PatternInterface.RangeValue
                ? this
                : base.GetPattern(patternInterface);

        protected override string GetHelpTextCore() =>
            Ru
                ? "Секунды от начала истории. Стрелки меняют время, Ctrl + Shift + стрелки выделяют период. Плюс и минус меняют масштаб. End возвращает к последним данным."
                : "Seconds from the start of history. Arrow keys change time, Ctrl+Shift+arrows select a period, plus and minus zoom, and End follows the latest data.";

        protected override string GetItemStatusCore()
        {
            if (Plot.latest == default)
                return "";
            string Format(DateTimeOffset value) =>
                value.ToLocalTime().ToString("G", DisplayCulture);
            var anchor = Plot.marker ?? Plot.latest;
            if (Plot.second is not { } tip)
            {
                var update = Plot.NearestEvent(anchor).Update;
                return update == null ? Format(anchor) : update.Label + " · " + Format(update.At);
            }
            return anchor <= tip
                ? $"{Format(anchor)} – {Format(tip)}"
                : $"{Format(tip)} – {Format(anchor)}";
        }

        public double Minimum => 0;
        public double Maximum => (Plot.latest - Plot.earliest).TotalSeconds;
        public double SmallChange => 1;
        public double LargeChange => 60;
        public double Value => ((Plot.marker ?? Plot.latest) - Plot.earliest).TotalSeconds;
        public bool IsReadOnly => !Plot.IsEnabled || Plot.latest == default;

        public void SetValue(double value)
        {
            if (!Plot.IsEnabled)
                throw new ElementNotEnabledException();
            if (Plot.latest == default)
                throw new InvalidOperationException();
            if (!double.IsFinite(value) || value < Minimum || value > Maximum)
                throw new ArgumentOutOfRangeException(nameof(value));
            if (value == Maximum)
                Plot.Follow();
            else
                Plot.SelectTime(Plot.earliest.AddSeconds(value));
        }
    }

    double Fraction(double x) => Math.Clamp((x - Left) / WidthOfPlot, 0, 1);

    double X(DateTimeOffset time) => Left + (time - Start) / Span * WidthOfPlot;

    DateTimeOffset TimeAt(double fraction) => Start + Span * fraction;

    // Align to wall-clock quarters, then advance by elapsed time. Converting
    // each tick separately preserves skipped and repeated hours at DST changes.
    internal static IEnumerable<DateTimeOffset> QuarterHours(
        DateTimeOffset start,
        DateTimeOffset end,
        TimeZoneInfo zone
    )
    {
        var step = TimeSpan.FromMinutes(15);
        long remainder = TimeZoneInfo.ConvertTime(start, zone).Ticks % step.Ticks;
        var first = remainder == 0 ? start : start.AddTicks(step.Ticks - remainder);
        for (var at = first; at <= end; at += step)
            yield return TimeZoneInfo.ConvertTime(at, zone);
    }

    // The graph and shared ticks jump straight to the new viewport. Only
    // ticks that cross an edge travel, with one x for both line and label.
    internal static IEnumerable<(DateTimeOffset Time, double X)> Dividers(
        DateTimeOffset before,
        DateTimeOffset start,
        TimeSpan span,
        double width,
        double progress
    )
    {
        foreach (var time in QuarterHours(start, start + span, TimeZoneInfo.Local))
        {
            double x = (time - start) / span * width;
            if (progress < 1 && (time < before || time > before + span))
            {
                double edge = time < before ? -40 : width + 40;
                x += (edge - x) * Math.Pow(1 - progress, 3);
            }
            yield return (time, x);
        }
        if (progress >= 1)
            yield break;
        foreach (var time in QuarterHours(before, before + span, TimeZoneInfo.Local))
        {
            if (time >= start && time <= start + span)
                continue;
            double x = (time - before) / span * width;
            double edge = time < start ? -40 : width + 40;
            yield return (time, x + (edge - x) * progress * progress);
        }
    }

    internal void Clear()
    {
        recorded.Clear();
        activity = [];
        curves = null;
        landmarks = [];
        updates = [];
        EndDrag();
        marker = second = right = null;
        BeginAnimation(PanProgressProperty, null);
        requested = TimeSpan.FromMinutes(DefaultMinutes);
        InvalidateVisual();
    }

    // Older hourly files only contain decisions. Draw the same two minutes
    // each decision contributes to the table, leaving unobserved gaps blank.
    internal void Restore(LogRecording recording)
    {
        if (recording.Entries.Length == 0)
            return;
        var live = recorded.ToArray();
        recorded.Clear();
        int mark = 0;
        foreach (var entry in recording.Entries)
        {
            while (mark < recording.Landmarks.Length && recording.Landmarks[mark] <= entry.Seen)
                mark++;
            var end = entry.Seen + LogHistory.Window;
            if (mark < recording.Landmarks.Length && recording.Landmarks[mark] < end)
                end = recording.Landmarks[mark];
            Include(entry.Seen, end);
        }
        foreach (var (from, to) in live)
            Include(from, to);
    }

    void Include(DateTimeOffset from, DateTimeOffset to)
    {
        if (recorded.Count > 0 && recorded[^1].To >= from)
        {
            var last = recorded[^1];
            recorded[^1] = (last.From < from ? last.From : from, last.To > to ? last.To : to);
        }
        else
            recorded.Add((from, to));
    }

    // Leave holes for periods when the observer was stopped or disconnected.
    internal void Record(DateTimeOffset now, DateTimeOffset oldest, bool live, TrafficEntry[] batch)
    {
        recorded.RemoveAll(r => r.To < oldest);
        if (!live && batch.Length == 0)
            return;
        var from = batch.Length == 0 ? now : batch.Min(e => e.Seen);
        if (recorded.Count > 0 && recorded[^1].To >= from.AddSeconds(-2) && recorded[^1].To < from)
            from = recorded[^1].To;
        Include(from, now);
    }

    internal bool RecordedAt(DateTimeOffset time, DateTimeOffset? from = null) =>
        recorded.Any(r => time >= r.From && (from ?? time) <= r.To);

    internal void Display(LogHistory history, DateTimeOffset now, DateTimeOffset last)
    {
        var peer = UIElementAutomationPeer.FromElement(this) as TimelinePeer;
        double oldValue = peer?.Value ?? 0,
            oldMaximum = peer?.Maximum ?? 0;
        earliest = history.Oldest(now);
        latest = last;
        marker = history.Marker;
        second = history.SecondMarker;
        var levels = history.Activity;
        if (!ReferenceEquals(levels, activity))
        {
            if (curves is { } cached && !SamePlot(cached, levels))
                curves = null;
            activity = levels;
        }
        landmarks = history.Landmarks;
        updates = history.Updates;
        SetView(right);
        if (peer != null && oldMaximum != peer.Maximum)
            peer.RaisePropertyChangedEvent(
                RangeValuePatternIdentifiers.MaximumProperty,
                oldMaximum,
                peer.Maximum
            );
        if (peer != null && oldValue != peer.Value)
            peer.RaisePropertyChangedEvent(
                RangeValuePatternIdentifiers.ValueProperty,
                oldValue,
                peer.Value
            );
    }

    void SetView(DateTimeOffset? desired)
    {
        var minimum = earliest + Span;
        right =
            desired == null || desired >= latest || minimum >= latest ? null
            : desired < minimum ? minimum
            : desired;
        if (marker != null)
            right ??= latest;
        ViewChanged?.Invoke();
        InvalidateVisual();
    }

    internal void Follow()
    {
        EndDrag();
        right = null;
        BeginAnimation(PanProgressProperty, null);
        Selected?.Invoke(null, null);
    }

    internal void Seek(double fraction)
    {
        dragPosition = Math.Clamp(fraction, 0, 1);
        var time = TimeAt(dragPosition);
        if (extending && dragAnchor is { } anchor)
            Selected?.Invoke(anchor, time);
        else
            Selected?.Invoke(time, null);
    }

    internal void BeginDrag(double fraction, bool shift)
    {
        // Capture the original pin before a plain press moves it. With live
        // time off screen, start a new interval at the press instead.
        dragAnchor = marker ?? (latest > End ? TimeAt(fraction) : latest);
        extending = shift;
        Seek(fraction);
    }

    internal void SetShift(bool shift)
    {
        if (dragAnchor == null || extending == shift)
            return;
        extending = shift;
        Seek(dragPosition);
    }

    internal void EndDrag()
    {
        dragAnchor = null;
        extending = false;
    }

    void SelectTime(DateTimeOffset time, bool extend = false)
    {
        time =
            time < earliest ? earliest
            : time > latest ? latest
            : time;
        if (time < Start || time > End)
            SetView(time + Span * .5);
        if (extend)
            Selected?.Invoke(marker ?? latest, time);
        else
            Selected?.Invoke(time, null);
    }

    internal void Scroll(double notches, bool zoom)
    {
        if (notches == 0)
            return;
        if (!zoom)
        {
            if (Fits)
                return;
            var before = Start;
            SetView(End - Span * (notches / ScrollSteps));
            if (before != Start)
            {
                previousStart = before;
                BeginAnimation(
                    PanProgressProperty,
                    Motion.Enabled && IsLoaded
                        ? new DoubleAnimation(0, 1, Motion.Duration)
                        {
                            FillBehavior = FillBehavior.Stop,
                        }
                        : null
                );
            }
            // The time under a held pointer changes even without MouseMove.
            // Resolve it against the new, clamped viewport.
            if (dragAnchor != null)
                Seek(dragPosition);
            return;
        }

        if (Fits && notches < 0)
            return;
        var minutes = Span.TotalMinutes;
        int next =
            notches > 0
                ? Spans.LastOrDefault(m => m < minutes, Spans[0])
                : Spans.FirstOrDefault(m => m > minutes, Spans[^1]);
        if (next == minutes)
            return;
        BeginAnimation(PanProgressProperty, null);
        requested = TimeSpan.FromMinutes(next);
        // Center the pin within the new span. SetView clamps at either history
        // boundary, and a null marker keeps the right edge following the clock.
        var center =
            marker is { } anchor && second is { } other ? anchor + (other - anchor) * .5 : marker;
        SetView(center + Span * .5);
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        Scroll(e.Delta / 120.0, Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
        e.Handled = true;
    }

    bool Dragging(MouseEventArgs e) =>
        dragAnchor != null && IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed;

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        if (CaptureMouse())
            BeginDrag(
                Fraction(e.GetPosition(this).X),
                Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)
            );
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var fraction = Fraction(e.GetPosition(this).X);
        HoverAt(fraction);
        if (Dragging(e))
            Seek(fraction);
    }

    internal void HoverAt(double? fraction)
    {
        hover = fraction;
        InvalidateVisual();
    }

    (DateTimeOffset? Time, LogAppUpdate? Update) NearestEvent(DateTimeOffset time)
    {
        double distance = 7;
        DateTimeOffset? nearest = null;
        LogAppUpdate? update = null;
        void Consider(DateTimeOffset at, LogAppUpdate? item)
        {
            if (at < Start || at > End)
                return;
            double pixels = Math.Abs((at - time) / Span * WidthOfPlot);
            if (pixels > distance)
                return;
            distance = pixels;
            nearest = at;
            update = item;
        }
        foreach (var at in landmarks)
            Consider(at, null);
        foreach (var item in updates)
            Consider(item.At, item);
        return (nearest, update);
    }

    (DateTimeOffset? Time, LogAppUpdate? Update) HoveredEvent =>
        hover is { } fraction ? NearestEvent(TimeAt(fraction)) : default;

    internal DateTimeOffset? HoveredLandmark => HoveredEvent.Time;
    internal LogAppUpdate? HoveredUpdate => HoveredEvent.Update;

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (IsMouseCaptured)
        {
            SetShift(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
            EndDrag();
            ReleaseMouseCapture();
        }
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        EndDrag();
        base.OnLostMouseCapture(e);
    }

    protected override void OnMouseLeave(MouseEventArgs e) => HoverAt(null);

    protected override void OnKeyUp(KeyEventArgs e)
    {
        if (e.Key is Key.LeftShift or Key.RightShift)
            SetShift(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        base.OnKeyUp(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (latest == default)
            return;
        switch (e.Key)
        {
            case Key.LeftShift:
            case Key.RightShift:
                SetShift(true);
                return;
            case Key.Left:
            case Key.Right:
                bool extend = Keyboard.Modifiers.HasFlag(ModifierKeys.Control | ModifierKeys.Shift);
                var next = ((extend ? second : null) ?? marker ?? latest).AddSeconds(
                    (e.Key == Key.Left ? -1 : 1)
                        * (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 60 : 1)
                );
                SelectTime(next, extend);
                break;
            case Key.Home:
                SetView(earliest + Span);
                Selected?.Invoke(earliest, null);
                break;
            case Key.End:
                Follow();
                break;
            case Key.Add:
            case Key.OemPlus:
            case Key.Subtract:
            case Key.OemMinus:
                Scroll(e.Key is Key.Add or Key.OemPlus ? 1 : -1, true);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    sealed record PlotCurves(
        DateTimeOffset Start,
        DateTimeOffset End,
        Size Viewport,
        int Peak,
        StreamGeometry Total,
        StreamGeometry Direct,
        StreamGeometry DirectAndBlocked
    );

    static int After(IReadOnlyList<LogLevel> levels, DateTimeOffset time)
    {
        int lo = 0,
            hi = levels.Count;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (levels[mid].Time <= time)
                lo = mid + 1;
            else
                hi = mid;
        }
        return lo;
    }

    // At the left edge only the carried counts matter. Inside the plot, even
    // a step that leaves the height unchanged can affect the next rounded bend.
    (LogLevel Initial, int First, int End) VisibleLevels(IReadOnlyList<LogLevel> levels)
    {
        int first = After(levels, Start);
        LogLevel initial = first == 0 ? default : levels[first - 1] with { Time = default };
        return (initial, first, After(levels, End));
    }

    bool SameViewport(PlotCurves cached) =>
        cached.Start == Start && cached.End == End && cached.Viewport == RenderSize;

    bool SamePlot(PlotCurves cached, IReadOnlyList<LogLevel> levels)
    {
        if (!SameViewport(cached))
            return false;
        var old = VisibleLevels(activity);
        var next = VisibleLevels(levels);
        int count = old.End - old.First;
        if (old.Initial != next.Initial || count != next.End - next.First)
            return false;
        for (int i = 0; i < count; i++)
            if (activity[old.First + i] != levels[next.First + i])
                return false;
        return true;
    }

    // Selection and hover do not change the activity snapshot. Keep just one viewport,
    // drawing recording gaps, animated dividers and markers separately.
    PlotCurves GetCurves(double top, double bottom)
    {
        if (curves is { } cached && SameViewport(cached))
            return cached;

        var start = Start;
        var until = End;
        var (initial, lo, end) = VisibleLevels(activity);
        int peak = Math.Max(initial.Count, 2);
        for (int i = lo; i < end; i++)
            peak = Math.Max(peak, activity[i].Count);
        peak += peak % 2;
        double Y(double level) => bottom - (bottom - top) * level / peak;

        double width = WidthOfPlot;
        var span = until - start;
        double Position(DateTimeOffset time) => Left + (time - start) / span * width;

        // Height counts executables. The two coloured bands divide that height
        // by the shares of all observed connections, including unidentified ones.
        var curve = Curve(s => s.Count);
        var direct = Curve(s => s.Total == 0 ? 0 : s.Count * (double)s.Direct / s.Total);
        var both = Curve(s =>
            s.Total == 0 ? 0 : s.Count * (double)(s.Direct + s.Blocked) / s.Total
        );
        curve.Freeze();
        direct.Freeze();
        both.Freeze();
        return curves = new PlotCurves(start, until, RenderSize, peak, curve, direct, both);

        StreamGeometry Curve(Func<LogLevel, double> value)
        {
            var shape = new StreamGeometry();
            using var path = shape.Open();
            double y = Y(value(initial)),
                previous = Left;
            path.BeginFigure(new Point(Left, bottom), true, false);
            path.LineTo(new Point(Left, y), false, false);
            for (int i = lo; i < end; i++)
            {
                double target = Y(value(activity[i]));
                if (target == y)
                    continue;
                double x = Position(activity[i].Time);
                double next = i + 1 < end ? Position(activity[i + 1].Time) : Left + width;
                // Rounding is capped by half of each adjoining step.
                double direction = Math.Sign(target - y);
                double radius = Math.Min(3, Math.Abs(target - y) / 2);
                double enter = Math.Min(radius, (x - previous) / 2);
                double exit = Math.Min(radius, (next - x) / 2);
                path.LineTo(new Point(x - enter, y), true, false);
                path.QuadraticBezierTo(
                    new Point(x, y),
                    new Point(x, y + enter * direction),
                    true,
                    false
                );
                path.LineTo(new Point(x, target - exit * direction), true, false);
                path.QuadraticBezierTo(
                    new Point(x, target),
                    new Point(x + exit, target),
                    true,
                    false
                );
                previous = x;
                y = target;
            }
            path.LineTo(new Point(Left + width, y), true, false);
            path.LineTo(new Point(Left + width, bottom), false, false);
            return shape;
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (ActualWidth < 100 || ActualHeight < 48 || latest == default)
            return;
        var muted = (Brush)FindResource("Muted");
        var line = new Pen((Brush)FindResource("Line"), 1);
        var accent = (Brush)FindResource("AccentIcon");
        var tick = new Pen(accent, 2);
        double top = 9,
            bottom = ActualHeight - 23;
        var face = new Typeface(
            AppFonts.Technical,
            FontStyles.Normal,
            FontWeights.Normal,
            FontStretches.Normal
        );
        FormattedText Label(string value, Brush color) =>
            new(
                value,
                DisplayCulture,
                FlowDirection.LeftToRight,
                face,
                11,
                color,
                VisualTreeHelper.GetDpi(this).PixelsPerDip
            );
        void Line(Pen pen, double x, double y, double x2, double y2) =>
            dc.DrawLine(pen, new Point(x, y), new Point(x2, y2));

        var plot = GetCurves(top, bottom);
        int peak = plot.Peak;
        for (int i = 0; i <= peak; i += peak / 2)
        {
            double y = bottom - (bottom - top) * i / peak;
            var label = Label(i.ToString(), muted);
            dc.DrawText(label, new Point(Left - label.Width - 10, y - label.Height / 2));
            Line(line, Left, y, Left + WidthOfPlot, y);
        }
        var progress = (double)GetValue(PanProgressProperty);
        var dividers = Dividers(previousStart, Start, Span, WidthOfPlot, progress).ToArray();
        dc.PushClip(new RectangleGeometry(new Rect(Left - 18, bottom, WidthOfPlot + 36, 23)));
        double lastLabel = double.NegativeInfinity;
        foreach (var (time, position) in dividers.OrderBy(d => d.X))
        {
            double x = Left + position;
            if (x - lastLabel < 48)
                continue;
            lastLabel = x;
            var label = Label(time.ToString("HH:mm"), muted);
            dc.DrawText(label, new Point(x - label.Width / 2, bottom + 7));
        }
        dc.Pop();
        foreach (var (_, position) in dividers)
            if (position >= 0 && position <= WidthOfPlot)
                Line(line, Left + position, top, Left + position, bottom);

        var blue = (Brush)FindResource("DirectText");
        var red = (Brush)FindResource("DangerText");
        var outline = new Pen(muted, 1.5) { LineJoin = PenLineJoin.Round };
        foreach (var (from, to) in recorded)
        {
            double a = Math.Max(Left, X(from)),
                b = Math.Min(Left + WidthOfPlot, X(to));
            if (a >= b)
                continue;
            dc.PushClip(new RectangleGeometry(new Rect(a, 0, b - a, bottom + 2)));
            dc.PushOpacity(.14);
            dc.DrawGeometry(muted, null, plot.Total);
            dc.Pop();
            dc.PushClip(plot.Total);
            dc.PushOpacity(.68);
            dc.DrawGeometry(red, null, plot.DirectAndBlocked);
            dc.DrawGeometry(blue, null, plot.Direct);
            dc.Pop();
            dc.Pop();
            dc.DrawGeometry(null, outline, plot.Total);
            dc.Pop();
        }

        // Rule applications stay neutral, including when the playhead crosses one.
        var landmark = new Pen(muted, 1.5) { DashStyle = DashStyles.Dash };
        foreach (var time in landmarks)
        {
            if (time < Start || time > End)
                continue;
            double x = X(time);
            Line(landmark, x, top, x, bottom);
            dc.PushTransform(new RotateTransform(45, x, bottom));
            dc.DrawRoundedRectangle(muted, null, new Rect(x - 3, bottom - 3, 6, 6), 1, 1);
            dc.Pop();
        }
        // Updates share the neutral guide, with an up arrow in place of the diamond.
        foreach (var update in updates)
        {
            if (update.At < Start || update.At > End)
                continue;
            double x = X(update.At);
            Line(landmark, x, top, x, bottom - 8);
            var arrow = new Pen((Brush)FindResource("Ink"), 1.7)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
            };
            Line(arrow, x, bottom - 5, x, bottom + 4);
            Line(arrow, x - 4, bottom - 1, x, bottom - 5);
            Line(arrow, x + 4, bottom - 1, x, bottom - 5);
        }
        void DrawMarker(DateTimeOffset selected)
        {
            if (selected < Start || selected > End)
                return;
            double x = X(selected);
            Line(tick, x, top, x, bottom);
            dc.DrawEllipse(accent, null, new Point(x, top), 4.5, 4.5);
        }
        var selected = marker ?? latest;
        if (second is { } other)
        {
            double a = Math.Max(Left, Math.Min(X(selected), X(other)));
            double b = Math.Min(Left + WidthOfPlot, Math.Max(X(selected), X(other)));
            if (a < b)
            {
                dc.PushOpacity(.14);
                dc.DrawRectangle(accent, null, new Rect(a, top, b - a, bottom - top));
                dc.Pop();
            }
            DrawMarker(other);
        }
        DrawMarker(selected);
        if (hover is { } fraction && !IsMouseCaptured)
        {
            var (at, update) = HoveredEvent;
            var time = at ?? TimeAt(fraction);
            double x = X(time);
            if (!at.HasValue)
                Line(new Pen(muted, 1), x, top, x, bottom);
            var text = time.ToLocalTime().ToString("HH:mm");
            if (at.HasValue)
                text = (update?.Label ?? Tr("Rules applied")) + " · " + text;
            var label = Label(text, (Brush)FindResource("Ink"));
            double w = label.Width + 14;
            double left = Math.Clamp(x - w / 2, 0, Math.Max(0, ActualWidth - w));
            dc.DrawRoundedRectangle(
                (Brush)FindResource("SelectedFill"),
                null,
                new Rect(left, 0, w, 21),
                6,
                6
            );
            dc.DrawText(label, new Point(left + 7, (21 - label.Height) / 2));
        }
    }
}
