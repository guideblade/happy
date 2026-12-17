namespace Happy.Desktop;

// One snapshot per editor. Only an explicit check can start a request or renew its lifetime.
internal sealed class IpLookupSession
{
    static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);
    (string Mode, string State, string Revision) connection;
    CancellationTokenSource? pending;

    internal sealed record Snapshot(IpInfo Info, DateTimeOffset CheckedAt);

    internal Snapshot? Cached { get; private set; }
    internal bool Checking => pending != null;

    // Called on the existing status tick, on entry to My IP and around each request.
    // Return true when the visible rows need to be rebuilt.
    internal bool Observe(string mode, string state, string revision, DateTimeOffset now)
    {
        if (connection != (mode, state, revision))
        {
            connection = (mode, state, revision);
            Invalidate();
            return true;
        }
        if (Cached == null || now >= Cached.CheckedAt && now - Cached.CheckedAt < Lifetime)
            return false;

        Cached = null;
        // Expiry of the previous result must not cancel a manual refresh.
        return !Checking;
    }

    internal CancellationTokenSource Begin()
    {
        if (Checking)
            throw new InvalidOperationException(Tr("An IP check is already in progress."));
        return pending = new CancellationTokenSource();
    }

    internal bool Complete(CancellationTokenSource request, IpInfo? result, DateTimeOffset now)
    {
        if (request != pending)
            return false;
        pending = null;
        if (result != null)
            Cached = new Snapshot(result, now);
        return true;
    }

    internal void Cancel()
    {
        var request = pending;
        pending = null;
        request?.Cancel();
    }

    internal void Invalidate()
    {
        Cached = null;
        Cancel();
    }
}
