using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;

namespace Happy.Desktop;

public partial class Shell
{
    static string PingFailure(ServerPing.Failure reason) =>
        reason switch
        {
            ServerPing.Failure.OtherTunnel => Tr("Other VPN"),
            ServerPing.Failure.Connecting => Tr("Connecting…"),
            ServerPing.Failure.DnsFailure => Tr("DNS error"),
            ServerPing.Failure.Offline => Tr("Offline"),
            ServerPing.Failure.RouterUnavailable => Tr("Router offline"),
            ServerPing.Failure.ApplyFirst => Tr("Apply first"),
            ServerPing.Failure.SelectFirst => Tr("Select first"),
            ServerPing.Failure.Paused => Tr("Paused"),
            ServerPing.Failure.Refused => Tr("Refused"),
            ServerPing.Failure.TimedOut => Tr("Timed out"),
            ServerPing.Failure.NoReply => Tr("No reply"),
            ServerPing.Failure.TunnelFailed => Tr("VPN error"),
            ServerPing.Failure.HttpsFailed => Tr("HTTPS error"),
            _ => Tr("Check failed"),
        };

    static string PingHint(ServerPing.Failure reason) =>
        reason switch
        {
            ServerPing.Failure.OtherTunnel => Tr(
                "Disconnect the other VPN and retry. Happy can’t measure server latency through another tunnel."
            ),
            ServerPing.Failure.ApplyFirst => Tr(
                "Connect with the saved server list or apply your changes first."
            ),
            ServerPing.Failure.SelectFirst => Tr(
                "Select this server and apply changes to test it while connected."
            ),
            ServerPing.Failure.Paused => Tr("Resume the VPNs to measure latency."),
            ServerPing.Failure.DnsFailure => Tr("Windows couldn’t resolve the server name."),
            ServerPing.Failure.TunnelFailed => Tr(
                "Couldn’t open the VPN connection to this server."
            ),
            ServerPing.Failure.HttpsFailed => Tr(
                "The test site didn’t return the expected HTTPS response."
            ),
            ServerPing.Failure.TimedOut => Tr(
                "The test took too long. Try again or choose another server."
            ),
            ServerPing.Failure.Refused => Tr("The connection was rejected. Try another server."),
            ServerPing.Failure.Connecting => Tr(
                "Wait for Happy to finish connecting, then try again."
            ),
            ServerPing.Failure.Offline => Tr("Check your network connection and try again."),
            ServerPing.Failure.RouterUnavailable => Tr(
                "Wait for the router to be ready before testing."
            ),
            ServerPing.Failure.NoReply => Tr("This server may ignore ICMP requests."),
            _ => Tr("Couldn’t start the test. Try again in a moment."),
        };

    internal sealed class ServerRow(Node server) : INotifyPropertyChanged
    {
        internal Node Server => server;
        public string Name => server.Name;

        public override string ToString() => Name;

        public double Milliseconds { get; private set; } = double.PositiveInfinity;
        public string Delay { get; private set; } = "";
        public string Hint { get; private set; } = "";
        public event PropertyChangedEventHandler? PropertyChanged;

        internal void Set(ServerPing.Result? result)
        {
            Milliseconds = result?.Elapsed?.TotalMilliseconds ?? double.PositiveInfinity;
            if (result?.Elapsed is TimeSpan time)
            {
                Delay =
                    (
                        time.TotalMilliseconds < 1
                            ? "<1"
                            : time.TotalMilliseconds.ToString("F0", DisplayCulture)
                    ) + Tr(" ms");
                Hint = Tr("Measure how long www.gstatic.com takes to respond through this VPN.");
            }
            else
            {
                Delay = result.HasValue ? PingFailure(result.Value.Reason) : "";
                Hint = result.HasValue ? PingHint(result.Value.Reason) : "";
            }
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        }
    }

    Action? resetBatch;

    void WireBatch(
        Window dialog,
        Button button,
        TextBlock note,
        CheckBox fastest,
        List<ServerRow> rows,
        string? key,
        Subscription feed
    )
    {
        CancellationTokenSource? batch = null;
        void Reset()
        {
            batch?.Cancel();
            fastest.IsChecked = false;
            fastest.Visibility = Visibility.Collapsed;
            note.Visibility = Visibility.Collapsed;
            foreach (var row in rows)
                row.Set(null);
        }
        resetBatch = Reset;
        dialog.Closed += (_, _) =>
        {
            batch?.Cancel();
            resetBatch = null;
        };
        button.Click += async (_, _) =>
        {
            if (batch != null)
            {
                batch.Cancel();
                return;
            }
            Reset();
            using var request = new CancellationTokenSource();
            batch = request;
            var token = request.Token;
            int count = 0;
            button.Content = Tr("Stop");
            note.Visibility = Visibility.Visible;
            note.Text = $"0 / {rows.Count}";
            try
            {
                var session = await Task.Run(ServerPing.Session.Open, token);
                token.ThrowIfCancellationRequested();
                var blocked = session.Blocked;
                if (blocked == null && key == null && session.Gateway != null)
                    blocked = ServerPing.Failure.ApplyFirst;
                if (blocked.HasValue)
                {
                    note.Text = PingHint(blocked.Value);
                    return;
                }
                var selected = key == null ? null : policy.Profiles[key];
                bool reportedSelection = false;
                var progress = new Progress<(int Index, ServerPing.Result Result)>(report =>
                {
                    if (token.IsCancellationRequested || batch != request)
                        return;
                    var row = rows[report.Index];
                    row.Set(report.Result);
                    // Duplicate rows can share a probe. Only the exact saved
                    // configuration contributes one result to route health.
                    if (
                        !reportedSelection
                        && key != null
                        && selected != null
                        && row.Server.Data == selected
                    )
                    {
                        reportedSelection = true;
                        RecordRoutePing(key, selected, report.Result);
                    }
                    note.Text = $"{++count} / {rows.Count}";
                });
                await Task.Run(
                    () =>
                        ServerPing.MeasureAll(
                            key ?? Guid.Empty.ToString("N"),
                            feed.Nodes,
                            selected,
                            session,
                            progress,
                            token,
                            session.Gateway == null
                                ? null
                                : PingGateway.ApprovedAlternatives(policy)
                        ),
                    token
                );
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception)
            {
                if (!token.IsCancellationRequested)
                    note.Text = Tr("Check failed");
            }
            finally
            {
                if (dialog.IsLoaded && rows.Any(row => double.IsFinite(row.Milliseconds)))
                    fastest.Visibility = Visibility.Visible;
                button.Content = Tr("Ping all");
                batch = null;
            }
        };
    }
}
