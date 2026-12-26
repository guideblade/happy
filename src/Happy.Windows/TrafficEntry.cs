namespace Happy.Platform;

internal enum TrafficState
{
    Offline,
    Connecting,
    UpdateRequired,
    TrialUpdate,
    Unavailable,
    Live,
}

internal enum TrafficIssue
{
    None,
    Mismatch,
    Unidentified,
    DifferentPath,
    ParentRule,
    RouterIdentity,
    SettingsChanged,
    MissingIdentity,
}

internal sealed record TrafficIdentity(
    string Path,
    string Name,
    int? Pid,
    string? ParentPath,
    int? ParentPid,
    DateTimeOffset? Started = null,
    string? UserSid = null
);

internal sealed record TrafficEntry(
    DateTimeOffset Seen,
    TrafficIdentity App,
    string EnginePath,
    string Network,
    string Destination,
    string Via,
    bool Fallback,
    RouteDecision? Expected,
    TrafficIssue Issue,
    string? RelatedPath = null,
    string Revision = "",
    bool Paused = false,
    string? RecordedRouteName = null,
    string Launch = "",
    uint? RuleIndex = null,
    ulong Sequence = 0,
    ulong Missed = 0
)
{
    internal string Host =>
        Destination[..Destination.LastIndexOf(':')].Trim('[', ']').TrimEnd('.').ToLowerInvariant();

    internal bool Protected =>
        Destination.EndsWith(":853", StringComparison.Ordinal) || Engine.IsRetired(Host);

    // Re-evaluate the saved side after an edit. The original selection and
    // identity evidence remain attached to the connection that produced them.
    internal TrafficEntry Review(RouteSnapshot routes)
    {
        int port = int.Parse(Destination[(Destination.LastIndexOf(':') + 1)..]);
        var expected = routes.Compare(App.Path, Host, port, Paused, App.UserSid);
        var issue = TrafficIssue.None;
        string? related = null;
        if (Revision != routes.Revision)
            issue = TrafficIssue.SettingsChanged;
        else if (App.Path.Length == 0)
            issue = TrafficIssue.Unidentified;
        else if (EnginePath.Length == 0)
            issue = TrafficIssue.MissingIdentity;
        else if (!App.Path.Equals(EnginePath, StringComparison.OrdinalIgnoreCase))
            issue = TrafficIssue.RouterIdentity;
        else if (expected?.Via != Via)
            issue = TrafficIssue.Mismatch;
        else if (
            !Protected
            && expected.Match == null
            && routes.SimilarPath(App.Path, App.UserSid) is { } other
        )
        {
            issue = TrafficIssue.DifferentPath;
            related = other;
        }
        else if (
            !Protected
            && expected.Match == null
            && App.ParentPath is { } parent
            && routes.App(parent, App.UserSid) != null
        )
            issue = TrafficIssue.ParentRule;
        else if (Fallback && expected.Match != null)
            issue = TrafficIssue.Mismatch;
        return this with { Expected = expected, Issue = issue, RelatedPath = related };
    }
}
