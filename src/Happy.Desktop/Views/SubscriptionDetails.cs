using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using ShapePath = System.Windows.Shapes.Path;

namespace Happy.Desktop;

public partial class Shell
{
    static string DataSize(long bytes)
    {
        string[] units = Ru
            ? ["Б", "КБ", "МБ", "ГБ", "ТБ", "ПБ", "ЭБ"]
            : ["B", "KB", "MB", "GB", "TB", "PB", "EB"];
        double size = bytes;
        int unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }
        return size.ToString("0.##", DisplayCulture) + "\u00a0" + units[unit];
    }

    internal static (double Remaining, string Label, string Details)? Quota(SubscriptionInfo info)
    {
        string used = info.UsedBytes is long bytes ? Tr("Used ") + DataSize(bytes) : "";
        if (info.TotalBytes == 0)
            return (1, "∞", Tr("Unlimited traffic") + (used == "" ? "" : "\n" + used));
        if (info.TotalBytes is not > 0 || info.UsedBytes == null)
            return null;

        long total = info.TotalBytes.Value;
        long left = Math.Max(0, total - info.UsedBytes.Value);
        double remaining = (double)left / total;
        string label = (remaining * 100).ToString("0", DisplayCulture);
        string percent = remaining is > 0 and < .01 ? "<1%" : label + "%";
        return (
            remaining,
            label,
            Tr("Remaining ")
                + DataSize(left)
                + " ("
                + percent
                + ")\n"
                + used
                + " / "
                + DataSize(total)
        );
    }

    const double MeterSize = 36;
    const double MeterStroke = 2.5;

    static Geometry MeterArc(double remaining)
    {
        const double center = MeterSize / 2;
        const double radius = center - MeterStroke / 2;
        if (remaining >= 1)
            return new EllipseGeometry(new Point(center, center), radius, radius);
        double angle = Math.Tau * remaining;
        var end = new Point(center + radius * Math.Sin(angle), center - radius * Math.Cos(angle));
        var arc = new StreamGeometry();
        using (var path = arc.Open())
        {
            path.BeginFigure(new Point(center, center - radius), false, false);
            path.ArcTo(
                end,
                new Size(radius, radius),
                0,
                remaining > .5,
                SweepDirection.Clockwise,
                true,
                false
            );
        }
        arc.Freeze();
        return arc;
    }

    Grid? TrafficMeter(SubscriptionInfo info)
    {
        if (Quota(info) is not { } quota)
            return null;
        var meter = new Grid
        {
            Width = MeterSize,
            Height = MeterSize,
            Margin = new Thickness(0, 0, 12, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent,
            ToolTip = quota.Details,
        };
        AutomationProperties.SetName(meter, quota.Details);
        ToolTipService.SetInitialShowDelay(meter, 180);
        if (quota.Remaining < 1)
            meter.Children.Add(
                new ShapePath
                {
                    Data = MeterArc(1),
                    Stroke = Paint("SelectedFill"),
                    StrokeThickness = MeterStroke,
                }
            );
        if (quota.Remaining > 0)
            meter.Children.Add(
                new ShapePath
                {
                    Data = MeterArc(quota.Remaining),
                    Stroke = Paint("AccentIcon"),
                    StrokeThickness = MeterStroke,
                }
            );
        meter.Children.Add(
            new TextBlock
            {
                Text = quota.Label,
                FontFamily = AppFonts.UserText,
                FontWeight = FontWeights.Bold,
                FontSize = info.TotalBytes == 0 ? 16 : 12,
                Margin = info.TotalBytes == 0 ? new Thickness(0, 0, 0, 4) : default,
                Foreground = Paint("Ink"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            }
        );
        return meter;
    }

    FrameworkElement SubscriptionStatus(Subscription feed, bool usingSavedSettings)
    {
        var local = (feed.LastChecked ?? feed.Updated).ToLocalTime();
        var stamp = new TextBlock
        {
            Text = local.ToString("d MMM, HH:mm", DisplayCulture),
            ToolTip =
                Tr("Last updated") + " · " + local.ToString("d MMM yyyy, HH:mm", DisplayCulture),
            Style = Theme("Fine"),
            FontSize = 12,
        };
        AutomationProperties.SetName(stamp, (string)stamp.ToolTip);
        var status = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        status.Children.Add(stamp);
        if (usingSavedSettings)
            status.Children.Add(
                new TextBlock
                {
                    Text = Tr("Using saved settings"),
                    Style = Theme("Fine"),
                    FontSize = 12,
                    Foreground = Paint("AccentText"),
                    Margin = new Thickness(12, 0, 0, 0),
                }
            );
        if (feed.Interval > 0)
        {
            var period = feed.Interval + (Ru ? " ч" : " h");
            var schedule = Line(
                Glyph(RefreshSymbol, 12, Paint("Muted")),
                new TextBlock
                {
                    Text = period,
                    Style = Theme("Fine"),
                    FontSize = 12,
                    Margin = new Thickness(5, 0, 0, 0),
                }
            );
            schedule.Background = Brushes.Transparent;
            schedule.Margin = new Thickness(12, 0, 0, 0);
            schedule.ToolTip = Tr("Auto-refresh") + " · " + period;
            AutomationProperties.SetName(schedule, (string)schedule.ToolTip);
            status.Children.Add(schedule);
        }
        if (feed.Details?.IntervalHours is int hours)
            stamp.ToolTip +=
                "\n" + Tr("Suggested refresh interval") + " · " + hours + (Ru ? " ч" : " h");
        if (feed.Skipped > 0)
            status.Children.Add(
                new TextBlock
                {
                    Text = "   ·   " + feed.Skipped + Tr(" skipped"),
                    Style = Theme("Fine"),
                    FontSize = 12,
                }
            );
        return status;
    }

    internal static string TimeLeft(DateTimeOffset now, DateTimeOffset expiry)
    {
        if (expiry <= now)
            return Tr("Expired");
        if (expiry - now < TimeSpan.FromDays(1))
            return Tr("Less than a day left");
        // Use calendar anniversaries, including Feb 29. Round a partial last day up.
        now = now.ToUniversalTime();
        expiry = expiry.ToUniversalTime();
        int years = expiry.Year - now.Year;
        if (now.AddYears(years) > expiry)
            years--;
        int days = (int)Math.Ceiling((expiry - now.AddYears(years)).TotalDays);
        string y =
            years
            + " "
            + (
                Ru ? Plural(years, "год", "года", "лет")
                : years == 1 ? "year"
                : "years"
            );
        string d =
            days
            + " "
            + (
                Ru ? Plural(days, "день", "дня", "дней")
                : days == 1 ? "day"
                : "days"
            );
        var span =
            years == 0 ? d
            : days == 0 ? y
            : y + (Ru ? " и " : " and ") + d;
        if (!Ru)
            return span + " left";
        int first = years > 0 ? years : days;
        return (first % 10 == 1 && first % 100 != 11 ? "Остался " : "Осталось ") + span;
    }

    readonly List<Action<DateTimeOffset>> expiryLabels = [];

    void RefreshExpirations(DateTimeOffset now)
    {
        foreach (var update in expiryLabels)
            update(now);
    }

    void AddSubscriptionInfo(StackPanel group, SubscriptionInfo info)
    {
        var meter = TrafficMeter(info);
        var body = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        };
        var summary = new WrapPanel();
        if (info.Title is string title)
        {
            var label = new TextBlock
            {
                FontFamily = AppFonts.UserText,
                FontWeight = FontWeights.SemiBold,
                FontSize = 14,
                Foreground = Paint("Ink"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 14, 0),
            };
            CountryFlags.SetText(label, title);
            summary.Children.Add(label);
        }

        // A missing counter isn't a zero. Display the available value without
        // inventing a percentage or an unlimited allowance.
        if (meter == null && (info.UsedBytes != null || info.TotalBytes != null))
            summary.Children.Add(
                new TextBlock
                {
                    Text = info.UsedBytes is long used
                        ? Tr("Used ") + DataSize(used)
                        : Tr("Limit ") + DataSize(info.TotalBytes!.Value),
                    Style = Theme("Fine"),
                    Margin = new Thickness(0, 0, 14, 0),
                }
            );
        if (info.Expires is DateTimeOffset expiry)
        {
            var icon = Glyph(TimeSymbol, 14, Paint("Muted"));
            var remaining = new TextBlock { Margin = new Thickness(6, 0, 0, 0) };
            var date = Line(icon, remaining);
            date.Background = Brushes.Transparent;
            var exact = expiry
                .ToLocalTime()
                .ToString(Ru ? "dd.MM.yyyy, HH:mm" : "d MMM yyyy, HH:mm", DisplayCulture);
            void Update(DateTimeOffset now)
            {
                string label = TimeLeft(now, expiry);
                if (label == remaining.Text)
                    return;
                remaining.Text = label;
                bool expired = expiry <= now;
                icon.Stroke = remaining.Foreground = expired ? Paint("DangerText") : Paint("Muted");
                var hint = Tr(expired ? "Expired " : "Expires ") + exact;
                date.ToolTip = hint;
                AutomationProperties.SetName(date, label + " · " + hint);
            }
            Update(DateTimeOffset.UtcNow);
            expiryLabels.Add(Update);
            summary.Children.Add(date);
        }
        if (summary.Children.Count > 0)
            body.Children.Add(summary);

        if (info.Notice is string notice)
        {
            var message = new TextBlock
            {
                Style = Theme("Fine"),
                FontFamily = AppFonts.UserText,
                Margin = new Thickness(0, summary.Children.Count == 0 ? 0 : 4, 0, 0),
            };
            CountryFlags.SetText(message, notice);
            body.Children.Add(message);
        }

        var links = Line();
        AddWebLinkIcon(
            links,
            Tr("Account"),
            "M5 21V19C5 15 8 14 12 14S19 15 19 19V21 M7.5 7A4.5 4.5 0 1 0 16.5 7A4.5 4.5 0 1 0 7.5 7",
            info.Website
        );
        AddWebLinkIcon(
            links,
            Tr("Support"),
            "M4 17Q2 15 2 11.5C2 6 6 3 12 3S22 6 22 11.5S18 20 12 20Q10 20 8.5 19.5L3 22Z M7 10H17M7 14H13",
            info.Support
        );
        if (meter == null && body.Children.Count == 0 && links.Children.Count == 0)
            return;

        group.Children.Add(new Border { Style = Theme("Divider") });
        var content = new DockPanel();
        if (meter != null)
            content.Children.Add(meter);
        content.Children.Add(body);
        var row = Row(content, links);
        double end =
            links.Children.Count == 0
                ? BorderMetrics.RowInset
                : BorderMetrics.EndIcon(BorderMetrics.RowInset);
        row.Margin = new Thickness(BorderMetrics.RowInset, 10, end, 10);
        group.Children.Add(row);
    }
}
