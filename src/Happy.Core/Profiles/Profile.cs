using System.Text.RegularExpressions;

namespace Happy.Core;

static class Profile
{
    public static string Kind(string input) =>
        input.TrimStart().StartsWith("[Interface]", StringComparison.OrdinalIgnoreCase)
            ? "WireGuard"
            : "VLESS";

    static string Safe(string? s, string field)
    {
        if (string.IsNullOrWhiteSpace(s) || s.Length > 1024 || s.Any(char.IsControl))
            throw new Exception("Check " + field + ".");
        return s.Trim();
    }

    public static JsonObject Parse(string data, string tag)
    {
        if (!Guid.TryParseExact(tag, "N", out _) || data.Length > 1024 * 1024)
            throw new Exception("Invalid profile or route.");
        data = data.Trim().TrimStart('\uFEFF');
        try
        {
            if (Kind(data) == "WireGuard")
                return Wire(data, tag);
            string server,
                id,
                sni,
                pk,
                sid,
                fp,
                flow,
                security;
            int port;
            string? ws = null,
                wsHost = null;
            if (data.StartsWith("vless://", StringComparison.OrdinalIgnoreCase))
            {
                Uri u = new(data);
                var q = System.Web.HttpUtility.ParseQueryString(u.Query);
                if (
                    (q["type"] ?? "tcp") is not ("tcp" or "raw" or "ws")
                    || (q["encryption"] ?? "none") != "none"
                    || (q["headerType"] ?? "none") != "none"
                )
                    throw new Exception();
                if (q["type"] == "ws")
                {
                    ws = q["path"] ?? "/";
                    wsHost = q["host"];
                }
                server = u.Host;
                id = u.UserInfo;
                port = u.Port;
                security = q["security"] ?? "";
                sni = q["sni"] ?? server;
                pk = q["pbk"] ?? "";
                sid = q["sid"] ?? "";
                fp = q["fp"] ?? "chrome";
                flow = q["flow"] ?? "";
            }
            else
            {
                var j = JsonNode.Parse(data)!;
                var ob = j["outbounds"]?.AsArray().First(x => x?["protocol"]?.ToString() == "vless")
                    ?? j;
                if (ob["protocol"]?.ToString() != "vless")
                    throw new Exception();
                var st = ob["streamSettings"]!;
                if (
                    (st["network"]?.ToString() ?? "tcp") is not ("tcp" or "raw" or "ws")
                    || st["sockopt"]?["dialerProxy"] != null
                    || ob["proxySettings"] != null
                )
                    throw new Exception();
                if (st["network"]?.ToString() == "ws")
                {
                    ws = st["wsSettings"]?["path"]?.ToString() ?? "/";
                    wsHost = st["wsSettings"]?["host"]?.ToString()
                        ?? st["wsSettings"]?["headers"]?["Host"]?.ToString();
                }
                var cfg = ob["settings"]!;
                var node = cfg["vnext"]?[0] ?? cfg;
                var user = node["users"]?[0] ?? node;
                if ((user["encryption"]?.ToString() ?? "none") != "none")
                    throw new Exception();
                server = node["address"]!.ToString();
                port = int.Parse(node["port"]!.ToString());
                id = user["id"]!.ToString();
                flow = user["flow"]?.ToString() ?? "";
                security = st["security"]!.ToString();
                var tls = st[security + "Settings"]!;
                sni = tls["serverName"]?.ToString() ?? server;
                pk = tls["publicKey"]?.ToString() ?? tls["password"]?.ToString() ?? "";
                sid = tls["shortId"]?.ToString() ?? "";
                fp = tls["fingerprint"]?.ToString() ?? "chrome";
            }
            if (
                port is < 1 or > 65535
                || security is not ("reality" or "tls")
                || flow is not ("" or "xtls-rprx-vision")
                || !Guid.TryParse(id, out _)
            )
                throw new Exception();
            if (string.IsNullOrEmpty(fp))
                fp = "chrome";
            if (string.IsNullOrEmpty(sni))
                sni = server;
            var tlsOut = new JsonObject
            {
                ["enabled"] = true,
                ["server_name"] = Rule.Host(sni),
                ["utls"] = new JsonObject
                {
                    ["enabled"] = true,
                    ["fingerprint"] = Safe(fp, "fingerprint"),
                },
            };
            if (security == "reality")
            {
                if (
                    !Regex.IsMatch(pk, @"^[A-Za-z0-9_-]{43}=?$")
                    || !Regex.IsMatch(sid, @"^([a-fA-F0-9]{2}){0,8}$")
                )
                    throw new Exception();
                tlsOut["reality"] = new JsonObject
                {
                    ["enabled"] = true,
                    ["public_key"] = pk.TrimEnd('='),
                    ["short_id"] = sid,
                };
            }
            var result = new JsonObject
            {
                ["type"] = "vless",
                ["tag"] = tag,
                ["server"] = Rule.Host(server),
                ["server_port"] = port,
                ["uuid"] = id,
                ["flow"] = flow,
                ["tls"] = tlsOut,
            };
            if (ws != null)
            {
                if (flow != "" || security != "tls")
                    throw new Exception();
                result["transport"] = new JsonObject
                {
                    ["type"] = "ws",
                    ["path"] = Safe(ws.Length == 0 ? "/" : ws, "path"),
                    ["headers"] = new JsonObject
                    {
                        ["Host"] = Rule.Host(string.IsNullOrWhiteSpace(wsHost) ? sni : wsHost),
                    },
                };
            }
            return result;
        }
        catch
        {
            throw new Exception(
                "Expected VLESS TCP / REALITY, TLS, WebSocket TLS, server JSON, or standard single-peer WireGuard. Choose Subscription link for an HTTPS feed."
            );
        }
    }

    static JsonObject Wire(string text, string tag)
    {
        Dictionary<string, string> d = new(StringComparer.OrdinalIgnoreCase);
        int peers = 0;
        foreach (var raw in text.Split('\n'))
        {
            var l = raw.Split('#')[0].Trim();
            if (l == "" || l == "[Interface]")
                continue;
            if (l == "[Peer]")
            {
                peers++;
                continue;
            }
            string[] kv = l.Split('=', 2, StringSplitOptions.TrimEntries);
            if (
                kv.Length != 2
                || !new[]
                {
                    "PrivateKey",
                    "Address",
                    "PublicKey",
                    "PresharedKey",
                    "Endpoint",
                    "AllowedIPs",
                    "DNS",
                    "MTU",
                    "PersistentKeepalive",
                }.Contains(kv[0], StringComparer.OrdinalIgnoreCase)
                || !d.TryAdd(kv[0], kv[1])
            )
                throw new Exception();
        }
        if (peers != 1)
            throw new Exception();
        string Key(string k) =>
            Convert.FromBase64String(d[k]).Length == 32 ? d[k] : throw new Exception();
        var ep = new Uri("udp://" + d["Endpoint"]);
        if (ep.Port is < 1 or > 65535)
            throw new Exception();
        var peer = new JsonObject
        {
            ["address"] = Rule.Host(ep.Host),
            ["port"] = ep.Port,
            ["public_key"] = Key("PublicKey"),
            ["allowed_ips"] = JsonSerializer.SerializeToNode(
                d["AllowedIPs"]
                    .Split(',', StringSplitOptions.TrimEntries)
                    .Select(x => Rule.Net(x).ToString())
                    .ToArray()
            ),
        };
        if (d.ContainsKey("PresharedKey"))
            peer["pre_shared_key"] = Key("PresharedKey");
        if (d.ContainsKey("PersistentKeepalive"))
            peer["persistent_keepalive_interval"] = ushort.Parse(d["PersistentKeepalive"]);
        var w = new JsonObject
        {
            ["type"] = "wireguard",
            ["tag"] = tag,
            ["system"] = false,
            ["address"] = JsonSerializer.SerializeToNode(
                d["Address"].Split(',', StringSplitOptions.TrimEntries)
            ),
            ["private_key"] = Key("PrivateKey"),
            ["peers"] = new JsonArray(peer),
        };
        if (d.ContainsKey("MTU"))
            w["mtu"] = ushort.Parse(d["MTU"]);
        if (d.ContainsKey("DNS"))
            w["_dns"] = IPAddress.Parse(d["DNS"].Split(',')[0].Trim()).ToString();
        return w;
    }
}
