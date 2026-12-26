namespace Happy.Core;

// One validated input to the router, the delegated worker and the editor. The
// editor can change its next document without changing an outstanding operation.
internal sealed class CompiledPolicy
{
    internal string Id { get; }
    internal string Scope { get; }
    internal string Revision { get; }
    internal string DefaultRoute { get; }
    internal bool RememberMappings { get; }
    internal bool HasTcpPing { get; }
    internal bool RequiresCurrentRouter { get; }

    internal static bool NeedsCurrentRouter(int accountDefaults, IEnumerable<Rule> rules) =>
        accountDefaults > 0 || rules.Any(r => r.Type == "App" || r.UserSid != null);

    internal IReadOnlyDictionary<string, string> Profiles { get; }
    internal IReadOnlyDictionary<string, string> UserDefaults { get; }
    internal IReadOnlyDictionary<string, IReadOnlyList<Rule>> Contributions { get; }
    internal IReadOnlyList<Rule> Effective { get; }
    internal IReadOnlyList<Rule> Ordered { get; }
    internal RouteSnapshot Routes => routes.Value;

    readonly Lazy<RouteSnapshot> routes;
    readonly Dictionary<Rule, string> sources = [];
    readonly Dictionary<string, string[]> alternatives;

    internal CompiledPolicy(
        Policy policy,
        Rule[] effective,
        Rule[] normalized,
        Dictionary<string, List<Rule>> contributions,
        string id,
        string scope,
        Dictionary<string, Subscription> feeds
    )
    {
        Id = id;
        Scope = scope;
        HasTcpPing = policy.HasTcpPing;
        Revision = Engine.Revision(id, HasTcpPing);
        DefaultRoute = policy.DefaultRoute;
        RememberMappings = policy.RememberMappings;
        Profiles = new Dictionary<string, string>(policy.Profiles).AsReadOnly();
        UserDefaults = new Dictionary<string, string>(policy.UserDefaults).AsReadOnly();
        RequiresCurrentRouter = NeedsCurrentRouter(UserDefaults.Count, effective);
        alternatives = feeds.ToDictionary(
            p => p.Key,
            p => p.Value.Nodes.Select(n => n.Data).ToArray()
        );
        Effective = Array.AsReadOnly(effective);
        Ordered = Array.AsReadOnly(RuleUpdate.Order(normalized));
        Contributions = contributions
            .ToDictionary(p => p.Key, p => (IReadOnlyList<Rule>)p.Value.AsReadOnly())
            .AsReadOnly();
        foreach (var list in policy.Lists)
        foreach (var rule in contributions[list.Id])
            sources.Add(rule, list.Name);
        routes = new Lazy<RouteSnapshot>(() => new RouteSnapshot(this));
    }

    internal string? Source(Rule rule) => sources.GetValueOrDefault(rule);

    internal IEnumerable<string> Alternatives(string key) =>
        alternatives.TryGetValue(key, out var nodes) ? Array.AsReadOnly(nodes) : [];
}
