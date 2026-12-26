namespace Happy.Core;

public partial class Policy
{
    public static readonly string[] Kinds = ["Domain", "IP / CIDR", "App", "Exact host"];
    public List<Rule> Rules { get; set; } = [];

    // Default rows cannot be deleted, grouped or switched off. Only explicit
    // account choices are stored, so inheritance follows future global edits.
    public string DefaultRoute { get; set; } = "Block";
    public Dictionary<string, string> UserDefaults { get; set; } = [];

    public string DefaultFor(string? userSid) =>
        userSid != null && UserDefaults.TryGetValue(userSid, out var route) ? route : DefaultRoute;

    internal bool HasDirectDefault =>
        DefaultRoute == "Direct" || UserDefaults.ContainsValue("Direct");

    internal bool CanStartRouting =>
        HasDirectDefault
        || Profiles.ContainsKey(DefaultRoute)
        || UserDefaults.Values.Any(Profiles.ContainsKey);

    public Dictionary<string, string> Profiles { get; set; } = [];
    public Dictionary<string, string> Names { get; set; } = [];
    public Dictionary<string, Subscription> Feeds { get; set; } = [];
    public bool RememberMappings { get; set; }

    public string Label(string key) =>
        Names.GetValueOrDefault(key, key == "Direct" ? "Direct" : "Block");

    public void Remove(string key)
    {
        if (
            Rules.Any(r =>
                r.Via == key
                && Folder(r) == ""
                && DisabledRouteGroups.Contains(RouteGroup("Block", r.UserSid))
                && !DisabledRouteGroups.Contains(RouteGroup(key, r.UserSid))
            )
        )
            throw new Exception(
                "Turn on the Block group before removing this profile so its rules stay blocked."
            );
        DisabledRouteGroups.RemoveWhere(k =>
            k == key || k.EndsWith("/" + key, StringComparison.Ordinal)
        );
        Profiles.Remove(key);
        Names.Remove(key);
        Feeds.Remove(key);
        if (DefaultRoute == key)
            DefaultRoute = "Block";
        foreach (
            var sid in UserDefaults
                .Where(item => item.Value == key)
                .Select(item => item.Key)
                .ToArray()
        )
            UserDefaults[sid] = "Block";
        Rules = Rules.Select(r => r.Via == key ? r with { Via = "Block" } : r).ToList();
        foreach (var list in Lists.Where(x => x.Via == key))
            list.Via = "Block";
    }

    public string Put(string? key, string name, string data)
    {
        name = name.Trim();
        if (
            name.Length is 0 or > 60
            || name.Any(char.IsControl)
            || new[] { "Block", "Direct" }.Contains(name, StringComparer.OrdinalIgnoreCase)
            || Names.Any(x =>
                x.Key != key && x.Value.Equals(name, StringComparison.OrdinalIgnoreCase)
            )
        )
            throw new Exception("Choose a unique profile name (up to 60 characters).");
        key ??= Guid.NewGuid().ToString("N");
        Profile.Parse(data, key);
        if (Profiles.Count == 0 && DefaultRoute == "Block" && UserDefaults.Count == 0)
            DefaultRoute = key;
        Names[key] = name;
        Profiles[key] = data;
        return key;
    }

    public void Validate() => ValidateRules(out _, out _);

    // The editor mutates Policy while an edit is in progress. Only capture immutable
    // snapshots explicitly, never cache a compiled result on the mutable document.
    internal CompiledPolicy Compile()
    {
        var normalized = ValidateRules(out var effective, out var contributions);
        var feeds = RoutingFeeds();
        return new CompiledPolicy(
            this,
            effective,
            normalized,
            contributions,
            RoutingId(effective, feeds),
            RuleScope(feeds),
            feeds
        );
    }

    Rule[] ValidateRules(out Rule[] effective, out Dictionary<string, List<Rule>> contributions)
    {
        ValidateBook();
        if (
            UserDefaults == null
            || UserDefaults.Keys.Any(sid => sid.Length > 68 || !Rule.ValidAccount(sid))
        )
            throw new Exception("Choose a Windows account.");
        if (
            DefaultRoute is not ("Block" or "Direct") && !Profiles.ContainsKey(DefaultRoute)
            || UserDefaults.Values.Any(route =>
                route == null || route is not ("Block" or "Direct") && !Profiles.ContainsKey(route)
            )
            || Rules.Any(r => r.Via is not ("Direct" or "Block") && !Profiles.ContainsKey(r.Via))
        )
            throw new Exception("One or more routes have no profile.");
        var personal = EnabledPersonalRules();
        contributions = ListContributions(personal);
        effective = [.. personal, .. contributions.Values.SelectMany(r => r)];
        var normalized = new Rule[effective.Length];
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Reserve(Rule rule)
        {
            if (!keys.Add(RuleGroup.Key(rule)))
                throw new Exception("This match already exists. Edit its route instead.");
        }
        // Disabled entries reserve personal matches, but no longer mask a list.
        if (personal.Count != Rules.Count)
        {
            foreach (var rule in Rules)
                Reserve(rule.Clean());
            keys.Clear();
        }
        for (int i = 0; i < effective.Length; i++)
        {
            // ValidateBook has already checked that list entries are canonical.
            normalized[i] = i < personal.Count ? effective[i].Clean() : effective[i];
            Reserve(normalized[i]);
        }
        foreach (var p in Profiles)
            Profile.Parse(p.Value, p.Key);
        return normalized;
    }

    Dictionary<string, Subscription> RoutingFeeds() =>
        Feeds.ToDictionary(p => p.Key, p => p.Value.ForRevision());

    // Keep the exact old revision when every account inherits. Sorting makes
    // editing the same set of overrides in a different order a no-op.
    string RoutingId(Rule[] effective, Dictionary<string, Subscription> feeds)
    {
        var global = new
        {
            Rules = effective,
            Profiles,
            Names,
            DefaultRoute,
            Feeds = feeds,
            RememberMappings,
        };
        object identity =
            UserDefaults.Count == 0
                ? global
                : new
                {
                    Policy = global,
                    UserDefaults = UserDefaults.OrderBy(pair => pair.Key, StringComparer.Ordinal),
                };
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(identity)))[
            ..16
        ];
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public string Id => RoutingId(EffectiveRules().ToArray(), RoutingFeeds());

    internal bool HasTcpPing => Profiles.Values.Any(value => Profile.Kind(value) == "VLESS");

    [System.Text.Json.Serialization.JsonIgnore]
    public string Scope => RuleScope(RoutingFeeds());

    string RuleScope(Dictionary<string, Subscription> feeds) =>
        Convert.ToHexString(
            SHA256.HashData(
                JsonSerializer.SerializeToUtf8Bytes(
                    new
                    {
                        // Old rule workers must not mark a pre-ping configuration as upgraded.
                        TcpPing = HasTcpPing ? 2 : 0,
                        Profiles,
                        Names,
                        Feeds = feeds,
                        RememberMappings,
                    }
                )
            )
        );

    public byte[] Serialize() => Serialize(Feeds);

    internal byte[] Serialize(Dictionary<string, Subscription> storedFeeds) =>
        JsonSerializer.SerializeToUtf8Bytes(
            new
            {
                Rules,
                Profiles,
                Names,
                DefaultRoute,
                UserDefaults,
                Feeds = storedFeeds,
                RememberMappings,
                Groups,
                DisabledRouteGroups,
                Lists,
            }
        );
}
