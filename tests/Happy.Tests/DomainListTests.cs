namespace Happy.Tests;

internal static partial class Tests
{
    static void TestDomainLists()
    {
        byte[] Field(int tag, byte[] bytes)
        {
            if (bytes.Length >= 128)
                throw new Exception("Test message too large");
            return [(byte)tag, (byte)bytes.Length, .. bytes];
        }
        byte[] Str(int tag, string s) => Field(tag, Encoding.UTF8.GetBytes(s));
        byte[] Entry(int type, string s) => Field(18, [8, (byte)type, .. Str(18, s)]);
        var binary = Field(
            10,
            [
                .. Str(10, "DEMO"),
                .. Entry(2, "cdn.test"),
                .. Entry(3, "exact.test"),
                .. Entry(1, ".*"),
                .. Entry(2, "example"),
                .. Entry(0, "site"),
            ]
        );
        string link =
            DomainSources.RoutingLinkPrefix
            + Convert.ToBase64String(
                JsonSerializer.SerializeToUtf8Bytes(
                    new
                    {
                        Name = "Saved",
                        GeositeUrl = "https://github.com/example/lists/releases/latest/download/sample.dat",
                        DirectSites = new[]
                        {
                            "geosite:demo",
                            "domain:example.test",
                            "full:host.test",
                            "regexp:ignored",
                        },
                        DirectIp = new[] { "geoip:ru", "0.0.0.0/0" },
                        ProxySites = new[] { "work.test" },
                        BlockSites = new[] { "safety.test" },
                        GlobalProxy = false,
                    }
                )
            );
        var list = DomainSources.ParseRoutingLink(link);
        DomainSources.Parse(list, binary);
        Expect(
            list.Entries.SequenceEqual(
                new[] { "=exact.test", "=host.test", "cdn.test", "example.test" }
            )
                && list.Skipped == 4,
            "routing link domain-only import"
        );
        Expect(
            list.Daily
                && list.Source
                    == "https://github.com/example/lists/releases/latest/download/sample.dat"
                && list.Via == "Direct",
            "source retained"
        );
        Fails(
            () => DomainSources.ParseRoutingLink(DomainSources.RoutingLinkPrefix + "????"),
            "invalid link"
        );
        foreach (
            var url in new[]
            {
                "http://github.com/a/b/releases/latest/download/dlc.dat",
                "https://localhost/list",
                "https://github.com@evil.test/",
                "https://raw.githubusercontent.com/a/b/c/d?k=1",
                "https://github.com.invalid/team/project/releases/latest/download/a",
            }
        )
            Fails(() => DomainSources.CheckSource(url), "reject unsafe list source");
        var before = list.Hash;
        Fails<InvalidDataException>(
            () => DomainSources.Parse(list, binary[..^1]),
            "truncated file"
        );
        Fails<InvalidDataException>(
            () => DomainSources.Parse(list, [10, 255, 255, 255, 255, 255]),
            "data length overflow"
        );
        Fails(() => DomainSources.Parse(list, Field(10, Str(10, "OTHER"))), "missing tag");
        Expect(list.Hash == before && list.Entries.Length == 4, "last good list preserved");
        var text = new DomainList
        {
            Source = "https://raw.githubusercontent.com/account/lists/main/domains.txt",
            Via = "Direct",
            Name = "Text",
        };
        DomainSources.Parse(
            text,
            Encoding.UTF8.GetBytes(
                " # stable\ndomain:site.test\n*.site.test\nfull:host.test\n0.0.0.0/0\nsu\n*.bücher.test\n"
            )
        );
        Expect(
            text.Entries.Length == 3
                && text.Skipped == 2
                && text.Entries.Contains("xn--bcher-kva.test"),
            "text lists normalize and deduplicate"
        );
        var personal = new Rule("Domain", "example.test", "Block");
        var path = new Rule("App", @"C:\Software\Demo.exe", "Direct");
        var policy = new Policy { Rules = [personal, path] };
        string legacy = Convert.ToHexString(
            SHA256.HashData(
                JsonSerializer.SerializeToUtf8Bytes(
                    new
                    {
                        policy.Rules,
                        policy.Profiles,
                        policy.Names,
                        policy.DefaultRoute,
                        policy.Feeds,
                        policy.RememberMappings,
                    }
                )
            )
        )[..16];
        var scope = policy.Scope;
        policy.Organize(null, "Group one", [personal, path]);
        policy.Organize(null, "Group two", [path]);
        policy.Validate();
        Expect(
            policy.Groups[0].Members.Count == 1 && policy.Folder(path) == policy.Groups[1].Id,
            "move group membership"
        );
        policy.Organize(policy.Groups[0].Id, "Renamed", [personal]);
        Expect(policy.Id == legacy, "group metadata does not change old revisions");
        list.Entries = [.. list.Entries, "sub.example.test", "=api.example.test"];
        policy.Lists.Add(list);
        policy.Lists.Add(text);
        policy.Validate();
        Expect(policy.Scope == scope && policy.Id != legacy, "rules-only update");
        Expect(
            policy.Lookup("", "sub.example.test") == "Block"
                && policy.Lookup("", "api.example.test") == "Block",
            "manual domains protected"
        );
        Expect(
            policy.Lookup("", "sub.cdn.test") == "Direct"
                && policy.Lookup("", "sub.exact.test") == "Block",
            "exact and suffix"
        );
        Expect(
            policy.Lookup("", "host.test") == "Direct"
                && policy.ListContributions()[text.Id].Count == 2,
            "list overlap"
        );
        var roundTrip = JsonSerializer.Deserialize<Policy>(policy.Serialize())!;
        roundTrip.Validate();
        Expect(
            roundTrip.Folder(path) == policy.Folder(path)
                && roundTrip.Id == policy.Id
                && roundTrip.Lists[0].Tags.Single() == "demo",
            "metadata round trip"
        );
        var imported = policy.Resolve("", "sub.cdn.test");
        Expect(
            imported.Via == "Direct" && imported.Source == list.Name,
            "winning subscription attribution"
        );
        Expect(policy.Resolve("", "sub.example.test").Source == null, "personal rule attribution");
        Expect(
            policy.Resolve("", "unmatched.test") == new RouteDecision("Block"),
            "default attribution"
        );

        var source = new ListSource("Sample", ListFormat.GeoSite, "", DomainSources.Community);
        var preview = source.Preview("ignored", "demo,DEMO,extra");
        Expect(
            preview.Source == DomainSources.Community
                && preview.Tags.SequenceEqual(["demo", "extra"]),
            "configured categories"
        );
        Fails<ArgumentException>(() => source.Preview("", ""), "reject missing category");
        var custom = new ListSource("Custom", ListFormat.DomainText, "");
        Fails(() => custom.Preview("file:///example", ""), "only approved public sources");
        Expect(
            custom.Preview(text.Source, "ignored").Tags.Length == 0,
            "text source ignores categories"
        );
        var req = RuleClient.Prepare(policy, "apply", "test");
        Expect(
            req.Rules.SequenceEqual(policy.EffectiveRules())
                && !JsonSerializer.Serialize(req).Contains("github.com"),
            "send flat matches only"
        );
        var trusted =
            Engine.Revision(policy)
            + "\n"
            + Engine.Build(policy)
            + "\n"
            + Engine.Build(policy, true)
            + "\n";
        Expect(req.Rewrite(trusted) == trusted, "list consistency with approved rule worker");
        string id = policy.Id;
        var candidate = new DomainList { Hash = "second", Entries = ["proposal.test"] };
        var now = list.Fetched.AddHours(25);
        var diff = ListResult.Compare(list, candidate, now);
        Expect(
            ListResult.Due(list, null, now)
                && !ListResult.Due(list, diff, now.AddHours(23))
                && ListResult.Due(list, diff, now.AddHours(24)),
            "daily schedule"
        );
        Expect(
            policy.Id == id && policy.Lookup("", "proposal.test") == "Block",
            "checks cannot change routing"
        );
        Expect(!diff.CanAcceptAutomatically(list), "list trust requires explicit opt-in");
        list.TrustUpdates = true;
        var saved = JsonSerializer.Deserialize<Policy>(policy.Serialize())!;
        var optedIn = saved.Lists[0];
        Expect(
            diff.CanAcceptAutomatically(optedIn)
                && !saved.Lists[1].TrustUpdates
                && saved.Id == id
                && saved.Scope == scope,
            "per-list trust survives restart without changing rules or permission scope"
        );
        Expect(
            !(diff with { SkippedHash = diff.Hash }).CanAcceptAutomatically(optedIn)
                && !ListResult.Compare(optedIn, optedIn, now).CanAcceptAutomatically(optedIn),
            "skipped and unchanged updates stay out of the policy"
        );
        optedIn.Enabled = false;
        Expect(!diff.CanAcceptAutomatically(optedIn), "disabled lists never accept automatically");
        optedIn.Enabled = true;
        optedIn.Source = "";
        Expect(!diff.CanAcceptAutomatically(optedIn), "a snapshot cannot trust a download");
        policy.Lists[0] = diff.Approved(list);
        Expect(
            !diff.CanAcceptAutomatically(policy.Lists[0]) && policy.Lists[0].TrustUpdates,
            "trust survives acceptance but a stale update is rejected"
        );
        Expect(
            policy.Lookup("", "proposal.test") == "Direct"
                && policy.Lookup("", "cdn.test") == "Block",
            "approval replaces only this list"
        );
        Fails(() => diff.Approved(policy.Lists[0]), "stale proposal");
        policy.Lists[0].Enabled = false;
        Expect(
            !ListResult.Due(policy.Lists[0], null, now)
                && policy.Lookup("", "proposal.test") == "Block",
            "disabled subscription"
        );
        policy.Forget(path);
        policy.Validate();
        Expect(policy.Groups[1].Members.Count == 0, "remove membership");
        policy.Groups.Clear();
        policy.Lists.Clear();
        Expect(policy.Rules.Single() == personal, "ungroup and unsubscribe keep personal rules");
    }
}
