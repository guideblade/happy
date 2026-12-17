using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Navigation;

namespace Happy.Desktop;

public partial class Shell
{
    // Hyperlinks in the main window and in owned dialogs share the same prompt.
    // Handle navigation even for rejected URLs so WPF never opens them itself.
    void EnableWebLinks(Window host) =>
        host.AddHandler(
            Hyperlink.RequestNavigateEvent,
            new RequestNavigateEventHandler(
                (_, e) =>
                {
                    e.Handled = true;
                    ShowWebLink(host, e.Uri);
                }
            )
        );

    void AddWebLinkIcon(Panel panel, string caption, string symbol, Uri? link)
    {
        if (link == null || !SubscriptionInfo.IsWebLink(link))
            return;
        var button = IconButton(
            caption,
            symbol,
            () => ShowWebLink(Window.GetWindow(panel) ?? this, link),
            navigation: true
        );
        button.ToolTip = caption + " · " + link.DnsSafeHost;
        panel.Children.Add(button);
    }

    internal static void AppendWebLinks(TextBlock label, params string[] addresses)
    {
        foreach (var address in addresses)
        {
            if (string.IsNullOrEmpty(address))
                continue;
            if (label.Inlines.Count > 0)
                label.Inlines.Add(new LineBreak());
            if (
                Uri.TryCreate(address, UriKind.Absolute, out var uri)
                && SubscriptionInfo.IsWebLink(uri)
            )
                label.Inlines.Add(
                    new Hyperlink(new Run(uri.AbsoluteUri))
                    {
                        NavigateUri = uri,
                        FontFamily = AppFonts.Technical,
                    }
                );
            else
                label.Inlines.Add(new Run(address));
        }
    }

    void ShowWebLink(Window owner, Uri link)
    {
        if (!SubscriptionInfo.IsWebLink(link))
            return;
        var address = link.AbsoluteUri;
        var (window, box) = Dialog(Tr("External link"), owner: owner);
        box.Children.Add(
            new TextBlock
            {
                Text = address,
                FontFamily = AppFonts.Technical,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 22,
                Margin = new Thickness(0, 14, 0, 0),
            }
        );
        var warning = Note("");
        warning.Foreground = Paint("DangerText");
        warning.Visibility = Visibility.Collapsed;
        box.Children.Add(warning);

        void Copy()
        {
            try
            {
                Clipboard.SetText(address);
            }
            catch (ExternalException)
            {
                warning.Text = Tr("Clipboard is busy. Try again.");
                warning.Visibility = Visibility.Visible;
                return;
            }
            window.Close();
            Say(Tr("Link copied"));
        }

        void Open()
        {
            try
            {
                Process.Start(new ProcessStartInfo(address) { UseShellExecute = true })?.Dispose();
            }
            catch
            {
                warning.Text = Tr("Could not open the link.");
                warning.Visibility = Visibility.Visible;
                return;
            }
            window.Close();
        }

        var cancel = Btn(Tr("Cancel"), window.Close);
        cancel.IsCancel = cancel.IsDefault = true;
        var actions = new WrapPanel
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 20, 0, 0),
        };
        actions.Children.Add(cancel);
        actions.Children.Add(Btn(Tr("Copy link"), Copy));
        actions.Children.Add(Btn(Tr("Open in browser"), Open, true));
        box.Children.Add(actions);
        window.CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy, (_, _) => Copy()));
        window.ContentRendered += (_, _) => cancel.Focus();
        window.ShowDialog();
    }
}
