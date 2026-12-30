using Happy.Desktop;

namespace Happy.Tests;

internal static partial class Tests
{
    static void TestReleaseRefs()
    {
        string main = new('a', 40),
            commit = new('b', 40),
            tag = new('c', 40);
        var release = new AppRelease(new Version(1, 2, 3), 4, new string('1', 64))
        {
            Commit = commit,
            TagObject = tag,
        };
        static string Packet(string value) => (value.Length + 5).ToString("x4") + value + "\n";
        string service = Packet("# service=git-upload-pack") + "0000";
        string head = Packet(
            main + " HEAD\0multi_ack symref=HEAD:refs/heads/main object-format=sha1"
        );
        string branch = Packet(main + " refs/heads/main");
        string named = Packet(tag + " refs/tags/v1.2.3");
        string peeled = Packet(commit + " refs/tags/v1.2.3^{}");
        string valid = service + head + branch + named + peeled + "0000";
        bool Check(string data, AppRelease? expected = null) =>
            ReleaseRefs.Matches(Encoding.ASCII.GetBytes(data), expected ?? release, main);

        Expect(Check(valid), "current main, tag and peeled commit agree");
        Expect(
            Check(valid.Replace(peeled, ""), release with { Commit = tag }),
            "lightweight tag points directly at the commit"
        );
        Expect(
            !Check(valid, release with { Commit = tag }),
            "lightweight tag cannot have a peeled value"
        );
        foreach (
            var broken in new[]
            {
                valid.Replace("git-upload-pack", "git-receive-pac"),
                valid.Replace(service, ""),
                valid.Replace(head, ""),
                valid.Replace(head, Packet(main + " HEAD")),
                valid.Replace("symref=HEAD:refs/heads/main", "symref=HEAD:refs/heads/fork"),
                valid.Replace(head, head.Replace(main, commit)),
                valid.Replace(branch, ""),
                valid.Replace(branch, branch + branch),
                valid.Replace(branch, branch.Replace(main, commit)),
                valid.Replace(named, named + named),
                valid.Replace(named, named.Replace(tag, main)),
                valid.Replace("v1.2.3", "v1.2.4"),
                valid.Replace(peeled, ""),
                valid.Replace(peeled, peeled + peeled),
                valid.Replace(peeled, peeled.Replace(commit, tag)),
                valid.Replace(named + peeled, peeled + named),
                valid.Replace(named, named + Packet(main + " refs/tags/v1.2.4")),
                valid.Replace(named, Packet(tag + " refs/tags/bad\0ref") + named),
                valid.Replace(named, "0000" + named),
                valid.Replace(named, "ffff" + named),
                valid.Replace(named, "0004" + named),
                valid.Replace(named, "zzzz" + named),
                valid[..^4],
                valid[..^6],
                valid + "0000",
            }
        )
            Expect(!Check(broken), "reject malformed, ambiguous or stale GitHub refs");
    }
}
