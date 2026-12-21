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

    internal string Revision { get; }

    internal RouteSnapshot(Policy policy)
    {
        Revision = Engine.Revision(policy);
        fallback = new(policy.DefaultRoute);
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
                    apps.Add(rule.Match, decision);
                    if (Path.IsPathFullyQualified(rule.Match))
                        paths.TryAdd(Path.GetFileName(rule.Match), rule.Match);
                    break;
                case "Exact host":
                    exact.Add(rule.Match, decision);
                    break;
                case "Domain":
                    domains.Add(rule.Match, decision);
                    break;
                case "IP / CIDR":
                    ranges.Add((Rule.Net(rule.Match), decision));
                    break;
            }
        }
    }

    internal string? SimilarPath(string path) => paths.GetValueOrDefault(Path.GetFileName(path));

    internal RouteDecision? App(string path) =>
        apps.GetValueOrDefault(path) ?? apps.GetValueOrDefault(Path.GetFileName(path));

    internal RouteDecision? Compare(string path, string host, int port, bool paused)
    {
        if (port == 853 || Engine.IsRetired(host))
            return new("Block");
        RouteDecision? decision = null;
        if (IPAddress.TryParse(host, out var address))
        {
            foreach (var range in ranges)
                if (range.Network.Contains(address))
                {
                    decision = range.Decision;
                    break;
                }
        }
        else
        {
            decision = exact.GetValueOrDefault(host);
            while (decision == null)
            {
                decision = domains.GetValueOrDefault(host);
                int dot = host.IndexOf('.');
                if (dot < 0)
                    break;
                host = host[(dot + 1)..];
            }
        }
        if (decision == null && path.Length == 0)
            return null;
        decision ??= App(path) ?? fallback;
        return paused && decision.Via != "Direct" ? decision with { Via = "Block" } : decision;
    }
}
