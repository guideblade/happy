using System.Net.NetworkInformation;
using System.Windows;

namespace Happy.Desktop;

internal readonly record struct TrafficSample(string Id, long Received, long Sent, long Timestamp)
{
    internal static TrafficSample? Read()
    {
        var adapter = NetworkInterface
            .GetAllNetworkInterfaces()
            .FirstOrDefault(n =>
                n.OperationalStatus == OperationalStatus.Up
                && n.Name.Equals(Engine.TunnelName, StringComparison.OrdinalIgnoreCase)
            );
        if (adapter == null)
            return null;
        var stats = adapter.GetIPStatistics();
        return new(adapter.Id, stats.BytesReceived, stats.BytesSent, Stopwatch.GetTimestamp());
    }

    internal (double Down, double Up)? Rates(TrafficSample? previous)
    {
        if (
            previous is not { } value
            || value.Id != Id
            || Received < value.Received
            || Sent < value.Sent
        )
            return null;
        double seconds = Stopwatch.GetElapsedTime(value.Timestamp, Timestamp).TotalSeconds;
        if (seconds <= 0 || seconds > 5)
            return null;
        return ((Received - value.Received) / seconds, (Sent - value.Sent) / seconds);
    }
}

public partial class Shell
{
    TrafficSample? sample;
    bool sampling;
    int trafficGeneration;

    void ResetTraffic()
    {
        trafficGeneration++;
        sample = null;
        DownRate.Text = UpRate.Text = "—";
    }

    static string Rate(double bytes)
    {
        string[] units = Ru ? ["Б/с", "КБ/с", "МБ/с", "ГБ/с"] : ["B/s", "KB/s", "MB/s", "GB/s"];
        int i = 0;
        while (bytes >= 1000 && i < units.Length - 1)
        {
            i++;
            bytes /= 1000;
        }
        return bytes.ToString(i == 0 || bytes >= 100 ? "F0" : "F1", DisplayCulture)
            + " "
            + units[i];
    }

    async void SampleTraffic()
    {
        if (
            !SecurityPage.IsVisible
            || WindowState == WindowState.Minimized
            || pingConnection.Mode is not ("ON" or "TRIAL")
            || pingConnection.State is not ("READY" or "DIRECT")
        )
        {
            if (sample.HasValue || sampling)
                ResetTraffic();
            return;
        }
        if (sampling)
            return;
        sampling = true;
        int generation = trafficGeneration;
        try
        {
            var current = await Task.Run(TrafficSample.Read);
            if (generation != trafficGeneration || !IsLoaded)
                return;
            var rates = current?.Rates(sample);
            sample = current;
            DownRate.Text = rates.HasValue ? Rate(rates.Value.Down) : "—";
            UpRate.Text = rates.HasValue ? Rate(rates.Value.Up) : "—";
        }
        catch (Exception)
        {
            ResetTraffic();
        }
        finally
        {
            sampling = false;
        }
    }
}
