namespace Happy.Core;

/// <summary>The saved route with the winning match and its optional list attribution.</summary>
internal sealed record RouteDecision(string Via, Rule? Match = null, string? Source = null);

public partial class Policy
{
    public string Lookup(string app, string dest, string? userSid = null) =>
        Resolve(app, dest, userSid).Via;

    internal RouteDecision Resolve(
        string application,
        string destination,
        string? userSid = null
    ) => Compile().Routes.Resolve(application, destination, userSid);

    public IEnumerable<Rule> Ordered => RuleUpdate.Order(EffectiveRules().Select(r => r.Clean()));
}
