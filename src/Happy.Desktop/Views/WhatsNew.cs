using System.Windows;
using System.Windows.Controls;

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
        var (window, box) = Dialog(Tr(title));
        window.Width = Math.Min(570, SystemParameters.WorkArea.Width - 24);
        ((TextBlock)box.Children[0]).Style = Theme("PageTitle");
        foreach (var note in notes)
        {
            var body = new StackPanel();
            body.Children.Add(
                new TextBlock
                {
                    Text = "Happy " + note.Version,
                    Style = Theme("Title"),
                    Foreground = Paint("AccentText"),
                }
            );
            foreach (var change in note.Changes)
            {
                var row = new DockPanel
                {
                    Margin = new Thickness(0, BorderMetrics.RelatedGap, 0, 0),
                };
                row.Children.Add(
                    new TextBlock
                    {
                        Text = "•",
                        Foreground = Paint("AccentText"),
                        VerticalAlignment = VerticalAlignment.Top,
                        Width = 17,
                        LineHeight = 20,
                    }
                );
                row.Children.Add(
                    new TextBlock
                    {
                        Text = Tr(change),
                        TextWrapping = TextWrapping.Wrap,
                        LineHeight = 20,
                    }
                );
                body.Children.Add(row);
            }
            var card = Card(body);
            card.Margin = new Thickness(0, BorderMetrics.CardGap, 0, 0);
            box.Children.Add(card);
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
        box.Children.Add(footer);
        window.ShowDialog();
    }
}
