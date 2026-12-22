using System.Buffers.Binary;
using System.Security.Principal;
using static Happy.Tests.Tests;

namespace Happy.Tests;

internal static class TrafficIdentityTests
{
    static byte[] Table(params byte[][] rows)
    {
        byte[] bytes = new byte[4 + rows.Sum(x => x.Length)];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, rows.Length);
        int offset = 4;
        foreach (var row in rows)
        {
            row.CopyTo(bytes, offset);
            offset += row.Length;
        }
        return bytes;
    }

    internal static void Run()
    {
        using var process = Process.GetCurrentProcess();
        using var identity = WindowsIdentity.GetCurrent();
        Expect(
            TrafficOwners.OwnerSid(process.SafeHandle) == identity.User!.Value,
            "read the account from the verified process handle"
        );
        var seen = DateTimeOffset.UtcNow;
        const string src = "10.0.0.1:50000",
            dst = "1.2.3.4:443";
        const string engine = @"\\server\share\launcher.exe";
        var fallback = new TrafficIdentity(engine, "launcher", null, null, null);
        var worker = new TrafficOwners.Image("worker.exe", seen.AddMinutes(-2), 8, "S-1-5-18");
        var parent = new TrafficOwners.Image("launcher.exe", seen.AddMinutes(-3), 0);
        TrafficOwners.Image? Lookup(int pid) =>
            pid switch
            {
                7 => worker,
                8 => parent,
                _ => null,
            };
        byte[] tcp =
        [
            5,
            0,
            0,
            0,
            10,
            0,
            0,
            1,
            0xc3,
            0x50,
            0,
            0,
            1,
            2,
            3,
            4,
            1,
            0xbb,
            0,
            0,
            7,
            0,
            0,
            0,
        ];
        byte[] other = [.. tcp];
        other[15] = 5;
        other[20] = 8;
        int reads = 0;
        var owners = new TrafficOwners(
            (stream, v6, _) =>
            {
                Expect(stream && !v6, "TCP4 requested");
                reads++;
                return Table(other, tcp);
            },
            Lookup
        );
        TrafficIdentity Resolve(string local = src, string remote = dst) =>
            owners.Identify("tcp", local, remote, engine, seen);
        var expected = new TrafficIdentity(
            "worker.exe",
            "worker",
            7,
            "launcher.exe",
            8,
            worker.Started,
            worker.UserSid
        );
        Expect(Resolve() == expected, "prefer exact socket owner over launcher");
        Expect(Resolve(remote: "1.2.3.4:80") == fallback, "remote port");
        Expect(Resolve(local: "10.0.0.2:50000") == fallback, "source address");
        Expect(Resolve(remote: "example.test:443") == fallback, "no DNS guesses");
        Expect(reads >= 1, "owner table read");

        // Independent clocks for when Guard first saw the connection and when
        // the log reader actually sampled Windows. No sleeps or timing races.
        long tick = 1000;
        int captures = 0;
        byte[] current = Table(other);
        var burst = new TrafficOwners(
            (_, _, _) =>
            {
                captures++;
                return current;
            },
            Lookup,
            () => tick
        );
        TrafficIdentity At(long flowTick, string network = "tcp") =>
            burst.Identify(network, src, dst, engine, seen, flowTick);
        Expect(At(995) == fallback, "first table predates the new TCP socket");
        current = Table(other, tcp);
        tick += 10;
        Expect(At(1005) == expected && captures == 2, "new TCP socket within 150 ms");
        Expect(At(1007) == expected && captures == 2, "queued connections share a fresh table");
        current = Table(other);
        tick += 150;
        Expect(At(1008) == fallback && captures == 3, "expire a past snapshot even during backlog");

        var noParent = new TrafficOwners(
            (_, _, _) => Table(tcp),
            pid => pid == 8 ? throw new UnauthorizedAccessException() : Lookup(pid)
        );
        Expect(
            noParent.Identify("tcp", src, dst, engine, seen)
                == (expected with { ParentPid = null, ParentPath = null }),
            "inaccessible parent keeps the verified socket owner"
        );
        parent = parent with { Started = seen.AddMinutes(-1) };
        Expect(
            Resolve() == (expected with { ParentPid = null, ParentPath = null }),
            "parent PID reused"
        );
        worker = worker with { Started = seen.AddSeconds(1) };
        Expect(Resolve() == fallback, "worker PID reused");
        worker = worker with { Started = seen.AddMinutes(-2) };

        TrafficOwners Fake(params byte[][] rows) => new((_, _, _) => Table(rows), Lookup);
        byte[] any = [0, 0, 0, 0, 0xc3, 0x50, 0, 0, 7, 0, 0, 0];
        byte[] exact = [10, 0, 0, 1, 0xc3, 0x50, 0, 0, 8, 0, 0, 0];
        current = Table(any);
        Expect(At(tick - 1, "udp").Pid == 7, "separate TCP and UDP tables");
        current = Table(exact);
        Expect(At(tick, "udp").Pid == 8, "port reused by another owner within one clock tick");
        current = Table(exact, any);
        tick++;
        Expect(At(tick, "udp") == fallback, "new shared port defeats an old positive match");
        current = [];
        tick++;
        Expect(At(tick, "udp") == fallback, "failed refresh discards the previous table");
        current = Table(any);
        Expect(At(tick - 1, "udp").Pid == 7, "failed reads do not poison the next lookup");
        Expect(Fake(any).Identify("udp", src, dst, "", seen).Pid == 7, "UDP wildcard");
        Expect(
            Fake(any, exact).Identify("udp", src, dst, engine, seen) == fallback,
            "shared UDP port"
        );
        Expect(Fake(exact).Identify("udp", "10.0.0.2:50000", dst, "", seen).Path == "", "unknown");
        Expect(
            Fake(any).Identify("udp", src, dst, engine, seen.AddMinutes(-1)) == fallback,
            "old event"
        );

        byte[] ipv6 = new byte[56];
        IPAddress.Parse("fe80::1").GetAddressBytes().CopyTo(ipv6, 0);
        ipv6[19] = 9;
        ipv6[21] = 80;
        IPAddress.Parse("2001:db8::1").GetAddressBytes().CopyTo(ipv6, 24);
        ipv6[45] = 81;
        ipv6[48] = 3;
        ipv6[52] = 7;
        const string src6 = "[fe80::1%9]:80",
            dst6 = "[2001:db8::1]:81";
        Expect(Fake(ipv6).Identify("tcp", src6, dst6, "", seen).Pid == 7, "IPv6 TCP");
        Expect(
            Fake(ipv6).Identify("tcp", "[fe80::1%8]:80", dst6, "", seen).Pid == null,
            "IPv6 scope"
        );
        ipv6[48] = 11;
        Expect(Fake(ipv6).Identify("tcp", src6, dst6, "", seen).Pid == null, "time wait");
        byte[] udp6 = [.. ipv6[..24], 7, 0, 0, 0];
        Expect(Fake(udp6).Identify("udp", src6, dst6, "", seen).Pid == 7, "IPv6 UDP");
        Expect(Fake(udp6).Identify("tcp", src6, dst6, engine, seen) == fallback, "short table");
    }
}
