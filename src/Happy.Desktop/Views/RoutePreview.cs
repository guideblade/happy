using System.Net.Http;
using System.Windows;
using System.Windows.Input;

namespace Happy.Desktop;

public partial class Shell
{
    CancellationTokenSource? siteCheck;
    string? siteRevision;

    void CancelSiteCheck()
    {
        siteCheck?.Cancel();
        SiteResponse.Visibility = Visibility.Collapsed;
        SiteResponse.Text = "";
    }

    void RefreshSiteProfiles()
    {
        // The revision includes profile labels, payloads and effective rules.
        // An edit to notes alone must not terminate an independent website test.
        if (siteRevision == id && SiteProfile.ItemsSource != null)
            return;
        siteRevision = id;
        CancelSiteCheck();
        var key = SiteProfile.SelectedValue as string;
        SiteProfile.ItemsSource = policy.Names.ToArray();
        SiteProfile.SelectedValue =
            key != null && policy.Profiles.ContainsKey(key) ? key
            : policy.Profiles.ContainsKey(policy.DefaultRoute) ? policy.DefaultRoute
            : policy.Profiles.Keys.FirstOrDefault();
        SiteButton.IsEnabled = SiteProfile.SelectedIndex >= 0;
    }

    internal static Uri? SiteOrigin(string input)
    {
        if (
            !PreviewDestination.TryParse(input, out var host)
            || IPAddress.TryParse(host, out _)
            || !host.Contains('.')
            || host.Split('.')[^1] is "local" or "localhost" or "internal" or "lan" or "home"
            || !Uri.TryCreate($"https://{host}/", UriKind.Absolute, out var origin)
            || origin.IsLoopback
        )
            return null;
        return origin;
    }

    async void CheckSite(object sender, RoutedEventArgs e)
    {
        if (siteCheck != null)
        {
            CancelSiteCheck();
            return;
        }
        SiteResponse.Visibility = Visibility.Visible;
        if (SiteOrigin(TestHost.Text) is not { } site)
        {
            SiteResponse.Text = Tr("Enter a website domain to test over HTTPS.");
            return;
        }
        if (
            SiteProfile.SelectedValue is not string key
            || !policy.Profiles.TryGetValue(key, out var payload)
        )
            return;
        using var request = new CancellationTokenSource();
        siteCheck = request;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(request.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        SiteButton.Content = Tr("Stop");
        SiteResponse.Text = Tr("Checking…");
        var snapshot = policy;
        var revision = id;
        try
        {
            var message = await Task.Run(
                async () =>
                {
                    var state = Machine.State();
                    PingGateway? via = null;
                    if (state.Mode is "ON" or "TRIAL")
                    {
                        if (state.State == "DIRECT")
                            return Tr("Resume the VPNs first.");
                        if (state.State != "READY")
                            return Tr("Wait for the connection to finish.");
                        if (Profile.Kind(payload) == "WireGuard")
                            return Tr("Disconnect Happy before testing a WireGuard route.");
                        via = Machine.ReadPingGateway();
                        if (via == null || state.Rev != revision)
                            return Tr("Apply saved changes before testing this VPN.");
                    }
                    else if (state.Mode is not ("OFF" or "IDLE" or "NEW"))
                        return Tr("Router offline");
                    else if (Engine.OtherTunnelActive())
                        return Tr(
                            "Disconnect the other VPN first. Your current routing is unchanged."
                        );
                    long start = Stopwatch.GetTimestamp();
                    var code = await Engine.ProbeWebsite(snapshot, key, site, via, token);
                    return $"{site.IdnHost}   ·   HTTP {(int)code}   ·   {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F0}"
                        + Tr(" ms");
                },
                token
            );
            if (!request.IsCancellationRequested)
                SiteResponse.Text = message;
        }
        catch (Exception ex)
        {
            if (!request.IsCancellationRequested)
                SiteResponse.Text = ex switch
                {
                    OperationCanceledException => Tr("Timed out"),
                    HttpRequestException
                    {
                        HttpRequestError: HttpRequestError.SecureConnectionError
                    } => Tr("The website’s TLS check failed."),
                    HttpRequestException => Tr("No HTTPS response through this VPN."),
                    _ => Tr("Couldn’t start the VPN check."),
                };
        }
        finally
        {
            SiteButton.Content = Tr("Test website");
            siteCheck = null;
        }
    }

    void WebsiteKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || !SiteButton.IsEnabled)
            return;
        e.Handled = true;
        CheckSite(sender, e);
    }
}
