using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Happy.Desktop;

internal static class ServerPing
{
    static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    internal enum Failure
    {
        Unavailable,
        OtherTunnel,
        Connecting,
        DnsFailure,
        Offline,
        RouterUnavailable,
        ApplyFirst,
        SelectFirst,
        Paused,
        TimedOut,
        Refused,
        NoReply,
        TunnelFailed,
        HttpsFailed,
    }

    internal readonly record struct Result(TimeSpan? Elapsed, Failure Reason = Failure.Unavailable);

    internal readonly record struct Session(
        string Mode,
        string State,
        PingGateway? Gateway,
        bool OtherTunnel
    )
    {
        internal static Session Open()
        {
            var state = Machine.State();
            return new(
                state.Mode,
                state.State,
                state.Mode is "ON" or "TRIAL" && state.State == "READY"
                    ? Machine.ReadPingGateway()
                    : null,
                state.Mode is "NEW" or "OFF" or "IDLE" && Engine.OtherTunnelActive()
            );
        }

        internal Failure? Blocked =>
            this switch
            {
                { OtherTunnel: true } => Failure.OtherTunnel,
                { Mode: "ON" or "TRIAL", State: "DIRECT" } => Failure.Paused,
                { Mode: "ON" or "TRIAL", State: not "READY" } => Failure.Connecting,
                { Mode: "ON" or "TRIAL", Gateway: null } => Failure.ApplyFirst,
                { Mode: "ON" or "TRIAL" or "OFF" or "NEW" or "IDLE" } => null,
                _ => Failure.RouterUnavailable,
            };
    }

    internal static Task<Result> MeasureAsync(
        string key,
        string payload,
        CancellationToken token
    ) => MeasureAsync(key, payload, Session.Open(), token);

    internal static async Task<Result> MeasureAsync(
        string key,
        string payload,
        Session session,
        CancellationToken token
    )
    {
        if (Profile.Kind(payload) == "WireGuard")
            return await Echo(Profile.Parse(payload, key), token);
        Result result = default;
        await Run(
            key,
            [new Node { Data = payload }],
            payload,
            session,
            (_, value) => result = value,
            token
        );
        return result;
    }

    internal static Task MeasureAll(
        string key,
        IReadOnlyList<Node> nodes,
        string? selected,
        Session session,
        IProgress<(int Index, Result Result)> progress,
        CancellationToken token,
        IReadOnlySet<string>? approved = null
    ) =>
        Run(
            key,
            nodes,
            selected,
            session,
            (i, value) => progress.Report((i, value)),
            token,
            approved
        );

    static async Task Run(
        string key,
        IReadOnlyList<Node> nodes,
        string? selected,
        Session session,
        Action<int, Result> report,
        CancellationToken token,
        IReadOnlySet<string>? approved = null
    )
    {
        token.ThrowIfCancellationRequested();
        if (session.Blocked is { } blocked)
        {
            for (int i = 0; i < nodes.Count; i++)
                report(i, new(null, blocked));
            return;
        }

        // Only byte-identical configurations may share a result. The gateway's
        // host/port identity is deliberately only for permission to dial.
        var targets = Enumerable
            .Range(0, nodes.Count)
            .GroupBy(i => nodes[i].Data, StringComparer.Ordinal);
        foreach (var chunk in targets.Chunk(64))
        {
            token.ThrowIfCancellationRequested();
            using var probe = new VpnLatency(session.Gateway);
            var routes = new List<(string Tag, IEnumerable<int> Rows)>();
            foreach (var rows in chunk)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if (
                        session.Gateway != null
                        && approved != null
                        && rows.Key != selected
                        && !approved.Contains(PingGateway.Alternative(Profile.Parse(rows.Key, key)))
                    )
                    {
                        foreach (int i in rows)
                            report(i, new(null, Failure.SelectFirst));
                        continue;
                    }
                    routes.Add((probe.Add(key, rows.Key, rows.Key == selected), rows));
                }
                catch (Exception)
                {
                    foreach (int i in rows)
                        report(i, new(null, Failure.Unavailable));
                }
            }
            if (routes.Count == 0)
                continue;
            try
            {
                await probe.Start(token);
            }
            catch (Exception) when (!token.IsCancellationRequested)
            {
                foreach (var route in routes)
                foreach (int i in route.Rows)
                    report(i, new(null, Failure.Unavailable));
                continue;
            }
            await Parallel.ForEachAsync(
                routes,
                new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = token },
                async (route, cancel) =>
                {
                    var result = await MeasureRoute(probe, route.Tag, cancel);
                    cancel.ThrowIfCancellationRequested();
                    foreach (int i in route.Rows)
                        report(i, result);
                }
            );
        }
    }

    static async Task<Result> MeasureRoute(VpnLatency probe, string tag, CancellationToken token)
    {
        try
        {
            var elapsed = await probe.Measure(tag, token);
            return elapsed.HasValue ? new(elapsed) : new(null, Failure.HttpsFailed);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return new(null, Failure.TimedOut);
        }
        catch (HttpRequestException e)
        {
            return new(
                null,
                e.HttpRequestError switch
                {
                    HttpRequestError.ProxyTunnelError => Failure.TunnelFailed,
                    HttpRequestError.NameResolutionError => Failure.DnsFailure,
                    _ when e.GetBaseException()
                            is SocketException
                            {
                                SocketErrorCode: SocketError.NetworkDown
                                    or SocketError.NetworkUnreachable
                            } => Failure.Offline,
                    _ when e.GetBaseException()
                            is SocketException { SocketErrorCode: SocketError.ConnectionRefused } =>
                        Failure.Refused,
                    _ => Failure.HttpsFailed,
                }
            );
        }
    }

    static async Task<Result> Echo(JsonObject profile, CancellationToken token)
    {
        try
        {
            string host = profile["peers"]![0]!["address"]!.ToString();
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(host, Timeout, cancellationToken: token);
            return reply.Status == IPStatus.Success
                ? new(TimeSpan.FromMilliseconds(reply.RoundtripTime))
                : new(null, Failure.NoReply);
        }
        catch (Exception e)
            when (e is PingException or SocketException or NetworkInformationException)
        {
            return new(null, Failure.NoReply);
        }
    }
}
