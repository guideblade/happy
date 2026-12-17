using System.Net.Sockets;

namespace Happy.Tests;

/// <summary>Exercises the real routing engine against local stand-ins for each outbound.</summary>
internal sealed class LoopbackProbe(
    int port,
    NetworkCredential auth,
    Dictionary<string, TcpListener> destinations
)
{
    readonly string credentials = Convert.ToBase64String(
        Encoding.ASCII.GetBytes($"{auth.UserName}:{auth.Password}")
    );

    public async Task Check(string address, string originalHost, string expected)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var token = deadline.Token;
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, port, token);
            var stream = client.GetStream();
            var target = Authority(address);
            var request =
                $"CONNECT {target} HTTP/1.1\r\nHost: {target}\r\nProxy-Authorization: Basic {credentials}\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(request), token);

            // The mixed inbound acknowledges CONNECT before applying the routing rules.
            // Only an authenticated handshake followed by closure and no outbound is a block.
            using var reply = new StreamReader(stream, Encoding.ASCII);
            var status = await reply.ReadLineAsync(token);
            if (status?.StartsWith("HTTP/1.1 200 ", StringComparison.Ordinal) != true)
                throw new InvalidDataException($"Proxy handshake failed: {status}");
            await ReadHeaders(reply, token);
            if (expected == "Block")
            {
                try
                {
                    if (await reply.ReadAsync(new char[1], token) != 0)
                        throw new InvalidDataException(
                            "Unexpected tunnel data on a blocked route."
                        );
                }
                catch (IOException error)
                    when (!token.IsCancellationRequested
                        && error.InnerException
                            is SocketException { SocketErrorCode: SocketError.ConnectionReset }
                    )
                {
                    // Windows also reports an explicit rejection as a TCP reset.
                }
                return;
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

    static async Task ReadHeaders(StreamReader reader, CancellationToken token)
    {
        while (await reader.ReadLineAsync(token) is { } line)
            if (line.Length == 0)
                return;
        throw new EndOfStreamException("Incomplete proxy headers.");
    }
}
