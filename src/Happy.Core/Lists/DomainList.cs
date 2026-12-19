namespace Happy.Core;

public sealed class DomainList
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Via { get; set; } = "Block";
    public string Pack { get; set; } = "";

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsBlocking => Pack != "";
    public bool Enabled { get; set; } = true;
    public bool Daily { get; set; } = true;
    public bool TrustUpdates { get; set; }
    public string Source { get; set; } = "";
    public string[] Tags { get; set; } = [];
    public string[] Literal { get; set; } = [];
    public string[] Entries { get; set; } = [];
    public DateTime Fetched { get; set; }
    public int Skipped { get; set; }
    public int Omitted { get; set; }
    public string Hash { get; set; } = "";

    public static Rule Match(string value, string via)
    {
        var exact = value.StartsWith("=", StringComparison.Ordinal);
        return new Rule(exact ? "Exact host" : "Domain", exact ? value[1..] : value, via);
    }

    public static string Display(string value) =>
        value.StartsWith('=') ? value[1..] + "   ·   Exact" : value;

    public IEnumerable<Rule> Rules() => Entries.Select(e => Match(e, Via));
}
