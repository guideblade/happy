using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace Happy.Core;

public record Rule(
    string Type,
    string Match,
    string Via,
    [property: System.Text.Json.Serialization.JsonIgnore(
        Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    )]
        string? UserSid = null
)
{
    // Keep existing global membership keys and policy revisions stable.
    internal string Key() => (UserSid == null ? "" : UserSid + "/") + Type + ":" + Match;

    internal static bool ValidAccount(string sid)
    {
        var parts = sid.Split('-');
        return parts.Length == 8
            && parts[0] == "S"
            && parts[1] == "1"
            && (parts[2], parts[3]) is ("5", "21") or ("12", "1")
            && parts
                .Skip(4)
                .All(p =>
                    uint.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
                    && value.ToString(CultureInfo.InvariantCulture) == p
                );
    }

    public static string Domain(string name)
    {
        string n = name.Trim().TrimEnd('.').ToLowerInvariant();
        if (n.StartsWith("*."))
            n = n[2..];
        else if (n.StartsWith('.'))
            n = n[1..];
        try
        {
            n = new IdnMapping { UseStd3AsciiRules = true }.GetAscii(n);
        }
        catch
        {
            throw new Exception("Enter a domain such as example.org, without a URL, port or path.");
        }
        if (
            n.Length > 253
            || n.Split('.').Any(x => x.Length is 0 or > 63)
            || IPAddress.TryParse(n, out _)
            || !Regex.IsMatch(n, @"^[a-z0-9.-]+$")
        )
            throw new Exception("Invalid domain.");
        return n;
    }

    public static string Host(string v)
    {
        v = v.Trim().Trim('[', ']');
        if (IPAddress.TryParse(v, out var addr))
            return addr.ToString();
        return Domain(v);
    }

    public static System.Net.IPNetwork Net(string v)
    {
        if (IPAddress.TryParse(v, out var ip))
            return new(ip, ip.AddressFamily == AddressFamily.InterNetwork ? 32 : 128);
        if (
            !System.Net.IPNetwork.TryParse(v, out var net)
            || !IPAddress.Parse(v.Split('/')[0]).Equals(net.BaseAddress)
        )
            throw new Exception(
                "Enter an IP address or a network such as 10.1.0.0/16. Check the network boundary."
            );
        return net;
    }

    public Rule Clean()
    {
        if (UserSid != null && (UserSid.Length > 68 || !ValidAccount(UserSid)))
            throw new Exception("Choose a Windows account.");
        string v = Match.Trim();
        if (Via is not ("Direct" or "Block") && !Guid.TryParseExact(Via, "N", out _))
            throw new Exception("Choose a route.");
        switch (Type)
        {
            case "Domain":
                v = Domain(v);
                break;
            case "Exact host":
                if (v.StartsWith('.') || v.StartsWith("*."))
                    throw new Exception("Enter a single host without a leading dot or wildcard.");
                v = Domain(v);
                break;
            case "IP / CIDR":
                v = Net(v).ToString();
                break;
            case "App":
                if (
                    !v.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                    || v.IndexOfAny(['*', '?', '"', '\r', '\n']) >= 0
                )
                    throw new Exception("Choose an .exe file.");
                if (Path.IsPathFullyQualified(v) && !v.StartsWith(@"\\", StringComparison.Ordinal))
                    v = Path.GetFullPath(v);
                else if (v != Path.GetFileName(v) || Via == "Direct")
                    throw new Exception(
                        "Choose the full local executable path for a direct exception."
                    );
                break;
            default:
                throw new Exception("Unknown rule type.");
        }
        return Match == v ? this : this with { Match = v };
    }

    // Rank is serialized by existing policies. Keep it stable. Destination
    // rules still precede applications, with account overrides in each tier.
    internal int Priority =>
        Rank
        + (
            UserSid == null ? 0
            : Type == "App" ? 10
            : 4000
        );

    public int Rank =>
        Type switch
        {
            "IP / CIDR" => 3000 + Net(Match).PrefixLength,
            "Exact host" => 2500,
            "Domain" => 2000 + Match.Split('.').Length,
            _ => Path.IsPathFullyQualified(Match) ? 101 : 100,
        };

    public bool Fits(string app, string host, string? userSid = null)
    {
        if (UserSid != null && UserSid != userSid)
            return false;
        if (Type == "App")
            return Match.Equals(
                Path.IsPathFullyQualified(Match) ? app : Path.GetFileName(app),
                StringComparison.OrdinalIgnoreCase
            );
        if (host.Length == 0)
            return false;
        if (IPAddress.TryParse(host, out var addr))
            return Type == "IP / CIDR" && Net(Match).Contains(addr);
        if (Type == "Exact host")
            return host == Match;
        return Type == "Domain"
            && (host == Match || host.EndsWith("." + Match, StringComparison.Ordinal));
    }
}
