using System.Globalization;

namespace Happy.Desktop;

// Installation events annotate the timeline without changing routing or traffic counts.
internal sealed record LogAppUpdate(DateTimeOffset At, string Previous, string Current)
{
    internal static bool ValidVersion(string? version) =>
        Version.TryParse(version, out var parsed)
        && parsed.Build >= 0
        && parsed.Revision < 0
        && parsed.ToString() == version;

    internal string Label =>
        Tr("App update") + " · " + (Previous == Current ? Current : $"{Previous} → {Current}");

    // Setup publishes one machine-wide completion time before relaunching the
    // editor. Each account consumes it once, independently of release popups.
    internal static void Import(string home, string? receipt, Version current, DateTimeOffset now)
    {
        if (
            receipt is not { Length: > 0 and <= 96 }
            || receipt.Split('|') is not [var stamp, var previous, var installed]
            || installed != current.ToString()
            || !ValidVersion(previous)
            || Version.Parse(previous) > current
            || !long.TryParse(
                stamp,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out long ticks
            )
            || ticks <= 0
            || ticks > now.ToFileTime()
        )
            return;

        // Keep the checkpoint outside Logs so deleting or expiring recordings
        // cannot recreate a marker the next time the editor starts.
        const string name = "last-log-update.txt";
        string folder = Path.Combine(home, "Updates");
        string path = Path.Combine(folder, name);
        if (
            File.Exists(path)
            && long.TryParse(
                File.ReadAllText(path),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var seen
            )
            && seen >= ticks
        )
            return;
        var at = DateTimeOffset.FromFileTime(ticks);
        var minutes = LogRetention.Load(home);
        if (
            RecordingSettings.Load(home).Mode != LogMode.Manual
            && (minutes == 0 || at >= now.AddMinutes(-minutes))
        )
        {
            var archive = new LogArchive(Path.Combine(home, "Logs"));
            using (archive)
                archive.AppUpdated(new(at, previous, installed));
            if (archive.Failed)
                return;
        }
        AppUpdates.SaveSetting(folder, name, ticks.ToString(CultureInfo.InvariantCulture));
    }
}
