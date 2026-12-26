using System.Globalization;
using System.IO.Pipes;
using System.Security.Principal;

namespace Happy.Platform;

// The observer has no control channel to the router. Pausing observation cancels
// the read and abandons both the short UI queue and the socket table snapshots.
internal sealed class TrafficMonitor : IDisposable
{
    readonly CancellationTokenSource stop = new();
    readonly ObservationBuffer entries = new();
    volatile TrafficState state = TrafficState.Connecting;
    readonly Task worker;
    internal TrafficState State => state;

    // Use the same clock as Guard even after Windows resumes from sleep.
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    internal static extern long GetTickCount64();

    internal TrafficMonitor(RouteSnapshot routes)
    {
        worker = Task.Run(() => Read(routes, stop.Token));
    }

    internal TrafficEntry[] Drain() => entries.Drain();

    // A disconnect can skip successful writes. The producer independently
    // reports observations discarded before sequencing. Convert both counters
    // into one per-row gap, and carry dropped rows to the next retained row.
    internal sealed class ObservationBuffer
    {
        readonly Queue<TrafficEntry> queue = new();
        string launch = "";
        ulong sequence,
            missed,
            dropped;

        static ulong Add(ulong a, ulong b) => ulong.MaxValue - a < b ? ulong.MaxValue : a + b;

        internal void Enqueue(TrafficEntry entry)
        {
            lock (queue)
            {
                if (entry.Launch.Length > 0)
                {
                    bool same = launch == entry.Launch;
                    if (same && (entry.Sequence <= sequence || entry.Missed < missed))
                        return;
                    // Attaching to a running router starts a new observation
                    // window. Earlier activity wasn't part of this recording.
                    var gap = same ? Add(entry.Sequence - sequence - 1, entry.Missed - missed) : 0;
                    (launch, sequence, missed) = (entry.Launch, entry.Sequence, entry.Missed);
                    if (gap != entry.Missed)
                        entry = entry with { Missed = gap };
                }
                if (queue.Count >= 4096)
                    dropped = Add(dropped, Add(1, queue.Dequeue().Missed));
                queue.Enqueue(entry);
            }
        }

        internal TrafficEntry[] Drain()
        {
            lock (queue)
            {
                var batch = queue.ToArray();
                queue.Clear();
                if (dropped != 0)
                {
                    batch[0] = batch[0] with { Missed = Add(batch[0].Missed, dropped) };
                    dropped = 0;
                }
                return batch;
            }
        }
    }

    public void Dispose()
    {
        stop.Cancel();
        _ = worker.ContinueWith(_ => stop.Dispose(), TaskScheduler.Default);
    }

    async Task Read(RouteSnapshot routes, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    var status = Machine.State();
                    if (status.Mode is "ON" or "TRIAL")
                    {
                        if (Machine.NeedsRouterUpdate())
                            state =
                                status.Mode == "TRIAL"
                                    ? TrafficState.TrialUpdate
                                    : TrafficState.UpdateRequired;
                        else
                        {
                            await Receive(routes, token);
                            state = TrafficState.Connecting;
                        }
                    }
                    else
                        state = TrafficState.Offline;
                }
                catch (Exception e)
                    when (e
                            is IOException
                                or TimeoutException
                                or UnauthorizedAccessException
                                or System.Security.SecurityException
                    )
                {
                    state = TrafficState.Unavailable;
                }
                await Task.Delay(1000, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    static NamedPipeClientStream OpenPipe() =>
        new NamedPipeClientStream(
            ".",
            "RouteLock.Traffic.1",
            PipeDirection.In,
            PipeOptions.Asynchronous,
            TokenImpersonationLevel.Anonymous
        );

    static async Task<(string Revision, bool Paused, string Launch)> ReadHeader(
        NamedPipeClientStream pipe,
        StreamReader stream,
        CancellationToken token
    )
    {
        await pipe.ConnectAsync(1500, token);
        // Refuse data from an ordinary process squatting on the service name.
        if (
            pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier))
                is not SecurityIdentifier owner
            || !owner.IsWellKnown(WellKnownSidType.LocalSystemSid)
        )
            throw new UnauthorizedAccessException();

        return ParseHeader(await stream.ReadLineAsync(token));
    }

    internal static (string Revision, bool Paused, string Launch) ParseHeader(string? line)
    {
        var header = line?.Split('\t');
        if (
            header is not [var revision, "0" or "1", ..]
            || !RuleUpdate.Hex(revision, 16)
            || header.Length > 3
            || (header.Length == 3 && !RuleUpdate.Hex(header[2], 32))
        )
            throw new IOException("Unrecognized observation stream.");
        return (revision, header[1] == "1", header.Length == 3 ? header[2] : "");
    }

    internal static bool VerifySession(string revision, bool paused, string? expectedLaunch = null)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        using var pipe = OpenPipe();
        using var stream = new StreamReader(pipe, Encoding.UTF8, false, 8192, true);
        var header = ReadHeader(pipe, stream, timeout.Token).GetAwaiter().GetResult();
        return header.Revision == revision
            && header.Paused == paused
            && (expectedLaunch == null || header.Launch == expectedLaunch);
    }

    async Task Receive(RouteSnapshot routes, CancellationToken token)
    {
        using var pipe = OpenPipe();
        using var stream = new StreamReader(pipe, Encoding.UTF8, false, 8192, true);
        var (revision, paused, launch) = await ReadHeader(pipe, stream, token);
        var owners = new TrafficOwners();
        state = TrafficState.Live;
        while (!token.IsCancellationRequested && await stream.ReadLineAsync(token) is { } line)
        {
            if (line.Length == 0)
                continue;
            var entry = Decode(line, owners, routes, revision, paused, launch);
            if (entry != null)
                entries.Enqueue(entry);
        }
    }

    internal static TrafficEntry? Decode(
        string line,
        TrafficOwners owners,
        RouteSnapshot routes,
        string revision,
        bool paused,
        string launch = ""
    )
    {
        if (line.Length > 16384)
            return null;
        var fields = line.Split('\t');
        bool structured = launch.Length > 0;
        uint index = 0;
        ulong sequence = 0,
            missed = 0;
        if (structured)
        {
            const NumberStyles number = NumberStyles.None;
            var invariant = CultureInfo.InvariantCulture;
            if (
                fields.Length != 12
                || !RuleUpdate.Hex(launch, 32)
                || !uint.TryParse(fields[9], number, invariant, out index)
                || !ulong.TryParse(fields[10], number, invariant, out sequence)
                || sequence == 0
                || !ulong.TryParse(fields[11], number, invariant, out missed)
            )
                return null;
        }
        else if (fields.Length is not (8 or 9))
            return null;
        var sid = fields.Length == 8 || (structured && fields[8].Length == 0) ? null : fields[8];
        if (
            fields
                is not [
                    var stamp,
                    var network,
                    var source,
                    var target,
                    var domain,
                    var path,
                    var via,
                    var fallback,
                    ..,
                ]
            || (sid != null && (sid.Length > 68 || !Rule.ValidAccount(sid)))
            || !long.TryParse(stamp, out long tick)
            || tick < 0
            || network is not ("tcp" or "udp")
            || fallback is not ("0" or "1")
            || (via is not ("Direct" or "Block") && !Guid.TryParseExact(via, "N", out _))
            || !IPEndPoint.TryParse(source, out var local)
            || local.Port == 0
            || !IPEndPoint.TryParse(target, out var remote)
            || remote.Port == 0
            || path.Any(char.IsControl)
            || domain.Any(char.IsControl)
        )
            return null;

        long age = GetTickCount64() - tick;
        if (age is < -100 or > 30000)
            return null;
        var seen = DateTimeOffset.UtcNow.AddMilliseconds(-Math.Max(0, age));
        var app = owners.Identify(network, source, target, path, seen, tick);
        // A short-lived process may already be gone. Trust the router's
        // account only for the exact same executable, never over a token.
        if (
            sid != null
            && app.UserSid == null
            && path.Length != 0
            && path.Equals(app.Path, StringComparison.OrdinalIgnoreCase)
        )
            app = app with { UserSid = sid };
        // Keep the original IP tuple for Windows. Use the recovered hostname
        // only for the display and comparison against domain rules.
        var destination = domain == "" ? target : $"{domain}:{remote.Port}";
        return new TrafficEntry(
            seen,
            app,
            path,
            network,
            destination,
            via,
            fallback == "1",
            null,
            TrafficIssue.None,
            Revision: revision,
            Paused: paused,
            Launch: launch,
            RuleIndex: structured ? index : null,
            Sequence: sequence,
            Missed: missed
        ).Review(routes);
    }
}
