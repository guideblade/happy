using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace Happy.Platform;

// One instance per background log reader. Never consult configured apps or routing rules.
internal sealed class TrafficOwners
{
    internal sealed record Image(
        string Path,
        DateTimeOffset Started,
        int Parent,
        string? UserSid = null
    );

    readonly Func<bool, bool, byte[]?, byte[]> table;
    readonly Func<int, Image?>? image;
    readonly Func<long> clock;

    public TrafficOwners()
        : this(ReadTable, null) { }

    internal TrafficOwners(
        Func<bool, bool, byte[]?, byte[]> table,
        Func<int, Image?>? image,
        Func<long>? clock = null
    )
    {
        this.table = table;
        this.image = image;
        this.clock = clock ?? TrafficMonitor.GetTickCount64;
    }

    readonly Dictionary<(bool Tcp, bool V6), (long Tick, byte[] Bytes)> snapshots = [];
    readonly Dictionary<string, string> names = new(StringComparer.OrdinalIgnoreCase);

    internal TrafficIdentity Identify(
        string network,
        string source,
        string destination,
        string enginePath,
        DateTimeOffset seen,
        long? flowTick = null
    )
    {
        // Router output is display text. Do not open, expand or resolve its paths.
        var fallback = new TrafficIdentity(
            enginePath,
            Path.GetFileNameWithoutExtension(enginePath),
            null,
            null,
            null
        );
        if (
            network is not ("tcp" or "udp")
            || (DateTimeOffset.UtcNow - seen).Duration() > TimeSpan.FromSeconds(5)
            || !IPEndPoint.TryParse(source, out var local)
            || local.Port == 0
            || local.Address.Equals(IPAddress.Any)
            || local.Address.Equals(IPAddress.IPv6Any)
        )
            return fallback;
        bool tcp = network == "tcp";
        IPEndPoint? remote = null;
        if (tcp && (!IPEndPoint.TryParse(destination, out remote) || remote.Port == 0))
            return fallback;
        bool v6 = local.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6;
        try
        {
            // Only share a table across flows already queued when it was read.
            // Guard and the reader use GetTickCount64. Within one clock tick
            // we can't tell whether a new socket (or port reuse) came first.
            long now = clock();
            if (
                !snapshots.TryGetValue((tcp, v6), out var snapshot)
                || snapshot.Tick <= (flowTick ?? now)
                || now - snapshot.Tick >= 150
                || snapshot.Bytes.Length < sizeof(uint)
            )
            {
                var bytes = table(tcp, v6, snapshot.Bytes);
                snapshots[(tcp, v6)] = snapshot = (now, bytes);
            }

            int pid = Owner(snapshot.Bytes, v6, local, remote);
            if (pid <= 0 || TryImage(pid, owner: true) is not { } app || app.Started > seen)
                return fallback;

            // A parent PID can refer to a different, newer process after the launcher exits.
            Image? parent = app.Parent > 0 && app.Parent != pid ? TryImage(app.Parent) : null;
            if (parent?.Started > app.Started)
                parent = null;
            return new(
                app.Path,
                Name(app.Path),
                pid,
                parent?.Path,
                parent == null ? null : app.Parent,
                app.Started,
                app.UserSid
            );
        }
        catch (Exception e) when (LookupFailed(e))
        {
            return fallback;
        }
    }

    // An inaccessible launcher doesn't invalidate the socket owner.
    Image? TryImage(int pid, bool owner = false)
    {
        try
        {
            return image == null ? ReadImage(pid, owner) : image(pid);
        }
        catch (Exception e) when (LookupFailed(e))
        {
            return null;
        }
    }

    static bool LookupFailed(Exception e) =>
        e
            is ExternalException
                or EntryPointNotFoundException
                or DllNotFoundException
                or UnauthorizedAccessException;

    string Name(string path)
    {
        if (names.TryGetValue(path, out var name))
            return name;
        name = Path.GetFileNameWithoutExtension(path);
        try
        {
            if (AppCatalog.Local(path) && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                // A junction on a fixed drive can still lead outside the local filesystem.
                for (int i = 3; i <= path.Length; i++)
                    if (
                        (i == path.Length || path[i] == '\\')
                        && (
                            File.GetAttributes(path[..i])
                            & (FileAttributes.ReparsePoint | FileAttributes.Offline)
                        ) != 0
                    )
                        return name;
                var info = FileVersionInfo.GetVersionInfo(path);
                foreach (var text in new[] { info.FileDescription, info.ProductName })
                    if (
                        text is { Length: > 0 and <= 128 }
                        && !string.IsNullOrWhiteSpace(text)
                        && !text.Any(char.IsControl)
                        && !text.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                    )
                    {
                        name = text.Trim();
                        break;
                    }
            }
        }
        catch { } // File metadata is optional.
        if (names.Count >= 256)
            names.Clear();
        return names[path] = name;
    }

    // MIB_{TCP,UDP}[6]ROW_OWNER_PID. Each endpoint has an address, optional
    // IPv6 scope and DWORD port (only the first two bytes are significant).
    static bool Matches(ReadOnlySpan<byte> row, IPEndPoint endpoint, bool v6, bool wildcard)
    {
        if (BinaryPrimitives.ReadUInt16BigEndian(row[(v6 ? 20 : 4)..]) != endpoint.Port)
            return false;
        IPAddress address = v6
            ? new IPAddress(row[..16], BinaryPrimitives.ReadUInt32BigEndian(row[16..]))
            : new IPAddress(row[..4]);
        return address.Equals(endpoint.Address)
            || (wildcard && address.Equals(v6 ? IPAddress.IPv6Any : IPAddress.Any));
    }

    static int Owner(ReadOnlySpan<byte> bytes, bool v6, IPEndPoint local, IPEndPoint? remote)
    {
        bool tcp = remote != null;
        int endpointSize = v6 ? 24 : 8;
        int stride = tcp ? 2 * endpointSize + 8 : endpointSize + 4;
        if (bytes.Length < 4)
            return 0;
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
        if (count > (bytes.Length - 4) / stride)
            return 0;
        int owner = 0;
        for (int i = 0; i < count; i++)
        {
            var row = bytes.Slice(4 + i * stride, stride);
            // TCP state precedes the endpoints in IPv4 and follows them in IPv6.
            if (tcp)
            {
                int state = BinaryPrimitives.ReadInt32LittleEndian(row[(v6 ? 48 : 0)..]);
                if (state is < 3 or > 10) // exclude closed, listen, time wait and delete TCB
                    continue;
                if (!v6)
                    row = row[4..];
            }
            if (
                !Matches(row, local, v6, !tcp)
                || (remote != null && !Matches(row[endpointSize..], remote, v6, false))
            )
                continue;
            int pid = BinaryPrimitives.ReadInt32LittleEndian(row[^4..]);
            if (pid <= 0 || (owner != 0 && pid != owner))
                return 0;
            owner = pid;
        }
        return owner;
    }

    [DllImport("iphlpapi.dll")]
    static extern uint GetExtendedTcpTable(
        [Out] byte[]? data,
        ref int length,
        bool sort,
        int family,
        int kind,
        int reserved
    );

    [DllImport("iphlpapi.dll")]
    static extern uint GetExtendedUdpTable(
        [Out] byte[]? data,
        ref int length,
        bool sort,
        int family,
        int kind,
        int reserved
    );

    static byte[] ReadTable(bool tcp, bool v6, byte[]? data)
    {
        // Refill this reader's per-family buffer. Most refreshes then need
        // just one Windows call, even during a burst of new connections.
        int length = data?.Length ?? 0,
            family = v6 ? 23 : 2;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            uint error = tcp
                ? GetExtendedTcpTable(data, ref length, false, family, 4, 0) // OWNER_PID_CONNECTIONS
                : GetExtendedUdpTable(data, ref length, false, family, 1, 0); // OWNER_PID
            if (error == 0)
                return data ?? [];
            if (error != 122 || length is < 4 or > 8_388_608)
                break;
            // Leave room for additional rows when connections arrive together.
            length = Math.Min(length + 4096, 8_388_608);
            data = new byte[length];
        }
        return [];
    }

    [DllImport("kernel32.dll")]
    static extern SafeProcessHandle OpenProcess(uint rights, bool inherit, int id);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern bool QueryFullProcessImageName(
        SafeProcessHandle handle,
        int flags,
        StringBuilder text,
        ref int size
    );

    [DllImport("kernel32.dll")]
    static extern bool GetProcessTimes(
        SafeProcessHandle handle,
        out long created,
        out long exited,
        out long kernel,
        out long user
    );

    [StructLayout(LayoutKind.Sequential)]
    struct BasicInformation
    {
        public nint Status,
            Peb,
            Affinity,
            Priority,
            Pid,
            Parent;
    }

    [DllImport("ntdll.dll")]
    static extern int NtQueryInformationProcess(
        SafeProcessHandle handle,
        int kind,
        out BasicInformation info,
        int size,
        IntPtr returned
    );

    [DllImport("advapi32.dll")]
    static extern bool OpenProcessToken(
        SafeProcessHandle process,
        uint access,
        out SafeAccessTokenHandle token
    );

    // Use the same handle as the path and creation time. Never infer the
    // owner from a profile directory or from the account running Happy.
    internal static string? OwnerSid(SafeProcessHandle process)
    {
        try
        {
            if (!OpenProcessToken(process, 0x0008, out var token)) // TOKEN_QUERY
                return null;
            using (token)
            using (var identity = new WindowsIdentity(token.DangerousGetHandle()))
                return identity.User?.Value;
        }
        catch (Exception e)
            when (LookupFailed(e) || e is System.Security.SecurityException or ArgumentException)
        {
            return null;
        }
    }

    static Image? ReadImage(int pid, bool owner)
    {
        using var process = OpenProcess(0x1000, false, pid); // QUERY_LIMITED_INFORMATION
        if (
            process.IsInvalid
            || !GetProcessTimes(process, out long created, out long exited, out _, out _)
            || exited != 0
        )
            return null;
        int size = 32768;
        var path = new StringBuilder(size);
        if (!QueryFullProcessImageName(process, 0, path, ref size))
            return null;
        int parent = 0;
        if (
            NtQueryInformationProcess(
                process,
                0,
                out var info,
                Marshal.SizeOf<BasicInformation>(),
                IntPtr.Zero
            ) == 0
        )
            parent = (int)info.Parent;
        return new(
            path.ToString(),
            DateTimeOffset.FromFileTime(created),
            parent,
            owner ? OwnerSid(process) : null
        );
    }
}
