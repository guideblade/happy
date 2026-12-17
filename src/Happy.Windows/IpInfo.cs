using System.Globalization;
using System.Net.Http;
using System.Net.Sockets;

namespace Happy.Platform;

internal sealed record IpInfo(
    string Address,
    bool IsV6,
    string Location,
    string Coordinates,
    string Timezone,
    string Asn,
    string Provider,
    string Organization
)
{
    // The endpoint infers the source address. Never append local adapter, profile or user data.
    internal const string Endpoint =
        "https://ipwho.is/?fields=success,ip,country,region,city,postal,latitude,longitude,timezone.id,connection.asn,connection.isp,connection.org";

    internal static async Task<IpInfo> LookupAsync(
        CancellationToken token,
        HttpMessageHandler? handler = null
    )
    {
        // Fresh connection on each explicit check, respecting Windows network settings.
        using var client = new HttpClient(
            handler ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }
        )
        {
            Timeout = TimeSpan.FromSeconds(10),
            MaxResponseContentBufferSize = 32768,
        };
        using var response = await client.GetAsync(Endpoint, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return Parse(json);
    }

    internal static IpInfo Parse(string json)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 12 });
        JsonElement Field(JsonElement parent, string key) =>
            parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(key, out var value)
                ? value
                : default;
        string Text(JsonElement parent, string key)
        {
            var item = Field(parent, key);
            if (item.ValueKind != JsonValueKind.String)
                return "";
            var value = item.GetString()!.Trim();
            if (
                value.Length > 160
                || value.Any(c =>
                    char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format
                )
            )
                return "";
            return value;
        }
        var root = doc.RootElement;
        string address = Text(root, "ip");
        if (
            Field(root, "success").ValueKind != JsonValueKind.True
            || address.Contains('%')
            || !IPAddress.TryParse(address, out var ip)
            || IPAddress.IsLoopback(ip)
            || ip.Equals(IPAddress.Any)
            || ip.Equals(IPAddress.IPv6Any)
            || (ip.AddressFamily == AddressFamily.InterNetwork && ip.ToString() != address)
        )
            throw new InvalidDataException("No public address returned.");

        string postal = Text(root, "postal");
        var postalValue = Field(root, "postal");
        if (postalValue.ValueKind == JsonValueKind.Number && postalValue.TryGetUInt32(out var code))
            postal = code.ToString(CultureInfo.InvariantCulture);
        string[] location =
        [
            Text(root, "country"),
            Text(root, "region"),
            Text(root, "city"),
            postal.Length > 0 ? "ZIP: " + postal : "",
        ];
        string coordinates = "";
        var lat = Field(root, "latitude");
        var lon = Field(root, "longitude");
        if (
            lat.ValueKind == JsonValueKind.Number
            && lon.ValueKind == JsonValueKind.Number
            && lat.TryGetDouble(out var y)
            && lon.TryGetDouble(out var x)
            && Math.Abs(y) <= 90
            && Math.Abs(x) <= 180
        )
            coordinates = FormattableString.Invariant($"{y:0.0###}, {x:0.0###}");
        var network = Field(root, "connection");
        var asn = Field(network, "asn");
        return new(
            ip.ToString(),
            ip.AddressFamily == AddressFamily.InterNetworkV6,
            string.Join(
                ", ",
                location.Where(v => v.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)
            ),
            coordinates,
            Text(Field(root, "timezone"), "id"),
            asn.ValueKind == JsonValueKind.Number && asn.TryGetUInt32(out var n) && n > 0
                ? "AS" + n.ToString(CultureInfo.InvariantCulture)
                : "",
            Text(network, "isp"),
            Text(network, "org")
        );
    }
}
