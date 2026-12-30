using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Happy.Platform;

static class RuleClient
{
    internal const int FullApprovalRequired = 7208;

    internal static RuleUpdate Prepare(Policy p, string op, string previous) =>
        Prepare(p.Compile(), op, previous);

    internal static RuleUpdate Prepare(CompiledPolicy p, string op, string previous) =>
        new(
            op,
            Convert.ToHexString(RandomNumberGenerator.GetBytes(16)),
            p.Scope,
            previous,
            p.Revision,
            p.DefaultRoute,
            p.Effective.ToArray(),
            p.UserDefaults.Count == 0 ? null : new(p.UserDefaults)
        );

    internal static async Task<int> Send(RuleUpdate request, Func<string, int> command)
    {
        if (!request.TryEncode(out var payload))
            return FullApprovalRequired;
        var digest = Convert.ToHexString(SHA256.HashData(payload));
        var acl = new PipeSecurity();
        acl.SetAccessRuleProtection(true, false);
        acl.AddAccessRule(
            new PipeAccessRule(
                new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
                PipeAccessRights.FullControl,
                AccessControlType.Deny
            )
        );
        acl.AddAccessRule(
            new PipeAccessRule(
                new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                PipeAccessRights.FullControl,
                AccessControlType.Allow
            )
        );
        acl.AddAccessRule(
            new PipeAccessRule(
                WindowsIdentity.GetCurrent().User!,
                PipeAccessRights.FullControl,
                AccessControlType.Allow
            )
        );
        using var pipe = NamedPipeServerStreamAcl.Create(
            "RouteLock.rules." + digest,
            PipeDirection.Out,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance,
            4096,
            65536,
            acl
        );
        using var deadline = new CancellationTokenSource(12000);
        async Task Transfer()
        {
            await pipe.WaitForConnectionAsync(deadline.Token);
            await pipe.WriteAsync(BitConverter.GetBytes(payload.Length), deadline.Token);
            await pipe.WriteAsync(payload, deadline.Token);
        }
        var tx = Transfer();
        var start = Task.Run(() => command(digest));
        await Task.WhenAny(tx, start);
        if (start.IsCompleted)
            deadline.Cancel();
        try
        {
            await tx;
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        var result = await start;
        if (!tx.IsCompletedSuccessfully && result == 0)
            return RuleUpdate.Timeout;
        return result;
    }

    internal static async Task<bool> TryUpdate(
        Policy saved,
        string operation,
        ApplyReview? review = null,
        CompiledPolicy? prepared = null
    )
    {
        if (saved.HasDirectDefault || !Machine.RulesEnabled)
            return false;
        if (Machine.MissingScopedRouter(saved))
        {
            if (operation == "stage")
                return false; // The broker provisions a full reviewed plan on cold start.
            throw new Exception(Machine.ScopedUpdateMessage);
        }
        var plan = prepared ?? saved.Compile();
        if (review != null && Machine.Review(saved, plan.Revision) != review)
            throw new IOException(PolicyStore.ChangedMessage);
        if (
            await Task.Run(() =>
                PolicyStore.ReviewToken(PolicyStore.Load()) != PolicyStore.ReviewToken(saved)
            )
        )
            throw new Exception("Saved settings have changed. Reopen this window before applying.");
        var state = Machine.State();
        if (
            operation == "stage"
                ? state.Mode != "OFF"
                : state.Mode != "ON" || state.State is not ("DIRECT" or "READY")
        )
            throw new Exception("Wait for a stable router state before applying rules.");
        if (
            review != null
            && (state.Mode, state.State, state.Rev) != (review.Mode, review.State, review.Active)
        )
            throw new IOException(PolicyStore.ChangedMessage);
        if (operation == "apply" && state.Rev == plan.Revision)
            return true;
        review ??= Machine.Review(saved, plan.Revision);
        int result = await Machine.SendRequest(new("rules-" + operation, review.Encode()));
        if (result is RuleUpdate.ScopeChanged or FullApprovalRequired)
            return false;
        if (result != 0)
            throw new Exception(
                result switch
                {
                    5 => "This account does not have permission to control Happy.",
                    7210 => "The router update was interrupted. Use Repair before trying again.",
                    RuleUpdate.Stale or Machine.ReviewChanged =>
                        "The active configuration changed. Review the current settings and try again.",
                    RuleUpdate.Invalid =>
                        "The router rejected these rules. Check the destinations and profiles.",
                    RuleUpdate.Restored =>
                        "The router could not load the rules. The previous configuration was restored.",
                    RuleUpdate.Recovery =>
                        "The previous connection could not be verified. Check Connection.",
                    _ =>
                        $"Rule update returned {result}. Check the active state before trying again.",
                }
            );
        return true;
    }
}
