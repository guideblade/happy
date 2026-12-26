namespace Happy.Core;

// Compile once for repeated comparisons. Never feed this prediction back into
// the observed route. Rule priority and group/list exclusions come from Policy.
internal sealed class RouteSnapshot
{
    readonly Dictionary<string, int> exact = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, int> domains = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, int> apps = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> paths = new(StringComparer.OrdinalIgnoreCase);
    readonly List<(System.Net.IPNetwork Network, int Index)> ranges = [];
    readonly RouteDecision[] decisions;
    readonly RouteDecision fallback;
    readonly Dictionary<string, RouteDecision> userDefaults;

    internal string Revision { get; }

    internal RouteSnapshot(Policy policy)
        : this(policy.Compile()) { }

    internal RouteSnapshot(CompiledPolicy policy)
    {
        Revision = policy.Revision;
        fallback = new(policy.DefaultRoute);
        userDefaults = policy.UserDefaults.ToDictionary(
            p => p.Key,
            p => new RouteDecision(p.Value)
        );
        decisions = new RouteDecision[policy.Ordered.Count];
        for (int i = 0; i < decisions.Length; i++)
        {
            var rule = policy.Ordered[i];
            decisions[i] = new RouteDecision(rule.Via, rule, policy.Source(rule));
            switch (rule.Type)
            {
                case "App":
                    apps.Add(Key(rule.Match, rule.UserSid), i);
                    if (Path.IsPathFullyQualified(rule.Match))
                        paths.TryAdd(Key(Path.GetFileName(rule.Match), rule.UserSid), rule.Match);
                    break;
                case "Exact host":
                    exact.Add(Key(rule.Match, rule.UserSid), i);
                    break;
                case "Domain":
                    domains.Add(Key(rule.Match, rule.UserSid), i);
                    break;
                case "IP / CIDR":
                    ranges.Add((Rule.Net(rule.Match), i));
                    break;
            }
        }
    }

    internal RouteDecision DefaultFor(string? userSid) =>
        userSid != null && userDefaults.TryGetValue(userSid, out var decision)
            ? decision
            : fallback;

    static string Key(string match, string? sid) => sid == null ? match : sid + "\0" + match;

    internal string? SimilarPath(string path, string? userSid = null) =>
        userSid != null && paths.TryGetValue(Key(Path.GetFileName(path), userSid), out var user)
            ? user
            : paths.GetValueOrDefault(Path.GetFileName(path));

    // Each index identifies candidates only. The earliest rule in the exact
    // order sent to the engine wins, including across account and rule types.
    const int Missing = int.MaxValue;

    static int Find(Dictionary<string, int> index, string match, string? sid)
    {
        int global = index.GetValueOrDefault(match, Missing);
        return sid == null
            ? global
            : Math.Min(global, index.GetValueOrDefault(Key(match, sid), Missing));
    }

    int AppIndex(string path, string? sid) =>
        Math.Min(Find(apps, path, sid), Find(apps, Path.GetFileName(path), sid));

    internal RouteDecision? App(string path, string? userSid = null)
    {
        int i = AppIndex(path, userSid);
        return i == Missing ? null : decisions[i];
    }

    int Destination(string host, string? sid)
    {
        if (host.Length == 0)
            return Missing;
        if (IPAddress.TryParse(host, out var address))
        {
            foreach (var (network, i) in ranges)
            {
                var owner = decisions[i].Match!.UserSid;
                if ((owner == null || owner == sid) && network.Contains(address))
                    return i;
            }
            return Missing;
        }
        int best = Find(exact, host, sid);
        while (true)
        {
            best = Math.Min(best, Find(domains, host, sid));
            int dot = host.IndexOf('.');
            if (dot < 0)
                return best;
            host = host[(dot + 1)..];
        }
    }

    RouteDecision? Match(string path, string host, string? sid)
    {
        int best = Destination(host, sid);
        if (path.Length > 0)
            best = Math.Min(best, AppIndex(path, sid));
        return best == Missing ? null : decisions[best];
    }

    internal RouteDecision Resolve(string application, string destination, string? userSid = null)
    {
        var host = string.IsNullOrWhiteSpace(destination) ? "" : Rule.Host(destination);
        return Match(application.Trim(), host, userSid) ?? DefaultFor(userSid);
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
        var decision = Match(path, host, userSid);
        if (decision == null && path.Length == 0)
            return null;
        decision ??= DefaultFor(userSid);
        return paused && decision.Via != "Direct" ? decision with { Via = "Block" } : decision;
    }
}
