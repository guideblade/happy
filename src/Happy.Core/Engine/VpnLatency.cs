using System.Net.Http;
using System.Net.NetworkInformation;

namespace Happy.Core;

// Short-lived, unprivileged engine shared by one batch. A distinct authenticated
// SOCKS user picks a complete VPN configuration, even for a shared entry server.
internal sealed class VpnLatency : IDisposable
{
    internal static readonly Uri Site = new("https://www.gstatic.com/generate_204");
    readonly (JsonObject inbound, Uri proxy, NetworkCredential auth) local = Engine.Local();
    readonly JsonArray users = [],
        inputs = [],
        rules = [],
        outbounds = [];
    readonly PingGateway? gateway;
    readonly Xray compatibility;
    Process? router,
        helper;

    internal VpnLatency(PingGateway? gateway)
    {
        this.gateway = gateway;
        compatibility = new Xray(local.inbound, gateway?.Port);
        local.inbound["type"] = "socks";
        local.inbound["users"] = users;
        inputs.Add(local.inbound);
        if (gateway == null)
            outbounds.Add(
                new JsonObject
                {
                    ["type"] = "direct",
                    ["tag"] = "Direct",
                    ["domain_resolver"] = "bootstrap",
                }
            );
    }

    internal string Add(string key, string data, bool selected) =>
        Add(key, data, selected, Site.Host, Site.Port);

    string Add(string key, string data, bool selected, string host, int port)
    {
        var profile = Profile.Parse(data, key);
        if (profile["type"]!.ToString() != "vless")
            throw new ArgumentException(nameof(data));
        var options = Xray.Setting(data);
        string tag = Guid.NewGuid().ToString("N");
        string dialer = "Direct";
        JsonObject? via = null;
        if (gateway != null)
        {
            dialer = "dial-" + tag;
            via = new JsonObject { ["tag"] = dialer };
            string user = selected ? PingGateway.User(profile) : PingGateway.Alternative(profile);
            gateway.RouteThroughGateway(profile, via, user, options != null);
        }
        profile["tag"] = tag;
        var vpn =
            options == null
                ? profile
                : compatibility.Add(profile, options, inputs, rules, dialer, tcpOnly: true);
        if (via != null)
            outbounds.Add(via);
        outbounds.Add(vpn);
        users.Add(new JsonObject { ["username"] = tag, ["password"] = local.auth.Password });
        rules.Add(
            new JsonObject
            {
                ["inbound"] = "local",
                ["auth_user"] = tag,
                ["network"] = "tcp",
                [IPAddress.TryParse(host, out _) ? "ip_cidr" : "domain"] = host,
                ["port"] = port,
                ["action"] = "route",
                ["outbound"] = tag,
            }
        );
        return tag;
    }

    internal async Task Start(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        rules.Add(new JsonObject { ["action"] = "reject" });
        var route = new JsonObject { ["rules"] = rules };
        var config = new JsonObject
        {
            ["log"] = new JsonObject { ["disabled"] = true },
            ["inbounds"] = inputs,
            ["outbounds"] = outbounds,
            ["route"] = route,
        };
        if (gateway == null)
        {
            var servers = new JsonArray();
            Engine.AddBootstrapServers(servers);
            config["dns"] = new JsonObject { ["servers"] = servers, ["final"] = "bootstrap" };
            route["default_domain_resolver"] = "bootstrap";
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        if (compatibility.FirstListener is int port && compatibility.Config() is { } xray)
        {
            helper = Xray.Start(xray, false);
            await WaitForListener(helper, port, timeout.Token);
        }
        router = Engine.Run(config.ToJsonString(), false);
        router.BeginErrorReadLine();
        router.BeginOutputReadLine();
        await WaitForListener(router, local.proxy.Port, timeout.Token);
    }

    static async Task WaitForListener(Process process, int port, CancellationToken token)
    {
        while (!process.HasExited)
        {
            // Windows can take seconds to fail a connect attempted before bind.
            // Wait for the loopback listener without opening a partial handshake.
            token.ThrowIfCancellationRequested();
            if (
                IPGlobalProperties
                    .GetIPGlobalProperties()
                    .GetActiveTcpListeners()
                    .Any(ep => ep.Port == port && ep.Address.Equals(IPAddress.Loopback))
            )
                return;
            await Task.Delay(25, token);
        }
        throw new IOException("The VPN check could not start.");
    }

    WebProxy Proxy(string tag) =>
        new(local.proxy) { Credentials = new NetworkCredential(tag, local.auth.Password) };

    // Only the provider's origin reaches the temporary router. The gateway
    // accepts the applied profile identity and fixes its outer destination.
    internal async Task<WebProxy> StartSubscription(
        string key,
        string data,
        string host,
        int port,
        CancellationToken token
    )
    {
        token.ThrowIfCancellationRequested();
        if (gateway == null || users.Count != 0 || host.Length == 0 || port is < 1 or > 65535)
            throw new InvalidOperationException();
        string tag = Add(key, data, true, host, port);
        await Start(token).ConfigureAwait(false);
        return Proxy(tag);
    }

    internal async Task<TimeSpan?> Measure(string tag, CancellationToken token)
    {
        using var client = new HttpClient(
            new SocketsHttpHandler
            {
                Proxy = Proxy(tag),
                UseProxy = true,
                UseCookies = false,
                AllowAutoRedirect = false,
            }
        )
        {
            Timeout = TimeSpan.FromSeconds(10),
        };
        return await Request(client, token);
    }

    // New connection per measurement. Exclude process startup and time waiting
    // for a slot. A TCP accept, redirect or captive portal is never a result.
    internal static async Task<TimeSpan?> Request(HttpClient client, CancellationToken token)
    {
        long start = Stopwatch.GetTimestamp();
        using var response = await client.GetAsync(
            Site,
            HttpCompletionOption.ResponseHeadersRead,
            token
        );
        return response.StatusCode == HttpStatusCode.NoContent
            ? Stopwatch.GetElapsedTime(start)
            : null;
    }

    public void Dispose()
    {
        try
        {
            Xray.Stop(router);
        }
        finally
        {
            Xray.Stop(helper);
        }
    }
}
