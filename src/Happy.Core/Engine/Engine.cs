using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Happy.Core;

static partial class Engine
{
    internal const string TunnelName = "RouteLock";
    public static string Here => AppContext.BaseDirectory;
    public const string CoreName = "sing-box.exe";

    // Both address families come from non-global benchmarking space. A ULA here
    // makes browsers classify an ordinary public subresource as a LAN request.
    public const string SyntheticV4 = "198.19.0.0/16";
    public const string SyntheticV6 = "2001:2:0:726c::/64";
    public const string RetiredV4 = "198.18.0.0/16";
    public const string RetiredV6 = "fc00:726c::/32";

    public static bool IsRetired(string host) =>
        IPAddress.TryParse(host, out var ip)
        && (Rule.Net(RetiredV4).Contains(ip) || Rule.Net(RetiredV6).Contains(ip));

    public static string OldMapPath =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "RouteLock",
            "Private",
            "mappings.db"
        );
    public static string MapPath =>
        Path.Combine(Path.GetDirectoryName(OldMapPath)!, "mappings-v2.db");

    public static string Revision(Policy p) =>
        Convert.ToHexString(
            SHA256.HashData(
                Encoding.ASCII.GetBytes(
                    SyntheticV4
                        + "|"
                        + SyntheticV6
                        + "|"
                        + (p.HasTcpPing ? "tcp-ping-v2|" : "")
                        + p.Id
                )
            )
        )[..16];

    internal static JsonObject MappingCache(string path) =>
        new()
        {
            ["cache_file"] = new JsonObject
            {
                ["enabled"] = true,
                ["path"] = path,
                ["store_fakeip"] = true,
                ["store_dns"] = false,
            },
        };

    public const string LegacyHash =
        "3B05BED4DCBFCAF2CEA3DE786486D8BCC0354582B104A31DB67C3A7C27FF9B2C";
    public const string Hash = "E3C8ADDF51306EE3BEDDF8308325A86CCB6E50D199BD01DD5428DB43809EC97B";

    public static void Verify(string path, string hash, params string[] compatible)
    {
        using var s = File.OpenRead(path);
        var actual = Convert.ToHexString(SHA256.HashData(s));
        if (
            !actual.Equals(hash, StringComparison.OrdinalIgnoreCase)
            && !compatible.Contains(actual, StringComparer.OrdinalIgnoreCase)
        )
            throw new Exception("Integrity check failed. Reinstall Happy from the original build.");
    }

    internal static void AddBootstrapServers(JsonArray servers)
    {
        servers.Add(
            new JsonObject
            {
                ["type"] = "https",
                ["tag"] = "bootstrap",
                ["server"] = "cloudflare-dns.com",
                ["domain_resolver"] = "resolver-ips",
                ["connect_timeout"] = "3s",
                ["tls"] = new JsonObject
                {
                    ["enabled"] = true,
                    ["server_name"] = "cloudflare-dns.com",
                },
            }
        );
        servers.Add(
            new JsonObject
            {
                ["type"] = "hosts",
                ["tag"] = "resolver-ips",
                ["predefined"] = new JsonObject
                {
                    ["cloudflare-dns.com"] = new JsonArray("1.0.0.1", "1.1.1.1"),
                },
            }
        );
    }

    public record Bundle(string Router, string? Compatibility);

    public static string Build(
        Policy p,
        bool paused = false,
        JsonObject? local = null,
        string? only = null
    ) => Plan(p, paused, local, only).Router;

    public static Bundle Plan(
        Policy p,
        bool paused = false,
        JsonObject? local = null,
        string? only = null,
        PingGateway? ping = null,
        PingGateway? probeVia = null,
        bool observeTraffic = true
    )
    {
        p.Validate();
        if (
            probeVia != null
            && (
                only == null
                || local == null
                || paused
                || !p.Profiles.TryGetValue(only, out var targetProfile)
                || Profile.Kind(targetProfile) != "VLESS"
            )
        )
            throw new ArgumentException("A routed probe requires one isolated profile.");
        if (paused || local != null || only != null)
            ping = null;
        var pingTargets = new List<JsonObject>();
        var outbounds = new JsonArray();
        var endpoints = new JsonArray();
        var rules = new JsonArray();
        var dnsRules = new JsonArray();
        var servers = new JsonArray();
        var wg = new HashSet<string>();
        var blocked = new HashSet<string>();
        // Local synthetic answers preserve the original hostname until the outbound is selected.
        servers.Add(
            new JsonObject
            {
                ["type"] = "fakeip",
                ["tag"] = "map",
                ["inet4_range"] = SyntheticV4,
                ["inet6_range"] = SyntheticV6,
            }
        );
        AddBootstrapServers(servers);
        dnsRules.Add(
            new JsonObject
            {
                ["query_type"] = new JsonArray("A", "AAAA"),
                ["action"] = "route",
                ["server"] = "map",
                ["rewrite_ttl"] = 2,
            }
        );
        dnsRules.Add(new JsonObject { ["action"] = "reject" });
        var direct = new JsonObject
        {
            ["type"] = "direct",
            ["tag"] = "Direct",
            ["domain_resolver"] = "bootstrap",
        };
        outbounds.Add(direct);
        JsonArray ins = new();
        var compat = new Xray(local, ping?.Port ?? probeVia?.Port);
        foreach (var kv in p.Profiles)
        {
            if (paused || (only != null && kv.Key != only))
            {
                blocked.Add(kv.Key);
                continue;
            }
            var ob = Profile.Parse(kv.Value, kv.Key);
            if (ob["type"]!.ToString() == "wireguard")
            {
                string dns = ob["_dns"]?.ToString() ?? "1.1.1.1";
                ob.Remove("_dns");
                wg.Add(kv.Key);
                endpoints.Add(ob);
                servers.Add(
                    new JsonObject
                    {
                        ["tag"] = "dns-" + kv.Key,
                        ["type"] = "udp",
                        ["server"] = dns,
                        ["detour"] = kv.Key,
                    }
                );
            }
            else
            {
                if (ping != null)
                    pingTargets.Add(ob);
                var options = Xray.Setting(kv.Value);
                if (probeVia != null)
                {
                    probeVia.RouteThroughGateway(ob, direct, PingGateway.User(ob), options != null);
                }
                else if (only == kv.Key && OtherTunnelActive())
                {
                    var family = IPAddress.TryParse(ob["server"]?.ToString(), out var target)
                        ? target.AddressFamily
                        : AddressFamily.InterNetwork;
                    var uplinks = NetworkInterface
                        .GetAllNetworkInterfaces()
                        .Where(n =>
                            n.OperationalStatus == OperationalStatus.Up
                            && n.NetworkInterfaceType
                                is NetworkInterfaceType.Ethernet
                                    or NetworkInterfaceType.Wireless80211
                            && n.GetIPProperties()
                                .GatewayAddresses.Any(a => a.Address.AddressFamily == family)
                            && !n.Description.Contains(
                                "Virtual",
                                StringComparison.OrdinalIgnoreCase
                            )
                        )
                        .ToList();
                    if (uplinks.Count == 1)
                    {
                        (options == null ? ob : direct)["bind_interface"] = uplinks[0].Name;
                        servers[1]!["bind_interface"] = uplinks[0].Name;
                    }
                }
                outbounds.Add(options == null ? ob : compat.Add(ob, options, ins, rules));
            }
        }
        ping?.Add(ins, rules, pingTargets, p.Feeds);
        // Reject stale client addresses before user rules, including broad Direct rules.
        // This does not affect a real hostname resolved on the outbound side.
        rules.Add(
            new JsonObject
            {
                ["ip_cidr"] = new JsonArray(RetiredV4, RetiredV6),
                ["action"] = "reject",
            }
        );
        if (local == null)
        {
            ins.Add(
                new JsonObject
                {
                    ["type"] = "tun",
                    ["tag"] = "tun-in",
                    ["interface_name"] = TunnelName,
                    ["address"] = new JsonArray("172.29.227.1/30", "fd6a:726c:1::1/126"),
                    ["auto_route"] = true,
                    ["strict_route"] = true,
                    ["stack"] = "mixed",
                    ["dns_mode"] = "hijack",
                    ["mtu"] = 1400,
                }
            );
            rules.Add(new JsonObject { ["port"] = 53, ["action"] = "hijack-dns" });
            rules.Add(new JsonObject { ["port"] = 853, ["action"] = "reject" });
        }
        else
            ins.Add(local);
        RuleUpdate.Append(
            rules,
            only == null ? p.Ordered : [],
            only ?? p.DefaultRoute,
            wg,
            blocked,
            only == null ? p.UserDefaults : null
        );
        var route = new JsonObject
        {
            ["rules"] = rules,
            ["auto_detect_interface"] = local == null,
            ["default_domain_resolver"] = "bootstrap",
        };
        // Attribute even connections that have no process rule. Only the service
        // consumes the router's decision stream. Keep isolated probes quiet.
        bool observe = local == null && observeTraffic;
        if (observe)
            route["find_process"] = true;
        var j = new JsonObject
        {
            ["log"] = new JsonObject
            {
                ["level"] = observe ? "debug" : "error",
                ["disabled"] = false,
            },
            ["dns"] = new JsonObject
            {
                ["servers"] = servers,
                ["rules"] = dnsRules,
                ["final"] = "bootstrap",
            },
            ["inbounds"] = ins,
            ["route"] = route,
            ["outbounds"] = outbounds,
            ["endpoints"] = endpoints,
        };
        // The normal and paused router share address identities, never a routing decision.
        // Isolated profile probes must not open the service's cache.
        if (local == null && p.RememberMappings)
            j["experimental"] = MappingCache(MapPath);
        return new(j.ToJsonString(), compat.Config());
    }
}
