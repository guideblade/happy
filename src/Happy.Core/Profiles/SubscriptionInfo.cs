using System.Globalization;
using System.Net.Http.Headers;

namespace Happy.Core;

// Optional presentation fields from the subscription response. Never import
// provider instructions, routing settings or automatically fetched resources.
public sealed record SubscriptionInfo
{
    public string? Title { get; init; }
    public string? Notice { get; init; }
    public long? UsedBytes { get; init; }
    public long? TotalBytes { get; init; }
    public DateTimeOffset? Expires { get; init; }
    public int? IntervalHours { get; init; }
    public Uri? Support { get; init; }
    public Uri? Website { get; init; }

    internal static bool IsWebLink(Uri uri) =>
        uri.IsAbsoluteUri
        && uri.Scheme == Uri.UriSchemeHttps
        && !uri.IsLoopback
        && uri.UserInfo.Length == 0
        && uri.IsWellFormedOriginalString();

    internal static bool TextHeader(string key) =>
        key.Equals("profile-title", StringComparison.OrdinalIgnoreCase)
        || key.Equals("announce", StringComparison.OrdinalIgnoreCase)
        || key.Equals("sub-info-text", StringComparison.OrdinalIgnoreCase);

    internal sealed class Reader(HttpResponseHeaders? headers)
    {
        readonly Dictionary<string, string> comments = new(StringComparer.OrdinalIgnoreCase);

        public string ReadPreamble(string data)
        {
            var remaining = data.AsSpan();
            while (remaining.StartsWith("#"))
            {
                int end = remaining.IndexOf('\n');
                if (end < 0)
                    return "";
                ReadComment(remaining[..end]);
                remaining = remaining[(end + 1)..].TrimStart();
            }
            return remaining.Length == data.Length ? data : remaining.ToString();
        }

        public void ReadComment(ReadOnlySpan<char> line)
        {
            if (line.Length > 2100)
                return;
            int colon = line.IndexOf(':');
            if (colon is < 2 or > 32)
                return;
            string key = line[1..colon].Trim().ToString().ToLowerInvariant();
            if (
                TextHeader(key)
                || key
                    is "subscription-userinfo"
                        or "profile-update-interval"
                        or "support-url"
                        or "profile-web-page-url"
            )
                comments.TryAdd(key, line[(colon + 1)..].Trim().ToString());
        }

        string? Field(string key)
        {
            string? raw =
                headers != null && headers.TryGetValues(key, out var values)
                    ? values.FirstOrDefault()?.Trim()
                    : comments.GetValueOrDefault(key);
            return raw is { Length: > 0 and <= 2048 } && raw != "0" ? raw : null;
        }

        string? Text(string key, int maxLength)
        {
            var value = Field(key);
            if (value == null)
                return null;
            if (value.StartsWith("base64:", StringComparison.OrdinalIgnoreCase))
            {
                string data = value[7..].Trim().Replace('-', '+').Replace('_', '/');
                try
                {
                    value = new UTF8Encoding(false, true).GetString(
                        Convert.FromBase64String(data.PadRight((data.Length + 3) / 4 * 4, '='))
                    );
                }
                catch (Exception ex) when (ex is FormatException or DecoderFallbackException)
                {
                    return null;
                }
            }
            var result = new StringBuilder();
            int lines = 1;
            foreach (var rune in value.ReplaceLineEndings("\n").EnumerateRunes())
            {
                if (rune.Value == '\n' && key != "profile-title" && lines++ < 6)
                    result.Append('\n');
                else if (Rune.IsWhiteSpace(rune))
                    result.Append(' ');
                else if (
                    !Rune.IsControl(rune)
                    && rune.Value
                        is not (
                            >= 0x202a
                            and <= 0x202e
                            or >= 0x2066
                            and <= 0x2069
                            or 0x200e
                            or 0x200f
                            or 0x061c
                        )
                )
                    result.Append(rune.ToString());
                if (--maxLength == 0)
                    break;
            }
            string text = result.ToString().Trim();
            return text.Length == 0 ? null : text;
        }

        Uri? Link(string key) =>
            Uri.TryCreate(Field(key), UriKind.Absolute, out var uri) && IsWebLink(uri) ? uri : null;

        public SubscriptionInfo? Build()
        {
            long? upload = null,
                download = null,
                total = null;
            DateTimeOffset? expires = null;
            foreach (var part in Field("subscription-userinfo")?.Split(';') ?? [])
            {
                int eq = part.IndexOf('=');
                if (
                    eq < 1
                    || !long.TryParse(
                        part.AsSpan(eq + 1).Trim(),
                        NumberStyles.None,
                        CultureInfo.InvariantCulture,
                        out long n
                    )
                )
                    continue;
                switch (part[..eq].Trim().ToLowerInvariant())
                {
                    case "upload":
                        upload = n;
                        break;
                    case "download":
                        download = n;
                        break;
                    case "total":
                        total = n;
                        break;
                    case "expire" when n > 0 && n <= DateTimeOffset.MaxValue.ToUnixTimeSeconds():
                        expires = DateTimeOffset.FromUnixTimeSeconds(n);
                        break;
                }
            }

            var info = new SubscriptionInfo
            {
                Title = Text("profile-title", 80),
                Notice = Text("announce", 200) ?? Text("sub-info-text", 200),
                UsedBytes =
                    (upload.HasValue || download.HasValue)
                    && (upload ?? 0) <= long.MaxValue - (download ?? 0)
                        ? (upload ?? 0) + (download ?? 0)
                        : null,
                TotalBytes = total,
                Expires = expires,
                IntervalHours =
                    int.TryParse(
                        Field("profile-update-interval"),
                        NumberStyles.None,
                        CultureInfo.InvariantCulture,
                        out var hours
                    )
                    && hours > 0
                        ? hours
                        : null,
                Support = Link("support-url"),
                Website = Link("profile-web-page-url"),
            };
            return info == new SubscriptionInfo() ? null : info;
        }
    }
}
