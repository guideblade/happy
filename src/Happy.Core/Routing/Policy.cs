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

    public void Validate()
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
        // Disabled entries still reserve their matches and must be safe to re-enable.
        static bool Duplicates(IEnumerable<Rule> rules) =>
            rules
                .Select(rule => rule.Clean())
                .GroupBy(RuleGroup.Key, StringComparer.OrdinalIgnoreCase)
                .Any(g => g.Count() > 1);
        if (Duplicates(Rules) || (Lists.Count > 0 && Duplicates(EffectiveRules())))
            throw new Exception("This match already exists. Edit its route instead.");
        foreach (var p in Profiles)
            Profile.Parse(p.Value, p.Key);
    }

    Dictionary<string, Subscription> RoutingFeeds() =>
        Feeds.ToDictionary(p => p.Key, p => p.Value.ForRevision());

    // Keep the exact old revision when every account inherits. Sorting makes
    // editing the same set of overrides in a different order a no-op.
    object RoutingIdentity()
    {
        var global = new
        {
            Rules = EffectiveRules().ToList(),
            Profiles,
            Names,
            DefaultRoute,
            Feeds = RoutingFeeds(),
            RememberMappings,
        };
        return UserDefaults.Count == 0
            ? global
            : new
            {
                Policy = global,
                UserDefaults = UserDefaults.OrderBy(pair => pair.Key, StringComparer.Ordinal),
            };
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public string Id =>
        Convert.ToHexString(
            SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(RoutingIdentity()))
        )[..16];

    internal bool HasTcpPing => Profiles.Values.Any(value => Profile.Kind(value) == "VLESS");

    [System.Text.Json.Serialization.JsonIgnore]
    public string Scope =>
        Convert.ToHexString(
            SHA256.HashData(
                JsonSerializer.SerializeToUtf8Bytes(
                    new
                    {
                        // Old rule workers must not mark a pre-ping configuration as upgraded.
                        TcpPing = HasTcpPing ? 2 : 0,
                        Profiles,
                        Names,
                        Feeds = RoutingFeeds(),
                        RememberMappings,
                    }
                )
            )
        );

    public byte[] Serialize() =>
        JsonSerializer.SerializeToUtf8Bytes(
            new
            {
                Rules,
                Profiles,
                Names,
                DefaultRoute,
                UserDefaults,
                Feeds,
                RememberMappings,
                Groups,
                DisabledRouteGroups,
                Lists,
            }
        );
}
