using System.Text.RegularExpressions;

namespace Happy.Core;

internal static class DomainSources
{
    internal const string Community =
        "https://github.com/v2fly/domain-list-community/releases/latest/download/dlc.dat";
    internal const string RoutingLinkPrefix = "happ://routing/add/";
    const int MaxBytes = GitHubDownload.MaxBytes;
    static readonly UTF8Encoding Utf8 = new(false, true);

    static string Tag(string s)
    {
        var tag = s.Trim().ToLowerInvariant();
        if (!Regex.IsMatch(tag, @"\A[a-z0-9][a-z0-9._-]{0,79}\z"))
            throw new Exception("Enter a valid GeoSite category name.");
        return tag;
    }

    internal static string[] Categories(string value) =>
        value
            .Split([',', ' ', ';', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries)
            .Select(Tag)
            .Distinct()
            .ToArray();

    internal static Uri CheckSource(string value)
    {
        if (
            value.Length > 2048
            || !Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || uri.Scheme != "https"
            || !uri.IsDefaultPort
            || uri.UserInfo != ""
            || uri.Fragment != ""
            || uri.Query != ""
            || !(
                uri.IdnHost == "raw.githubusercontent.com" && uri.Segments.Length >= 5
                || uri.IdnHost == "github.com"
                    && Regex.IsMatch(
                        uri.AbsolutePath,
                        @"^/[\w.-]+/[\w.-]+/releases/(?:latest/download|download/[^/]+)/[^/]+$"
                    )
            )
        )
            throw new Exception(
                "Use a public GitHub release file or raw.githubusercontent.com URL over HTTPS, without credentials or query parameters."
            );
        return uri;
    }

    static string? Entry(string value, bool exact = false)
    {
        string host = value.Trim();
        if (host.StartsWith("full:", StringComparison.OrdinalIgnoreCase))
        {
            exact = true;
            host = host[5..];
        }
        else if (host.StartsWith("domain:", StringComparison.OrdinalIgnoreCase))
            host = host[7..];
        if (exact && (host.StartsWith('.') || host.StartsWith("*.")))
            return null;
        if (host.StartsWith("+."))
            host = host[2..];
        try
        {
            host = Rule.Domain(host);
            // A feed must not add an entire TLD or an IP range as a side effect.
            if (!host.Contains('.'))
                return null;
            return (exact ? "=" : "") + host;
        }
        catch
        {
            return null;
        }
    }

    internal static DomainList ParseRoutingLink(string link)
    {
        link = link.Trim().Replace(@"happ\://", "happ://", StringComparison.OrdinalIgnoreCase);
        if (
            link.Length > 512 * 1024
            || !link.StartsWith(RoutingLinkPrefix, StringComparison.OrdinalIgnoreCase)
        )
            throw new Exception("Paste a valid routing link.");
        JsonObject json;
        try
        {
            string payload = Uri.UnescapeDataString(link[RoutingLinkPrefix.Length..])
                .Replace('-', '+')
                .Replace('_', '/');
            json = JsonNode
                .Parse(
                    Convert.FromBase64String(payload.PadRight((payload.Length + 3) / 4 * 4, '=')),
                    new JsonNodeOptions { PropertyNameCaseInsensitive = true },
                    new JsonDocumentOptions { MaxDepth = 12 }
                )!
                .AsObject();
        }
        catch
        {
            throw new Exception("This routing link could not be decoded.");
        }
        if (json["DirectSites"] is not JsonArray items || items.Count == 0)
            throw new Exception("This link has no DirectSites entries.");
        var tags = new HashSet<string>();
        var literals = new HashSet<string>();
        int skipped = 0;
        foreach (var item in items)
        {
            string text = item?.GetValue<string>()?.Trim() ?? "";
            if (text.StartsWith("geosite:", StringComparison.OrdinalIgnoreCase))
            {
                if (text.Contains('@') || text.Contains('!'))
                {
                    skipped++;
                    continue;
                }
                tags.Add(Tag(text[8..]));
            }
            else if (Entry(text) is string literal)
                literals.Add(literal);
            else
                skipped++;
        }
        string url =
            tags.Count > 0
                ? CheckSource(
                    json["GeositeUrl"]?.GetValue<string>()?.Trim() ?? Community
                ).AbsoluteUri
                : "";
        string title = json["Name"]?.GetValue<string>()?.Trim() ?? "";
        return new DomainList
        {
            Name =
                title.Length is > 0 and <= 60 && !title.Any(char.IsControl)
                    ? title
                    : "Imported domains",
            Via = "Direct",
            Source = url,
            Tags = tags.ToArray(),
            Literal = literals.ToArray(),
            Omitted = skipped,
        };
    }

    // Bounded reader for v2fly routercommon GeoSiteList, GeoSite and Domain.
    // Only RootDomain (2) and Full (3) have a direct equivalent in Happy.
    ref struct Fields(ReadOnlySpan<byte> bytes)
    {
        ReadOnlySpan<byte> rest = bytes;
        public ReadOnlySpan<byte> Data;
        public uint Number;

        uint Read()
        {
            uint n = 0;
            for (int i = 0; i < 5; i++)
            {
                if (rest.IsEmpty)
                    throw Invalid();
                byte b = rest[0];
                rest = rest[1..];
                if (i == 4 && b > 15)
                    throw Invalid();
                n |= (uint)(b & 127) << (7 * i);
                if (b < 128)
                    return n;
            }
            throw Invalid();
        }

        public bool Next(out uint tag)
        {
            tag = 0;
            if (rest.IsEmpty)
                return false;
            tag = Read();
            if (tag < 8)
                throw Invalid();
            Data = [];
            Number = 0;
            if ((tag & 7) == 0)
            {
                Number = Read();
                return true;
            }
            uint size = (tag & 7) switch
            {
                1 => 8u,
                2 => Read(),
                5 => 4u,
                _ => throw Invalid(),
            };
            if (size > rest.Length)
                throw Invalid();
            Data = rest[..(int)size];
            rest = rest[(int)size..];
            return true;
        }
    }

    static InvalidDataException Invalid() =>
        new("This download is not a valid GeoSite domain file.");

    static string? ReadDomain(ReadOnlySpan<byte> bytes)
    {
        var fields = new Fields(bytes);
        uint type = 0;
        string value = "";
        while (fields.Next(out uint tag))
        {
            if (tag == 8)
                type = fields.Number;
            if (tag == 18 && fields.Data.Length <= 1024)
                value = Utf8.GetString(fields.Data);
        }
        return
            type is 2 or 3
            && value.Length > 0
            && value.IndexOfAny([':', '*', '+']) < 0
            && !value.StartsWith('.')
            ? Entry(value, type == 3)
            : null;
    }

    static void ReadGeo(byte[] bytes, string[] tags, Action<string?> add)
    {
        var wanted = new HashSet<string>(tags, StringComparer.OrdinalIgnoreCase);
        if (wanted.Count is 0 or > 200)
            throw new Exception("Choose between 1 and 200 GeoSite categories.");
        var outer = new Fields(bytes);
        int entries = 0;
        while (outer.Next(out uint tag))
        {
            if (tag != 10)
                continue;
            var group = new Fields(outer.Data);
            string category = "";
            while (group.Next(out uint key))
                if (key == 10 && group.Data.Length <= 128)
                    category = Utf8.GetString(group.Data);
            if (!wanted.Remove(category))
                continue;
            group = new Fields(outer.Data);
            while (group.Next(out uint key))
            {
                if (key != 18)
                    continue;
                if (++entries > 150000)
                    throw new Exception("Too many list entries. Choose narrower categories.");
                add(ReadDomain(group.Data));
            }
        }
        if (wanted.Count > 0)
            throw new Exception(
                "Missing GeoSite categories in this file — "
                    + string.Join(", ", wanted.Take(8))
                    + ". Check the source and category names."
            );
    }

    // Only whole-domain filters have a safe routing equivalent. In particular,
    // never strip a cosmetic selector, path, modifier or exception into a block.
    static string? BlockEntry(string value)
    {
        if (value.Contains('*') || value.Contains('#') || value.StartsWith('.'))
            return null;
        if (value.StartsWith("||", StringComparison.Ordinal) && value.EndsWith('^'))
            value = value[2..^1];
        if (
            value.StartsWith("0.0.0.0 ")
            || value.StartsWith("127.0.0.1 ")
            || value.StartsWith("0.0.0.0\t")
            || value.StartsWith("127.0.0.1\t")
        )
            return Entry(value[(value.IndexOfAny([' ', '\t']) + 1)..].Trim(), true);
        return Entry(value);
    }

    internal static void Parse(DomainList list, byte[] bytes) => ParseParts(list, [bytes]);

    internal static void ParseParts(DomainList list, byte[][] parts)
    {
        if (parts.Sum(b => (long)b.Length) > MaxBytes)
            throw new Exception("Lists must be smaller than 16 MB.");
        int skipped = list.Omitted;
        var entries = new HashSet<string>(list.Literal, StringComparer.OrdinalIgnoreCase);
        void Add(string? s)
        {
            if (s == null)
            {
                skipped++;
                return;
            }
            entries.Add(s);
            if (entries.Count > 10000)
                throw new Exception("Over 10,000 distinct domains. Choose narrower categories.");
        }
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var bytes in parts)
        {
            hash.AppendData(bytes);
            if (list.Tags.Length > 0)
                ReadGeo(bytes, list.Tags, Add);
            else if (list.Source != "" || (list.IsBlocking && bytes.Length > 0))
            {
                bool supported = false;
                using var text = new StringReader(Utf8.GetString(bytes).TrimStart('\uFEFF'));
                while (text.ReadLine() is string line)
                {
                    string value = list.IsBlocking ? line.Trim() : line.Split('#', 2)[0].Trim();
                    if (value == "" || value[0] is '!' or '#')
                        continue;
                    var parsed =
                        value.Length > 1024 ? null
                        : list.IsBlocking ? BlockEntry(value)
                        : Entry(value);
                    supported |= parsed != null;
                    Add(parsed);
                }
                if (list.IsBlocking && !supported)
                    throw new Exception(
                        "A source returned no supported domains. The previous list is unchanged."
                    );
            }
        }
        if (entries.Count == 0)
            throw new Exception("No supported domains found. The previous list is unchanged.");
        list.Entries = entries.Order(StringComparer.Ordinal).ToArray();
        list.Skipped = skipped;
        list.Hash = Convert.ToHexString(hash.GetHashAndReset());
        list.Fetched = DateTime.UtcNow;
    }

    internal static async Task Fetch(DomainList list, CancellationToken cancel)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(50));
        var token = limit.Token;
        if (list.Source == "")
        {
            Parse(list, []);
            return;
        }
        var uri = CheckSource(list.Source);
        var pack = BlockPack.Find(list.Pack);
        if (pack is { Sources.Length: > 1 })
        {
            var parts = await Task.WhenAll(
                    pack.Sources.Select(url => GitHubDownload.Get(CheckSource(url), token))
                )
                .ConfigureAwait(false);
            await Task.Run(() => ParseParts(list, parts), token).ConfigureAwait(false);
            return;
        }
        byte[] bytes = await GitHubDownload.Get(uri, token).ConfigureAwait(false);
        if (uri.AbsoluteUri == Community)
        {
            var data = await GitHubDownload
                .Get(new Uri(Community + ".sha256sum"), token)
                .ConfigureAwait(false);
            string hash = Utf8.GetString(data).Trim().Split([' ', '\t', '\n', '\r'], 2)[0];
            if (
                !Convert
                    .ToHexString(SHA256.HashData(bytes))
                    .Equals(hash, StringComparison.OrdinalIgnoreCase)
            )
                throw new Exception(
                    "The V2Fly checksum did not match. Try again after the release finishes updating."
                );
        }
        await Task.Run(() => Parse(list, bytes), token).ConfigureAwait(false);
    }
}
