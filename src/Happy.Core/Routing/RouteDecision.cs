namespace Happy.Core;

/// <summary>The saved route with the winning match and its optional list attribution.</summary>
internal sealed record RouteDecision(string Via, Rule? Match = null, string? Source = null);

public partial class Policy
{
    public string Lookup(string app, string dest) => Resolve(app, dest).Via;

    internal RouteDecision Resolve(string application, string destination)
    {
        var host = string.IsNullOrWhiteSpace(destination) ? "" : Rule.Host(destination);
        var app = application.Trim();
        var candidates = EffectiveRules(out var contributions);
        var match = InPriorityOrder(candidates).FirstOrDefault(rule => rule.Fits(app, host));

        if (match is null)
            return new RouteDecision(DefaultRoute);

        var source = Lists.FirstOrDefault(list => contributions[list.Id].Contains(match));
        return new RouteDecision(match.Via, match, source?.Name);
    }

    private static IEnumerable<Rule> InPriorityOrder(IEnumerable<Rule> candidates) =>
        candidates.Select(rule => rule.Clean()).OrderByDescending(rule => rule.Rank);

    public IEnumerable<Rule> Ordered => InPriorityOrder(EffectiveRules());
}
