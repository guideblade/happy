namespace Happy.Core;

// One authenticated loopback listener for the approved VLESS endpoints.
// The client only identifies a profile. The router supplies the real address
// and port from the same parsed outbound it uses for VPN traffic.
internal sealed record PingGateway(int Port, string Password)
{
    internal const string Tag = "profile-ping";
    internal const int AlternativeLimit = 2048;

    public override string ToString() => Tag;

    internal static PingGateway Create() =>
        new(Engine.LoopbackPort(), Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));

    // A changed server must never measure the previously applied server.
    internal static string User(JsonObject profile) =>
        Convert.ToHexString(
            SHA256.HashData(
                Encoding.UTF8.GetBytes(
                    $"{profile["tag"]}|{profile["server"]}|{profile["server_port"]}"
                )
            )
        );

    // Use a separate identifier for alternatives so duplicate subscriptions
    // share one approved target. Never accept a host or port from the client.
    internal static string Alternative(JsonObject profile) =>
        Convert.ToHexString(
            SHA256.HashData(
                Encoding.UTF8.GetBytes($"feed|{profile["server"]}|{profile["server_port"]}")
            )
        );

    // The gateway maps this identity to a fixed address and port. Only replace the
    // outer dial destination. The VLESS handshake still uses the original settings.
    internal void RouteThroughGateway(JsonObject profile, JsonObject dialer, string user, bool xray)
    {
        string tag = dialer["tag"]!.ToString();
        dialer.Clear();
        dialer["type"] = "socks";
        dialer["tag"] = tag;
        dialer["server"] = "127.0.0.1";
        dialer["server_port"] = Port;
        dialer["version"] = "5";
        dialer["username"] = user;
        dialer["password"] = Password;
        profile["server"] = "127.0.0.1";
        profile["server_port"] = 1;
        if (!xray)
            profile["detour"] = tag;
    }

    // The picker and the router must agree on the exact set of dial targets,
    // including the shared cap across subscriptions.
    internal static HashSet<string> ApprovedAlternatives(Policy policy) =>
        Alternatives(
                policy.Profiles.Where(p => Profile.Kind(p.Value) == "VLESS").Select(p => p.Key),
                key =>
                    policy.Feeds.TryGetValue(key, out var feed)
                        ? (feed.RoutingBaseline ?? feed).Nodes.Select(n => n.Data)
                        : []
            )
            .Select(item => item.User)
            .ToHashSet();

    static IEnumerable<(JsonObject Profile, string User)> Alternatives(
        IEnumerable<string> keys,
        Func<string, IEnumerable<string>> alternatives
    )
    {
        var seen = new HashSet<string>();
        foreach (string key in keys)
        {
            foreach (var data in alternatives(key))
            {
                if (seen.Count >= AlternativeLimit)
                    yield break;
                var candidate = Profile.Parse(data, key);
                if (candidate["type"]!.ToString() != "vless")
                    continue;
                string user = Alternative(candidate);
                if (seen.Add(user))
                    yield return (candidate, user);
            }
        }
    }

    internal void Add(
        JsonArray inputs,
        JsonArray rules,
        IEnumerable<JsonObject> targets,
        Func<string, IEnumerable<string>> alternatives
    )
    {
        var users = new JsonArray();
        void Allow(JsonObject profile, string user)
        {
            users.Add(new JsonObject { ["username"] = user, ["password"] = Password });
            rules.Add(
                new JsonObject
                {
                    ["inbound"] = Tag,
                    ["auth_user"] = user,
                    ["network"] = "tcp",
                    ["ip_cidr"] = "127.0.0.1/32",
                    ["port"] = 1,
                    ["action"] = "route",
                    ["override_address"] = profile["server"]!.ToString(),
                    ["override_port"] = profile["server_port"]!.GetValue<int>(),
                    ["outbound"] = "Direct",
                }
            );
        }
        foreach (var profile in targets)
            Allow(profile, User(profile));
        foreach (
            var (candidate, user) in Alternatives(
                targets.Select(p => p["tag"]!.ToString()),
                alternatives
            )
        )
            Allow(candidate, user);
        if (users.Count == 0)
            return;
        rules.Add(new JsonObject { ["inbound"] = Tag, ["action"] = "reject" });
        inputs.Add(
            new JsonObject
            {
                ["type"] = "socks",
                ["tag"] = Tag,
                ["listen"] = "127.0.0.1",
                ["listen_port"] = Port,
                ["users"] = users,
            }
        );
    }
}
