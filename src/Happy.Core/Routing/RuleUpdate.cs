using System.Text.Json.Serialization;

namespace Happy.Core;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal record RuleUpdate(
    string Operation,
    string Salt,
    string Scope,
    string Previous,
    string Revision,
    string DefaultRoute,
    Rule[] Rules,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        Dictionary<string, string>? UserDefaults = null
)
{
    internal const int Limit = 2 * 1024 * 1024;
    internal const int ScopeChanged = 7201,
        Stale = 7202,
        Invalid = 7203,
        Timeout = 7204,
        Restored = 7205,
        Recovery = 7206,
        Failed = 7207;
    internal static readonly JsonSerializerOptions Options = new()
    {
        MaxDepth = 8,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
    };

    public static bool Hex(string? value, int n) =>
        value?.Length == n && value.All(c => char.IsAsciiHexDigitUpper(c));

    static bool ProfileId(string? id) =>
        id != null && Guid.TryParseExact(id, "N", out var guid) && guid.ToString("N") == id;

    static void Require(bool ok)
    {
        if (!ok)
            throw new InvalidDataException("Invalid route update.");
    }

    internal static RuleUpdate Decode(byte[] payload, string key)
    {
        Require(
            payload.Length is > 0 and <= Limit
                && Hex(key, 64)
                && Convert.ToHexString(SHA256.HashData(payload)) == key
        );
        var req = JsonSerializer.Deserialize<RuleUpdate>(payload, Options)
            ?? throw new InvalidDataException();
        Require(
            req.Operation is "dry" or "apply" or "stage"
                && Hex(req.Salt, 32)
                && Hex(req.Scope, 64)
                && Hex(req.Revision, 16)
        );
        Require(req.Operation == "stage" ? req.Previous == "" : Hex(req.Previous, 16));
        Require(
            req.Rules != null
                && req.Rules.Length <= 10000
                && req.UserDefaults is not { Count: > 10000 }
        );
        return req;
    }

    // Both the editor and privileged worker use this exact route compiler. Keys and
    // actions are fixed here. An app path is compared as text, never opened.
    internal static void Append(
        JsonArray result,
        IEnumerable<Rule> ordered,
        string fallback,
        HashSet<string> wireguard,
        HashSet<string> blocked,
        IReadOnlyDictionary<string, string>? userDefaults
    )
    {
        void Add(JsonObject r, string via)
        {
            if (blocked.Contains(via) || via == "Block")
            {
                r["action"] = "reject";
                result.Add(r);
                return;
            }
            if (wireguard.Contains(via))
            {
                var resolve = r.DeepClone().AsObject();
                resolve["action"] = "resolve";
                resolve["server"] = "dns-" + via;
                result.Add(resolve);
            }
            r["action"] = "route";
            r["outbound"] = via;
            result.Add(r);
        }
        foreach (var r in ordered)
        {
            var field = r.Type switch
            {
                "Domain" => "domain_suffix",
                "Exact host" => "domain",
                "App" => Path.IsPathFullyQualified(r.Match) ? "process_path" : "process_name",
                "IP / CIDR" => "ip_cidr",
                _ => throw new InvalidDataException(),
            };
            var condition = new JsonObject { [field] = r.Match };
            if (r.UserSid != null)
                condition["user"] = r.UserSid;
            Add(condition, r.Via);
        }
        // A SID alone catches only otherwise unmatched traffic. Leave the
        // unconditional route last for other users and unresolved owners.
        if (userDefaults != null)
            foreach (
                var (sid, via) in userDefaults.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            )
                Add(new JsonObject { ["user"] = sid }, via);
        Add(new(), fallback);
    }

    internal string Rewrite(string config)
    {
        var parts = config.Split('\n', 4);
        Require(parts.Length == 4 && Hex(parts[0], 16));
        var active = JsonNode.Parse(parts[1])!.AsObject();
        var paused = JsonNode.Parse(parts[2])!.AsObject();
        var profiles = new HashSet<string>();
        var wg = new HashSet<string>();
        foreach (var node in active["outbounds"]!.AsArray())
        {
            var tag = node!["tag"]!.GetValue<string>();
            if (tag == "Direct")
                continue;
            Require(ProfileId(tag) && profiles.Add(tag));
        }
        foreach (var node in active["endpoints"]!.AsArray())
        {
            var tag = node!["tag"]!.GetValue<string>();
            Require(ProfileId(tag) && profiles.Add(tag));
            wg.Add(tag);
        }
        // Existing delegated permissions cover approved VPN and Block defaults.
        // A Direct default always goes through the elevated full configuration.
        Require(DefaultRoute == "Block" || profiles.Contains(DefaultRoute));
        if (UserDefaults != null)
            foreach (var (sid, via) in UserDefaults)
                Require(
                    sid.Length <= 68
                        && Rule.ValidAccount(sid)
                        && (via == "Block" || profiles.Contains(via))
                );
        var clean = new List<Rule>();
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in Rules)
        {
            Require(
                item != null
                    && item.Match is { Length: > 0 and <= 32767 }
                    && !item.Match.Any(char.IsControl)
            );
            Require(item!.Via is "Direct" or "Block" || profiles.Contains(item.Via));
            if (item.Type == "App")
            {
                var value = item.Match.Trim();
                Require(
                    !value.StartsWith('\\')
                        && !value.StartsWith('/')
                        && !value.Contains('/')
                        && value.IndexOfAny(['<', '>', '|']) < 0
                        && (
                            !value.Contains(':')
                            || value.Length > 3
                                && char.IsAsciiLetter(value[0])
                                && value[1] == ':'
                                && value[2] == '\\'
                                && value.LastIndexOf(':') == 1
                        )
                );
            }
            var r = item.Clean();
            Require(keys.Add(r.Key()));
            clean.Add(r);
        }
        var sorted = clean.OrderByDescending(r => r.Priority).ToArray();
        string Replace(JsonObject router, bool pause)
        {
            var rules = router["route"]!["rules"]!.AsArray();
            // The profile gateways, retired address block and DNS guards always
            // precede user routes. Refuse an unknown protected configuration.
            int cut = 0;
            while (cut < rules.Count && rules[cut]!["inbound"] != null)
                cut++;
            Require(
                cut + 3 < rules.Count
                    && rules[cut]!["action"]?.ToString() == "reject"
                    && rules[cut]!["ip_cidr"] is JsonArray
                    && rules[cut + 1]!["port"]?.ToString() == "53"
                    && rules[cut + 1]!["action"]?.ToString() == "hijack-dns"
                    && rules[cut + 2]!["port"]?.ToString() == "853"
                    && rules[cut + 2]!["action"]?.ToString() == "reject"
            );
            while (rules.Count > cut + 3)
                rules.RemoveAt(rules.Count - 1);
            Append(rules, sorted, DefaultRoute, wg, pause ? profiles : [], UserDefaults);
            return router.ToJsonString();
        }
        return string.Join('\n', Revision, Replace(active, false), Replace(paused, true), parts[3]);
    }
}
