using System.Buffers.Binary;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace Happy.Platform;

static partial class Machine
{
    internal static string ControllerName { get; } =
        Environment.UserDomainName + @"\" + Environment.UserName;
}

internal static class Broker
{
    const string Name = "RouteLockBroker";

    internal static async Task<int> SendAsync(
        BrokerRequest request,
        Func<Stream, CancellationToken, Task>? upload = null,
        CancellationToken cancellation = default
    )
    {
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(request);
        if (payload.Length > BrokerServer.RequestLimit)
            throw new InvalidDataException();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromMinutes(upload == null ? 5 : 15));
        var token = timeout.Token;
        using var pipe = new NamedPipeClientStream(
            ".",
            BrokerServer.PipeName,
            PipeAccessRights.ReadWrite
                | PipeAccessRights.ReadPermissions
                | PipeAccessRights.Synchronize,
            PipeOptions.Asynchronous,
            TokenImpersonationLevel.Impersonation,
            HandleInheritability.None
        );
        try
        {
            await pipe.ConnectAsync(request.Action == "check" ? 2000 : 10000, token)
                .ConfigureAwait(false);
        }
        catch (Exception e) when (e is TimeoutException or UnauthorizedAccessException)
        {
            throw new IOException(
                "Routing control is unavailable. Run Happy Setup to restore access.",
                e
            );
        }
        // Never send a request to a pipe that has been squatted while the service was down.
        if (
            pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier))
                is not SecurityIdentifier owner
            || !owner.IsWellKnown(WellKnownSidType.LocalSystemSid)
            || !GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint pid)
            || !IsService(pid)
        )
            throw new UnauthorizedAccessException();
        byte[] word = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(word, payload.Length);
        await pipe.WriteAsync(word, token).ConfigureAwait(false);
        await pipe.WriteAsync(payload, token).ConfigureAwait(false);
        if (upload != null)
            await upload(pipe, token).ConfigureAwait(false);
        await pipe.ReadExactlyAsync(word, token).ConfigureAwait(false);
        return BinaryPrimitives.ReadInt32LittleEndian(word);
    }

    static bool IsService(uint pid)
    {
        var manager = OpenSCManager(null, null, 1);
        if (manager == 0)
            return false;
        try
        {
            var service = OpenService(manager, Name, 4);
            if (service == 0)
                return false;
            try
            {
                return QueryServiceStatusEx(
                        service,
                        0,
                        out var status,
                        Marshal.SizeOf<ProcessStatus>(),
                        out _
                    )
                    && status.Status.State == Running
                    && status.Pid == pid
                    && pid != 0;
            }
            finally
            {
                CloseServiceHandle(service);
            }
        }
        finally
        {
            CloseServiceHandle(manager);
        }
    }

    const uint Running = 4,
        Stopping = 3,
        Stopped = 1;
    static readonly object Gate = new();
    static readonly ServiceMain MainCallback = MainService;
    static readonly Handler Control = Handle;
    static readonly CancellationTokenSource Stop = new();
    static Func<CancellationToken, Task>? work;
    static nint handle;
    static Status current;

    internal static int Dispatch(Func<CancellationToken, Task> run)
    {
        work = run;
        Entry[] entries = [new() { Name = Name, Main = MainCallback }, default];
        return StartServiceCtrlDispatcher(entries) ? 0 : Marshal.GetLastWin32Error();
    }

    static void MainService(uint count, nint args)
    {
        uint error = 0;
        try
        {
            Task lifetime;
            lock (Gate)
            {
                handle = RegisterServiceCtrlHandler(Name, Control);
                if (handle == 0)
                    return;
                // Open every listener before advertising a running service to Setup.
                lifetime = work!(Stop.Token);
                if (lifetime.IsCompleted)
                    throw new IOException();
                Report(Running);
            }
            lifetime.GetAwaiter().GetResult();
            if (!Stop.IsCancellationRequested)
                error = 1067;
        }
        catch (OperationCanceledException) when (Stop.IsCancellationRequested) { }
        catch
        {
            error = 1067;
        }
        finally
        {
            lock (Gate)
            {
                if (handle != 0)
                    Report(Stopped, error);
                handle = 0;
            }
        }
    }

    static void Handle(uint code)
    {
        lock (Gate)
        {
            if (handle == 0)
                return;
            if (code is 1 or 5 && current.State == Running)
            {
                Report(Stopping);
                _ = Stop.CancelAsync();
            }
            else if (code == 4)
                SetServiceStatus(handle, ref current);
        }
    }

    static void Report(uint state, uint error = 0)
    {
        current = new Status
        {
            Type = 0x10,
            State = state,
            Accepted = state == Running ? 5u : 0,
            Error = error,
            Hint = state == Stopping ? 30000u : 0,
        };
        SetServiceStatus(handle, ref current);
    }

    delegate void ServiceMain(uint count, nint args);
    delegate void Handler(uint control);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Entry
    {
        public string? Name;
        public ServiceMain? Main;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Status
    {
        public uint Type,
            State,
            Accepted,
            Error,
            Specific,
            Checkpoint,
            Hint;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ProcessStatus
    {
        public Status Status;
        public uint Pid,
            Flags;
    }

    [DllImport("kernel32.dll")]
    static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint pid);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    static extern nint OpenSCManager(string? machine, string? database, uint access);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    static extern nint OpenService(nint manager, string name, uint access);

    [DllImport("advapi32.dll")]
    static extern bool QueryServiceStatusEx(
        nint service,
        int level,
        out ProcessStatus status,
        int size,
        out int needed
    );

    [DllImport("advapi32.dll")]
    static extern bool CloseServiceHandle(nint handle);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool StartServiceCtrlDispatcher([In] Entry[] entries);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    static extern nint RegisterServiceCtrlHandler(string name, Handler handler);

    [DllImport("advapi32.dll")]
    static extern bool SetServiceStatus(nint handle, ref Status status);
}
