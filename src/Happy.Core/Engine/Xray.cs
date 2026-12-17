using System.Net.Sockets;

namespace Happy.Core;

// Preserve provider-supplied VLESS transport settings that the main router cannot represent.
// The compatibility engine receives only a generated config and uses loopback for both legs.
sealed class Xray
{
    public const string FileName = "xray.exe";
    public const string Hash = "D5B558191CCCB1E92A5772B68B8CAB67717B26F634B0F15153215F65AE982A7E";
    const string Cipher = "2022-blake3-aes-128-gcm";
    readonly List<object> ins = [],
        outs = [],
        routes = [];
    readonly HashSet<int> ports = [];

    public Xray(JsonObject? local, int? reserved = null)
    {
        if (reserved.HasValue)
            ports.Add(reserved.Value);
        if (local?["listen_port"] != null)
            ports.Add(local["listen_port"]!.GetValue<int>());
    }

    public static JsonObject? Setting(string profile)
    {
        string raw = profile.Trim().TrimStart('\uFEFF');
        JsonNode? fm;
        if (raw.StartsWith("vless://", StringComparison.OrdinalIgnoreCase))
        {
            var option = System.Web.HttpUtility.ParseQueryString(new Uri(raw).Query)["fm"];
            if (string.IsNullOrWhiteSpace(option))
                return null;
            fm = JsonNode.Parse(option);
        }
        else if (raw.StartsWith('{'))
        {
            var json = JsonNode.Parse(raw)!;
            var ob = json["outbounds"]
                ?.AsArray()
                .FirstOrDefault(o => o?["protocol"]?.ToString() == "vless")
                ?? json;
            var stream = ob["streamSettings"];
            fm = stream?["finalmask"] ?? stream?["finalMask"];
        }
        else
            return null;
        if (fm == null || fm is JsonObject { Count: 0 })
            return null;
        // Never paste provider JSON into the service configuration. Rebuild only this schema.
        if (
            fm is not JsonObject obj
            || obj.Count != 1
            || obj["tcp"] is not JsonArray { Count: 1 } entries
            || entries[0] is not JsonObject item
            || item.Count != 2
            || item["type"]?.ToString() != "fragment"
            || item["settings"] is not JsonObject options
            || options.Count > 4
            || options.ToJsonString().Length > 4096
        )
            throw new FormatException("Unsupported FinalMask configuration.");
        var safe = new JsonObject();
        foreach (var kv in options)
        {
            if (
                kv.Key is not ("delays" or "lengths" or "packets" or "maxSplit")
                || kv.Value == null
            )
                throw new FormatException("Unsupported FinalMask setting.");
            static bool Scalar(JsonNode? n) =>
                n is JsonValue
                && (n.GetValueKind() is JsonValueKind.String or JsonValueKind.Number)
                && System.Text.RegularExpressions.Regex.IsMatch(
                    n.ToString(),
                    @"^[a-zA-Z0-9._-]{1,48}$"
                );
            if (!(Scalar(kv.Value) || kv.Value is JsonArray a && a.Count <= 64 && a.All(Scalar)))
                throw new FormatException("Unsupported FinalMask value.");
            safe[kv.Key] = kv.Value.DeepClone();
        }
        return new JsonObject
        {
            ["tcp"] = new JsonArray(new JsonObject { ["type"] = "fragment", ["settings"] = safe }),
        };
    }

    internal int? FirstListener { get; private set; }

    // The compatibility listener needs both protocols on the same loopback port.
    // A free TCP port can already be in use by a UDP socket.
    internal static bool UdpAvailable(int port)
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp)
        {
            ExclusiveAddressUse = true,
        };
        try
        {
            socket.Bind(new IPEndPoint(IPAddress.Loopback, port));
            return true;
        }
        catch (SocketException e)
            when (e.SocketErrorCode is SocketError.AddressAlreadyInUse or SocketError.AccessDenied)
        {
            return false;
        }
    }

    int Port(bool udp = false) =>
        FindPort(port => (!udp || UdpAvailable(port)) && ports.Add(port));

    internal static int FindPort(Func<int, bool> accept)
    {
        for (int i = 0; i < 32; i++)
        {
            // Windows can assign consecutive TCP ports inside a much wider UDP
            // exclusion. After the OS choice, sample across the dynamic range.
            int candidate = i == 0 ? 0 : RandomNumberGenerator.GetInt32(49152, 65536);
            using var listener = new TcpListener(IPAddress.Loopback, candidate);
            try
            {
                listener.Start();
            }
            catch (SocketException e)
                when (e.SocketErrorCode is SocketError.AddressAlreadyInUse or SocketError.AccessDenied)
            {
                continue;
            }
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            if (accept(port))
                return port;
        }
        throw new IOException("Unable to allocate local router ports.");
    }

    public JsonObject Add(
        JsonObject ob,
        JsonObject fm,
        JsonArray inputs,
        JsonArray rules,
        string dialer = "Direct",
        bool tcpOnly = false
    )
    {
        if (
            ob["type"]!.ToString() != "vless"
            || ob["transport"] != null
            || ob["tls"]?["reality"] == null
        )
            throw new FormatException(
                "FinalMask requires a supported VLESS TCP / REALITY profile."
            );
        string tag = ob["tag"]!.ToString(),
            host = ob["server"]!.ToString();
        int port = ob["server_port"]!.GetValue<int>(),
            localPort = Port(udp: !tcpOnly),
            socket = Port();
        FirstListener ??= localPort;
        var tls = ob["tls"]!;
        var reality = tls["reality"]!;
        string password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
        string gate = "gateway-" + tag,
            entry = "local-" + tag,
            user = Guid.NewGuid().ToString("N"),
            pass = Guid.NewGuid().ToString("N");
        ins.Add(
            new
            {
                tag = entry,
                listen = "127.0.0.1",
                port = localPort,
                protocol = "shadowsocks",
                settings = new
                {
                    method = Cipher,
                    password,
                    network = tcpOnly ? "tcp" : "tcp,udp",
                },
            }
        );
        routes.Add(
            new
            {
                type = "field",
                inboundTag = new[] { entry },
                outboundTag = tag,
            }
        );
        outs.Add(
            new
            {
                tag,
                protocol = "vless",
                settings = new
                {
                    vnext = new[]
                    {
                        new
                        {
                            address = host,
                            port,
                            users = new[]
                            {
                                new
                                {
                                    id = ob["uuid"]!.ToString(),
                                    flow = ob["flow"]!.ToString(),
                                    encryption = "none",
                                },
                            },
                        },
                    },
                },
                streamSettings = new
                {
                    network = "tcp",
                    security = "reality",
                    realitySettings = new
                    {
                        serverName = tls["server_name"]!.ToString(),
                        fingerprint = tls["utls"]!["fingerprint"]!.ToString(),
                        publicKey = reality["public_key"]!.ToString(),
                        shortId = reality["short_id"]!.ToString(),
                    },
                    finalmask = fm,
                    sockopt = new { dialerProxy = gate },
                },
            }
        );
        outs.Add(
            new
            {
                tag = gate,
                protocol = "socks",
                settings = new
                {
                    servers = new[]
                    {
                        new
                        {
                            address = "127.0.0.1",
                            port = socket,
                            users = new[] { new { user, pass } },
                        },
                    },
                },
            }
        );
        inputs.Add(
            JsonSerializer.SerializeToNode(
                new
                {
                    type = "socks",
                    tag = gate,
                    listen = "127.0.0.1",
                    listen_port = socket,
                    users = new[] { new { username = user, password = pass } },
                }
            )
        );
        // An authenticated gateway socket may reach this exact VPN endpoint only.
        rules.Add(
            new JsonObject
            {
                ["inbound"] = gate,
                ["network"] = "tcp",
                [IPAddress.TryParse(host, out _) ? "ip_cidr" : "domain"] = host,
                ["port"] = port,
                ["action"] = "route",
                ["outbound"] = dialer,
            }
        );
        rules.Add(new JsonObject { ["inbound"] = gate, ["action"] = "reject" });
        return new JsonObject
        {
            ["type"] = "shadowsocks",
            ["tag"] = tag,
            ["server"] = "127.0.0.1",
            ["server_port"] = localPort,
            ["method"] = Cipher,
            ["password"] = password,
        };
    }

    public string? Config()
    {
        if (ins.Count == 0)
            return null;
        return JsonSerializer.Serialize(
            new
            {
                log = new { loglevel = "none" },
                inbounds = ins,
                outbounds = new object[]
                {
                    new
                    {
                        tag = "reject",
                        protocol = "blackhole",
                        settings = new { },
                    },
                }.Concat(outs),
                routing = new { domainStrategy = "AsIs", rules = routes },
            }
        );
    }

    public static Process Start(string json, bool check)
    {
        string path = Path.Combine(Engine.Here, FileName);
        Engine.Verify(path, Hash);
        var si = new ProcessStartInfo(
            path,
            "run " + (check ? "-test " : "") + "-format json -c stdin:"
        )
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Engine.Here,
            RedirectStandardInput = true,
            StandardInputEncoding = new UTF8Encoding(false),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        var process = Process.Start(si)!;
        try
        {
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            process.StandardInput.Write(json);
            process.StandardInput.Close();
            return process;
        }
        catch
        {
            Stop(process);
            throw;
        }
    }

    public static void Stop(Process? process)
    {
        if (process == null)
            return;
        using (process)
        {
            if (!process.HasExited)
                process.Kill();
            process.WaitForExit(3000);
        }
    }

    public static void Check(string? json)
    {
        if (json == null)
            return;
        var proc = Start(json, true);
        try
        {
            if (!proc.WaitForExit(8000) || proc.ExitCode != 0)
                throw new Exception(
                    "Xray rejected the compatibility settings. Check the selected server."
                );
        }
        finally
        {
            Stop(proc);
        }
    }
}
