namespace Happy.Core;

public partial class Policy
{
    public List<RuleGroup> Groups { get; set; } = [];
    public List<DomainList> Lists { get; set; } = [];

    // Automatic groups contain only unassigned personal rules. Use stable route IDs
    // so renaming a profile never changes its switch or the default route.
    public HashSet<string> DisabledRouteGroups { get; set; } = [];

    public static string RouteGroup(string route, string? userSid) =>
        userSid == null ? route : userSid + "/" + route;

    public void SetRouteGroupEnabled(string route, bool enabled, string? userSid = null)
    {
        route = RouteGroup(route, userSid);
        if (enabled)
            DisabledRouteGroups.Remove(route);
        else
            DisabledRouteGroups.Add(route);
    }

    internal Dictionary<string, RuleGroup> GroupAssignments() =>
        Groups
            .SelectMany(group => group.Members.Select(key => (key, group)))
            .ToDictionary(pair => pair.key, pair => pair.group, StringComparer.OrdinalIgnoreCase);

    internal IReadOnlyList<Rule> EnabledPersonalRules()
    {
        if (DisabledRouteGroups.Count == 0 && Groups.All(group => group.Enabled))
            return Rules;

        var assigned = GroupAssignments();
        return Rules
            .Where(rule =>
                assigned.TryGetValue(RuleGroup.Key(rule), out var group)
                    ? group.Enabled
                    : !DisabledRouteGroups.Contains(RouteGroup(rule.Via, rule.UserSid))
            )
            .ToArray();
    }

    public string Folder(Rule rule) =>
        Groups
            .FirstOrDefault(g =>
                g.Members.Contains(RuleGroup.Key(rule), StringComparer.OrdinalIgnoreCase)
            )
            ?.Id
        ?? "";

    public void Assign(Rule rule, string id)
    {
        string key = RuleGroup.Key(rule);
        foreach (var g in Groups)
            g.Members.RemoveAll(m => m.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (id != "")
            Groups.Single(g => g.Id == id).Members.Add(key);
    }

    public void Forget(Rule rule)
    {
        Assign(rule, "");
        Rules.Remove(rule);
    }

    public void Organize(string? id, string name, IEnumerable<Rule> members)
    {
        var group = id == null ? new RuleGroup() : Groups.Single(g => g.Id == id);
        if (id == null)
            Groups.Add(group);
        group.Name = name.Trim();
        group.Members.Clear();
        foreach (var r in members)
            Assign(r, group.Id);
    }

    // Explicit hostname rules take precedence over subscriptions even when a feed
    // adds a more specific child. An exact override still leaves its children alone.
    public Dictionary<string, List<Rule>> ListContributions() =>
        ListContributions(EnabledPersonalRules());

    private Dictionary<string, List<Rule>> ListContributions(IReadOnlyList<Rule> personal)
    {
        var result = new Dictionary<string, List<Rule>>();
        if (Lists.Count == 0)
            return result;
        var domains = new HashSet<string>(
            personal
                .Where(r => r.Type == "Domain" && r.UserSid == null)
                .Select(r => Rule.Domain(r.Match)),
            StringComparer.OrdinalIgnoreCase
        );
        var used = new HashSet<string>(
            personal.Select(RuleGroup.Key),
            StringComparer.OrdinalIgnoreCase
        );
        bool Covered(string host)
        {
            while (true)
            {
                if (domains.Contains(host))
                    return true;
                int dot = host.IndexOf('.');
                if (dot < 0)
                    return false;
                host = host[(dot + 1)..];
            }
        }
        // Reserve blocked suffixes before ordinary subscriptions, irrespective of install order.
        foreach (var list in Lists.OrderByDescending(l => l.IsBlocking))
        {
            var effective = new List<Rule>();
            result.Add(list.Id, effective);
            if (!list.Enabled)
                continue;
            foreach (var rule in list.Rules())
            {
                if (Covered(rule.Match) || !used.Add(RuleGroup.Key(rule)))
                    continue;
                effective.Add(rule);
                if (list.IsBlocking && rule.Type == "Domain")
                    domains.Add(rule.Match);
            }
        }
        return result;
    }

    public IEnumerable<Rule> EffectiveRules() => EffectiveRules(out _);

    private IEnumerable<Rule> EffectiveRules(out Dictionary<string, List<Rule>> contributions)
    {
        var personal = EnabledPersonalRules();
        contributions = ListContributions(personal);
        return personal.Concat(contributions.Values.SelectMany(r => r));
    }

    void ValidateBook()
    {
        foreach (var key in DisabledRouteGroups)
        {
            var split = key.IndexOf('/');
            var route = key[(split + 1)..];
            if (
                split >= 0 && !Rule.ValidAccount(key[..split])
                || route is not ("Direct" or "Block") && !Profiles.ContainsKey(route)
            )
                throw new Exception("Choose a valid route group.");
        }
        var ids = new HashSet<string>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void CheckName(string id, string name)
        {
            if (!Guid.TryParseExact(id, "N", out _) || !ids.Add(id))
                throw new Exception("Invalid group identifier.");
            if (
                name.Length is 0 or > 60
                || name.Any(char.IsControl)
                || name.Trim() != name
                || !names.Add(name)
            )
                throw new Exception("Use a unique group or list name of 1 to 60 characters.");
        }
        var available = new HashSet<string>(
            Rules.Select(RuleGroup.Key),
            StringComparer.OrdinalIgnoreCase
        );
        foreach (var group in Groups)
        {
            CheckName(group.Id, group.Name);
            if (group.Members.Any(x => !available.Remove(x)))
                throw new Exception("A rule can belong to only one group.");
        }
        var installed = new HashSet<string>();
        foreach (var list in Lists)
        {
            CheckName(list.Id, list.Name);
            if (list.IsBlocking)
                BlockPack.Validate(list, installed);
            if (list.Via is not ("Direct" or "Block") && !Profiles.ContainsKey(list.Via))
                throw new Exception("Choose a valid list route.");
            if (list.Entries.Length is 0 or > 10000)
                throw new Exception("Choose a list with 1 to 10,000 domains.");
            foreach (var rule in list.Rules())
                if (rule.Clean() != rule)
                    throw new Exception("Invalid host in the domain list.");
        }
        if (Lists.Count > 0)
        {
            var effective = EffectiveRules().Take(10001).ToArray();
            if (
                effective.Length > 10000
                || JsonSerializer.SerializeToUtf8Bytes(effective).Length > RuleUpdate.Limit - 1024
            )
                throw new Exception(
                    "These rules exceed the router limit of 10,000 rules or 2 MB. Choose smaller categories."
                );
        }
    }
}
