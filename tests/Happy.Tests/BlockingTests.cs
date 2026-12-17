using Happy.Desktop;

namespace Happy.Tests;

internal static partial class Tests
{
    static void TestBlocking()
    {
        Expect(BlockPack.Catalog.Length == 7, "seven curated packs");
        foreach (var pack in BlockPack.Catalog)
        {
            foreach (var url in pack.Sources)
                DomainSources.CheckSource(url);
            var item = pack.Create();
            Expect(item.IsBlocking && item.Via == "Block", "pack defaults");
            BlockPack.Validate(item, []);
        }
        var block = new DomainList
        {
            Pack = BlockPack.Custom,
            Name = "Custom",
            Source = "https://raw.githubusercontent.com/example/repo/main/list.txt",
        };
        DomainSources.ParseParts(
            block,
            [
                Encoding.UTF8.GetBytes(
                    "||ads.example.org^\n!comment\n@@||safe.example.org^\n||partial.example.org^$third-party\nexample.org##selector\n*.wildcard.test\nhttps://example.org/path\n0.0.0.0 host.example.org\n"
                ),
                Encoding.UTF8.GetBytes(
                    "ads.example.org\nfull:exact.example.net\ndomain:sample.org\n"
                ),
            ]
        );
        Expect(
            block.Entries.SequenceEqual([
                "=exact.example.net",
                "=host.example.org",
                "ads.example.org",
                "sample.org",
            ])
                && block.Skipped == 5,
            "only supported filters, duplicates merged"
        );
        var before = block.Hash;
        Fails(
            () =>
                DomainSources.ParseParts(
                    block,
                    ["new.example.org"u8.ToArray(), "!!empty"u8.ToArray()]
                ),
            "partial update rejected"
        );
        Expect(block.Hash == before && block.Entries.Length == 4, "old block list retained");
        var normal = new DomainList
        {
            Name = "Other",
            Via = "Direct",
            Entries =
            [
                "ads.example.org",
                "=page.ads.example.org",
                "other.ads.example.org",
                "example.net",
            ],
        };
        var p = new Policy
        {
            Lists = [normal, block],
            Rules =
            [
                new Rule("Domain", "safe.ads.example.org", "Direct"),
                new Rule("Exact host", "login.ads.example.org", "Direct"),
            ],
        };
        p.Validate();
        Expect(
            p.Lookup("", "page.ads.example.org") == "Block"
                && p.Lookup("", "other.ads.example.org") == "Block",
            "blocks beat specific subscriptions"
        );
        Expect(
            p.Lookup("", "login.ads.example.org") == "Direct"
                && p.Lookup("", "child.login.ads.example.org") == "Block",
            "personal exact host has priority"
        );
        Expect(p.Lookup("", "www.safe.ads.example.org") == "Direct", "personal domain wins");
        Expect(
            p.Lookup("", "exact.example.net") == "Block"
                && p.Lookup("", "child.exact.example.net") == "Direct",
            "exact block stays exact"
        );
        var copy = JsonSerializer.Deserialize<Policy>(p.Serialize())!;
        Expect(
            copy.Lists[1].Pack == BlockPack.Custom && copy.Id == p.Id,
            "pack survives serialization"
        );
        p.Lists.Reverse();
        Expect(p.Resolve("", "page.ads.example.org").Source == block.Name, "order independent");
        block.Enabled = false;
        Expect(p.Lookup("", "page.ads.example.org") == "Direct", "off restores subscriptions");
        block.Via = "Direct";
        Fails(p.Validate, "pack cannot redirect traffic");
        var pack1 = BlockPack.Catalog[0].Create();
        pack1.Entries = ["ads.test"];
        var pack2 = BlockPack.Catalog[0].Create();
        pack2.Name = "Copy";
        pack2.Entries = pack1.Entries;
        Fails(new Policy { Lists = [pack1, pack2] }.Validate, "duplicate packs rejected");
    }

    static void TestSpotifyCompanion()
    {
        var bytes = "synthetic portable application"u8.ToArray();
        var sha = Convert.ToHexString(SHA256.HashData(bytes));
        var asset = new
        {
            name = "BurntSushi.exe",
            size = bytes.Length,
            digest = "sha256:" + sha,
            browser_download_url = "https://github.com/OpenByteDev/burnt-sushi/releases/download/1.2.3/BurntSushi.exe",
        };
        var json = JsonSerializer.Serialize(
            new
            {
                draft = false,
                prerelease = false,
                tag_name = "1.2.3",
                assets = new[] { asset },
            }
        );
        SpotifyCompanion.Release Parse(string text) =>
            SpotifyCompanion.ParseRelease(Encoding.UTF8.GetBytes(text));
        var release = Parse(json);
        Expect(release.Version == "1.2.3", "version from GitHub metadata");
        Fails(() => Parse(json.Replace("github.com", "example.org")), "foreign release");
        Fails(() => Parse(json.Replace("sha256:", "sha1:")), "missing SHA-256");
        Fails(() => Parse(json.Replace("1.2.3", "../other")), "invalid tag");
        Fails(() => Parse(json.Replace("false", "true")), "unstable release");
        var folder = Directory.CreateTempSubdirectory("happy-spotify-");
        try
        {
            var app = new SpotifyCompanion(folder.FullName);
            app.Install(release, bytes, CancellationToken.None);
            Expect(app.Matches(release), "private install verified");
            var newer = release with { Version = "1.3.0" };
            var different = (byte[])bytes.Clone();
            different[0]++;
            Fails(
                () => app.Install(newer, different, CancellationToken.None),
                "mismatched checksum"
            );
            Fails<OperationCanceledException>(
                () => app.Install(newer, bytes, new CancellationToken(true)),
                "cancelled update"
            );
            Expect(app.Matches(release), "failed update leaves previous version");
            app.Install(newer, bytes, CancellationToken.None);
            Expect(app.Matches(newer), "version updated");
            string other = Path.Combine(folder.FullName, "other.txt");
            File.WriteAllText(other, "unrelated");
            File.WriteAllBytes(Path.Combine(folder.FullName, "BurntSushi.exe"), different);
            Expect(!app.Matches(newer), "detect changed file");
            app.Remove();
            Expect(!app.HasFiles && File.Exists(other), "removal limited to managed files");
        }
        finally
        {
            folder.Delete(true);
        }
    }
}
