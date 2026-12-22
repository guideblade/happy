using System.Net.Sockets;

namespace Happy.Tests;

/// <summary>Exercises the real routing engine against local stand-ins for each outbound.</summary>
internal sealed class LoopbackProbe(int port, NetworkCredential auth, string phase, Policy policy)
    : IDisposable
{
    readonly Dictionary<string, TcpListener> destinations = [];
    Process? engine;
    internal int Count { get; private set; }

    internal async Task Start(JsonObject config)
    {
        // Replace every outbound, including Direct, before starting the router.
        foreach (var outbound in config["outbounds"]!.AsArray())
        {
            var item = outbound!.AsObject();
            var tag = item["tag"]!.GetValue<string>();
            var listener = new TcpListener(IPAddress.Loopback, 0);
            destinations.Add(tag, listener);
            listener.Start();
            item.Clear();
            item["type"] = "http";
            item["tag"] = tag;
            item["server"] = "127.0.0.1";
            item["server_port"] = ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        engine = await StartEngine(config);
    }

    public void Dispose()
    {
        try
        {
            if (engine != null)
            {
                var running = engine;
                engine = null;
                StopEngine(running);
            }
        }
        finally
        {
            foreach (var listener in destinations.Values)
                listener.Stop();
        }
    }

    static void StopEngine(Process process)
    {
        using (process)
        {
            if (!process.HasExited)
                process.Kill();
            if (!process.WaitForExit(3000))
                throw new TimeoutException("Loopback router failed to exit.");
        }
    }

    // Connecting before Windows binds the listener can stall for seconds.
    // Wait for the pinned router to finish starting all inbounds, including DNS.
    internal static async Task<Process> StartEngine(JsonObject config)
    {
        config["log"]!["level"] = "info";
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var engine = Engine.Run(config.ToJsonString(), false);
        void Read(object sender, DataReceivedEventArgs e)
        {
            if (e.Data?.Contains("sing-box started", StringComparison.Ordinal) == true)
                ready.TrySetResult();
        }
        try
        {
            engine.Exited += (_, _) =>
                ready.TrySetException(
                    new InvalidOperationException("Router exited during startup.")
                );
            engine.EnableRaisingEvents = true;
            engine.OutputDataReceived += Read;
            engine.ErrorDataReceived += Read;
            engine.BeginOutputReadLine();
            engine.BeginErrorReadLine();
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(8));
            return engine;
        }
        catch (Exception startup)
        {
            ready.TrySetCanceled();
            try
            {
                StopEngine(engine);
            }
            catch (Exception cleanup)
            {
                throw new AggregateException(startup, cleanup);
            }
            throw;
        }
    }

    public async Task Check(string address, string originalHost, string expected)
    {
        try
        {
            await Tunnel(address, originalHost, expected);
            if (engine!.HasExited)
                throw new InvalidOperationException("Engine exited during the probe.");
            if (destinations.Values.Any(listener => listener.Pending()))
                throw new InvalidOperationException("Unexpected outbound connection.");
            Count++;
        }
        catch (Exception error)
        {
            var other = destinations.FirstOrDefault(pair => pair.Value.Pending()).Key;
            var actual = other == null ? "" : $", reached {policy.Label(other)}";
            var target = address == originalHost ? address : $"{originalHost} ({address})";
            throw new InvalidOperationException(
                $"Loopback {phase}: {target} expected {policy.Label(expected)}{actual}.",
                error
            );
        }
    }

    async Task Tunnel(string address, string originalHost, string expected)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var token = deadline.Token;
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, port, token);
            var stream = client.GetStream();
            // Check HTTP CONNECT on both Direct and VPN routes. Use SOCKS for cached
            // addresses and rejections so auth completes before we send the target.
            bool http = expected != "Block" && address == originalHost;
            if (http)
                await HttpConnect(stream, address, token);
            else
            {
                await SocksConnect(stream, address, token);
                if (expected == "Block")
                {
                    await SocksReply(stream, blocked: true, token);
                    return;
                }
            }

            using var destination = await destinations[expected].AcceptTcpClientAsync(token);
            var outbound = destination.GetStream();
            using var reader = new StreamReader(outbound, Encoding.ASCII);
            var line = await reader.ReadLineAsync(token);
            if (line != $"CONNECT {Authority(originalHost)} HTTP/1.1")
                throw new InvalidDataException($"Unexpected outbound CONNECT request: {line}");
            await ReadHeaders(reader, token);
            await outbound.WriteAsync(
                "HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(),
                token
            );
            if (!http)
                await SocksReply(stream, blocked: false, token);

            await stream.WriteAsync("probe\r\n"u8.ToArray(), token);
            if (await reader.ReadLineAsync(token) != "probe")
                throw new InvalidDataException("The outbound did not receive the probe payload.");
        }
        catch (OperationCanceledException error) when (token.IsCancellationRequested)
        {
            throw new TimeoutException(
                "Timed out waiting for a routing decision or tunnel data.",
                error
            );
        }
    }

    static string Authority(string host) => host.Contains(':') ? $"[{host}]:443" : $"{host}:443";

    async Task HttpConnect(NetworkStream stream, string address, CancellationToken token)
    {
        var credentials = Convert.ToBase64String(
            Encoding.ASCII.GetBytes($"{auth.UserName}:{auth.Password}")
        );
        var target = Authority(address);
        var request =
            $"CONNECT {target} HTTP/1.1\r\nHost: {target}\r\nProxy-Authorization: Basic {credentials}\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(request), token);
        using var reply = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
        var status = await reply.ReadLineAsync(token);
        if (status?.StartsWith("HTTP/1.1 200 ", StringComparison.Ordinal) != true)
            throw new InvalidDataException($"Proxy handshake failed: {status}");
        await ReadHeaders(reply, token);
    }

    async Task SocksConnect(NetworkStream stream, string address, CancellationToken token)
    {
        var ack = new byte[2];
        await stream.WriteAsync(new byte[] { 5, 1, 2 }, token);
        await stream.ReadExactlyAsync(ack, token);
        if (ack is not [5, 2])
            throw new InvalidDataException("SOCKS5 did not negotiate password authentication.");

        var user = Encoding.ASCII.GetBytes(auth.UserName);
        var password = Encoding.ASCII.GetBytes(auth.Password);
        byte[] login = [1, (byte)user.Length, .. user, (byte)password.Length, .. password];
        await stream.WriteAsync(login, token);
        await stream.ReadExactlyAsync(ack, token);
        if (ack is not [1, 0])
            throw new InvalidDataException("SOCKS5 authentication failed.");

        byte[] target = IPAddress.TryParse(address, out var ip)
            ?
            [
                (byte)(ip.AddressFamily == AddressFamily.InterNetwork ? 1 : 4),
                .. ip.GetAddressBytes(),
            ]
            : [3, (byte)address.Length, .. Encoding.ASCII.GetBytes(address)];
        byte[] request = [5, 1, 0, .. target, 0x01, 0xbb]; // CONNECT, port 443
        await stream.WriteAsync(request, token);
    }

    static async Task SocksReply(NetworkStream stream, bool blocked, CancellationToken token)
    {
        // Read a complete IPv4 reply in one call when available (IPv6 adds 12 bytes).
        var reply = new byte[10];
        int received = await Read();
        if (blocked && received == 0)
            return;
        await stream.ReadExactlyAsync(reply.AsMemory(received), token);
        bool rejected = blocked && reply[1] is 1 or 2 or 5;
        if (reply is not [5, _, 0, 1 or 4, ..] || (reply[1] != 0 && !rejected))
            throw new InvalidDataException(
                $"Unexpected SOCKS5 reply: {Convert.ToHexString(reply)}"
            );
        if (reply[3] == 4)
            await stream.ReadExactlyAsync(new byte[12], token);
        if (blocked && await Read() != 0)
            throw new InvalidDataException("Unexpected tunnel data on a blocked route.");

        // Windows can report a reject as a reset before or after the CONNECT response.
        // Never accept a truncated reply, failed authentication, or a timeout as a block.
        async Task<int> Read()
        {
            try
            {
                return await stream.ReadAsync(reply, token);
            }
            catch (IOException error)
                when (blocked
                    && !token.IsCancellationRequested
                    && error.InnerException
                        is SocketException { SocketErrorCode: SocketError.ConnectionReset }
                )
            {
                return 0;
            }
        }
    }

    static async Task ReadHeaders(StreamReader reader, CancellationToken token)
    {
        while (await reader.ReadLineAsync(token) is { } line)
            if (line.Length == 0)
                return;
        throw new EndOfStreamException("Incomplete proxy headers.");
    }
}
