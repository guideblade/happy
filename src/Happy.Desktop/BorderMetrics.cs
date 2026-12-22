using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Happy.Desktop;

public static class BorderMetrics
{
    public const double Width = 4;

    // The page owns its outer space, including the end of a scrolling list.
    const double PageInset = 20;
    internal const double RelatedGap = 8;
    public static Thickness SelectMenuMargin { get; } = new(0, ListGap, 0, ListGap);
    internal const double CardGap = 12;
    public static Thickness EditorInset { get; } = new(24, PageInset, 4, 0);
    public static Thickness BannerMargin { get; } = new(0, 0, 20, PageInset);
    public static Thickness NoticeMargin { get; } = new(24, PageInset, 24, PageInset);
    public static Thickness NoticePadding { get; } =
        new(RowInset, RelatedGap, RelatedGap, RelatedGap);

    // Give selection highlights the same clearance from the frame and the thumb.
    const double ListGap = 4;
    public static Thickness ListPadding { get; } = new(ListGap);
    public static Thickness ListItemMargin { get; } = new(0, 1, 0, 1);
    public static Thickness ListItemPadding { get; } = new(12, 9, 12, 9);
    public const double AppRowHeight = 56;
    public const double AccordionHeaderHeight = 48;
    public const double AppListHeight = 4 * AppRowHeight + 2 * (Width + ListGap);
    public const double DomainRowHeight = 40;
    public const double DomainPreviewHeight = 5 * DomainRowHeight + 2 * (Width + ListGap);
    public static Thickness ThumbInset { get; } = new(ListGap, 1, 0, 1);
    public static Thickness PageBottom { get; } = new(0, 0, 0, PageInset);

    // Start and end inside rounded surfaces. One extra unit lives in the thumb's hit area.
    const double TrackInset = 5;
    public static Thickness TrackMargin { get; } = new(10, TrackInset, 10, TrackInset);
    public static Thickness ListTrackMargin { get; } = new(0, TrackInset, 0, TrackInset);
    public static Thickness TableTrackMargin { get; } = new(10, TrackInset, 0, TrackInset);
    public static Thickness PageTrackMargin { get; } =
        new(10, TrackInset, 0, PageInset + TrackInset);

    // Insets end at the visible glyph. Keep the transparent part of an icon
    // button in the gutter so its click target stays full size.
    internal const double RowInset = 15;
    internal const double IconPadding = 7;

    internal static double EndIcon(double inset) => inset - IconPadding;

    // The pin and right-facing chevron each have two units of side bearing
    // in their square slots. Keep the text column fixed when aligning their ink.
    internal static Thickness LeadingNarrowIcon(double gap) => new(-2, 0, gap + 2, 0);

    // Depth moves only the leading cell. Route, time, switch and action columns
    // share the same trailing edge at every level in Rules and Logs.
    internal const double TableInset = 18;
    const double NestingStep = 16;
    internal const double DisclosureSize = 10;
    const double DisclosureGap = 12;
    internal const double RuleIconSize = 30;

    internal static Thickness RuleIconMargin(bool expandable) =>
        new(expandable ? 0 : DisclosureSize + DisclosureGap, 0, 12, 0);

    internal static Thickness DisclosureMargin(bool open) =>
        open ? new Thickness(0, 0, DisclosureGap, 0) : LeadingNarrowIcon(DisclosureGap);

    internal static int ScopeDepth(AppScope scope) => scope == AppScope.Unknown ? 1 : 0;

    internal static double NestedOffset(int depth) => depth * NestingStep;

    internal static double InlineInset(int depth) => TableInset + NestedOffset(depth);

    internal static Thickness RuleActionsMargin { get; } = new(0, 0, EndIcon(TableInset), 0);
    public static Thickness RuleHeadingInset { get; } = new(TableInset, 10, 0, 9);
    public static Thickness LogHeadingInset { get; } = new(TableInset, 10, TableInset, 9);

    // A Settings detail starts under its heading text, after the icon and gap.
    const double SettingsIconSlot = 16 + 9;
    public static Thickness SettingsRowMargin { get; } = new(TableInset, 15, TableInset, 15);
    public static Thickness SettingsDetailMargin { get; } =
        new(TableInset + SettingsIconSlot, 15, TableInset, 15);
    public static GridLength LogAppColumn { get; } = new(46, GridUnitType.Star);
    public static GridLength LogRouteColumn { get; } = new(41, GridUnitType.Star);
    public const double LogRouteMinWidth = 300;
    public static GridLength LogTimeColumn { get; } = new(96);
    public static GridLength RouteColumn { get; } = new(148);

    // Align the heading with the visible track inside the larger click target.
    public const double GroupSwitchWidth = 60;
    public const double GroupTrackWidth = 48;
    public static Thickness SettingsSwitchMargin { get; } =
        new(0, 0, -(GroupSwitchWidth - GroupTrackWidth) / 2, 0);
    internal static Thickness GroupSwitchMargin { get; } = new(9, 0, 9, 0);
    public static GridLength EnabledColumn { get; } =
        new(GroupSwitchMargin.Left + GroupSwitchWidth + GroupSwitchMargin.Right);
    public static Thickness EnabledHeadingInset { get; } =
        new(GroupSwitchMargin.Left + (GroupSwitchWidth - GroupTrackWidth) / 2, 0, 0, 0);

    // The header reserves the icon-only width. A localized action can expand
    // the shared column for every group and its child rows.
    public const double RuleActionsMinWidth = 96;

    internal static ColumnDefinition RuleActionsColumn() =>
        new() { Width = GridLength.Auto, SharedSizeGroup = "RuleActions" };

    public static Thickness All { get; } = new(Width);
    public static Thickness Top { get; } = new(0, Width, 0, 0);
    public static Thickness Left { get; } = new(Width, 0, 0, 0);
    public static Thickness Right { get; } = new(0, 0, Width, 0);

    public static CornerRadius CardOuter { get; } = new(24);
    public const double ControlRadius = 12;
    public static CornerRadius ControlCorner { get; } = new(ControlRadius);

    internal static FrameworkElement OutlineTarget(FrameworkElement item)
    {
        if (item is Thumb thumb && thumb.Template?.FindName("ThumbFill", thumb) is Border fill)
            return fill;
        // The app picker puts the check mark on the right. Ordinary checkboxes put it on the left.
        if (item is CheckBox check && check.Template?.FindName("Box", check) is Border box)
            return box;
        if (
            item is ListBoxItem or ComboBoxItem
            && VisualTreeHelper.GetChildrenCount(item) > 0
            && VisualTreeHelper.GetChild(item, 0) is SmoothBorder panel
        )
            return panel;
        return item;
    }

    internal static double OutlineRadius(FrameworkElement target) =>
        target is SmoothBorder border ? border.CornerRadius.TopLeft : ControlRadius;
}

// Border rounds its own paint only. Content, row highlights and hit testing
// must share the same curve at the inside edge of the frame.
public sealed class CardInterior : Grid
{
    protected override Geometry GetLayoutClip(Size layoutSlotSize)
    {
        double width = BorderMetrics.Width;
        var outer = Rect.Inflate(new Rect(RenderSize), width, width);
        return SmoothBorder.Outline(outer, BorderMetrics.CardOuter.TopLeft, width);
    }
}
