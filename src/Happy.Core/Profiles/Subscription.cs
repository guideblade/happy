using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json.Serialization;

namespace Happy.Core;

public sealed class DeviceRequired(string host)
    : Exception("This provider requires device registration.")
{
    public string Host { get; } = host;
}

public sealed class ProviderNotice(string message, bool connectionFailed = false)
    : Exception(message)
{
    internal bool ConnectionFailed { get; } = connectionFailed;
}

internal static class DeviceRegistration
{
    // Generate one private seed per local installation. No hardware identifiers are read.
    static byte[] Seed()
    {
        string path = Path.Combine(PolicyStore.SharedHome, "installation.bin");
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException();
        var stored = ProtectedData.Unprotect(
            File.ReadAllBytes(path),
            null,
            DataProtectionScope.LocalMachine
        );
        if (stored.Length != 32)
            throw new CryptographicException();
        return stored;
    }

    internal static string Derive(byte[] seed, Uri uri)
    {
        if (uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length != 0 || uri.IsLoopback)
            throw new ArgumentException();
        var context = "RouteLock:device:v1:" + uri.IdnHost.ToLowerInvariant() + ":" + uri.Port;
        return Convert.ToHexString(HMACSHA256.HashData(seed, Encoding.UTF8.GetBytes(context)))[
            ..32
        ];
    }

    public static string For(Uri uri)
    {
        var seed = Seed();
        try
        {
            return Derive(seed, uri);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(seed);
        }
    }

    public static void Check(HttpResponseMessage msg, Uri uri, bool sent)
    {
        bool Flag(string key) =>
            msg.Headers.TryGetValues(key, out var values)
            && values.Any(v =>
                v.Trim().Equals("true", StringComparison.OrdinalIgnoreCase) || v.Trim() == "1"
            );
        if (Flag("x-hwid-not-supported"))
        {
            if (!sent)
                throw new DeviceRequired(uri.IdnHost);
            throw new ProviderNotice(
                "The provider did not accept the device ID. No profile was changed."
            );
        }
        if (Flag("x-hwid-max-devices-reached") || Flag("x-hwid-limit"))
            throw new ProviderNotice(
                "The provider reports a full device limit. Check your devices with the provider before retrying. No device was removed."
            );
    }
}

public class Node
{
    public string Name { get; set; } = "";
    public string Data { get; set; } = "";

    public string Identity()
    {
        var x = Profile.Parse(Data, Guid.Empty.ToString("N"));
        return x["server"]?.ToString()
            + "/"
            + x["server_port"]?.ToString()
            + "/"
            + x["uuid"]?.ToString();
    }
}

public class Subscription
{
    public string Source { get; set; } = "";

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Registered { get; set; }

    // Zero keeps refresh manual. -1 follows the provider's suggested interval.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int RefreshHours { get; set; }

    [JsonIgnore]
    internal int ProviderInterval => Math.Clamp(Details?.IntervalHours ?? 24, 1, 168);

    [JsonIgnore]
    internal int Interval =>
        RefreshHours switch
        {
            -1 => ProviderInterval,
            >= 1 and <= 168 => RefreshHours,
            _ => 0,
        };

    internal bool Due(DateTime now) =>
        Interval > 0 && now - (LastChecked ?? Updated) >= TimeSpan.FromHours(Interval);

    internal Subscription Refreshed(Subscription previous)
    {
        var copy = (Subscription)MemberwiseClone();
        copy.PreserveUnchangedList(previous);
        return copy;
    }

    // The router approves a fixed set of ping destinations. Preserve the exact
    // original projection for installed revisions, including the old timestamp.
    // Only one baseline is retained, regardless of how often the feed changes.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Subscription? RoutingBaseline { get; set; }

    internal Subscription RefreshCatalog(Subscription previous, string payload)
    {
        var copy = Refreshed(previous);
        var baseline = previous.ForRevision();
        if (
            previous.RoutingBaseline != null
            || copy.Updated != previous.Updated
            || !SameList(previous)
            || Registered != previous.Registered
            || Skipped != previous.Skipped
            || !Omitted.SequenceEqual(previous.Omitted)
            || Source != previous.Source
        )
            copy.RoutingBaseline = baseline;

        // A provider can change the label, URL encoding or JSON formatting
        // without changing the actual outbound. Keep the saved wire payload.
        if (Selected(payload) == null)
        {
            var name = previous.Selected(payload)?.Name ?? baseline.Selected(payload)?.Name;
            var candidate = Match(payload, name);
            if (candidate != null && SameConnection(payload, candidate.Data))
                copy.Nodes = Nodes
                    .Select(node =>
                        node == candidate ? new Node { Name = node.Name, Data = payload } : node
                    )
                    .ToList();
        }
        return copy;
    }

    static bool SameConnection(string left, string right)
    {
        string key = Guid.Empty.ToString("N");
        return JsonNode.DeepEquals(Profile.Parse(left, key), Profile.Parse(right, key))
            && JsonNode.DeepEquals(Xray.Setting(left), Xray.Setting(right));
    }

    internal Subscription ForSelection()
    {
        var selected = (Subscription)MemberwiseClone();
        selected.RoutingBaseline = null;
        return selected;
    }

    internal Subscription WithSchedule(int hours)
    {
        var copy = (Subscription)MemberwiseClone();
        copy.RefreshHours = hours;
        return copy;
    }

    internal Subscription WithBaseline(Subscription approved)
    {
        var copy = WithSchedule(approved.RefreshHours);
        copy.Source = approved.Source;
        copy.Registered = approved.Registered;
        copy.RoutingBaseline = approved.ForRevision();
        return copy;
    }

    bool SameList(Subscription other) =>
        Nodes
            .Select(n => (n.Data, n.Name))
            .SequenceEqual(other.Nodes.Select(n => (n.Data, n.Name)));

    public List<Node> Nodes { get; set; } = [];
    public int Skipped { get; set; }
    public Dictionary<string, int> Omitted { get; set; } = [];
    public DateTime Updated { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SubscriptionInfo? Details { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? LastChecked { get; set; }

    // The original timestamp participates in existing router revisions. Keep it
    // when a refresh only changes the provider's notes or traffic counters.
    internal void PreserveUnchangedList(Subscription previous)
    {
        RefreshHours = previous.RefreshHours;
        if (SameList(previous))
        {
            LastChecked = Updated;
            Updated = previous.Updated;
        }
    }

    internal Subscription ForRevision()
    {
        var copy = (RoutingBaseline ?? this).ForSelection();
        copy.RefreshHours = 0;
        copy.Details = null;
        copy.LastChecked = null;
        return copy;
    }

    public static Task<Subscription> Fetch(
        string url,
        bool registered = false,
        CancellationToken cancellation = default,
        Func<bool>? routeReady = null
    ) => Fetch(url, registered, cancellation, null, routeReady);

    internal static Task<Subscription> FetchVia(
        string url,
        bool registered,
        string key,
        string payload,
        PingGateway gateway,
        CancellationToken cancellation,
        Func<bool>? routeReady = null
    )
    {
        ArgumentNullException.ThrowIfNull(gateway);
        return Fetch(url, registered, cancellation, (key, payload, gateway), routeReady);
    }

    static async Task<Subscription> Fetch(
        string url,
        bool registered,
        CancellationToken cancellation,
        (string Key, string Payload, PingGateway Gateway)? via,
        Func<bool>? routeReady
    )
    {
        var input = url.Trim();
        if (input.StartsWith("happ://add/", StringComparison.OrdinalIgnoreCase))
            input = Uri.UnescapeDataString(input[11..]);
        if (
            !Uri.TryCreate(input, UriKind.Absolute, out var uri)
            || uri.Scheme != "https"
            || !string.IsNullOrEmpty(uri.UserInfo)
            || uri.IsLoopback
        )
            throw new Exception("Enter a provider HTTPS subscription URL.");
        try
        {
            cancellation.ThrowIfCancellationRequested();
            if (routeReady != null && !routeReady())
                throw new ProviderNotice("Routing changed. Try refreshing again.");
            // One deadline covers starting the alternate route, redirects,
            // any retry and reading the entire HTTPS response.
            using var deadline = via.HasValue
                ? CancellationTokenSource.CreateLinkedTokenSource(cancellation)
                : null;
            deadline?.CancelAfter(TimeSpan.FromSeconds(20));
            var token = deadline?.Token ?? cancellation;
            using var tunnel = via.HasValue ? new VpnLatency(via.Value.Gateway) : null;
            var proxy = via is { } route
                ? await tunnel!
                    .StartSubscription(route.Key, route.Payload, uri.IdnHost, uri.Port, token)
                    .ConfigureAwait(false)
                : null;
            token.ThrowIfCancellationRequested();
            using var client = new HttpClient(
                new SocketsHttpHandler
                {
                    ResponseHeaderEncodingSelector = (name, _) =>
                        SubscriptionInfo.TextHeader(name) ? Encoding.UTF8 : null,
                    AllowAutoRedirect = false,
                    UseCookies = false,
                    UseProxy = via.HasValue,
                    Proxy = proxy,
                    AutomaticDecompression = DecompressionMethods.All,
                }
            )
            {
                Timeout = TimeSpan.FromSeconds(20),
                MaxResponseContentBufferSize = 8388608,
            };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Happy/0.11");
            if (registered)
                client.DefaultRequestHeaders.Add("x-hwid", DeviceRegistration.For(uri));
            var result = await Download(client, uri, registered, token, routeReady)
                .ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            result.Source = input;
            return result;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (via.HasValue)
                throw new OperationCanceledException(cancellation);
            throw;
        }
        catch (DeviceRequired)
        {
            throw;
        }
        catch (ProviderNotice)
        {
            throw;
        }
        catch (CryptographicException)
        {
            throw new Exception(
                "Windows could not open the saved installation key. No new ID was sent."
            );
        }
        catch (OperationCanceledException)
        {
            throw new ProviderNotice("The subscription request timed out.", true);
        }
        catch (HttpRequestException ex)
        {
            throw new ProviderNotice(RequestFailure(ex), ex.StatusCode == null);
        }
        catch (FormatException)
        {
            throw new ProviderNotice("No supported VLESS servers were found in this subscription.");
        }
        catch (InvalidDataException)
        {
            throw new Exception(
                "Subscription redirects to a different provider or URL. Use its final HTTPS address."
            );
        }
        catch
        {
            throw new Exception(
                "Could not load subscription. Check the URL, provider and connection."
            );
        }
    }

    // Never display the URL, host or request text from an HTTP exception.
    internal static string RequestFailure(HttpRequestException error) =>
        error.StatusCode is { } status
            ? "The subscription provider returned HTTP " + (int)status + "."
            : error.HttpRequestError switch
            {
                HttpRequestError.NameResolutionError =>
                    "Windows couldn’t resolve the subscription provider’s address.",
                HttpRequestError.SecureConnectionError =>
                    "Couldn’t establish a secure connection to the subscription provider.",
                HttpRequestError.ConnectionError =>
                    "Couldn’t reach the subscription provider through the current connection.",
                _ => "Could not load subscription. Check the URL, provider and connection.",
            };

    internal static async Task<Subscription> Download(
        HttpClient client,
        Uri uri,
        bool registered,
        CancellationToken cancellation = default,
        Func<bool>? routeReady = null
    )
    {
        bool retried = false;
        int redirects = 0;
        while (redirects < 4)
        {
            // Consent, redirects and retry delays can outlive the applied rule.
            if (routeReady != null && !routeReady())
                throw new ProviderNotice("Routing changed. Try refreshing again.");
            HttpResponseMessage response;
            try
            {
                response = await client.GetAsync(uri, cancellation);
            }
            catch (HttpRequestException ex)
                when (!retried
                    && ex.StatusCode == null
                    && ex.HttpRequestError
                        is HttpRequestError.NameResolutionError
                            or HttpRequestError.ConnectionError
                            or HttpRequestError.ResponseEnded
                )
            {
                // The tunnel or DNS may still be coming up. Retry once, using
                // the same client, URL and Windows routing policy.
                retried = true;
                await Task.Delay(TimeSpan.FromSeconds(2), cancellation);
                continue;
            }
            using var msg = response;
            if (
                (int)msg.StatusCode >= 300
                && (int)msg.StatusCode <= 399
                && msg.Headers.Location != null
            )
            {
                Uri target = new(uri, msg.Headers.Location);
                if (
                    target.Scheme != "https"
                    || !target.IdnHost.Equals(uri.IdnHost, StringComparison.OrdinalIgnoreCase)
                    || target.Port != uri.Port
                    || target.UserInfo.Length != 0
                )
                    throw new InvalidDataException();
                redirects++;
                uri = target;
                continue;
            }
            DeviceRegistration.Check(msg, uri, registered);
            if (msg.StatusCode == HttpStatusCode.ServiceUnavailable)
            {
                var after = msg.Headers.RetryAfter;
                var delay = after?.Delta
                    ?? (after?.Date - DateTimeOffset.UtcNow)
                    ?? TimeSpan.FromSeconds(2);
                // Retry a short outage once. Longer cooldowns end this refresh.
                if (retried || delay > TimeSpan.FromSeconds(5))
                    throw new ProviderNotice(
                        "Subscription temporarily unavailable (HTTP 503). Try again later."
                    );
                retried = true;
                if (delay > TimeSpan.Zero)
                    await Task.Delay(delay, cancellation);
                continue;
            }
            if (!msg.IsSuccessStatusCode)
                throw new HttpRequestException("status", null, msg.StatusCode);
            var result = Parse(await msg.Content.ReadAsStringAsync(cancellation), msg.Headers);
            result.Registered = registered;
            return result;
        }
        throw new InvalidDataException();
    }

    public static Subscription Parse(string raw) => Parse(raw, null);

    internal static Subscription Parse(string raw, HttpResponseHeaders? headers)
    {
        var info = new SubscriptionInfo.Reader(headers);
        // Older settings omit RefreshHours for manual subscriptions. Only
        // newly imported feeds should start following the provider schedule.
        var result = new Subscription { Updated = DateTime.UtcNow, RefreshHours = -1 };
        void Skip(string type)
        {
            result.Skipped++;
            result.Omitted[type] = result.Omitted.GetValueOrDefault(type) + 1;
        }
        string data = raw.Trim().TrimStart('\uFEFF');
        // Some providers put metadata outside the encoded server list.
        data = info.ReadPreamble(data);
        if (!data.StartsWith('[') && !data.StartsWith('{') && !data.Contains("://"))
        {
            var b = string.Concat(data.Where(c => !char.IsWhiteSpace(c)))
                .Replace('-', '+')
                .Replace('_', '/');
            data = Encoding
                .UTF8.GetString(Convert.FromBase64String(b.PadRight((b.Length + 3) / 4 * 4, '=')))
                .Trim()
                .TrimStart('\uFEFF');
            data = info.ReadPreamble(data);
        }
        void Add(string payload, string name)
        {
            try
            {
                Profile.Parse(payload, Guid.Empty.ToString("N"));
                var display = new string(
                    name.Where(c => !char.IsControl(c) && c is not ('\u202e' or '\u202d'))
                        .Take(120)
                        .ToArray()
                ).Trim();
                if (display.Length == 0 || display.Contains("://"))
                    display = "Server " + (result.Nodes.Count + 1);
                result.Nodes.Add(new() { Data = payload, Name = display });
            }
            catch
            {
                if (Uri.TryCreate(payload, UriKind.Absolute, out var link))
                {
                    var q = System.Web.HttpUtility.ParseQueryString(link.Query);
                    var t = q["type"] ?? "tcp";
                    var sec = q["security"] ?? "none";
                    Skip(
                        (
                            t
                                is "ws"
                                    or "grpc"
                                    or "xhttp"
                                    or "splithttp"
                                    or "tcp"
                                    or "raw"
                                    or "httpupgrade"
                                ? t
                                : "other"
                        )
                            + " / "
                            + (sec is "tls" or "reality" or "none" ? sec : "other")
                    );
                }
                else
                    Skip("VLESS variant");
            }
        }
        if (data.StartsWith('[') || data.StartsWith('{'))
        {
            var json = JsonNode.Parse(data)!;
            var array = json as JsonArray ?? new JsonArray(json);
            foreach (var x in array)
            {
                var ob = x?["outbounds"]?.AsArray()
                    .FirstOrDefault(o => o?["protocol"]?.ToString() == "vless")
                    ?? x;
                if (ob != null)
                    Add(
                        ob.ToJsonString(),
                        x?["remarks"]?.ToString() ?? x?["name"]?.ToString() ?? ""
                    );
            }
        }
        else
            foreach (
                string line in data.Split(
                    '\n',
                    StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
                )
            )
            {
                if (line.StartsWith('#'))
                {
                    info.ReadComment(line);
                    continue;
                }
                if (!line.StartsWith("vless://", StringComparison.OrdinalIgnoreCase))
                {
                    var scheme = line.Split(':')[0].ToLowerInvariant();
                    Skip(
                        scheme is "ss" or "trojan" or "hysteria2" or "vmess" or "hy2" or "tuic"
                            ? scheme
                            : "other"
                    );
                    continue;
                }
                int pos = line.IndexOf('#');
                Add(line, pos < 0 ? "" : Uri.UnescapeDataString(line[(pos + 1)..]));
            }
        if (result.Nodes.Count == 0)
            throw new FormatException();
        result.Details = info.Build();
        return result;
    }

    public Node? Selected(string payload) => Nodes.FirstOrDefault(x => x.Data == payload);

    public Node? Match(string payload, string? oldName = null)
    {
        var exact = Selected(payload);
        if (exact != null)
            return exact;
        var id = new Node { Data = payload }.Identity();
        var same = Nodes.Where(n => n.Identity() == id).ToList();
        if (same.Count == 1)
            return same[0];
        if (oldName == null)
            return null;
        // Ambiguous identities need an explicit choice, even if the labels match.
        var named = same.Where(n => n.Name == oldName).Take(2).ToList();
        return named.Count == 1 ? named[0] : null;
    }
}
