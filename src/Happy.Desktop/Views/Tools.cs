using System.Net.Http;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Happy.Desktop;

public partial class Shell
{
    const string MapSymbol = "M2 5L8 2L16 5L22 2V19L16 22L8 19L2 22ZM8 2V19M16 5V22";
    const string SignalSymbol =
        "M3 10A13 13 0 0 1 21 10M6 14A9 9 0 0 1 18 14M9 18A5 5 0 0 1 15 18M12 21V21.2";
    const string TimeSymbol = "M2 12A10 10 0 1 1 22 12A10 10 0 1 1 2 12M12 6V12L16 15";
    const string BuildingSymbol = "M2 22H22 M5 22V3H16V22 M16 10H20V22 M9 7H12 M9 11H12 M9 15H12";
    readonly List<(string Name, string Value)> ipValues = [];
    readonly DispatcherTimer copyFeedback = new() { Interval = TimeSpan.FromSeconds(1.6) };
    readonly IpLookupSession ipLookup = new();

    void ChooseTool(object sender, RoutedEventArgs e)
    {
        if ((sender == IpTab) != (IpPane.Visibility == Visibility.Visible))
            ShowTool(sender == IpTab);
    }

    void ShowTool(bool ip)
    {
        foreach (var button in new[] { IpTab, RouteTab })
        {
            bool selected = (button == IpTab) == ip;
            button.Background = selected ? Paint("SelectedFill") : Brushes.Transparent;
            button.Foreground = selected ? Paint("AccentText") : Paint("Muted");
            AutomationProperties.SetItemStatus(button, selected ? Tr("Selected") : "");
        }
        (ip ? RoutePane : IpPane).Visibility = Visibility.Collapsed;
        Motion.Show(ip ? IpPane : RoutePane);
        if (ip)
        {
            var current = Machine.State();
            ipLookup.Observe(current.Mode, current.State, current.Rev, DateTimeOffset.UtcNow);
        }
        ResetIp();
    }

    bool ShowingIp =>
        TestPage.Visibility == Visibility.Visible && IpPane.Visibility == Visibility.Visible;

    void TrackConnection(string mode, string state, string revision)
    {
        if (ipLookup.Observe(mode, state, revision, DateTimeOffset.UtcNow) && ShowingIp)
            ResetIp();
    }

    void NetworkChanged(object? sender, EventArgs e)
    {
        // Windows raises network events off the UI thread. The tunnel can keep
        // the same local address even when the underlying connection changes.
        Dispatcher.InvokeAsync(() =>
        {
            if (IsLoaded)
            {
                InvalidateIp();
                ResetNetworkMeasurements();
            }
        });
    }

    void PowerChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
            NetworkChanged(sender, e);
    }

    void InvalidateIp()
    {
        ipLookup.Invalidate();
        if (ShowingIp)
            ResetIp();
    }

    void ResetIp()
    {
        ipLookup.Cancel();
        IpRows.Children.Clear();
        ipValues.Clear();
        LookupStatus.Text = "";
        ClearCopyFeedback();
        if (!ShowingIp)
            return;
        IpPane.ScrollToTop();
        ShowIpResult();
    }

    void ShowIpResult(string? error = null)
    {
        var cached = ipLookup.Cached;
        Lookup.IsEnabled = true;
        Lookup.Content =
            cached != null ? Tr("Refresh")
            : error != null ? Tr("Try again")
            : Tr("Check IP and location");
        string status = error ?? Tr("ipwho.is will see your public IP.");
        if (cached != null)
        {
            string time = cached.CheckedAt.ToLocalTime().ToString("HH:mm:ss");
            status = error == null ? "ipwho.is  ·  " + time : error + Tr("  ·  Last check ") + time;
        }
        DisplayIp(cached?.Info, status, error != null);
    }

    async void LookupIp(object sender, RoutedEventArgs e)
    {
        if (!ShowingIp || ipLookup.Checking)
            return;
        Refresh();
        using var request = ipLookup.Begin();
        Lookup.IsEnabled = false;
        Lookup.Content = Tr("Checking…");
        DisplayIp(null, "ipwho.is");
        IpInfo? result = null;
        string? error = null;
        try
        {
            result = await IpInfo.LookupAsync(request.Token);
        }
        catch (OperationCanceledException)
        {
            error = Tr("Lookup timed out. Try again.");
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests)
        {
            error = Tr("Lookup limit reached. Try again later.");
        }
        catch (Exception)
        {
            error = Tr("Couldn’t check this connection. Try again later.");
        }
        if (request.IsCancellationRequested)
            return;
        Refresh();
        if (ipLookup.Complete(request, result, DateTimeOffset.UtcNow))
            ShowIpResult(error);
    }

    void DisplayIp(IpInfo? result, string status, bool error = false)
    {
        LookupStatus.Text = status;
        LookupStatus.Foreground = error ? Color("#FFB4C0") : Paint("Muted");
        IpRows.Children.Clear();
        ipValues.Clear();
        ClearCopyFeedback();
        AddIpRow(
            result == null ? Tr("Public IP")
                : result.IsV6 ? Tr("Public IPv6")
                : Tr("Public IPv4"),
            result?.Address,
            Globe,
            technical: true,
            highlight: true
        );
        AddIpRow(
            Tr("Location"),
            result?.Location,
            MapSymbol,
            Tr("Approximate location of the public IP")
        );
        AddIpRow(
            Tr("GeoCoordinates"),
            result?.Coordinates,
            Pin,
            Tr("Approximate coordinates of the public IP"),
            technical: true
        );
        AddIpRow(Tr("Timezone"), result?.Timezone, TimeSymbol, technical: true);
        AddIpRow("AS", result?.Asn, Network, technical: true);
        AddIpRow(Tr("ISP"), result?.Provider, SignalSymbol);
        AddIpRow(Tr("Organization"), result?.Organization, BuildingSymbol);
        FitIpRows();
    }

    void IpLayout(object sender, SizeChangedEventArgs e)
    {
        if (e.HeightChanged)
            FitIpRows();
    }

    void FitIpRows()
    {
        int count = IpRows.Children.Count;
        if (count == 0)
            return;
        double height = Math.Clamp(Math.Floor((IpPane.ActualHeight - 88) / count) - 2, 29, 38);
        foreach (Button row in IpRows.Children)
            row.MinHeight = height;
    }

    void AddIpRow(
        string label,
        string? value,
        string symbol,
        string note = "",
        bool technical = false,
        bool highlight = false
    )
    {
        int index = ipValues.Count;
        ipValues.Add((label, value ?? ""));
        bool available = !string.IsNullOrEmpty(value);
        var button = Btn(label, () => CopyIp(index));
        button.Style = Theme("Flat");
        button.Margin = new Thickness(0, 1, 0, 1);
        button.Padding = new Thickness(11, 3, 11, 3);
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.IsEnabled = available;
        var row = new DockPanel();
        var icon = Glyph(symbol, 16, highlight ? Paint("AccentIcon") : Color("#B3B2BC"));
        icon.Margin =
            symbol == Pin ? BorderMetrics.LeadingNarrowIcon(13) : new Thickness(0, 0, 13, 0);
        row.Children.Add(icon);
        if (available)
        {
            var shortcut = Chip((index + 1).ToString(), Color("#BCBBC6"), Color("#2B2B30"), 11);
            shortcut.ToolTip = null;
            shortcut.Margin = new Thickness(14, 0, 0, 0);
            DockPanel.SetDock(shortcut, Dock.Right);
            row.Children.Add(shortcut);
            AutomationProperties.SetAcceleratorKey(button, (index + 1).ToString());
        }
        var text = new TextBlock
        {
            Text =
                value == null ? "—"
                : available ? value
                : Tr("Unavailable"),
            TextWrapping = TextWrapping.Wrap,
            Foreground = highlight ? Paint("AccentText") : Color("#CFCDD6"),
            FontSize = 13,
            FontFamily =
                !available ? AppFonts.Body
                : technical ? AppFonts.Technical
                : AppFonts.UserText,
            FontWeight = highlight ? FontWeights.SemiBold : FontWeights.Normal,
        };
        button.ToolTip = note.Length == 0 ? label : label + "\n" + note;
        ToolTipService.SetShowOnDisabled(button, true);
        row.Children.Add(text);
        button.Content = row;
        AutomationProperties.SetName(
            button,
            available ? Tr("Copy ") + label + " " + value : label + Tr(" unavailable")
        );
        IpRows.Children.Add(button);
    }

    void ToolKey(object sender, KeyEventArgs e)
    {
        if (
            Overlay.IsVisible
            || !ShowingIp
            || e.IsRepeat
            || Keyboard.Modifiers != ModifierKeys.None
        )
            return;
        int index = e.Key switch
        {
            >= Key.D1 and <= Key.D9 => e.Key - Key.D1,
            >= Key.NumPad1 and <= Key.NumPad9 => e.Key - Key.NumPad1,
            _ => -1,
        };
        if (index < 0 || index >= ipValues.Count)
            return;
        e.Handled = true;
        CopyIp(index);
    }

    void CopyIp(int index)
    {
        var (name, value) = ipValues[index];
        if (string.IsNullOrEmpty(value))
            return;
        try
        {
            Clipboard.SetText(value);
            CopyStatus.Text = Tr("Copied ") + name;
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            CopyStatus.Text = Tr("Clipboard is busy. Try again.");
        }
        LookupStatus.Visibility = Visibility.Hidden;
        CopyStatus.Visibility = Visibility.Visible;
        copyFeedback.Stop();
        copyFeedback.Start();
    }

    void ClearCopyFeedback()
    {
        copyFeedback.Stop();
        CopyStatus.Visibility = Visibility.Collapsed;
        CopyStatus.Text = "";
        LookupStatus.Visibility = Visibility.Visible;
    }
}
