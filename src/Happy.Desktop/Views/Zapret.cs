using System.Windows;

namespace Happy.Desktop;

public partial class Shell
{
    Machine.ZapretInfo? zapretShown;
    string? zapretPending;
    string? zapretRetry;
    bool syncingZapret;

    void SetZapretSwitch(bool enabled)
    {
        if (ZapretToggle.IsChecked == enabled)
            return;
        syncingZapret = true;
        try
        {
            ZapretToggle.IsChecked = enabled;
        }
        finally
        {
            syncingZapret = false;
        }
    }

    void RefreshZapret()
    {
        var info = Machine.ZapretStatus();
        if (!Equals(info, zapretShown))
            zapretRetry = null;
        zapretShown = info;
        bool changed = ZapretToggle.IsChecked != info.Enabled;
        SetZapretSwitch(info.Enabled);
        if (
            changed
            && ZapretToggle.IsVisible
            && ZapretToggle.Template?.FindName("Thumb", ZapretToggle) is FrameworkElement thumb
        )
            Motion.SlideThumb(thumb);
        ZapretToggle.IsEnabled = !busy;
        ZapretVersion.Text =
            info.Installed && !string.IsNullOrEmpty(info.Version)
                ? Tr("Version ") + info.Version
                : "";
        string? action = zapretRetry
            ?? info.State switch
            {
                "failed" when info.Enabled => "retry",
                "update" when info.Enabled => "update",
                _ when info.Installed && !info.Enabled => "remove",
                _ => null,
            };
        ZapretAction.Visibility =
            action != null && zapretPending == null ? Visibility.Visible : Visibility.Collapsed;
        ZapretAction.IsEnabled = !busy;
        ZapretAction.Tag = action;
        ZapretAction.Content = Tr(
            action switch
            {
                "remove" => "Remove Zapret",
                "update" => "Update Zapret",
                _ => "Try again",
            }
        );
        bool failed = zapretPending == null && (zapretRetry != null || info.State == "failed");
        ZapretStatusText.Foreground = Paint(failed ? "DangerText" : "Muted");
        ZapretStatusText.Text = Tr(
            zapretPending switch
            {
                "enable" when !info.Installed => "Downloading and verifying Zapret…",
                "update" => "Updating Zapret…",
                "remove" => "Removing Zapret…",
                "disable" => "Turning off Zapret…",
                not null => "Starting Zapret…",
                _ when zapretRetry != null => "Couldn’t change Zapret settings. Try again.",
                _ => info.State switch
                {
                    "waiting" => "Zapret will start when Happy connects.",
                    "starting" => "Starting Zapret…",
                    "running" =>
                        "Zapret is active. Direct connections still use your public IP address.",
                    "failed" => "Zapret couldn’t start. Check that Windows allows WinDivert.",
                    "upgrade" => "Choose Update router in Logs to start using Zapret.",
                    "update" => "A verified Zapret update is available.",
                    _ when info.Installed => "Zapret is installed and turned off.",
                    _ => "Happy downloads and updates Zapret for you.",
                },
            }
        );
    }

    bool ConfirmZapret(string action) =>
        action switch
        {
            "enable" => Ask(
                Tr(
                    "Happy downloads verified Zapret files from Flowseal and bol-van on GitHub, chooses the settings and manages updates. Windows will ask for administrator approval to use the WinDivert driver.\n\nThis affects Direct connections for all Windows accounts. Sites can still see your public IP address."
                ),
                "Enable Zapret"
            ),
            "remove" => Ask(
                Tr("Remove Happy’s copy of Zapret for all Windows accounts?"),
                "Remove Zapret",
                true
            ),
            _ => true,
        };

    void ZapretToggleChanged(object sender, RoutedEventArgs e)
    {
        if (syncingZapret || zapretShown is not { } shown)
            return;
        bool requested = ZapretToggle.IsChecked == true;
        // Keep the switch on the confirmed state through the prompt and elevation.
        SetZapretSwitch(shown.Enabled);
        if (requested != shown.Enabled)
            ChangeZapret(requested ? "enable" : "disable");
    }

    void ZapretActionClicked(object sender, RoutedEventArgs e)
    {
        if (ZapretAction.Tag is string action)
            ChangeZapret(action);
    }

    async void ChangeZapret(string action)
    {
        if (busy || exiting)
            return;
        var reviewed = zapretShown;
        busy = true;
        try
        {
            // Let the Toggle automation provider return before opening a modal dialog.
            await Task.Yield();
            if (!ConfirmZapret(action) || exiting || !Equals(reviewed, Machine.ZapretStatus()))
                return;
            zapretRetry = null;
            zapretPending = action;
            Refresh();
            await Machine.SetZapret(action);
        }
        catch (OperationCanceledException) { }
        catch
        {
            zapretRetry = action;
        }
        finally
        {
            zapretPending = null;
            busy = false;
            Refresh();
        }
    }
}
