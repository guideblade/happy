namespace Happy.Core;

// Compile once for repeated comparisons. Never feed this prediction back into
// the observed route. Rule priority and group/list exclusions come from Policy.
internal sealed class RouteSnapshot
{
    readonly Dictionary<string, RouteDecision> exact = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, RouteDecision> domains = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, RouteDecision> apps = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> paths = new(StringComparer.OrdinalIgnoreCase);
    readonly List<(System.Net.IPNetwork Network, RouteDecision Decision)> ranges = [];
    readonly RouteDecision fallback;
    readonly Dictionary<string, RouteDecision> userDefaults;

    internal string Revision { get; }

    internal RouteSnapshot(Policy policy)
    {
        Revision = Engine.Revision(policy);
        fallback = new(policy.DefaultRoute);
        userDefaults = policy.UserDefaults.ToDictionary(
            p => p.Key,
            p => new RouteDecision(p.Value)
        );
        var lists = policy.ListContributions();
        var sources = policy
            .Lists.SelectMany(list => lists[list.Id].Select(rule => (rule, list.Name)))
            .ToDictionary(x => x.rule, x => x.Name);
        foreach (var rule in policy.Ordered)
        {
            var decision = new RouteDecision(rule.Via, rule, sources.GetValueOrDefault(rule));
            switch (rule.Type)
            {
                case "App":
                    apps.Add(Key(rule.Match, rule.UserSid), decision);
                    if (Path.IsPathFullyQualified(rule.Match))
                        paths.TryAdd(Key(Path.GetFileName(rule.Match), rule.UserSid), rule.Match);
                    break;
                case "Exact host":
                    exact.Add(Key(rule.Match, rule.UserSid), decision);
                    break;
                case "Domain":
                    domains.Add(Key(rule.Match, rule.UserSid), decision);
                    break;
                case "IP / CIDR":
                    ranges.Add((Rule.Net(rule.Match), decision));
                    break;
            }
        }
    }

    internal RouteDecision DefaultFor(string? userSid) =>
        userSid != null && userDefaults.TryGetValue(userSid, out var decision)
            ? decision
            : fallback;

    static string Key(string match, string? sid) => sid == null ? match : sid + "\0" + match;

    static T? Find<T>(Dictionary<string, T> index, string match, string? sid)
        where T : class =>
        sid != null && index.TryGetValue(Key(match, sid), out var user)
            ? user
            : index.GetValueOrDefault(match);

    internal string? SimilarPath(string path, string? userSid = null) =>
        Find(paths, Path.GetFileName(path), userSid);

    RouteDecision? AppIn(string path, string? sid) =>
        apps.GetValueOrDefault(Key(path, sid))
        ?? apps.GetValueOrDefault(Key(Path.GetFileName(path), sid));

    internal RouteDecision? App(string path, string? userSid = null) =>
        AppIn(path, userSid) ?? (userSid != null ? AppIn(path, null) : null);

    RouteDecision? DomainIn(string host, string? sid)
    {
        if (exact.TryGetValue(Key(host, sid), out var decision))
            return decision;
        while (true)
        {
            if (domains.TryGetValue(Key(host, sid), out decision))
                return decision;
            int dot = host.IndexOf('.');
            if (dot < 0)
                return null;
            host = host[(dot + 1)..];
        }
    }

    internal RouteDecision? Compare(
        string path,
        string host,
        int port,
        bool paused,
        string? userSid = null
    )
    {
        if (port == 853 || Engine.IsRetired(host))
            return new("Block");
        RouteDecision? decision = null;
        if (IPAddress.TryParse(host, out var address))
        {
            foreach (var range in ranges)
                if (
                    (
                        range.Decision.Match!.UserSid == null
                        || range.Decision.Match.UserSid == userSid
                    ) && range.Network.Contains(address)
                )
                {
                    decision = range.Decision;
                    break;
                }
        }
        else
        {
            decision = DomainIn(host, userSid) ?? (userSid != null ? DomainIn(host, null) : null);
        }
        if (decision == null && path.Length == 0)
            return null;
        decision ??= App(path, userSid) ?? DefaultFor(userSid);
        return paused && decision.Via != "Direct" ? decision with { Via = "Block" } : decision;
    }
}
