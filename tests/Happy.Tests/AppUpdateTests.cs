using System.Net.Http;
using System.Security.AccessControl;
using System.Windows.Input;
using Happy.Desktop;
using Microsoft.Win32;

namespace Happy.Tests;

internal static partial class Tests
{
    static void TestReleaseNotes()
    {
        Expect(
            ReleaseNotes.History.First().Version == AppUpdates.Current
                && ReleaseNotes.History.Select(n => n.Version).Distinct().Count()
                    == ReleaseNotes.History.Length
                && ReleaseNotes.History.All(n => n.Changes.Length > 0),
            "each update has one release note, newest version first"
        );
        var firstUpdate = new Version(1, 0, 1);
        Expect(
            ReleaseNotes.History.Last().Version == firstUpdate
                && ReleaseNotes.Since(new Version(1, 0, 0), firstUpdate).Single().Version
                    == firstUpdate,
            "history starts with the first update and shows it on upgrade from 1.0.0"
        );
        ReleaseNote[] history = Enumerable
            .Range(2, 11)
            .Select(i => new ReleaseNote(new Version(1, i, 0), "Sample"))
            .ToArray();
        var previous = new Version(1, 3, 0);
        var current = new Version(1, 11, 0);
        var missed = ReleaseNotes.Since(previous, current, history);
        Expect(
            missed.Select(n => n.Version.Minor).SequenceEqual([11, 10, 9, 8, 7, 6, 5, 4]),
            "seven skipped releases and the installed release, newest first, no future entries"
        );
        Expect(
            ReleaseNotes.Since(new Version(1, 10, 0), current, history).Single().Version == current
                && ReleaseNotes.Since(current, current, history).Length == 0
                && ReleaseNotes.Since(current, previous, history).Length == 0,
            "one block per upgrade, no duplicate on repair or downgrade"
        );
        var folder = Directory.CreateTempSubdirectory("Happy notes ");
        try
        {
            var path = folder.FullName;
            Expect(
                ReleaseNotes.Seen(path) == null
                    && ReleaseNotes.Pending(path, firstUpdate).Length == 0,
                "fresh install has no prior history"
            );
            var initial = new Version(1, 0, 0);
            Expect(
                ReleaseNotes.Remember(path, initial)
                    && ReleaseNotes.Pending(path, firstUpdate).Single().Version == firstUpdate,
                "show updates by default"
            );
            AppUpdates.Save(path, UpdateMode.Download);
            Expect(
                ReleaseNotes.SetPopupDisabled(path, true)
                    && ReleaseNotes.PopupDisabled(path)
                    && ReleaseNotes.Pending(path, firstUpdate).Length == 0
                    && ReleaseNotes.Since(initial, firstUpdate).Length == 1
                    && AppUpdates.Load(path) == UpdateMode.Download,
                "hide automatic notes without hiding history or changing the update schedule"
            );
            Expect(
                ReleaseNotes.SetPopupDisabled(path, false)
                    && ReleaseNotes.Pending(path, firstUpdate).Length == 1,
                "show the next update after opting back in"
            );
            Expect(
                ReleaseNotes.SetPopupDisabled(path, true)
                    && ReleaseNotes.Remember(path, firstUpdate)
                    && ReleaseNotes.PopupDisabled(path)
                    && ReleaseNotes.SetPopupDisabled(path, false)
                    && !ReleaseNotes.PopupDisabled(path)
                    && ReleaseNotes.Pending(path, firstUpdate).Length == 0,
                "re-enabling popups does not replay dismissed versions"
            );
            Expect(
                !ReleaseNotes.SetPopupDisabled(Path.Combine(path, "mode.txt"), true)
                    && !ReleaseNotes.PopupDisabled(path),
                "report a failed preference write without changing the saved choice"
            );
            Expect(
                ReleaseNotes.Remember(path, previous) && ReleaseNotes.Seen(path) == previous,
                "remember previous version across restarts"
            );
            Expect(
                ReleaseNotes.Remember(path, current)
                    && ReleaseNotes.Remember(path, previous)
                    && ReleaseNotes.Seen(path) == current,
                "older editor cannot reset release history"
            );
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    static void TestUpdateLimits()
    {
        var now = new DateTimeOffset(2026, 12, 22, 17, 52, 5, TimeSpan.Zero);
        using var forbidden = new HttpResponseMessage(HttpStatusCode.Forbidden);
        Expect(
            GitHubRateLimitException.FromResponse(forbidden, now) == null,
            "an ordinary permission error is not evidence of a quota limit"
        );
        forbidden.Headers.Add("X-RateLimit-Remaining", "0");
        forbidden.Headers.Add("X-RateLimit-Reset", "1797963777");
        var limit = GitHubRateLimitException.FromResponse(forbidden, now);
        Expect(
            limit?.RetryAt == now.AddMinutes(30).AddSeconds(52)
                && limit.StatusCode == HttpStatusCode.Forbidden,
            "primary GitHub reset uses Unix seconds"
        );
        forbidden.Headers.RetryAfter = new(TimeSpan.FromMinutes(45));
        Expect(
            GitHubRateLimitException.FromResponse(forbidden, now)?.RetryAt == now.AddMinutes(45),
            "honor a longer retry delay"
        );
        forbidden.Headers.RetryAfter = null;
        forbidden.Headers.Remove("X-RateLimit-Reset");
        forbidden.Headers.Add("X-RateLimit-Reset", long.MaxValue.ToString());
        Expect(
            GitHubRateLimitException.FromResponse(forbidden, now)?.RetryAt == now.AddHours(1),
            "an invalid reset cannot overflow or trigger a retry loop"
        );
        using var secondary = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        Expect(
            GitHubRateLimitException.FromResponse(secondary, now)?.RetryAt == now.AddMinutes(1),
            "secondary limits without a deadline wait at least a minute"
        );
        secondary.Headers.RetryAfter = new(now.AddMinutes(4));
        Expect(
            GitHubRateLimitException.FromResponse(secondary, now)?.RetryAt == now.AddMinutes(4),
            "honor an absolute Retry-After"
        );
        secondary.StatusCode = HttpStatusCode.OK;
        Expect(
            GitHubRateLimitException.FromResponse(secondary, now) == null,
            "a successful response is still usable"
        );
    }

    static void TestEditorReservation()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var root = folder.FullName;
            using var first = EditorReservation.Enter(root, 1, 51);
            using (var other = EditorReservation.Enter(root, 3, 72))
            {
                using var attempt = EditorReservation.Reserve(root, 51, out var blockers, [8, 3]);
                Expect(
                    first != null
                        && other != null
                        && attempt == null
                        && blockers.SequenceEqual([3, 8]),
                    "identify another editor session before handoff"
                );
            }
            using (var gate = EditorReservation.Reserve(root, 51, out var remaining))
            {
                using var blocked = EditorReservation.Enter(root, 4, 83);
                using var setup = File.Open(
                    Path.Combine(root, "editor-update.lock"),
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read
                );
                Expect(
                    gate != null && remaining.Length == 0 && blocked == null,
                    "Setup and the editor can hold the gate together while new editors wait"
                );
            }
            using var reopened = EditorReservation.Enter(root, 4, 83);
            using var ready = EditorReservation.Acknowledgment(out string ticket);
            using var approval = EditorReservation.Approval(ticket);
            string name = @"Local\Happy.Update." + ticket;
            using var sender = EventWaitHandleAcl.OpenExisting(name, EventWaitHandleRights.Modify);
            using var setupWait = EventWaitHandleAcl.OpenExisting(
                name + ".Approved",
                EventWaitHandleRights.Synchronize
            );
            Expect(
                !ready.WaitOne(0) && sender.Set() && ready.WaitOne(0) && !setupWait.WaitOne(0),
                "installer readiness alone cannot authorize replacement"
            );
            Expect(
                !EditorReservation.ApproveUpdate(approval, false, true)
                    && !EditorReservation.ApproveUpdate(approval, true, false)
                    && !setupWait.WaitOne(0),
                "a cancelled handoff or revoked eligibility leaves Setup without approval"
            );
            Expect(
                EditorReservation.ApproveUpdate(approval, true, true)
                    && setupWait.WaitOne(0)
                    && !setupWait.WaitOne(0),
                "Setup can consume the editor's final approval exactly once"
            );
            Expect(
                reopened != null
                    && EditorReservation.CanClose(true, false, false, false)
                    && !EditorReservation.CanClose(false, false, false, false)
                    && !EditorReservation.CanClose(true, false, true, false)
                    && !EditorReservation.CanClose(true, false, false, true),
                "restore, edit or cancellation during verification prevents automatic closure"
            );
        }
        finally
        {
            folder.Delete(true);
        }
    }

    static void TestInstallExit()
    {
        const ModifierKeys chord = ModifierKeys.Control | ModifierKeys.Shift;
        Expect(
            Shell.ExitShortcut(Key.Q, chord, false)
                && !Shell.ExitShortcut(Key.Q, chord, true)
                && !Shell.ExitShortcut(Key.Q, ModifierKeys.Control, false)
                && !Shell.ExitShortcut(Key.Q, chord | ModifierKeys.Alt, false)
                && !Shell.ExitShortcut(Key.W, chord, false),
            "only a deliberate Ctrl+Shift+Q asks to exit the editor"
        );

        string name = $"Happy.Test.Exit.{Guid.NewGuid():N}";
        var scope = EditorReservation.LocalEditor;
        bool Never() => throw new Exception("Unexpected exit prompt");
        Expect(
            scope.CurrentUserOnly
                && scope.CurrentSessionOnly
                && !EditorReservation.ConfirmInstallExit(name, Never, Never),
            "a stale signal cannot prompt after the same-session requester has left"
        );
        using var pending = new AutoResetEvent(true);
        bool Request(Func<bool> idle, Func<bool> confirm) =>
            EditorReservation.TryAcceptExit(idle, confirm, () => pending.WaitOne(0));
        int checks = 0;
        Expect(
            !Request(() => false, Never)
                && !Request(() => true, () => false)
                && !Request(() => ++checks == 1, () => true)
                && checks == 2,
            "busy, declined or newly busy editors refuse installation"
        );
        Expect(
            !Request(() => true, () => pending.WaitOne(0)),
            "a timeout during confirmation withdraws the permission before the editor can close"
        );
        pending.Set();
        Expect(
            Request(() => true, () => true)
                && !pending.WaitOne(0)
                && !Request(() => true, () => true),
            "a confirmed idle exit consumes only one live permission"
        );
    }

    static void TestAppUpdates()
    {
        TestUpdateLimits();
        TestEditorReservation();
        TestInstallExit();
        UpdateTransferTests.Run();
        Version current = new(1, 2, 3);
        byte[] content = "test installer"u8.ToArray();
        string digest = Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();
        JsonObject Metadata(string v) =>
            new()
            {
                ["draft"] = false,
                ["prerelease"] = false,
                ["tag_name"] = "v" + v,
                ["published_at"] = "2025-01-10T09:00:00Z",
                ["assets"] = new JsonArray(
                    new JsonObject
                    {
                        ["name"] = $"Happy-Setup-{v}-x64.exe",
                        ["size"] = content.Length,
                        ["state"] = "uploaded",
                        ["created_at"] = "2025-01-10T09:15:00Z",
                        ["updated_at"] = "2025-01-10T12:30:00+03:00",
                        ["digest"] = "sha256:" + digest,
                        ["browser_download_url"] =
                            $"https://github.com/guideblade/happy/releases/download/v{v}/Happy-Setup-{v}-x64.exe",
                    }
                ),
            };
        AppRelease? Parse(JsonObject doc) =>
            AppUpdates.Parse(JsonSerializer.SerializeToUtf8Bytes(doc), current);
        Expect(
            Parse(Metadata("1.2.3")) == null && Parse(Metadata("1.1.9")) == null,
            "never reinstall or downgrade"
        );
        foreach (string bad in new[] { "1.3", "1.3.0.0", "1.03.0", "1.3.0-rc.1", "2.0.0+dev" })
            Fails<InvalidDataException>(() => Parse(Metadata(bad)), bad);
        foreach (var field in new[] { "draft", "prerelease" })
        {
            var doc = Metadata("1.3.0");
            doc[field] = true;
            Fails<InvalidDataException>(() => Parse(doc), field);
        }
        void Reject(Action<JsonArray> edit)
        {
            var doc = Metadata("1.3.0");
            edit(doc["assets"]!.AsArray());
            Fails<InvalidDataException>(
                () => Parse(doc),
                "untrusted or incomplete installer metadata"
            );
        }
        Reject(a => a.Clear());
        Reject(a => a.Add(a[0]!.DeepClone()));
        Reject(a => a[0]!["state"] = "pending");
        Reject(a => a[0]!["digest"] = null);
        Reject(a => a[0]!["digest"] = "sha256:" + new string('z', 64));
        Reject(a => a[0]!["size"] = 0);
        Reject(a => a[0]!["size"] = int.MaxValue);
        Reject(a => a[0]!["browser_download_url"] = "https://github.com/other/setup.exe");

        var major = Parse(Metadata("2.0.0"))!;
        var minor = Parse(Metadata("1.10.0"))!;
        var patch = Parse(Metadata("1.2.4"))!;
        // Even the most permissive mode must stop at a major version.
        Expect(
            !major.Automatic(UpdateMode.Install, UpdateMode.Download, current)
                && !major.Automatic(UpdateMode.Install, UpdateMode.Install, current),
            "major updates require consent"
        );
        Expect(
            minor.Automatic(UpdateMode.Install, UpdateMode.Install, current),
            "a newer minor version is eligible for automatic installation"
        );
        foreach (var mode in Enum.GetValues<UpdateMode>())
        {
            Expect(
                patch.Automatic(mode, UpdateMode.Download, current)
                    == (mode is UpdateMode.Download or UpdateMode.Install),
                "download requires opt-in"
            );
            Expect(
                patch.Automatic(mode, UpdateMode.Install, current) == (mode == UpdateMode.Install),
                "install requires separate opt-in"
            );
        }
        var verified = TestUpdateEligibility(current, Metadata);

        var folder = Directory.CreateTempSubdirectory("Happy-updates-");
        try
        {
            var path = folder.FullName;
            Expect(AppUpdates.Load(path) == UpdateMode.Check, "only check by default");
            TestEarlyUpdates(path);
            AppUpdates.Save(path, UpdateMode.Check);
            Expect(
                AppUpdates.Load(path) == UpdateMode.Check,
                "return to check-only after install opt-in"
            );
            File.WriteAllText(Path.Combine(path, "mode.txt"), "3");
            Expect(AppUpdates.Load(path) == UpdateMode.Manual, "invalid preference fails closed");
            string cache = Path.Combine(path, "Happy-Setup.exe");
            bool Cached() => verified.IsCached(path, default).GetAwaiter().GetResult();
            Expect(!Cached(), "cache miss");
            File.WriteAllBytes(cache, content);
            Expect(Cached(), "size and digest match");
            using (var installer = verified.VerifyInstaller(path, default).GetAwaiter().GetResult())
                Expect(installer.Length == content.Length, "eligible cached installer opens");
            Fails<InvalidDataException>(
                () => patch.VerifyInstaller(path, default).GetAwaiter().GetResult().Dispose(),
                "a digest alone does not establish a release came from main"
            );
            File.WriteAllBytes(cache, content[..^1]);
            Expect(!Cached(), "truncated installer");
            content[0] ^= 1;
            File.WriteAllBytes(cache, content);
            Expect(!Cached(), "tampered installer");
            Fails<InvalidDataException>(
                () => verified.VerifyInstaller(path, default).GetAwaiter().GetResult().Dispose(),
                "verify cached installer again before launch"
            );
        }
        finally
        {
            folder.Delete(true);
        }
    }

    static void TestEarlyUpdates(string path)
    {
        string other = Path.Combine(path, "second-account");
        AppUpdates.Save(path, UpdateMode.Download);
        AppUpdates.Save(other, UpdateMode.Manual);
        File.WriteAllText(Path.Combine(path, "early-updates.txt"), "True");
        File.WriteAllText(Path.Combine(other, "early-updates.txt"), "False");

        string keyPath = $@"Software\Happy.Tests.{Guid.NewGuid():N}";
        try
        {
            using var root = Registry.CurrentUser.CreateSubKey(keyPath);
            Expect(!Machine.EarlyUpdatesEnabled(root), "stale profile cannot opt in");
            Machine.SetEarlyUpdates(root, true);
            using var key = root.OpenSubKey(@"SOFTWARE\Happy", writable: true)!;
            const string value = "EarlyUpdates";
            Expect(
                Machine.EarlyUpdatesEnabled(root)
                    && key.GetValueKind(value) == RegistryValueKind.DWord
                    && key.GetValue(value) is 1,
                "machine opt-in overrides stale profile preferences"
            );
            Expect(
                AppUpdates.Load(path) == UpdateMode.Download
                    && AppUpdates.Load(other) == UpdateMode.Manual,
                "machine opt-in preserves account schedules"
            );
            AppUpdates.Save(path, UpdateMode.Install);
            Expect(
                AppUpdates.Load(path) == UpdateMode.Install
                    && AppUpdates.Load(other) == UpdateMode.Manual
                    && Machine.EarlyUpdatesEnabled(root),
                "changing an account schedule leaves the other account and machine opt-in alone"
            );

            key.DeleteValue(value);
            Expect(!Machine.EarlyUpdatesEnabled(root), "missing value defaults off");
            key.SetValue(value, "1", RegistryValueKind.String);
            Expect(!Machine.EarlyUpdatesEnabled(root), "string cannot opt in");
            key.SetValue(value, 1L, RegistryValueKind.QWord);
            Expect(!Machine.EarlyUpdatesEnabled(root), "QWORD cannot opt in");
            key.SetValue(value, 2, RegistryValueKind.DWord);
            Expect(!Machine.EarlyUpdatesEnabled(root), "invalid DWORD defaults off");

            Machine.SetEarlyUpdates(root, true);
            Machine.SetEarlyUpdates(root, false);
            Expect(
                !Machine.EarlyUpdatesEnabled(root)
                    && key.GetValueKind(value) == RegistryValueKind.DWord
                    && key.GetValue(value) is 0,
                "machine opt-out persists"
            );
            Expect(
                AppUpdates.Load(path) == UpdateMode.Install
                    && AppUpdates.Load(other) == UpdateMode.Manual,
                "machine opt-out preserves account schedules"
            );
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(keyPath, throwOnMissingSubKey: false);
        }
    }

    static AppRelease TestUpdateEligibility(Version current, Func<string, JsonObject> metadata)
    {
        const string version = "1.3.0";
        const string urgent = "Publish Happy 1.3.0 urgent";
        const string latest = "releases/latest";
        const string main = "git/ref/heads/main";
        const string tag = "git/ref/tags/v1.3.0";
        const string api = "https://api.github.com/repos/guideblade/happy/";
        const string web = "https://github.com/guideblade/happy/releases/";
        const string installed = web + "tag/v1.2.3";
        string commit = new('a', 40),
            head = new('b', 40),
            annotation = new('c', 40);
        string annotated = "git/tags/" + annotation;
        string compare = $"compare/{commit}...{head}?per_page=1";
        DateTimeOffset uploaded = new(2025, 1, 10, 9, 30, 0, TimeSpan.Zero);
        var due = uploaded.AddHours(1);
        JsonObject Asset(JsonObject release) => release["assets"]![0]!.AsObject();
        AppRelease Parse(JsonObject doc) =>
            AppUpdates.Parse(JsonSerializer.SerializeToUtf8Bytes(doc), current)!;

        foreach (var field in new[] { "published_at", "created_at", "updated_at" })
        {
            var release = metadata(version);
            var owner = field == "published_at" ? release : Asset(release);
            owner.Remove(field);
            Fails<InvalidDataException>(() => Parse(release), "missing " + field);
            owner[field] = "2025-01-10T05:45:00-04:00";
            Expect(Parse(release).AvailableAt == due.AddMinutes(15), "wait from latest " + field);
        }
        foreach (
            string? value in new string?[] { null, "bad", "2025-01-10T09:00:00", "2025-01-10" }
        )
        {
            var release = metadata(version);
            Asset(release)["updated_at"] = value;
            Fails<InvalidDataException>(() => Parse(release), "invalid or unzoned asset timestamp");
        }
        var extra = metadata(version);
        extra["assets"]!
            .AsArray()
            .Add(
                new JsonObject
                {
                    ["name"] = "unrelated.zip",
                    ["updated_at"] = "2099-01-01T00:00:00Z",
                }
            );
        Expect(Parse(extra).AvailableAt == due, "only the matching installer starts the wait");

        // Every URL must be a canonical API endpoint. Missing, repeated and
        // unexpected lookups fail the fixture instead of going to the network.
        (AppRelease? Release, DateTimeOffset? RetryAt) Poll(
            DateTimeOffset now,
            string? message = null,
            bool atTip = false,
            Action<Dictionary<string, JsonObject>>? edit = null,
            string v = version,
            string? target = null,
            string? limitedAt = null,
            bool earlyUpdates = false
        )
        {
            target ??= commit;
            string name = "v" + v;
            static JsonObject Ref(string path, string type, string sha) =>
                new()
                {
                    ["ref"] = "refs/" + path,
                    ["object"] = new JsonObject { ["type"] = type, ["sha"] = sha },
                };
            var responses = new Dictionary<string, JsonObject>
            {
                [latest] = metadata(v),
                ["git/ref/tags/" + name] =
                    message == null
                        ? Ref("tags/" + name, "commit", target)
                        : Ref("tags/" + name, "tag", annotation),
                [main] = Ref("heads/main", "commit", atTip ? target : head),
            };
            if (message != null)
                responses[annotated] = new JsonObject
                {
                    ["sha"] = annotation,
                    ["tag"] = name,
                    ["message"] = message,
                    ["object"] = new JsonObject { ["type"] = "commit", ["sha"] = target },
                };
            if (!atTip)
                responses[$"compare/{target}...{head}?per_page=1"] = new JsonObject
                {
                    ["status"] = "ahead",
                    ["behind_by"] = 0,
                    ["base_commit"] = new JsonObject { ["sha"] = target },
                    ["merge_base_commit"] = new JsonObject { ["sha"] = target },
                };
            edit?.Invoke(responses);
            using var cancel = new CancellationTokenSource();
            Task<byte[]> Get(Uri uri, CancellationToken token)
            {
                if (
                    token != cancel.Token
                    || !uri.AbsoluteUri.StartsWith(api, StringComparison.Ordinal)
                )
                    throw new NotSupportedException("Unexpected API origin or cancellation token");
                string endpoint = uri.AbsoluteUri[api.Length..];
                if (!responses.Remove(endpoint, out var json))
                    throw new NotSupportedException("Unexpected update endpoint " + endpoint);
                if (endpoint == limitedAt)
                    throw new HttpRequestException(
                        "Rate limited",
                        null,
                        HttpStatusCode.TooManyRequests
                    );
                return Task.FromResult(JsonSerializer.SerializeToUtf8Bytes(json));
            }
            static Task<Uri> Redirect(Uri uri, CancellationToken token) =>
                throw new NotSupportedException(
                    "A successful releases/latest lookup must not redirect."
                );

            bool ReadEarlyUpdates()
            {
                // InvalidOperationException is treated as bad release metadata.
                // A broken fixture contract must never satisfy a rejection test.
                if (responses.Count != 0)
                    throw new NotSupportedException(
                        "Read early updates before GitHub verification."
                    );
                return earlyUpdates;
            }
            var result = AppUpdates
                .Check(current, Get, cancel.Token, now, Redirect, ReadEarlyUpdates)
                .GetAwaiter()
                .GetResult();
            Expect(responses.Count == 0, "complete main-branch verification even while hidden");
            return result;
        }

        AppRelease Check(
            string? message = null,
            bool atTip = false,
            Action<Dictionary<string, JsonObject>>? edit = null,
            string v = version,
            string? target = null
        )
        {
            var (release, retryAt) = Poll(due, message, atTip, edit, v, target);
            Expect(
                release?.Version == Version.Parse(v) && retryAt == null,
                "eligible release needs no retry"
            );
            return release!;
        }

        int currentCalls = 0;
        Task<byte[]> AlreadyCurrent(Uri uri, CancellationToken _)
        {
            if (++currentCalls != 1 || uri.AbsoluteUri != api + latest)
                throw new NotSupportedException("No ref lookup needed for the installed version");
            return Task.FromResult(
                JsonSerializer.SerializeToUtf8Bytes(metadata(current.ToString()))
            );
        }
        var unchanged = AppUpdates
            .Check(current, AlreadyCurrent, default, due)
            .GetAwaiter()
            .GetResult();
        Expect(
            currentCalls == 1 && unchanged is (null, null),
            "no release or deadline when already current"
        );

        var hidden = Poll(due.AddTicks(-1));
        Expect(
            hidden.Release == null && hidden.RetryAt == due,
            "ordinary release stays hidden until the exact deadline"
        );
        var ordinary = Check();
        Expect(
            ordinary.AvailableAt == due
                && !ordinary.IsAvailable(due.AddTicks(-1))
                && ordinary.IsAvailable(due),
            "lightweight ancestor tag waits exactly one hour"
        );
        var early = Poll(uploaded, earlyUpdates: true);
        Expect(
            early.Release == (ordinary with { AvailableAt = uploaded }) && early.RetryAt == null,
            "early updates skip only the wait after the latest release or asset timestamp"
        );
        var beforeUpload = Poll(uploaded.AddTicks(-1), earlyUpdates: true);
        Expect(
            beforeUpload.Release == null && beforeUpload.RetryAt == uploaded,
            "early updates cannot precede the installer timestamp"
        );
        var verifiedEarly = Poll(uploaded, atTip: true, earlyUpdates: true);
        AppUpdates.EnsureCurrent(early.Release!, verifiedEarly.Release, uploaded);
        Fails<InvalidDataException>(
            () => AppUpdates.EnsureCurrent(early.Release!, hidden.Release, due.AddTicks(-1)),
            "turning off early updates withdraws a pending installer during the wait"
        );
        Fails<InvalidDataException>(
            () => Poll(uploaded, edit: r => r[compare]["status"] = "diverged", earlyUpdates: true),
            "early updates still require verified main ancestry"
        );
        Fails<InvalidDataException>(
            () => Poll(uploaded, edit: r => Asset(r[latest])["digest"] = null, earlyUpdates: true),
            "early updates still require an installer digest"
        );
        var earlyMajor = Poll(uploaded, v: "2.0.0", earlyUpdates: true).Release!;
        Expect(
            !earlyMajor.Automatic(UpdateMode.Install, UpdateMode.Download, current)
                && !early.Release!.Automatic(UpdateMode.Manual, UpdateMode.Download, current),
            "early updates respect major-version consent and the selected mode"
        );
        var tip = Check(atTip: true, edit: r =>
        {
            r[latest]["name"] = urgent;
            r[latest]["body"] = urgent;
            r[latest]["target_commitish"] = "main";
        });
        Expect(tip.AvailableAt == due, "release text cannot grant urgency");
        var future = Poll(due, urgent, edit: r =>
            r[latest]["published_at"] = "2099-01-10T09:00:00Z"
        );
        Expect(
            future.Release == null
                && future.RetryAt == new DateTimeOffset(2099, 1, 10, 9, 0, 0, TimeSpan.Zero),
            "future urgent releases expose only their publication deadline"
        );
        foreach (string suffix in new[] { "", "\n", "\r\n" })
        {
            var (fast, retryAt) = Poll(uploaded, urgent + suffix);
            Expect(
                fast != null
                    && retryAt == null
                    && fast.AvailableAt == uploaded
                    && !fast.IsAvailable(uploaded.AddTicks(-1))
                    && fast.IsAvailable(uploaded),
                "exact annotation skips only the one-hour wait"
            );
        }
        var expedited = Poll(uploaded, urgent, earlyUpdates: true);
        AppUpdates.EnsureCurrent(expedited.Release!, Poll(uploaded, urgent).Release, uploaded);
        foreach (
            string message in new[]
            {
                "Publish Happy 1.3.0",
                "Publish Happy 1.2.9 urgent",
                "Publish Happy 1.3.0 URGENT",
                " " + urgent,
                urgent + " ",
                urgent + "\r",
                urgent + "\n\n",
                urgent + "\nmore",
            }
        )
        {
            var normal = Poll(uploaded, message, atTip: true);
            Expect(normal.Release == null && normal.RetryAt == due, "reject urgency lookalikes");
        }
        var major = Check("Publish Happy 2.0.0 urgent", v: "2.0.0");
        Expect(
            major.AvailableAt == uploaded
                && !major.Automatic(UpdateMode.Install, UpdateMode.Download, current)
                && !major.Automatic(UpdateMode.Install, UpdateMode.Install, current),
            "urgent major updates still require explicit consent"
        );

        void Reject(Action<Dictionary<string, JsonObject>> edit, string name) =>
            Fails<InvalidDataException>(() => Check(urgent, edit: edit), name);
        Reject(r => r[tag]["ref"] = "refs/tags/v1.3.1", "wrong tag ref");
        Reject(r => r[tag]["object"]!["type"] = "tree", "wrong tag object");
        Reject(r => r[tag]["object"]!["sha"] = "abcd", "abbreviated annotation hash");
        Reject(r => r[annotated]["sha"] = head, "annotation hash mismatch");
        Reject(r => r[annotated]["tag"] = "v1.3.1", "annotation version mismatch");
        Reject(r => r[annotated].Remove("message"), "missing annotation text");
        Reject(r => r[annotated]["object"]!["type"] = "tag", "nested tag");
        Reject(r => r[annotated]["object"]!["sha"] = new string('z', 40), "invalid commit hash");
        Reject(r => r[main]["ref"] = "refs/heads/preview", "wrong branch");
        Reject(r => r[main]["object"]!["type"] = "tag", "main must point to a commit");
        Reject(r => r[main]["object"]!["sha"] = "", "missing main commit");
        foreach (string status in new[] { "behind", "diverged", "identical" })
            Reject(
                r =>
                {
                    r[latest]["target_commitish"] = "main";
                    r[compare]["status"] = status;
                },
                "declared main cannot override " + status + " history"
            );
        Reject(r => r[compare]["behind_by"] = 1, "tag has commits outside main");
        Reject(r => r[compare]["base_commit"]!["sha"] = head, "wrong comparison base");
        Reject(r => r[compare]["merge_base_commit"]!["sha"] = head, "tag is not the merge base");
        Reject(r => r[compare].Remove("behind_by"), "incomplete ancestry response");

        foreach (string endpoint in new[] { tag, annotated, main, compare })
        {
            var failure = Fails<HttpRequestException>(
                () => Poll(due, urgent, limitedAt: endpoint),
                "rate limit during verification at " + endpoint
            );
            Expect(
                failure.StatusCode == HttpStatusCode.TooManyRequests,
                "preserve verification errors"
            );
        }

        void Denied(
            HttpStatusCode status,
            string? location,
            bool upToDate = false,
            bool allowRedirect = true
        )
        {
            using var cancel = new CancellationTokenSource();
            var original = new HttpRequestException("API unavailable", null, status);
            var calls = new List<string>();
            Task<byte[]> Get(Uri uri, CancellationToken token)
            {
                calls.Add(uri.AbsoluteUri);
                Expect(token == cancel.Token, "API cancellation token");
                return Task.FromException<byte[]>(original);
            }
            Task<Uri> Redirect(Uri uri, CancellationToken token)
            {
                calls.Add(uri.AbsoluteUri);
                Expect(token == cancel.Token, "redirect cancellation token");
                return location == null
                    ? Task.FromException<Uri>(new HttpRequestException("Web unavailable"))
                    : Task.FromResult(new Uri(location, UriKind.RelativeOrAbsolute));
            }
            var check = allowRedirect
                ? AppUpdates.Check(current, Get, cancel.Token, redirect: Redirect)
                : AppUpdates.Check(current, Get, cancel.Token);
            if (upToDate)
                Expect(
                    check.GetAwaiter().GetResult() is (null, null),
                    "already current at " + location
                );
            else
                Expect(
                    ReferenceEquals(
                        original,
                        Fails<HttpRequestException>(
                            () => check.GetAwaiter().GetResult(),
                            "unverified update " + location
                        )
                    ),
                    "preserve the original API error for " + location
                );
            bool fallback =
                allowRedirect
                && status is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests;
            Expect(
                calls.SequenceEqual(fallback ? [api + latest, web + "latest"] : [api + latest]),
                "only the first API request and at most one redirect lookup for " + location
            );
        }
        // Both status codes enter the same redirect validator. Cover its
        // boundaries once while exercising success and failure for each status.
        Denied(HttpStatusCode.Forbidden, installed, upToDate: true);
        Denied(HttpStatusCode.TooManyRequests, web + "tag/v1.1.99", upToDate: true);
        Denied(HttpStatusCode.Forbidden, web + "tag/v1.2.4");
        Denied(HttpStatusCode.TooManyRequests, web + "tag/v1.10.0");
        Denied(HttpStatusCode.Forbidden, null);
        Denied(HttpStatusCode.TooManyRequests, installed, allowRedirect: false);
        Denied(HttpStatusCode.InternalServerError, installed);
        foreach (
            string location in new[]
            {
                "http://github.com/guideblade/happy/releases/tag/v1.2.3",
                "https://github.com.example/guideblade/happy/releases/tag/v1.2.3",
                "https://user@github.com/guideblade/happy/releases/tag/v1.2.3",
                "https://github.com:8443/guideblade/happy/releases/tag/v1.2.3",
                "https://github.com/other/happy/releases/tag/v1.2.3",
                "https://github.com/guideblade/other/releases/tag/v1.2.3",
                "/guideblade/happy/releases/tag/v1.2.3",
                web + "latest",
                web + "tag/1.2.3",
                web + "tag/v1.2",
                web + "tag/v1.02.3",
                web + "tag/v1.2.2.0",
                web + "tag/v1.2.2-rc.1",
                installed + "/",
                installed + "?query",
                installed + "#fragment",
            }
        )
            Denied(HttpStatusCode.Forbidden, location);

        using (var cancel = new CancellationTokenSource())
        {
            int gets = 0,
                redirects = 0;
            Task<byte[]> Cancel(Uri uri, CancellationToken token)
            {
                gets++;
                cancel.Cancel();
                return Task.FromCanceled<byte[]>(token);
            }
            Task<Uri> Redirect(Uri uri, CancellationToken token)
            {
                redirects++;
                return Task.FromResult(new Uri(installed));
            }
            Fails<OperationCanceledException>(
                () =>
                    AppUpdates
                        .Check(current, Cancel, cancel.Token, redirect: Redirect)
                        .GetAwaiter()
                        .GetResult(),
                "cancelled API request"
            );
            Expect(gets == 1 && redirects == 0, "cancellation cannot trigger a fallback");
        }

        AppUpdates.EnsureCurrent(ordinary, tip, due);
        var unverified = Parse(metadata(version));
        Fails<InvalidDataException>(
            () => AppUpdates.EnsureCurrent(unverified, unverified, due),
            "a parsed release without a verified commit cannot be launched"
        );
        Fails<InvalidDataException>(
            () => AppUpdates.EnsureCurrent(ordinary, ordinary, due.AddTicks(-1)),
            "still waiting before launch"
        );
        var changedHash = Check(edit: r =>
            Asset(r[latest])["digest"] = "sha256:" + new string('f', 64)
        );
        var replaced = Check(target: new string('d', 40));
        var nowUrgent = Check(urgent);
        var changedObject = Check("Publish Happy 1.3.0");
        var changedTime = Check(edit: r => Asset(r[latest])["updated_at"] = "2025-01-10T09:26:00Z");
        foreach (
            var fresh in new AppRelease?[]
            {
                null,
                changedHash,
                replaced,
                nowUrgent,
                changedObject,
                changedTime,
                major,
            }
        )
            Fails<InvalidDataException>(
                () => AppUpdates.EnsureCurrent(ordinary, fresh, due),
                "release changed before install"
            );
        Fails<InvalidDataException>(
            () => AppUpdates.EnsureCurrent(nowUrgent, ordinary, due),
            "urgent marker removed"
        );
        return ordinary;
    }
}
