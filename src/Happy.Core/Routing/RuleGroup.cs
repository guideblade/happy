namespace Happy.Core;

// Membership is independent of rule priority and survives a route change.
public sealed class RuleGroup
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public List<string> Members { get; set; } = [];

    public static string Key(Rule rule) => rule.Type + ":" + rule.Match;
}
