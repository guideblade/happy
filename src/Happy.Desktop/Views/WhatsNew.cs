using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Happy.Desktop;

public partial class Shell
{
    void ShowMissedReleases(object? sender, EventArgs e)
    {
        if (!IsVisible || exiting)
            return;
        ContentRendered -= ShowMissedReleases;
        var current = AppUpdates.Current;
        var missed = ReleaseNotes.Pending(AppUpdates.Folder, current);
        if (missed.Length > 0)
            ShowReleaseNotes(missed);
        // Re-enabling popups should only announce future updates.
        if (!ReleaseNotes.Remember(AppUpdates.Folder, current))
            Say(Tr("Couldn’t remember that you’ve seen these release notes."), true);
    }

    void OpenReleaseHistory(object sender, RoutedEventArgs e) =>
        ShowReleaseNotes(ReleaseNotes.History, "Update history");

    void ShowReleaseNotes(IEnumerable<ReleaseNote> notes, string title = "What’s new?")
    {
        var pages = notes.Chunk(ReleaseNotes.PageSize).ToArray();
        if (pages.Length == 0)
            return;
        var box = new Grid
        {
            RowDefinitions =
            {
                new() { Height = GridLength.Auto },
                new(),
                new() { Height = GridLength.Auto },
            },
        };
        var window = Dialog(box, Tr(title));
        window.Width = Math.Min(570, SystemParameters.WorkArea.Width - 24);
        var heading = new TextBlock
        {
            Text = window.Title,
            Style = Theme("PageTitle"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var counter = new TextBlock
        {
            Style = Theme("Fine"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(BorderMetrics.CardGap, 0, BorderMetrics.CardGap, 0),
        };
        int page = 0;
        var rows = new AccordionRows();
        var previous = new Button { Content = Tr("Previous"), Style = Theme("NavigationButton") };
        var next = new Button { Content = Tr("Next"), Style = Theme("NavigationButton") };
        previous.Click += (_, _) => ShowPage(page - 1);
        next.Click += (_, _) => ShowPage(page + 1);
        AutomationProperties.SetAutomationId(previous, "HistoryPrevious");
        AutomationProperties.SetAutomationId(next, "HistoryNext");
        AutomationProperties.SetAutomationId(counter, "HistoryPage");
        var header = Row(heading, Line(previous, counter, next));
        box.Children.Add(header);
        var card = Card(new CardInterior { Children = { rows } });
        card.Padding = default;
        card.Margin = new Thickness(0, BorderMetrics.CardGap, 0, 0);
        Grid.SetRow(card, 1);
        box.Children.Add(card);

        void ShowPage(int index)
        {
            if (index < 0 || index >= pages.Length)
                return;
            page = index;
            counter.Text = $"{page + 1} / {pages.Length}";
            previous.IsEnabled = page > 0;
            next.IsEnabled = page + 1 < pages.Length;
            rows.Children.Clear();
            foreach (var note in pages[page])
            {
                var entry = ReleaseEntry(note);
                entry.BorderThickness = rows.Children.Count == 0 ? default : BorderMetrics.Top;
                rows.Children.Add(entry);
                entry.Expanded += (_, _) =>
                {
                    foreach (Expander other in rows.Children)
                        if (other != entry)
                            other.IsExpanded = false;
                };
            }
            ((Expander)rows.Children[0]).IsExpanded = true;
        }
        var hide = new ActionCheckBox
        {
            Content = Tr("Don’t show again"),
            IsChecked = ReleaseNotes.PopupDisabled(AppUpdates.Folder),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
        };
        hide.Click += (_, _) =>
        {
            bool disabled = hide.IsChecked == true;
            if (!ReleaseNotes.SetPopupDisabled(AppUpdates.Folder, disabled))
            {
                hide.IsChecked = !disabled;
                Say(Tr("Couldn’t save update settings."), true);
            }
        };
        var close = NavigationButton(Tr("Close"), window.Close, true);
        close.IsCancel = true;
        close.IsDefault = true;
        var footer = Row(hide, close);
        footer.Margin = new Thickness(0, 16, 0, 0);
        Grid.SetRow(footer, 2);
        box.Children.Add(footer);
        ShowPage(0);
        window.ShowDialog();
    }

    Expander ReleaseEntry(ReleaseNote note)
    {
        string name = "Happy " + note.Version;
        var arrow = Glyph(ClosedSymbol, BorderMetrics.DisclosureSize, Paint("Muted"));
        arrow.RenderTransformOrigin = new Point(.5, .5);
        var rotation = new RotateTransform();
        arrow.RenderTransform = rotation;
        var label = new TextBlock
        {
            Text = name,
            Style = Theme("Title"),
            Foreground = Paint("Ink"),
        };
        var header = Line(arrow, label);
        header.Margin = new Thickness(BorderMetrics.TableInset, 0, BorderMetrics.TableInset, 0);
        var body = new StackPanel
        {
            Margin = new Thickness(
                BorderMetrics.InlineInset(1),
                BorderMetrics.CardGap,
                BorderMetrics.TableInset,
                16
            ),
        };
        foreach (var change in note.Changes)
        {
            var row = new DockPanel();
            if (body.Children.Count > 0)
                row.Margin = new Thickness(0, BorderMetrics.RelatedGap, 0, 0);
            row.Children.Add(
                new TextBlock
                {
                    Text = "-",
                    Foreground = Paint("Ink"),
                    VerticalAlignment = VerticalAlignment.Top,
                    Width = BorderMetrics.NestedOffset(1),
                    LineHeight = 20,
                }
            );
            row.Children.Add(
                new TextBlock
                {
                    Text = Tr(change),
                    Foreground = Paint("Ink"),
                    TextWrapping = TextWrapping.Wrap,
                    LineHeight = 20,
                }
            );
            body.Children.Add(row);
        }
        var entry = new Expander
        {
            Style = Theme("Accordion"),
            Header = header,
            Content = new ScrollViewer
            {
                Content = body,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            },
        };
        AutomationProperties.SetAutomationId(entry, "Release-" + note.Version);
        AutomationProperties.SetName(entry, name);
        void UpdateHeader()
        {
            double from = rotation.Angle;
            double to = entry.IsExpanded ? 90 : 0;
            rotation.Angle = to;
            rotation.BeginAnimation(
                RotateTransform.AngleProperty,
                Motion.Enabled && entry.IsLoaded ? Motion.Transition(from, to) : null
            );
            arrow.Margin = BorderMetrics.DisclosureMargin(entry.IsExpanded);
        }
        entry.Expanded += (_, _) => UpdateHeader();
        entry.Collapsed += (_, _) => UpdateHeader();
        UpdateHeader();
        return entry;
    }
}
