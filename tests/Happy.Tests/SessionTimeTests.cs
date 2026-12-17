using Happy.Desktop;

namespace Happy.Tests;

internal static partial class Tests
{
    static void TestSessionTime()
    {
        var now = DateTimeOffset.Parse("2026-03-10T10:00:00Z");
        var minute = TimeSpan.FromMinutes(1);
        var hour = TimeSpan.FromHours(1);
        var start = now - 3 * hour - 7 * minute;
        var current = Usage.Empty.Resume(true, now, start);
        Expect(
            current.Clock == "03:07" && current.Total == now - start,
            "pick up a running service"
        );
        var resumed = current.Resume(true, now + minute, start);
        Expect(
            resumed.Clock == "03:08" && resumed.Total == current.Total + minute,
            "reopening the editor credits only the time since the checkpoint"
        );
        var stopped = resumed.Resume(false, now + hour, now + 2 * minute);
        Expect(
            stopped.Clock == "00:00" && stopped.Total == current.Total + 2 * minute,
            "a stop during app exit ends at the service status timestamp"
        );
        var restarted = current.Resume(true, now + hour, now + 10 * minute);
        Expect(
            restarted.Clock == "00:50" && restarted.Total == current.Total + 50 * minute,
            "a different service start excludes the gap between sessions"
        );
        Expect(
            Usage.FormatClock(TimeSpan.FromSeconds(59.9)) == "00:00"
                && Usage.FormatClock(100 * hour + 3 * minute) == "100:03"
                && Usage.FormatClock(9998 * hour + 59 * minute) == "9998:59"
                && Usage.FormatClock(9999 * hour) == "9999",
            "display whole minutes up to the compact limit"
        );
        Expect(
            (Usage.Empty with { Total = 278 * hour + 22 * minute }).Statistic
                == "You’ve used Happy for 278 hours and 22 minutes."
                && (Usage.Empty with { Total = hour + minute }).Statistic
                    == "You’ve used Happy for 1 hour and 1 minute.",
            "human readable usage totals"
        );

        string file = Path.Combine(Path.GetTempPath(), $"happy-usage-{Guid.NewGuid():N}.json");
        try
        {
            var clock = new SessionTime(file, Usage.Empty, 0);
            clock.Observe("TRIAL", now, 100);
            clock.Observe("ON", now + minute, 60_100);
            clock.Observe("ON", now + minute, 90_100);
            clock.Observe("UNKNOWN", now + minute, 90_450);
            clock.Observe("OFF", now + 2 * minute, 100_100);
            clock.Observe("ON", now + hour, 300_100);
            clock.Observe("ON", now + hour, 320_100);
            clock.Flush();
            var saved = SessionTime.Load(file);
            Expect(
                saved.Total == 2 * minute && saved.Session == TimeSpan.FromSeconds(20),
                "sum partial minutes across sessions, excluding off time and retaining trial promotion"
            );
            var large = new SessionTime(file, current, 0);
            large.Observe("ON", now + 10000 * hour, 36_000_000_000);
            large.Flush();
            var restored = SessionTime.Load(file);
            Expect(
                restored.Clock == "9999"
                    && restored.Total == current.Total + 10000 * hour
                    && restored.Session == restored.Total,
                "only the clock display is capped"
            );
            File.WriteAllText(file, "{");
            Expect(
                SessionTime.Load(file) == Usage.Empty,
                "a damaged checkpoint cannot prevent startup"
            );
        }
        finally
        {
            File.Delete(file);
        }
    }
}
