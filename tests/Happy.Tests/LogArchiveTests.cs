using System.Globalization;
using Happy.Desktop;

namespace Happy.Tests;

internal static partial class Tests
{
    static void CheckHourReplacement(
        string root,
        string path,
        string[] lines,
        DateTimeOffset cutoff
    )
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        void Run(uint error, int expectedAttempts, bool success)
        {
            File.WriteAllLines(path, lines.Take(2));
            var original = File.ReadAllBytes(path);
            int attempts = 0;
            void Replace(string temp, string target)
            {
                if (++attempts > expectedAttempts)
                    throw new InvalidOperationException("Exceeded hour replacement retry limit");
                if (attempts == 1 || !success)
                {
                    if (success)
                        File.AppendAllText(target, lines[2] + Environment.NewLine);
                    throw new IOException("Injected replacement conflict", unchecked((int)error));
                }
                // Model a successful replacement without a second Windows ReplaceFile race.
                File.Move(temp, target, true);
            }
            var archive = new LogArchive(root, Replace);
            using (archive)
                archive.Expire(cutoff);
            Expect(
                attempts == expectedAttempts
                    && archive.Failed == !success
                    && !Directory.EnumerateFiles(root, "*.tmp", SearchOption.AllDirectories).Any()
                    && (
                        success
                            ? File.ReadAllLines(path).SequenceEqual([lines[0], lines[2]])
                            : File.ReadAllBytes(path).SequenceEqual(original)
                    ),
                $"hour replacement 0x{error:X8} after {attempts} attempts, {archive.Failure}"
            );
        }

        Run(0x80070497, 2, true);
        Run(0x80070020, 2, true);
        Run(0x80070005, 1, false);
        Run(0x80070497, 3, false);
    }

    static void CheckUpdateReceipts(string home, DateTimeOffset now)
    {
        var logs = Path.Combine(home, "Logs");
        var current = new Version(1, 2, 0);
        string Receipt(DateTimeOffset at, string versions = "1.1.0|1.2.0") =>
            FormattableString.Invariant($"{at.ToFileTime()}|{versions}");
        LogAppUpdate[] Reopen()
        {
            using var archive = new LogArchive(logs);
            var recording = archive
                .ReadAsync(DateTimeOffset.MinValue, DateTimeOffset.MaxValue)
                .GetAwaiter()
                .GetResult();
            Expect(!recording.Incomplete, "imported update recordings are readable");
            return recording.Updates;
        }

        new RecordingSettings(LogMode.Manual, 15).Save(home);
        LogAppUpdate.Import(home, Receipt(now.AddMinutes(-45)), current, now);
        Expect(!Directory.Exists(logs), "manual recording creates no logs at editor startup");

        new RecordingSettings(LogMode.Always, 15).Save(home);
        LogRetention.Save(home, 30);
        foreach (
            var invalid in new[]
            {
                "bad|1.1.0|1.2.0",
                Receipt(now.AddMinutes(-4), "1.1.0|1.1.1"),
                Receipt(now.AddMinutes(-3), "1.3.0|1.2.0"),
                Receipt(now.AddMinutes(1)),
                Receipt(now.AddMinutes(-31)),
            }
        )
            LogAppUpdate.Import(home, invalid, current, now);
        Expect(
            Reopen().Length == 0,
            "malformed, mismatched, downgrade, future and expired receipts are ignored"
        );

        var receipt = Receipt(now);
        LogAppUpdate.Import(home, receipt, current, now);
        LogAppUpdate.Import(home, receipt, current, now);
        Expect(
            Reopen().Single() == new LogAppUpdate(now, "1.1.0", "1.2.0"),
            "repeated startup imports the installation once"
        );
        using (var archive = new LogArchive(logs))
            archive.Expire(now.AddMinutes(1));
        var later = now.AddMinutes(31);
        LogRetention.Save(home, 0);
        LogAppUpdate.Import(home, receipt, current, later);
        Expect(Reopen().Length == 0, "extending retention cannot resurrect an expired update");

        var next = Receipt(later, "1.2.0|1.2.1");
        var upgraded = new Version(1, 2, 1);
        LogAppUpdate.Import(home, next, upgraded, later);
        Expect(Reopen().Single().At == later, "a subsequent update still records");
        using (var archive = new LogArchive(logs))
            Expect(archive.ClearAsync().GetAwaiter().GetResult(), "clear the imported update");
        LogAppUpdate.Import(home, next, upgraded, later);
        Expect(Reopen().Length == 0, "restarting after deletion cannot recreate a cleared update");
    }

    static void TestLogArchive()
    {
        var temp = Directory.CreateTempSubdirectory("happy-log-archive-");
        try
        {
            var root = Path.Combine(temp.FullName, "Logs");
            var defaults = new RecordingSettings(LogMode.OnOpen, 15);
            Expect(
                RecordingSettings.Load(temp.FullName) == defaults,
                "record only on open by default"
            );
            // Each persisted value once. Only Always changes the effective delay.
            foreach (int delay in RecordingSettings.Delays)
            {
                var mode = delay switch
                {
                    5 => LogMode.Always,
                    0 or RecordingSettings.Never => LogMode.Manual,
                    _ => LogMode.OnOpen,
                };
                var timing = new RecordingSettings(mode, delay);
                timing.Save(temp.FullName);
                var loaded = RecordingSettings.Load(temp.FullName);
                Expect(
                    loaded == timing
                        && loaded.EffectiveDelay
                            == (mode == LogMode.Always ? RecordingSettings.Never : delay),
                    $"saved and effective recording schedule after restart for {timing}"
                );
            }
            foreach (
                string malformed in new[]
                {
                    "Always",
                    "Always 2",
                    "1 15",
                    "Always 15 extra",
                    "Bad -1",
                }
            )
            {
                File.WriteAllText(Path.Combine(temp.FullName, "log-recording.txt"), malformed);
                Expect(
                    RecordingSettings.Load(temp.FullName) == defaults,
                    "invalid setting cannot enable background recording"
                );
            }
            Expect(LogRetention.Load(temp.FullName) == 60, "recordings default to an hour");
            foreach (int minutes in LogRetention.Options)
            {
                LogRetention.Save(temp.FullName, minutes);
                Expect(LogRetention.Load(temp.FullName) == minutes, "retention survives restart");
            }
            File.WriteAllText(Path.Combine(temp.FullName, "log-retention.txt"), "corrupt");
            Expect(LogRetention.Load(temp.FullName) == 0, "invalid preference cannot expire logs");
            string FileAt(DateTimeOffset at) =>
                Path.Combine(
                    root,
                    at.ToLocalTime()
                        .ToString("yyyy/MM/dd/HH", CultureInfo.InvariantCulture)
                        .Replace('/', Path.DirectorySeparatorChar) + ".jsonl"
                );
            var boundary = new DateTimeOffset(
                new DateTime(2026, 2, 10, 12, 0, 0, DateTimeKind.Local)
            );
            var earlier = boundary.AddTicks(-1);
            CheckUpdateReceipts(Path.Combine(temp.FullName, "Receipts"), boundary);
            var cutoff = boundary.AddMinutes(15);
            const string vpn = "00000000000040008000000000000001";
            var names = new Dictionary<string, string>
            {
                [vpn] = "Работа",
                ["unused"] = "private-other-profile",
            };
            TrafficEntry Sample(DateTimeOffset seen) =>
                new(
                    seen.ToUniversalTime(),
                    new(
                        SampleApplication,
                        "Example",
                        42,
                        null,
                        null,
                        boundary.AddHours(-1),
                        "S-1-5-18"
                    ),
                    SampleApplication,
                    "tcp",
                    "example.test:443",
                    vpn,
                    true,
                    new RouteDecision("Block", new Rule("Domain", "secret.test", "Block")),
                    TrafficIssue.Mismatch,
                    Revision: "private-revision"
                );

            const string revision = "0123456789ABCDEF",
                launch = "ABCDEF0123456789ABCDEF0123456789";
            using (var observed = new LogArchive(Path.Combine(temp.FullName, "Observed")))
            {
                observed.Append([
                    Sample(cutoff) with
                    {
                        Revision = revision,
                        Launch = launch,
                        RuleIndex = 0,
                        Sequence = 81,
                        Missed = 4,
                    },
                ]);
                var reopened = observed.ReadAsync(cutoff, cutoff).GetAwaiter().GetResult();
                Expect(
                    !reopened.Incomplete
                        && reopened.Entries.Single()
                            is {
                                Revision: revision,
                                Launch: launch,
                                RuleIndex: 0,
                                Sequence: 81,
                                Missed: 4,
                                Expected: null
                            },
                    "archive retains router identity, decision index and gaps without a predicted rule"
                );
            }
            var archive = new LogArchive(root);
            using (archive)
            {
                archive.Append([Sample(earlier), Sample(cutoff), Sample(boundary)], names);
                names[vpn] = "Renamed";
                archive.Applied(cutoff.AddTicks(1));
                archive.Expire(null);
                var recorded = archive
                    .ReadAsync(earlier, cutoff.AddTicks(1))
                    .GetAwaiter()
                    .GetResult();
                Expect(
                    !recorded.Incomplete
                        && recorded
                            .Entries.Select(e => e.Seen)
                            .SequenceEqual([earlier, boundary, cutoff])
                        && recorded.Landmarks.SequenceEqual([cutoff.AddTicks(1)]),
                    "queued reads include both boundaries and order late decisions across hours"
                );
                Expect(
                    recorded.Entries.All(e =>
                        e.App == Sample(e.Seen).App
                        && e.Via == vpn
                        && e.RecordedRouteName == "Работа"
                        && e.Fallback
                        && e.Expected == null
                        && e.Revision == ""
                        && e.Issue == TrafficIssue.SettingsChanged
                    ),
                    "reopen the original identity and route without a saved comparison"
                );
                var instant = archive.ReadAsync(cutoff, cutoff).GetAwaiter().GetResult();
                Expect(
                    instant.Entries.Single().Seen == cutoff && instant.Landmarks.Length == 0,
                    "single instant excludes adjacent observations"
                );
            }
            string path = FileAt(boundary);
            var lines = File.ReadAllLines(path);
            Expect(
                !archive.Failed
                    && archive.Root == root
                    && File.Exists(FileAt(earlier))
                    && lines.Length == 3,
                "hour partition, keep-all and disposal flush"
            );
            using var saved = JsonDocument.Parse(lines[0]);
            var row = saved.RootElement;
            Expect(
                row.GetProperty("type").GetString() == "connection"
                    && row.GetProperty("pid").GetInt32() == 42
                    && row.GetProperty("path").GetString() == SampleApplication
                    && row.GetProperty("destination").GetString() == "example.test:443"
                    && row.GetProperty("via").GetString() == vpn
                    && row.GetProperty("routeName").GetString() == "Работа"
                    && row.GetProperty("time").GetDateTimeOffset().EqualsExact(cutoff)
                    && !lines[0].Contains("secret.test")
                    && !lines[0].Contains("private-"),
                "persist observation, local offset and original route name only"
            );
            using var marker = JsonDocument.Parse(lines[2]);
            Expect(
                marker.RootElement.GetProperty("type").GetString() == "rules-applied",
                "record the rule application landmark"
            );

            var conflicts = Path.Combine(temp.FullName, "Conflicts");
            CheckHourReplacement(
                conflicts,
                Path.Combine(conflicts, Path.GetRelativePath(root, path)),
                lines,
                cutoff
            );
            var ranges = Path.Combine(temp.FullName, "Ranges");
            var hourFile = Path.Combine(ranges, Path.GetRelativePath(root, path));
            var updateFile = Path.ChangeExtension(hourFile, "updates.jsonl");
            var update = new LogAppUpdate(boundary, "1.1.0", "1.2.0");
            var rebuild = new LogAppUpdate(cutoff, "1.2.0", "1.2.0");
            using (archive = new LogArchive(ranges))
            {
                archive.AppUpdated(update);
                archive.Applied(boundary);
                Expect(
                    archive.ReadAsync(cutoff, cutoff).GetAwaiter().GetResult().Landmarks.Length
                        == 0,
                    "initial request can exclude an earlier marker"
                );
                archive.Applied(cutoff);
                archive.AppUpdated(rebuild);
                Expect(
                    archive.ReadAsync(cutoff, cutoff).GetAwaiter().GetResult().Landmarks.Single()
                        == cutoff,
                    "a subsequent read sees appends to the same hour"
                );
                var exited = Sample(cutoff);
                var account = exited.App with
                {
                    Pid = null,
                    Started = null,
                    UserSid = "S-1-5-21-1-2-3-1001",
                };
                archive.Append([exited with { App = account }]);
                var reopened = archive.ReadAsync(cutoff, cutoff).GetAwaiter().GetResult();
                Expect(
                    !reopened.Incomplete && reopened.Entries.Single().App == account,
                    "restore a router-confirmed account after the process has exited"
                );
                Expect(
                    reopened.Updates.Single() == rebuild && reopened.Landmarks.Single() == cutoff,
                    "same-version updates and rule changes remain distinct at the same instant"
                );
                var updates = File.ReadAllLines(updateFile);
                using var savedUpdate = JsonDocument.Parse(updates[0]);
                Expect(
                    savedUpdate.RootElement.GetProperty("type").GetString() == "app-update"
                        && savedUpdate.RootElement.EnumerateObject().Count() == 5
                        && File.ReadAllLines(hourFile).Length == 3,
                    "update metadata stays out of older editors' connection and rule files"
                );
                archive.Expire(cutoff);
                var retained = archive.ReadAsync(boundary, cutoff).GetAwaiter().GetResult();
                Expect(
                    !archive.Failed
                        && !retained.Incomplete
                        && retained.Updates.SequenceEqual([rebuild])
                        && File.ReadAllLines(updateFile).SequenceEqual([updates[1]]),
                    $"expiry preserves the update exactly at the cutoff ({archive.Failure})"
                );
                Expect(
                    archive.ClearAsync().GetAwaiter().GetResult()
                        && !File.Exists(updateFile)
                        && !File.Exists(hourFile),
                    "deleting recordings also removes app updates"
                );
                var invalid = JsonNode.Parse(updates[0])!;
                invalid["previous"] = "1.1.0+private";
                File.WriteAllLines(
                    updateFile,
                    new[] { invalid.ToJsonString(), updates[0], lines[2] }
                );
                var damagedUpdates = archive
                    .ReadAsync(boundary, cutoff.AddTicks(1))
                    .GetAwaiter()
                    .GetResult();
                Expect(
                    damagedUpdates.Incomplete
                        && damagedUpdates.Updates.Single() == update
                        && damagedUpdates.Landmarks.Length == 0,
                    "invalid versions and misplaced rule rows do not hide valid app updates"
                );
                Expect(
                    !archive.ClearAsync().GetAwaiter().GetResult() && File.Exists(updateFile),
                    "refuse to delete a mixed update file"
                );
            }
            var otherHour = FileAt(boundary.AddHours(1));
            // Older v1 rows lack display name and process start time. Preserve
            // usable records around damage without consulting the machine.
            var legacy = JsonNode.Parse(lines[0])!.AsObject();
            legacy.Remove("name");
            legacy.Remove("started");
            legacy.Remove("userSid");
            legacy.Remove("routeName");
            foreach (var key in new[] { "revision", "launch", "ruleIndex", "sequence", "missed" })
                legacy.Remove(key);
            legacy["routerPath"] = "Background task";
            legacy["destination"] = "[2001:db8::1]:443";
            string Invalid(string key, JsonNode? value)
            {
                var copy = legacy.DeepClone();
                copy[key] = value;
                return copy.ToJsonString();
            }
            File.WriteAllLines(
                path,
                new[]
                {
                    "partial",
                    legacy.ToJsonString(),
                    Invalid("schema", "unrelated"),
                    Invalid("revision", "private-revision"),
                    Invalid("launch", launch),
                    Invalid("ruleIndex", -1),
                    Invalid("sequence", 0.5),
                    Invalid("missed", -1),
                    Invalid("pid", 0),
                    Invalid("pid", -1),
                    Invalid("userSid", "untrusted-name"),
                    Invalid("pid", 1L << 40),
                    Invalid("path", @"..\relative.exe"),
                    Invalid("path", @"C:\Apps\..\example.exe"),
                    Invalid("routerPath", "invalid\nlabel"),
                    Invalid("destination", "localhost"),
                    Invalid("destination", "site.test:65536"),
                    Invalid("destination", "https://site.test:443"),
                    Invalid("started", cutoff.AddSeconds(1)),
                    Invalid("via", "untrusted-route"),
                    new string('x', 600000),
                    lines[2],
                    lines[0],
                }
            );
            using (archive = new LogArchive(root))
            {
                var result = archive
                    .ReadAsync(boundary, cutoff.AddMinutes(1))
                    .GetAwaiter()
                    .GetResult();
                Expect(
                    result.Incomplete
                        && !archive.Failed
                        && result.Entries.Length == 2
                        && result.Entries[0].App
                            is { Name: "player", Pid: 42, Started: null, UserSid: null }
                        && result.Entries[0].EnginePath == "Background task"
                        && result.Entries[1].App.Name == "Example"
                        && result.Landmarks.Single() == cutoff.AddTicks(1),
                    "legacy read and malformed row isolation with stable ties"
                );
            }
            File.WriteAllLines(path, lines);
            var unrelated = Path.Combine(root, "notes.jsonl");
            File.WriteAllText(otherHour, "{\"type\":\"foreign\"}\n");
            File.WriteAllText(unrelated, "leave me");
            using (archive = new LogArchive(root))
                archive.Expire(cutoff);
            Expect(
                !archive.Failed
                    && !File.Exists(FileAt(earlier))
                    && File.ReadAllLines(path).SequenceEqual([lines[0], lines[2]]),
                $"remove old hours and only older rows in a mixed unsorted hour ({archive.Failure})"
            );
            using (archive = new LogArchive(root))
            {
                archive.Applied(boundary.AddHours(1));
                archive.Applied(boundary.AddDays(3));
            }
            Expect(
                archive.Failed
                    && File.ReadAllText(otherHour) == "{\"type\":\"foreign\"}\n"
                    && File.Exists(FileAt(boundary.AddDays(3))),
                "reject an unrelated hour and continue writing"
            );

            using (archive = new LogArchive(root))
            {
                archive.Applied(boundary.AddDays(4));
                var clear = archive.ClearAsync();
                archive.Applied(boundary.AddDays(5));
                Expect(clear.GetAwaiter().GetResult(), "clear completes on writer queue");
            }
            Expect(
                !File.Exists(path)
                    && !File.Exists(FileAt(boundary.AddDays(3)))
                    && !File.Exists(FileAt(boundary.AddDays(4)))
                    && File.Exists(FileAt(boundary.AddDays(5)))
                    && File.ReadAllText(unrelated) == "leave me"
                    && File.Exists(otherHour),
                "clear preserves unrelated files and later writes"
            );

            var damaged = FileAt(boundary.AddDays(5));
            File.AppendAllText(damaged, "partial");
            var original = File.ReadAllBytes(damaged);
            using (archive = new LogArchive(root))
            {
                archive.Expire(boundary.AddDays(7));
                Expect(
                    !archive.ClearAsync().GetAwaiter().GetResult(),
                    "partial archive reports incomplete cleanup"
                );
            }
            Expect(
                archive.Failed && File.ReadAllBytes(damaged).SequenceEqual(original),
                "never truncate a damaged or mixed-format file"
            );

            using (archive = new LogArchive(unrelated))
            {
                archive.Append([Sample(boundary)]);
                Expect(
                    !archive.ClearAsync().GetAwaiter().GetResult(),
                    "invalid archive root fails closed"
                );
            }
            Expect(
                archive.Failed && File.ReadAllText(unrelated) == "leave me",
                "write error is visible to the UI"
            );

            // Two instances of the same wall-clock hour, independent of the
            // machine's own time zone. Reuse an actual archive record.
            var dstRoot = Path.Combine(temp.FullName, "Repeated");
            string folder = Directory
                .CreateDirectory(Path.Combine(dstRoot, "2026", "10", "25"))
                .FullName;
            string hour = Path.Combine(folder, "02.jsonl");
            var sample = JsonNode.Parse(lines[2])!;
            string Repeated(int offset)
            {
                sample["time"] = new DateTimeOffset(
                    2026,
                    10,
                    25,
                    2,
                    30,
                    0,
                    TimeSpan.FromHours(offset)
                );
                return sample.ToJsonString();
            }
            string second = Repeated(1);
            File.WriteAllLines(hour, new[] { Repeated(2), second });
            using (archive = new LogArchive(dstRoot))
            {
                var firstInstant = new DateTimeOffset(2026, 10, 25, 0, 30, 0, TimeSpan.Zero);
                var repeated = archive
                    .ReadAsync(firstInstant, firstInstant.AddHours(1))
                    .GetAwaiter()
                    .GetResult();
                Expect(
                    repeated.Landmarks.SequenceEqual([firstInstant, firstInstant.AddHours(1)]),
                    "read both offsets during a repeated local hour"
                );
                archive.Expire(new DateTimeOffset(2026, 10, 25, 1, 0, 0, TimeSpan.Zero));
            }
            Expect(
                !archive.Failed && File.ReadAllLines(hour).SequenceEqual([second]),
                $"expiry distinguishes both offsets in a repeated local hour ({archive.Failure})"
            );

            // Some Windows installations require a privilege to create links.
            var link = Path.Combine(temp.FullName, "Linked");
            try
            {
                Directory.CreateSymbolicLink(link, dstRoot);
            }
            catch (Exception e)
                when (e is UnauthorizedAccessException or IOException or NotSupportedException)
            {
                return;
            }
            using (archive = new LogArchive(link))
            {
                var unsafeRead = archive
                    .ReadAsync(DateTimeOffset.MinValue, DateTimeOffset.MaxValue)
                    .GetAwaiter()
                    .GetResult();
                Expect(
                    unsafeRead.Incomplete && unsafeRead.Landmarks.Length == 0,
                    "never read linked archive root"
                );
                archive.Applied(boundary);
                Expect(
                    !archive.ClearAsync().GetAwaiter().GetResult(),
                    "refuse a linked archive root"
                );
            }
            Expect(
                archive.Failed
                    && File.Exists(hour)
                    && !Directory.Exists(Path.Combine(dstRoot, "2026", "02")),
                "never write through or clear a linked root"
            );
        }
        finally
        {
            temp.Delete(true);
        }
    }
}
