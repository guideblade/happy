namespace Happy.Core;

public partial class Policy
{
    public static readonly string[] Kinds = ["Domain", "IP / CIDR", "App", "Exact host"];
    public List<Rule> Rules { get; set; } = [];
    public string DefaultRoute { get; set; } = "Block";
    public Dictionary<string, string> Profiles { get; set; } = [];
    public Dictionary<string, string> Names { get; set; } = [];
    public Dictionary<string, Subscription> Feeds { get; set; } = [];
    public bool RememberMappings { get; set; }

    public string Label(string key) =>
        Names.GetValueOrDefault(key, key == "Direct" ? "Direct" : "Block");

    public void Remove(string key)
    {
        if (
            DisabledRouteGroups.Contains("Block")
            && !DisabledRouteGroups.Contains(key)
            && Rules.Any(r => r.Via == key && Folder(r) == "")
        )
            throw new Exception(
                "Turn on the Block group before removing this profile so its rules stay blocked."
            );
        DisabledRouteGroups.Remove(key);
        Profiles.Remove(key);
        Names.Remove(key);
        Feeds.Remove(key);
        if (DefaultRoute == key)
            DefaultRoute = "Block";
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
        if (Profiles.Count == 0)
            DefaultRoute = key;
        Names[key] = name;
        Profiles[key] = data;
        return key;
    }

    public void Validate()
    {
        ValidateBook();
        if (
            DefaultRoute != "Block" && !Profiles.ContainsKey(DefaultRoute)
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

    // Preserve the existing revision for presentation-only changes and old policies.
    [System.Text.Json.Serialization.JsonIgnore]
    public string Id =>
        Convert.ToHexString(
            SHA256.HashData(
                JsonSerializer.SerializeToUtf8Bytes(
                    new
                    {
                        Rules = EffectiveRules().ToList(),
                        Profiles,
                        Names,
                        DefaultRoute,
                        Feeds = RoutingFeeds(),
                        RememberMappings,
                    }
                )
            )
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
                Feeds,
                RememberMappings,
                Groups,
                DisabledRouteGroups,
                Lists,
            }
        );
}
