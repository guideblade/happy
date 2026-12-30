using System.Buffers.Binary;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;

namespace Happy.Platform;

// These commands act on an existing session. They deliberately have no reference
// to the editor's saved settings, which can contain entirely unrelated changes.
internal sealed record BrokerTarget(string Mode, string State, string Revision, string Launch)
{
    internal static BrokerTarget Capture(RouterHeartbeat status) =>
        new(status.Mode, status.State, status.Revision, status.Launch);

    internal bool ValidFor(string action) =>
        (action == "off" && Mode == "SEALED" && State == "" && Revision == "" && Launch == "")
        || RuleUpdate.Hex(Revision, 16)
            && (Launch == "" || RuleUpdate.Hex(Launch, 32))
            && (action, Mode, State)
                is
                    ("off", "ON" or "TRIAL", "READY" or "DIRECT" or "WAIT")
                    or
                    ("keep", "TRIAL", "READY")
                    or
                    ("pause", "ON", "READY")
                    or
                    ("resume", "ON", "DIRECT")
                    or
                    ("router-update", "ON", "READY" or "DIRECT");
}

// The wire carries only a document identity, a router identity, or update
// metadata. The broker never accepts an engine plan, path, SID or command line.
internal sealed record BrokerRequest(
    string Action,
    string? Review = null,
    string? Update = null,
    BrokerTarget? Expected = null
)
{
    internal static bool NeedsTarget(string action) =>
        action is "off" or "keep" or "pause" or "resume" or "router-update";

    internal bool Valid()
    {
        if (Action == "install-update")
            return Review == null && Expected == null && Update is { Length: > 0 and <= 512 };
        if (Update != null)
            return false;
        if (NeedsTarget(Action))
            return Review == null && Expected?.ValidFor(Action) == true;
        if (Expected != null)
            return false;
        if (
            Action
            is "trial"
                or "on"
                or "apply"
                or "dns-update"
                or "rules-apply"
                or "rules-dry"
                or "rules-stage"
        )
            return ApplyReview.Decode(Review) != null;
        return Review == null
            && Action
                is "check"
                    or "verify"
                    or "revoke"
                    or "install"
                    or "clear-cache"
                    or "early-updates-on"
                    or "early-updates-off"
                    or "zapret-enable"
                    or "zapret-update"
                    or "zapret-retry"
                    or "zapret-disable"
                    or "zapret-remove";
    }
}

internal static class BrokerServer
{
    internal const string PipeName = "Happy.RouteLock.Broker.v1";
    internal const int RequestLimit = 4096;
    const int Connections = 4;
    const string SettingsKey = @"SOFTWARE\Happy";
    const string Controller = "ControllerSid";

    internal static string? ControllerSid()
    {
        try
        {
            using var machine = RegistryKey.OpenBaseKey(
                RegistryHive.LocalMachine,
                RegistryView.Registry64
            );
            using var key = machine.OpenSubKey(SettingsKey);
            return ReadController(key);
        }
        catch (Exception e)
            when (e
                    is IOException
                        or UnauthorizedAccessException
                        or System.Security.SecurityException
            )
        {
            return null;
        }
    }

    internal static string? ReadController(RegistryKey? key) =>
        key?.GetValue(Controller, null, RegistryValueOptions.DoNotExpandEnvironmentNames)
            is string { Length: <= 68 } sid
        && key.GetValueKind(Controller) == RegistryValueKind.String
        && Rule.ValidAccount(sid)
            ? sid
            : null;

    internal static void Revoke()
    {
        using var machine = RegistryKey.OpenBaseKey(
            RegistryHive.LocalMachine,
            RegistryView.Registry64
        );
        using var key = machine.OpenSubKey(SettingsKey, writable: true)
            ?? throw new UnauthorizedAccessException();
        // Keep the tombstone so that an unattended upgrade cannot re-enroll anyone.
        key.SetValue(Controller, "", RegistryValueKind.String);
    }

    internal static PipeSecurity Permissions(string? sid)
    {
        var acl = new PipeSecurity();
        acl.SetAccessRuleProtection(true, false);
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        acl.SetOwner(system);
        foreach (
            var type in new[] { WellKnownSidType.NetworkSid, WellKnownSidType.RemoteLogonIdSid }
        )
            acl.AddAccessRule(
                new PipeAccessRule(
                    new SecurityIdentifier(type, null),
                    PipeAccessRights.FullControl,
                    AccessControlType.Deny
                )
            );
        acl.AddAccessRule(
            new PipeAccessRule(system, PipeAccessRights.FullControl, AccessControlType.Allow)
        );
        if (sid != null)
            acl.AddAccessRule(
                new PipeAccessRule(
                    new SecurityIdentifier(sid),
                    // GENERIC_WRITE would also grant FILE_CREATE_PIPE_INSTANCE.
                    PipeAccessRights.ReadWrite | PipeAccessRights.Synchronize,
                    AccessControlType.Allow
                )
            );
        return acl;
    }

    internal static async Task<BrokerRequest> ReadRequest(Stream pipe, CancellationToken token)
    {
        byte[] word = new byte[4];
        await pipe.ReadExactlyAsync(word, token);
        int length = BinaryPrimitives.ReadInt32LittleEndian(word);
        if (length is <= 0 or > RequestLimit)
            throw new InvalidDataException();
        byte[] body = new byte[length];
        await pipe.ReadExactlyAsync(body, token);
        var request = JsonSerializer.Deserialize<BrokerRequest>(body, RuleUpdate.Options);
        return request?.Valid() == true ? request : throw new InvalidDataException();
    }

    internal static bool LocalController(
        string? user,
        string? controller,
        bool interactive,
        bool network,
        bool remote
    ) =>
        interactive
        && !network
        && !remote
        && controller is { Length: <= 68 }
        && user == controller
        && Rule.ValidAccount(controller);

    internal static bool Authorized(WindowsIdentity account, string? controller)
    {
        var principal = new WindowsPrincipal(account);
        bool Member(WellKnownSidType type) =>
            principal.IsInRole(new SecurityIdentifier(type, null));
        return LocalController(
            account.User?.Value,
            controller,
            Member(WellKnownSidType.InteractiveSid),
            Member(WellKnownSidType.NetworkSid),
            Member(WellKnownSidType.RemoteLogonIdSid)
        );
    }

    internal static WindowsIdentity Authenticate(NamedPipeServerStream pipe, string? controller)
    {
        // Impersonate the writer of the just-read message. Keep the token only
        // for this request, for opening the caller's files and user-bound DPAPI.
        WindowsIdentity? caller = null;
        pipe.RunAsClient(() => caller = WindowsIdentity.GetCurrent(ifImpersonating: true));
        if (
            caller?.ImpersonationLevel != TokenImpersonationLevel.Impersonation
            || !Authorized(caller, controller)
        )
        {
            caller?.Dispose();
            throw new UnauthorizedAccessException();
        }
        return caller;
    }

    internal static async Task RunAsync(
        CancellationToken token,
        Func<string, Stream, Func<Func<int>, int>, CancellationToken, int> installUpdate
    )
    {
        using var service = WindowsIdentity.GetCurrent();
        if (!service.IsSystem)
            throw new UnauthorizedAccessException();
        var acl = Permissions(ControllerSid());
        var listeners = new List<NamedPipeServerStream>();
        try
        {
            // Retain the first instance for the service lifetime. A long update
            // transfer must not block a second client from revoking access.
            for (int i = 0; i < Connections; ++i)
                listeners.Add(
                    NamedPipeServerStreamAcl.Create(
                        PipeName,
                        PipeDirection.InOut,
                        Connections,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous
                            | (i == 0 ? PipeOptions.FirstPipeInstance : PipeOptions.None),
                        65536,
                        4096,
                        acl
                    )
                );
            await Task.WhenAll(listeners.Select(Serve));
        }
        finally
        {
            foreach (var listener in listeners)
                listener.Dispose();
        }

        async Task Serve(NamedPipeServerStream pipe)
        {
            while (!token.IsCancellationRequested)
            {
                bool connected = false;
                try
                {
                    await pipe.WaitForConnectionAsync(token);
                    connected = true;
                    int result;
                    try
                    {
                        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                        deadline.CancelAfter(TimeSpan.FromSeconds(8));
                        var request = await ReadRequest(pipe, deadline.Token);
                        using var caller = Authenticate(pipe, ControllerSid());
                        int RunAuthorized(Func<int> action) =>
                            Machine.WithConfigurationLock(() =>
                                !token.IsCancellationRequested
                                && Authorized(caller, ControllerSid())
                                    ? action()
                                    : 5
                            );
                        // Network and interactive waits happen outside the lock.
                        // The update callback must launch via RunAuthorized.
                        result = request.Action switch
                        {
                            "check" => 0,
                            "install-update" => installUpdate(
                                request.Update!,
                                pipe,
                                RunAuthorized,
                                token
                            ),
                            _ => RunAuthorized(() => Machine.Execute(request, caller)),
                        };
                    }
                    catch (UnauthorizedAccessException)
                    {
                        result = 5;
                    }
                    catch (Exception e) when (e is JsonException or InvalidDataException)
                    {
                        result = 87;
                    }
                    catch (OperationCanceledException)
                    {
                        result = 1223;
                    }
                    catch (IOException e) when (e.Message == PolicyStore.ChangedMessage)
                    {
                        result = Machine.ReviewChanged;
                    }
                    catch (Exception)
                    {
                        result = 31;
                    }

                    // DisconnectNamedPipe discards unread data. Give the client
                    // time to read and close even if Setup just stopped us.
                    using var finish = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    byte[] word = new byte[4];
                    BinaryPrimitives.WriteInt32LittleEndian(word, result);
                    await pipe.WriteAsync(word, finish.Token);
                    _ = await pipe.ReadAsync(word.AsMemory(0, 1), finish.Token);
                }
                catch (Exception e) when (e is IOException or OperationCanceledException) { }
                finally
                {
                    if (connected)
                        pipe.Disconnect();
                }
            }
        }
    }
}
