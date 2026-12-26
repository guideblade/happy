namespace Happy.Core;

// Only non-secret identities cross the elevation prompt. A new edit must never
// replace the policy that prompted the user, even if both plans route identically.
internal sealed record ApplyReview(
    string Token,
    string Target,
    string Active,
    string Launch,
    string Mode,
    string State
)
{
    internal static bool Required(string action) =>
        action is "apply" or "dns-update" or "rule-controls" or "trial" or "on" or "resume";

    internal static ApplyReview Capture(string token, string target, RouterHeartbeat status) =>
        new(token, target, status.Revision, status.Launch, status.Mode, status.State);

    internal string Encode() => string.Join(".", Token, Target, Active, Launch, Mode, State);

    internal static ApplyReview? Decode(string? wire)
    {
        if (
            wire is not { Length: <= 170 }
            || wire.Split('.')
                is not [var token, var target, var active, var launch, var mode, var state]
            || !RuleUpdate.Hex(token, 64)
            || !RuleUpdate.Hex(target, 16)
            || (launch != "" && !RuleUpdate.Hex(launch, 32))
        )
            return null;
        if (mode is "ON" or "TRIAL")
        {
            if (state is not ("READY" or "DIRECT") || !RuleUpdate.Hex(active, 16))
                return null;
        }
        else if (
            mode is not ("OFF" or "UNKNOWN" or "SEALED")
            || active != ""
            || launch != ""
            || state != ""
        )
            return null;
        return new(token, target, active, launch, mode, state);
    }

    internal bool Matches(string token, string target, RouterHeartbeat status) =>
        this == Capture(token, target, status);
}
