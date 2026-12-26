namespace Happy.Tests;

internal static partial class Tests
{
    static void TestTraffic()
    {
        const string endpoint =
            "vless://00000000-0000-4000-8000-000000000001@192.0.2.1:443?security=tls&sni=example.com";
        const string editor = @"C:\Apps\editor.exe",
            browser = @"C:\Tools\browser.exe";
        const string other = @"C:\Tools\other.exe";
        const string alice = "S-1-5-21-1-2-3-1001",
            bob = "S-1-12-1-1-2-3-1002";
        var policy = new Policy();
        var normal = policy.Put(null, "Default", endpoint);
        var personal = policy.Put(null, "Personal", endpoint);
        var office = policy.Put(null, "Office", endpoint);
        policy.Rules =
        [
            new("App", editor, personal),
            new("App", editor, "Direct", alice),
            new("App", browser, office),
            new("App", SampleApplication, "Direct"),
            new("Domain", "internal.test", office),
            new("Exact host", "deny.internal.test", "Block"),
            new("IP / CIDR", "192.0.2.0/24", "Direct"),
        ];
        policy.Lists.Add(
            new DomainList
            {
                Name = "Shared",
                Via = "Block",
                Entries = ["shared.test", "cdn.internal.test"],
            }
        );
        policy.Validate();
        var routes = new RouteSnapshot(policy);
        var noOwner = new TrafficOwners((_, _, _) => [], _ => null);

        // Synthetic UDP owner at 10.0.0.1:50000. Its parent has a rule of its own.
        var now = DateTimeOffset.UtcNow;
        var helper = new TrafficOwners(
            (_, _, _) => [1, 0, 0, 0, 10, 0, 0, 1, 0xc3, 0x50, 0, 0, 7, 0, 0, 0],
            pid =>
                pid switch
                {
                    7 => new("helper.exe", now.AddMinutes(-1), 8),
                    8 => new(editor, now.AddMinutes(-2), 0),
                    _ => null,
                }
        );

        TrafficEntry Read(
            string path,
            string via,
            bool fallback = false,
            string domain = "",
            bool paused = false,
            TrafficOwners? owners = null,
            string? revision = null,
            string? sid = null
        )
        {
            string line =
                $"{TrafficMonitor.GetTickCount64()}\tudp\t10.0.0.1:50000\t203.0.113.7:443\t{domain}\t{path}\t{via}\t{(fallback ? 1 : 0)}";
            if (sid != null)
                line += "\t" + sid;
            return TrafficMonitor.Decode(
                line,
                owners ?? noOwner,
                routes,
                revision ?? routes.Revision,
                paused
            ) ?? throw new Exception("Valid traffic record was rejected");
        }

        foreach (
            var (app, via) in new[]
            {
                (editor, personal),
                (browser, office),
                (SampleApplication, "Direct"),
            }
        )
        {
            var entry = Read(app, via);
            Expect(
                entry.Issue == TrafficIssue.None
                    && !entry.Fallback
                    && entry.Via == via
                    && entry.Expected?.Via == via
                    && entry.Expected.Match?.Match == app,
                "explicit app route"
            );
        }
        var unmatched = Read(other, normal, true);
        var closed = Read(editor, "Direct", sid: alice);
        Expect(
            closed.App is { Pid: null, UserSid: alice }
                && closed.Expected?.Match?.UserSid == alice
                && closed.Issue == TrafficIssue.None,
            "router account retains a short-lived process's scoped route without inventing a PID"
        );
        Expect(
            Read("", normal, true, sid: alice).App.UserSid == null
                && Read(editor, personal, owners: helper, sid: alice).App.UserSid == null
                && Read("Helper.exe", normal, true, owners: helper, sid: bob).App.UserSid == bob,
            "an owner hint requires a matching nonempty executable"
        );
        var verified = new TrafficOwners(
            (_, _, _) => [1, 0, 0, 0, 10, 0, 0, 1, 0xc3, 0x50, 0, 0, 7, 0, 0, 0],
            _ => new(editor, now.AddMinutes(-1), 0, bob)
        );
        Expect(
            Read(editor, personal, owners: verified, sid: alice)
                is { App.UserSid: bob, Issue: TrafficIssue.None },
            "a router hint cannot replace a verified socket owner's account"
        );
        const string launch = "ABCDEF0123456789ABCDEF0123456789";
        Expect(
            TrafficMonitor.ParseHeader($"{routes.Revision}\t1") == (routes.Revision, true, "")
                && TrafficMonitor.ParseHeader($"{routes.Revision}\t0\t{launch}")
                    == (routes.Revision, false, launch),
            "legacy and generation-aware stream headers"
        );
        Fails<IOException>(
            () => TrafficMonitor.ParseHeader($"{routes.Revision}\t0\tbad"),
            "malformed generation must not become a legacy stream"
        );
        TrafficEntry? Structured(string tail, string generation = launch) =>
            TrafficMonitor.Decode(
                $"{TrafficMonitor.GetTickCount64()}\tudp\t10.0.0.1:50000\t203.0.113.7:443\t\t{editor}\t{personal}\t0\t{tail}",
                verified,
                routes,
                routes.Revision,
                false,
                generation
            );
        var observed = Structured($"{alice}\t0\t11\t3")!;
        Expect(
            observed is { App.UserSid: bob, Launch: launch, RuleIndex: 0, Sequence: 11, Missed: 3 }
                && Structured("\t10\t1\t0") is { App.UserSid: bob, RuleIndex: 10 }
                && Structured("\t10\t1\t0", "") == null
                && Structured(alice) == null,
            "the observer keeps independent owner evidence and never mixes protocol versions"
        );
        foreach (
            var malformed in new[] { "\t0\t0\t0", "\t-1\t2\t0", "\t0\t2\t-1", "\t0\t2\t0\tmore" }
        )
            Expect(Structured(malformed) == null, "invalid observation counters");
        var buffer = new TrafficMonitor.ObservationBuffer();
        buffer.Enqueue(observed);
        Expect(buffer.Drain().Single().Missed == 0, "late attachment establishes the baseline");
        buffer.Enqueue(observed); // replay
        buffer.Enqueue(observed with { Sequence = 15, Missed = 5 });
        buffer.Enqueue(observed with { Sequence = 16, Missed = 4 }); // counter went backwards
        Expect(buffer.Drain().Single().Missed == 5, "three pipe gaps plus two producer drops");
        buffer.Enqueue(observed with { Launch = new string('F', 32), Sequence = 1, Missed = 0 });
        Expect(buffer.Drain().Single().Missed == 0, "new launches restart counters");
        for (ulong i = 2; i <= 4098; i++)
            buffer.Enqueue(
                observed with
                {
                    Launch = new string('F', 32),
                    Sequence = i,
                    Missed = 2,
                }
            );
        var overflow = buffer.Drain();
        Expect(
            overflow.Length == 4096
                && overflow[0] is { Sequence: 3, Missed: 3 }
                && overflow[^1].Missed == 0
                && buffer.Drain().Length == 0,
            "a discarded observation and its producer gap survive on the next retained row"
        );
        Expect(
            unmatched is { Issue: TrafficIssue.None, Fallback: true, Expected.Match: null }
                && unmatched.Expected.Via == normal,
            "unmatched app uses default"
        );
        var wrong = Read(browser, personal);
        Expect(
            wrong.Issue == TrafficIssue.Mismatch
                && wrong.Via == personal
                && wrong.Expected?.Via == office,
            "comparison preserves observed VPN"
        );
        Expect(
            Read(editor, personal, true).Issue == TrafficIssue.Mismatch,
            "unexpected fallback flag"
        );
        Expect(
            Read("", normal, true) is { Issue: TrafficIssue.Unidentified, Expected: null },
            "unidentified socket"
        );
        Expect(
            Read("", normal, true, owners: helper)
                is { Issue: TrafficIssue.MissingIdentity, App.Pid: 7 },
            "Windows identifies owner omitted by router"
        );
        var disagreement = Read(editor, personal, owners: helper);
        Expect(
            disagreement.Issue == TrafficIssue.RouterIdentity
                && disagreement.EnginePath == editor
                && disagreement.App.Path == "helper.exe"
                && disagreement.Expected?.Via == normal,
            "router path does not override Windows owner"
        );
        var child = Read("helper.exe", normal, true, owners: helper);
        Expect(
            child.Issue == TrafficIssue.ParentRule
                && child.App.ParentPath == editor
                && child.Expected?.Via == normal,
            "no rule inheritance for helper"
        );
        var moved = Read(@"D:\Portable\Editor.exe", normal, true);
        Expect(
            moved.Issue == TrafficIssue.DifferentPath
                && moved.RelatedPath == editor
                && moved.Expected?.Via == normal,
            "same name at a new location"
        );

        Expect(
            Read(editor, office, domain: "CDN.INTERNAL.TEST.")
                is {
                    Issue: TrafficIssue.None,
                    Expected.Match.Type: "Domain",
                    Expected.Source: null
                },
            "personal domain overrides app and matching list"
        );
        Expect(
            Read(editor, "Block", domain: "deny.internal.test")
                is { Issue: TrafficIssue.None, Expected.Match.Type: "Exact host", Via: "Block" },
            "exact reject over suffix"
        );
        Expect(
            Read(editor, "Block", domain: "cdn.shared.test")
                is {
                    Issue: TrafficIssue.None,
                    Expected.Source: "Shared",
                    Destination: "cdn.shared.test:443"
                },
            "list attribution"
        );
        Expect(
            routes.Compare(editor, "192.0.2.5", 443, false)?.Via == "Direct",
            "network override"
        );
        Expect(
            Read(editor, "Block", paused: true).Issue == TrafficIssue.None
                && Read(SampleApplication, "Direct", paused: true).Issue == TrafficIssue.None,
            "pause blocks VPN while preserving Direct"
        );
        Expect(
            routes.Compare(editor, "203.0.113.7", 853, false)?.Via == "Block",
            "protected DNS port"
        );

        var saved = Read(editor, personal);
        string previous = routes.Revision;
        policy.SetRouteGroupEnabled(personal, false);
        routes = new RouteSnapshot(policy);
        Expect(
            routes.Revision != previous
                && routes.App(editor) == null
                && Read(editor, normal, true).Issue == TrafficIssue.None,
            "disabled rules excluded"
        );
        var changed = saved.Review(routes);
        Expect(
            changed.Seen == saved.Seen && changed.App == saved.App && changed.Revision == previous,
            "review preserves original evidence"
        );
        Expect(
            changed.Issue == TrafficIssue.SettingsChanged
                && changed.Expected?.Via == normal
                && changed.Via == personal,
            "old observation keeps current comparison"
        );
        Expect(
            Read(browser, office, revision: previous).Issue == TrafficIssue.SettingsChanged,
            "revision warning even on agreeing routes"
        );

        foreach (
            string invalid in new[]
            {
                "partial",
                $"{TrafficMonitor.GetTickCount64()}\tudp\t10.0.0.1:50000\t203.0.113.7:443\t\t{editor}\tDirect\t0\t{alice}\textra",
                $"{TrafficMonitor.GetTickCount64()}\tudp\t10.0.0.1:50000\t203.0.113.7:443\t\t{editor}\tDirect\t0\t{alice}.exe",
                $"{TrafficMonitor.GetTickCount64()}\tudp\t10.0.0.1:50000\t203.0.113.7:443\t\t{editor}\tunknown\t0",
                $"{TrafficMonitor.GetTickCount64() - 31000}\ttcp\t10.0.0.1:50000\t203.0.113.7:443\t\t{editor}\tBlock\t0",
            }
        )
            Expect(
                TrafficMonitor.Decode(invalid, noOwner, routes, routes.Revision, false) == null,
                "malformed or stale traffic rejected"
            );
    }
}
