using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Happy.Core;

static partial class Engine
{
    public static Process Run(string json, bool check)
    {
        string core = Path.Combine(Here, CoreName);
        Verify(core, Hash);
        var start = new ProcessStartInfo(
            core,
            (check ? "check" : "run") + " --disable-color -c stdin"
        )
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Here,
            RedirectStandardInput = true,
            StandardInputEncoding = new UTF8Encoding(false),
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        var proc = Process.Start(start)!;
        try
        {
            proc.StandardInput.Write(json);
            proc.StandardInput.Close();
            return proc;
        }
        catch
        {
            if (!proc.HasExited)
                proc.Kill();
            proc.Dispose();
            throw;
        }
    }

    public static void Check(Bundle pair)
    {
        Check(pair.Router);
        Xray.Check(pair.Compatibility);
    }

    public static void Check(string json, bool dummy = false)
    {
        using var proc = Run(json, true);
        var err = proc.StandardError.ReadToEndAsync();
        proc.BeginOutputReadLine();
        if (!proc.WaitForExit(7000))
        {
            proc.Kill();
            throw new Exception("Engine validation timed out.");
        }
        if (proc.ExitCode != 0)
            throw new Exception(
                dummy
                    ? err.Result
                    : "The engine rejected this configuration. Check profile settings and rule formats."
            );
    }

    public static (JsonObject inbound, Uri proxy, NetworkCredential auth) Local()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var pw = Guid.NewGuid().ToString("N");
        var auth = new NetworkCredential("check", pw);
        return (
            new JsonObject
            {
                ["type"] = "mixed",
                ["tag"] = "local",
                ["listen"] = "127.0.0.1",
                ["listen_port"] = port,
                ["users"] = new JsonArray(
                    new JsonObject { ["username"] = "check", ["password"] = pw }
                ),
            },
            new Uri($"socks5://127.0.0.1:{port}"),
            auth
        );
    }

    public static Task Probe(Policy p, string key) =>
        ProbeWebsite(p, key, null, null, CancellationToken.None);

    internal static async Task<HttpStatusCode> ProbeWebsite(
        Policy p,
        string key,
        Uri? site,
        PingGateway? via,
        CancellationToken token
    )
    {
        token.ThrowIfCancellationRequested();
        if (
            site != null
            && (
                site.Scheme != "https"
                || site.UserInfo != ""
                || site.IsLoopback
                || site.Port != 443
                || site.PathAndQuery != "/"
                || site.Fragment != ""
            )
        )
            throw new ArgumentException(nameof(site));
        if (!p.Profiles.ContainsKey(key))
            throw new Exception("Choose a profile first.");
        var local = Local();
        var plan = Plan(p, false, local.inbound, key, probeVia: via);
        var helper = plan.Compatibility == null ? null : Xray.Start(plan.Compatibility, false);
        try
        {
            using var proc = Run(plan.Router, false);
            string problem = "";
            proc.ErrorDataReceived += (_, e) =>
            {
                if (e.Data == null)
                    return;
                foreach (
                    string cause in new[]
                    {
                        "timeout",
                        "rejected",
                        "refused",
                        "unauthorized",
                        "reset by peer",
                        "dns",
                        "EOF",
                        "not found",
                        "resolve",
                        "unreachable",
                        "invalid",
                        "permission",
                        "address already in use",
                        "failed to start",
                        "handshake",
                        "tls",
                        "reality",
                        "certificate",
                        "unsupported",
                        "closed",
                        "deprecated",
                        "not allowed",
                        "failed to initialize",
                    }
                )
                {
                    if (e.Data.Contains(cause, StringComparison.OrdinalIgnoreCase))
                    {
                        problem += cause + " ";
                        break;
                    }
                }
            };
            proc.BeginErrorReadLine();
            proc.BeginOutputReadLine();
            try
            {
                for (int i = 0; i < 60; i++)
                {
                    if (proc.HasExited || helper?.HasExited == true)
                        throw new Exception("Engine failed to start.");
                    try
                    {
                        using var client = new TcpClient();
                        await client.ConnectAsync(IPAddress.Loopback, local.proxy.Port, token);
                        break;
                    }
                    catch (SocketException) when (i < 59)
                    {
                        await Task.Delay(80, token);
                    }
                }
                using HttpClient c = new(
                    new HttpClientHandler
                    {
                        Proxy = new WebProxy(local.proxy) { Credentials = local.auth },
                        UseProxy = true,
                        AllowAutoRedirect = false,
                        UseCookies = false,
                    }
                )
                {
                    Timeout = TimeSpan.FromSeconds(15),
                };
                using var response = await c.GetAsync(
                    site ?? VpnLatency.Site,
                    HttpCompletionOption.ResponseHeadersRead,
                    token
                );
                if (site != null)
                    return response.StatusCode;
                if (response.StatusCode != HttpStatusCode.NoContent)
                {
                    problem += "HTTP " + (int)response.StatusCode;
                    throw new Exception();
                }
                return response.StatusCode;
            }
            catch (Exception e) when (site == null)
            {
                await Task.Delay(150);
                string kind = e.GetType().Name + " / " + e.GetBaseException().GetType().Name;
                if (e is HttpRequestException error)
                    kind += " " + error.HttpRequestError;
                if (proc.HasExited)
                    kind += " engine exit " + proc.ExitCode;
                throw new Exception(
                    "HTTPS check failed ("
                        + kind
                        + " "
                        + problem.Trim()
                        + "). Private-only networks may block this test."
                );
            }
            finally
            {
                if (!proc.HasExited)
                    proc.Kill();
                proc.WaitForExit(3000);
            }
        }
        finally
        {
            Xray.Stop(helper);
        }
    }

    // Windows exposes Wintun adapters as IANA ifType 53 (propVirtual).
    // A virtual adapter without a gateway can be a private, split-route network.
    internal static bool IsOtherTunnel(NetworkInterfaceType type, string name, bool hasGateway) =>
        type is NetworkInterfaceType.Tunnel or (NetworkInterfaceType)53
        && !name.Equals(TunnelName, StringComparison.OrdinalIgnoreCase)
        && hasGateway;

    public static bool OtherTunnelActive() =>
        NetworkInterface
            .GetAllNetworkInterfaces()
            .Any(n =>
                n.OperationalStatus == OperationalStatus.Up
                && IsOtherTunnel(
                    n.NetworkInterfaceType,
                    n.Name,
                    n.GetIPProperties().GatewayAddresses.Count > 0
                )
            );
}
