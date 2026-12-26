using Happy.Desktop;

namespace Happy.Tests;

internal static partial class Tests
{
    static void TestLogAccountDefaults()
    {
        const string alice = "S-1-5-21-1-2-3-1001";
        const string bob = "S-1-5-21-1-2-3-1002";
        var policy = new Policy();
        policy.Put(
            null,
            "Global VPN",
            "vless://00000000-0000-4000-8000-000000000001@192.0.2.1:443?security=tls&sni=example.com"
        );
        policy.UserDefaults[alice] = "Block";
        RouteDecision? Line(string sid) =>
            Shell.LogAccountOverride(policy, new RouteSnapshot(policy), SampleApplication, sid);

        Expect(
            Line(alice) is { Via: "Block", Match: null } && Line(bob) == null,
            "show the personal default once and omit inherited account lines"
        );
        policy.Rules.Add(new("App", SampleApplication, "Direct"));
        Expect(Line(alice) == null, "a shared app rule takes precedence over personal defaults");
        policy.Rules.Add(new("App", SampleApplication, "Block", alice));
        Expect(
            Line(alice) is { Via: "Block", Match.UserSid: alice } && Line(bob) == null,
            "an account app rule stays explicit even when it equals the account default"
        );
        policy.Rules.Clear();
        policy.UserDefaults.Remove(alice);
        Expect(Line(alice) == null, "restoring inheritance removes the redundant account line");
    }

    static void TestLogHistory()
    {
        var changes = new ObservedRevisions();
        Expect(
            !changes.Observe("A")
                && !changes.Observe("")
                && changes.Observe("B")
                && !changes.Commit("A", "B")
                && changes.Commit("B", "A")
                && !changes.Observe("A"),
            "an external Apply or local confirmation produces one boundary in either arrival order"
        );
        TestLogAccountDefaults();
        var folder = Path.Combine(Path.GetTempPath(), "Happy archive", "Журнал");
        var open = Happy.Desktop.Shell.LogFolderStartInfo(folder);
        Expect(
            !open.UseShellExecute
                && open.FileName
                    == Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                        "explorer.exe"
                    )
                && open.ArgumentList.Single() == folder,
            "open the folder as one literal Explorer argument"
        );
        var origin = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        DateTimeOffset At(int minute) => origin.AddMinutes(minute);
        var zone = TimeZoneInfo.CreateCustomTimeZone(
            "Test",
            TimeSpan.FromMinutes(340),
            "Test",
            "Test"
        );
        var marks = LogTimeline.QuarterHours(origin.AddSeconds(1), At(30), zone).ToArray();
        Expect(
            marks.SequenceEqual([At(5), At(20)]) && marks.All(t => t.Offset == zone.BaseUtcOffset),
            "use local quarter hours even when the viewport starts between ticks"
        );
        Expect(
            LogTimeline.QuarterHours(At(5), At(20), zone).SequenceEqual(marks),
            "keep both edge labels at exact quarters"
        );
        Expect(
            !LogTimeline.QuarterHours(At(6), At(19), zone).Any(),
            "do not add subdivisions when zoomed in"
        );
        // Pan 07:18 → 07:08 and back. A shared tick must already occupy
        // its final position halfway through the edge animation.
        var hour = new DateTimeOffset(new DateTime(2026, 1, 12, 7, 0, 0, DateTimeKind.Local));
        foreach (var (oldMinute, newMinute) in new[] { (18, 8), (8, 18) })
        {
            var moving = LogTimeline
                .Dividers(
                    hour.AddMinutes(oldMinute),
                    hour.AddMinutes(newMinute),
                    TimeSpan.FromHours(1),
                    600,
                    .5
                )
                .ToDictionary(d => d.Time, d => d.X);
            var entering = hour.AddMinutes(newMinute < oldMinute ? 15 : 75);
            var leaving = hour.AddMinutes(newMinute < oldMinute ? 75 : 15);
            Expect(
                Math.Abs(moving[hour.AddMinutes(30)] - (30 - newMinute) * 10) < .001
                    && (
                        newMinute < oldMinute
                            ? moving[entering] is > 0 and < 70 && moving[leaving] > 570
                            : moving[entering] is > 570 and < 600 && moving[leaving] < 70
                    ),
                "only the incoming and outgoing quarter-hour dividers slide"
            );
        }
        TrafficEntry Entry(DateTimeOffset time, string path = SampleApplication, int pid = 1) =>
            new(
                time,
                new(path, "Example", pid, null, null),
                path,
                "tcp",
                "example.test:443",
                "Direct",
                false,
                null,
                TrafficIssue.None
            );

        var history = new LogHistory();
        Expect(
            history.Oldest(origin) == At(-60) && !history.Update(origin, []),
            "empty live history"
        );
        var a = Entry(origin);
        var b = Entry(origin, SampleApplication.ToUpperInvariant(), 2);
        var unknown = Entry(At(1), "");
        var c = Entry(At(2), "another.exe");
        Expect(history.Update(At(2), [a, b, unknown, c]), "retain a batch");
        Expect(history.At(origin).SequenceEqual([b, a]), "simultaneous decisions retain both PIDs");
        Expect(
            history.At(At(2).AddTicks(-1)).SequenceEqual([unknown, b, a]),
            "exclude future decisions"
        );
        Expect(history.At(At(2)).SequenceEqual([c, unknown]), "exclude exact two-minute boundary");
        Expect(
            history.Activity.SequenceEqual([
                new(origin, 1, 2, 2, 0),
                new(At(1), 1, 3, 3, 0),
                new(At(2), 1, 2, 2, 0),
                new(At(3), 1, 1, 1, 0),
                new(At(4), 0, 0, 0, 0),
            ]),
            "distinct paths ignore case, PIDs and unknowns, simultaneous replacement is one level"
        );
        var before = history.Activity;
        Expect(
            !history.Update(At(3), []) && ReferenceEquals(before, history.Activity),
            "an idle clock tick keeps the cached series"
        );

        var later = Entry(At(3), "another.exe", 3);
        var late = Entry(At(1), SampleApplication, 4);
        var older = history.At(At(2), from: origin);
        var newer = new[] { later, c, unknown };
        Expect(
            LogOverlap.Find(older, newer) == new LogOverlap(0, 1, 2)
                && LogOverlap.Find(newer, older) == new LogOverlap(1, 0, 2)
                && LogOverlap.Find(older, [b, a]) == new LogOverlap(2, 0, 2),
            "align either drag direction without splitting simultaneous decisions"
        );
        Expect(
            LogOverlap.Find(older, [later]) == default
                && LogOverlap.Find(older, []) == default
                && LogOverlap.Find(older, [c, unknown, b]) == default
                && LogOverlap.Find([c, unknown, b], older) == default
                && LogOverlap.Find(older, [c, unknown with { }, b, a]) == default,
            "rebuild after a jump, reset, partial tie or replacement with equal evidence"
        );
        history.Update(At(3), [later, late]);
        Expect(
            history.At(At(2)).SequenceEqual([c, late, unknown])
                && LogOverlap.Find(older, history.At(At(3), from: origin)) == default,
            "merge late events in arrival order for ties"
        );
        Expect(
            history.Activity.SequenceEqual([
                new(origin, 1, 2, 2, 0),
                new(At(1), 1, 4, 4, 0),
                new(At(2), 2, 3, 3, 0),
                new(At(3), 1, 2, 2, 0),
                new(At(4), 1, 1, 1, 0),
                new(At(5), 0, 0, 0, 0),
            ]),
            "late overlap extends the path lifetime across a block boundary"
        );
        var policy = new Policy { Rules = [new("App", SampleApplication, "Block")] };
        var activity = history.Activity;
        history.Review(new RouteSnapshot(policy));
        Expect(
            history.At(origin).All(e => e.Expected?.Via == "Block" && e.Via == "Direct")
                && ReferenceEquals(activity, history.Activity),
            "review changes predictions only"
        );

        // Move both endpoints through restored history, including a gap and
        // simultaneous arrivals. A partial review must not hide the next slice.
        history.Clear();
        var routes = new RouteSnapshot(policy);
        var restored = a with { Issue = TrafficIssue.SettingsChanged };
        var unidentified = unknown with { Issue = TrafficIssue.SettingsChanged };
        var end = restored with { Seen = At(8) };
        history.Update(At(9), [restored, unidentified, end, end with { Seen = At(9) }]);
        var narrow = history.At(At(8), routes, At(1));
        var wide = history.At(At(9), routes, origin);
        Expect(
            narrow.Length == 2
                && narrow[0].Seen == At(8)
                && narrow[1].Seen == At(1)
                && wide.Length == 4
                && wide[0].Expected?.Via == "Block"
                && wide[^1].Expected?.Via == "Block"
                && wide[2].Expected == null
                && LogOverlap.Find(narrow, wide) == new LogOverlap(0, 1, 2)
                && ReferenceEquals(wide[2], history.At(At(1), routes, At(1)).Single()),
            "review newly exposed boundaries and reuse an unresolved archived decision"
        );
        history.Update(At(9), [restored with { Seen = At(1) }]);
        var tie = history.At(At(1), routes, At(1));
        Expect(
            tie.Length == 2 && tie[0].Expected?.Via == "Block" && tie[1].App.Path == "",
            "review late arrivals in a completed block and include both ends of an instant"
        );

        history.Clear();
        Expect(
            history.Count == 0 && history.Activity.Count == 0 && history.At(origin).Length == 0,
            "clear discards events and activity"
        );
        var first = Entry(At(-62).AddTicks(1));
        var second = Entry(At(-60));
        history.Update(origin, [Entry(At(-62)), second, first]);
        Expect(
            history.Count == 2 && history.At(history.Oldest(origin)).SequenceEqual([second, first]),
            "leftmost selectable instant has a complete lookbehind"
        );
        Expect(
            history.Update(origin.AddTicks(1), [])
                && history.Count == 1
                && history.Activity.SequenceEqual([
                    new(At(-60), 1, 1, 1, 0),
                    new(At(-58), 0, 0, 0, 0),
                ]),
            "idle removal invalidates affected activity"
        );
        Expect(
            !history.Update(origin.AddTicks(1), [first]),
            "too-late decision cannot restore pruned data"
        );
        history.Select(At(-120), origin);
        Expect(
            history.Marker == At(-60) && history.Oldest(At(90)) == At(-60),
            "clamp old selection without revealing discarded history"
        );
        history.Clear();
        history.Select(At(10), origin);
        Expect(history.Marker == origin, "clamp future selection");
        history.Clear();
        Expect(history.Marker == null && history.Oldest(At(90)) == At(30), "clear removes holds");
        history.PausedAt = origin;
        history.Update(At(180), [a]);
        Expect(history.ArchiveCutoff(At(180)) == At(120), "pause does not freeze file expiry");
        history.Select(At(180), At(180));
        Expect(
            history.Oldest(At(180)) == At(-60) && history.Marker == origin && history.Count == 1,
            "manual pause freezes both ends of the timeline"
        );
        history.PausedAt = null;
        history.Clear();
        history.Select(At(-30), origin);
        history.Applied(origin);
        history.Update(origin, [a]);
        history.Clear(At(120));
        Expect(
            history.Marker == null
                && history.Landmarks.Count == 0
                && history.Count == 0
                && history.ArchiveCutoff(At(134)) == At(-45)
                && history.ArchiveCutoff(At(135)) == At(75),
            "view clear releases file protection with a fifteen-minute cooldown"
        );

        // Pin a window, let it fall outside the hour, then release successive
        // prefixes. The second move must not renew the first prefix.
        history.Select(At(-30), origin);
        var edge = Entry(At(-47).AddTicks(1));
        history.Update(origin, [Entry(At(-47)), edge, Entry(At(-35)), Entry(At(-25)), a]);
        history.Update(At(180), [Entry(At(30)), Entry(At(180))]);
        Expect(
            history.Oldest(At(180)) == At(-45)
                && history.At(At(-45)).Single() == edge
                && history.Count == 6,
            "pin keeps lookbehind and all later observations indefinitely"
        );
        history.Select(At(-20), At(180));
        history.Select(At(-10), At(185));
        Expect(history.Oldest(At(195).AddTicks(-1)) == At(-45), "first cooldown still active");
        Expect(
            history.Update(At(195), []) && history.Oldest(At(195)) == At(-35) && history.Count == 5,
            "only first prefix expires at fifteen minutes"
        );
        Expect(
            history.Update(At(200), []) && history.Oldest(At(200)) == At(-25) && history.Count == 4,
            "second prefix expires on its own clock"
        );
        history.Select(origin, At(200));
        history.Select(At(-10), At(201));
        Expect(
            !history.Update(At(216), []) && history.Oldest(At(216)) == At(-25),
            "moving back protects a released interval again"
        );
        history.Select(null, At(216));
        Expect(
            history.Marker == null && history.Oldest(At(230)) == At(-25),
            "returning to live preserves a final cooldown"
        );
        Expect(
            history.Update(At(231), []) && history.Count == 1 && history.Oldest(At(231)) == At(171),
            "live history resumes ordinary retention after cooldown"
        );

        history.Clear();
        var many = Enumerable
            .Range(0, 1500)
            .Select(i => Entry(origin.AddMilliseconds(i)))
            .ToArray();
        history.Update(At(1), many.Reverse().ToArray());
        Expect(
            history.Count == many.Length
                && history.At(At(1)).SequenceEqual(many.Reverse())
                && history.Activity.Count == 2 * many.Length
                && history.Activity[many.Length - 1]
                    == new LogLevel(many[^1].Seen, 1, many.Length, many.Length, 0)
                && history.Activity[^1] == new LogLevel(many[^1].Seen.AddMinutes(2), 0, 0, 0, 0),
            "retain every decision in a burst above 500 without inflating activity"
        );

        // Cross-check incremental blocks against a direct count at every possible
        // change, including idle gaps, updates to earlier blocks and pruning.
        history.Clear();
        var samples = Enumerable
            .Range(0, 90)
            .Select(i =>
                Entry(origin.AddSeconds(i * 37 % 600), i % 7 == 0 ? "" : $"app{i % 5}.exe", i) with
                {
                    Via = (i % 3) switch
                    {
                        0 => "Direct",
                        1 => "Block",
                        _ => "vpn",
                    },
                }
            )
            .ToArray();
        var retained = new List<TrafficEntry>();
        void CheckSeries(DateTimeOffset now, TrafficEntry[] batch)
        {
            history.Update(now, batch);
            retained.AddRange(batch);
            retained.RemoveAll(e => e.Seen <= now.AddMinutes(-62));
            var expected = new List<LogLevel>();
            LogLevel last = default;
            foreach (
                var time in retained
                    .SelectMany(e => new[] { e.Seen, e.Seen.AddMinutes(2) })
                    .Distinct()
                    .Order()
            )
            {
                var window = retained
                    .Where(e => e.Seen <= time && e.Seen > time.AddMinutes(-2))
                    .ToArray();
                int count = window
                    .Select(e => e.App.Path)
                    .Where(path => path.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Count();
                var level = new LogLevel(
                    time,
                    count,
                    window.Length,
                    window.Count(e => e.Via == "Direct"),
                    window.Count(e => e.Via == "Block")
                );
                if (level != (last with { Time = time }))
                    expected.Add(level);
                last = level;
            }
            Expect(
                history.Activity.SequenceEqual(expected),
                "activity matches direct counts at " + now
            );
        }
        foreach (var batch in samples.Chunk(19))
            CheckSeries(At(10), batch);
        CheckSeries(At(65), [Entry(At(57))]);
        CheckSeries(At(72), []);
        CheckSeries(At(119), []);

        // The plot is bounded even when a marker or an unlimited archive
        // protects older observations on disk.
        history.Clear();
        history.Retention = TimeSpan.FromMinutes(30);
        Expect(history.ArchiveCutoff(origin) == At(-30), "configured archive retention");
        history.Select(At(-12), origin);
        history.Update(origin, [Entry(At(-12))]);
        history.Update(At(1500), []);
        Expect(
            history.Oldest(At(1500)) == At(60)
                && history.Marker == At(60)
                && history.ArchiveCutoff(At(1500)) == At(-27)
                && history.Count == 0,
            "clamp a day-old pin on screen without moving its protected archive start"
        );
        history.Select(null, At(1500));
        Expect(
            history.Oldest(At(1514)) == At(74)
                && history.ArchiveCutoff(At(1514)) == At(-27)
                && history.ArchiveCutoff(At(1515)) == At(1485),
            "released disk hold outlives the visible day until its cooldown ends"
        );
        history.Retention = TimeSpan.FromDays(7);
        Expect(
            history.ArchiveCutoff(origin) == origin.AddDays(-7)
                && history.Oldest(origin) == origin.AddDays(-1),
            "long archive does not extend the timeline"
        );
        history.Retention = null;
        history.Select(At(-90), origin);
        history.Select(null, origin);
        Expect(
            history.ArchiveCutoff(origin) == null && history.Oldest(origin) == At(-1440),
            "keep all has no disk cutoff"
        );
        history.Retention = TimeSpan.FromHours(1);
        Expect(
            history.Oldest(At(14)) == At(-105) && history.Oldest(At(15)) == At(-45),
            "shortening retention honors the remaining release grace"
        );

        history.Clear();
        var earlier = At(1).AddTicks(-1);
        history.Update(At(2), [a, Entry(At(1), "new.exe"), c]);
        history.Select(earlier, At(2));
        var beforeUpdate = history.Activity;
        var installation = new LogAppUpdate(At(1), "1.1.0", "1.2.0");
        history.AppUpdated(installation);
        history.AppUpdated(installation);
        Expect(
            history.Updates.Single() == installation
                && history.Marker == earlier
                && history.At(At(1)).Contains(a)
                && history.Activity.SequenceEqual(beforeUpdate),
            "app updates annotate existing activity without resetting the traffic window"
        );
        history.Applied(At(2));
        history.Applied(At(1));
        history.Applied(At(1));
        history.Update(At(3), [Entry(earlier, "late.exe"), Entry(At(1), SampleApplication)]);
        Expect(
            history.Landmarks.SequenceEqual([At(1), At(2)])
                && history.Marker == earlier
                && history.At(earlier).Length == 2
                && history
                    .At(At(1))
                    .Select(e => e.App.Path)
                    .SequenceEqual([SampleApplication, "new.exe"])
                && history.At(At(2)).SequenceEqual([c]),
            "apply includes ties, keeps prior pinned data and fences out late earlier arrivals"
        );
        history.Select(At(2), At(3), earlier);
        Expect(
            history
                .At(At(2), from: earlier)
                .Select(e => e.Seen)
                .SequenceEqual([At(2), At(1), At(1), earlier])
                && history.ArchiveCutoff(At(65)) == earlier.AddMinutes(-15),
            "a reverse selection keeps both endpoints, crosses policy changes and protects the earlier end"
        );
        Expect(
            history.Activity.SequenceEqual([
                new(origin, 1, 1, 1, 0),
                new(earlier, 2, 2, 2, 0),
                new(At(2), 1, 1, 1, 0),
                new(At(4), 0, 0, 0, 0),
            ]),
            "simultaneous starts and neutral boundaries produce one level per timestamp"
        );
        history.Applied(At(3));
        Expect(
            history.At(At(3)).Length == 0
                && history.Activity.SequenceEqual([
                    new(origin, 1, 1, 1, 0),
                    new(earlier, 2, 2, 2, 0),
                    new(At(2), 1, 1, 1, 0),
                    new(At(3), 0, 0, 0, 0),
                ]),
            "apply after the last start resets activity before its natural expiry"
        );
        history.Select(null, At(3));
        history.Update(At(64), []);
        Expect(
            history.Landmarks.SequenceEqual([At(3)]) && history.Updates.Count == 0,
            "keep boundaries needed by the lookbehind"
        );
        Expect(
            history.Update(At(65), []) && history.Landmarks.Count == 0,
            "age out idle boundaries"
        );
        history.Applied(At(65));
        history.AppUpdated(installation with { At = At(65) });
        history.Clear();
        Expect(
            history.Landmarks.Count == 0 && history.Updates.Count == 0,
            "clear removes both kinds of timeline events"
        );

        history.Update(At(2), [a, Entry(At(1))]);
        history.Applied(At(1));
        Expect(
            history.Activity.SequenceEqual([new(origin, 1, 1, 1, 0), new(At(3), 0, 0, 0, 0)]),
            "pre-apply expiry cannot remove a reused path"
        );

        history.Clear();
        var vpn = a with { Via = "vpn", Fallback = true };
        var blocked = Entry(origin, "") with { Via = "Block" };
        history.Update(
            At(2),
            [
                a,
                blocked,
                blocked,
                .. Enumerable.Repeat(vpn, 7),
                .. Enumerable.Repeat(vpn with { Seen = At(2) }, 10),
            ]
        );
        Expect(
            history.Activity.SequenceEqual([
                new(origin, 1, 10, 1, 2),
                new(At(2), 1, 10, 0, 0),
                new(At(4), 0, 0, 0, 0),
            ]),
            "10% direct and 20% blocked include unknown owners and change at constant height and total"
        );
        history.Applied(At(1));
        history.Update(At(2), [blocked with { Seen = At(1) }]);
        Expect(
            history.Activity.SequenceEqual([
                new(origin, 1, 10, 1, 2),
                new(At(1), 0, 1, 0, 1),
                new(At(2), 1, 11, 0, 1),
                new(At(3), 1, 10, 0, 0),
                new(At(4), 0, 0, 0, 0),
            ]),
            "apply resets the whole mix and an unidentified-only window contributes no app height"
        );
    }
}
