using Happy.Desktop;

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

    static void TestAppUpdates()
    {
        Version current = new(1, 2, 3);
        byte[] content = "test installer"u8.ToArray();
        string digest = Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();
        JsonObject Metadata(string v) =>
            new()
            {
                ["draft"] = false,
                ["prerelease"] = false,
                ["tag_name"] = "v" + v,
                ["assets"] = new JsonArray(
                    new JsonObject
                    {
                        ["name"] = $"Happy-Setup-{v}-x64.exe",
                        ["size"] = content.Length,
                        ["state"] = "uploaded",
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
        foreach (var mode in Enum.GetValues<UpdateMode>())
        {
            Expect(
                !major.Automatic(mode, UpdateMode.Download, current)
                    && !major.Automatic(mode, UpdateMode.Install, current),
                "major updates require consent"
            );
            foreach (var release in new[] { minor, patch })
            {
                Expect(
                    release.Automatic(mode, UpdateMode.Download, current)
                        == (mode is UpdateMode.Download or UpdateMode.Install),
                    "download requires opt-in"
                );
                Expect(
                    release.Automatic(mode, UpdateMode.Install, current)
                        == (mode == UpdateMode.Install),
                    "install requires separate opt-in"
                );
            }
        }
        string assets =
            $"<a href=\"{minor.Url.AbsolutePath}\"></a>"
            + $"<clipboard-copy aria-label=\"Copy to clipboard digest for Happy-Setup-1.10.0-x64.exe\" value=\"sha256:{digest}\"></clipboard-copy>";
        var fallback = AppUpdates.ParseAssets(minor.Version, assets);
        Expect(
            fallback.Hash == digest && fallback.Url == minor.Url,
            "rate limit fallback pins the same digest"
        );
        foreach (
            string invalid in new[]
            {
                assets + assets,
                assets.Replace(digest, "123"),
                assets.Replace("x64", "arm"),
                assets.Replace("/guideblade/", "/other/"),
            }
        )
            Fails<InvalidDataException>(
                () => AppUpdates.ParseAssets(minor.Version, invalid),
                "reject ambiguous release page"
            );

        var folder = Directory.CreateTempSubdirectory("Happy-updates-");
        try
        {
            var path = folder.FullName;
            Expect(AppUpdates.Load(path) == UpdateMode.Check, "only check by default");
            foreach (var mode in Enum.GetValues<UpdateMode>())
            {
                AppUpdates.Save(path, mode);
                Expect(AppUpdates.Load(path) == mode, "update preference roundtrip");
            }
            File.WriteAllText(Path.Combine(path, "mode.txt"), "3");
            Expect(AppUpdates.Load(path) == UpdateMode.Manual, "invalid preference fails closed");
            string cache = Path.Combine(path, "Happy-Setup.exe");
            bool Cached() => patch.IsCached(path, default).GetAwaiter().GetResult();
            Expect(!Cached(), "cache miss");
            File.WriteAllBytes(cache, content);
            Expect(Cached(), "size and digest match");
            File.WriteAllBytes(cache, content[..^1]);
            Expect(!Cached(), "truncated installer");
            content[0] ^= 1;
            File.WriteAllBytes(cache, content);
            Expect(!Cached(), "tampered installer");
            Fails<InvalidDataException>(
                () => patch.VerifyInstaller(path, default).GetAwaiter().GetResult(),
                "verify cached installer again before launch"
            );
        }
        finally
        {
            folder.Delete(true);
        }
    }
}
