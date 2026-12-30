using System.Buffers.Binary;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Happy.Tests;

internal static partial class Tests
{
    static void TestBroker()
    {
        const string controller = "S-1-5-21-1-2-3-1001";
        const string other = "S-1-5-21-1-2-3-1002";
        const string cloud = "S-1-12-1-1-2-3-4";
        foreach (var sid in new[] { controller, cloud })
        {
            Expect(
                BrokerServer.LocalController(sid, sid, true, false, false),
                "allow a local interactive controller"
            );
            Expect(
                !BrokerServer.LocalController(other, sid, true, false, false)
                    && !BrokerServer.LocalController(sid, null, true, false, false)
                    && !BrokerServer.LocalController(sid, "", true, false, false)
                    && !BrokerServer.LocalController(sid, sid, false, false, false)
                    && !BrokerServer.LocalController(sid, sid, true, true, false)
                    && !BrokerServer.LocalController(sid, sid, true, false, true),
                "reject unrelated, revoked, service, network and remote logons"
            );
        }
        Expect(
            !BrokerServer.LocalController("S-1-5-18", "S-1-5-18", true, false, false)
                && !BrokerServer.LocalController(null, null, true, false, false),
            "SYSTEM and an absent identity can never be enrolled"
        );

        var acl = BrokerServer.Permissions(controller);
        var rules = acl.GetAccessRules(true, true, typeof(SecurityIdentifier))
            .Cast<PipeAccessRule>()
            .ToList();
        var allow = rules
            .Where(rule => rule.AccessControlType == AccessControlType.Allow)
            .ToArray();
        var editor = allow.Single(rule => rule.IdentityReference.Value == controller);
        Expect(
            acl.AreAccessRulesProtected
                && acl.GetOwner(typeof(SecurityIdentifier)) is SecurityIdentifier owner
                && owner.IsWellKnown(WellKnownSidType.LocalSystemSid)
                && allow.Length == 2
                && editor.PipeAccessRights
                    == (PipeAccessRights.ReadWrite | PipeAccessRights.Synchronize)
                && !editor.PipeAccessRights.HasFlag(PipeAccessRights.CreateNewInstance)
                && rules.Count(rule => rule.AccessControlType == AccessControlType.Deny) == 2,
            "the controller can inspect the server and exchange messages but cannot create a server"
        );

        var current = new RouterHeartbeat(
            "ON",
            "READY",
            new string('A', 16),
            new string('B', 32),
            1
        );
        var target = BrokerTarget.Capture(current);
        Expect(
            target.ValidFor("pause")
                && target.ValidFor("router-update")
                && target.ValidFor("off")
                && !target.ValidFor("resume")
                && !target.ValidFor("keep")
                && (target with { State = "DIRECT" }).ValidFor("resume")
                && (target with { Mode = "TRIAL" }).ValidFor("keep")
                && !(target with { Mode = "TRIAL" }).ValidFor("router-update")
                && !(target with { Launch = "../" }).ValidFor("pause")
                && new BrokerTarget("SEALED", "", "", "").ValidFor("off"),
            "only a compatible stable live session may be modified"
        );
        Expect(
            target == BrokerTarget.Capture(current with { Sequence = 2 })
                && target != BrokerTarget.Capture(current with { Launch = new string('C', 32) })
                && target != BrokerTarget.Capture(current with { State = "DIRECT" })
                && target != BrokerTarget.Capture(current with { Revision = new string('D', 16) }),
            "queued commands bind to the launch, revision and pause state, independent of drafts"
        );

        var approval = ApplyReview
            .Capture(new string('C', 64), new string('D', 16), current)
            .Encode();
        foreach (
            string action in new[]
            {
                "apply",
                "dns-update",
                "trial",
                "on",
                "rules-apply",
                "rules-dry",
            }
        )
            Expect(
                new BrokerRequest(action, approval).Valid()
                    && !new BrokerRequest(action).Valid()
                    && !new BrokerRequest(action, approval + ".extra").Valid()
                    && !new BrokerRequest(action, approval, Expected: target).Valid()
                    && !new BrokerRequest(action, approval, "installer").Valid(),
                "strict reviewed command " + action
            );
        foreach (string action in new[] { "pause", "off", "resume", "keep", "router-update" })
            Expect(
                !new BrokerRequest(action).Valid() && !new BrokerRequest(action, approval).Valid(),
                "a saved policy must not stand in for a live router target"
            );
        foreach (
            string action in new[]
            {
                "clear-cache",
                "check",
                "verify",
                "install",
                "early-updates-on",
                "early-updates-off",
                "revoke",
                "zapret-enable",
                "zapret-disable",
                "zapret-retry",
                "zapret-update",
                "zapret-remove",
            }
        )
            Expect(
                new BrokerRequest(action).Valid()
                    && !new BrokerRequest(action, approval).Valid()
                    && !new BrokerRequest(action, Update: "file").Valid()
                    && !new BrokerRequest(action, Expected: target).Valid(),
                "fixed operation " + action
            );
        foreach (
            string action in new[]
            {
                "rescue",
                "repair",
                "controls",
                "rule-controls",
                "revoke-rules",
                "admin-on",
                "rules",
                "start",
                "cmd.exe",
                "apply --plan",
                "zapret-custom",
                "pause ",
                "on\0",
                "",
            }
        )
            Expect(
                !new BrokerRequest(action).Valid() && !new BrokerRequest(action, approval).Valid(),
                "service has no arbitrary program, recovery or permission-grant operation"
            );
        foreach (
            string action in new[]
            {
                "on",
                "apply",
                "router-update",
                "controls",
                "rule-controls",
                "revoke",
                "zapret-enable",
            }
        )
            Expect(
                Machine.Admin(action) == 87 && Machine.Admin(action, controller, approval) == 87,
                "no elevation fallback for " + action
            );

        BrokerRequest Read(string json, int? length = null)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            using var input = new MemoryStream();
            input.Write(BitConverter.GetBytes(length ?? bytes.Length));
            input.Write(bytes);
            input.Position = 0;
            return BrokerServer.ReadRequest(input, default).GetAwaiter().GetResult();
        }
        var request = new BrokerRequest("pause", Expected: target);
        Expect(
            Read(JsonSerializer.Serialize(request)) == request,
            "router target survives transport"
        );
        foreach (
            int count in new[] { int.MinValue, -1, 0, BrokerServer.RequestLimit + 1, int.MaxValue }
        )
            Fails<InvalidDataException>(
                () => Read("", count),
                "reject oversized or empty frames before allocation"
            );
        Fails<EndOfStreamException>(() => Read("{}", 10), "partial request cannot reach dispatch");
        Fails<InvalidDataException>(() => Read("null"), "reject absent command");
        Fails<InvalidDataException>(() => Read("{}"), "reject absent action");
        foreach (
            var json in new[]
            {
                """{"Action":"check","Action":"revoke"}""",
                """{"Action":"check","Sid":"S-1-5-18"}""",
                """{"Action":"check","Arguments":["setup"]}""",
                """{"Action":"apply","Config":{"outbounds":[]}}""",
                """{"Action":"install-update","Path":"C:\\tmp\\setup.exe"}""",
                """{"Action":"pause","Expected":{"Revision":"A","Revision":"B"}}""",
            }
        )
            Fails<JsonException>(() => Read(json), "reject ambiguous or unexpected fields");
        CheckControllerPipe(request).GetAwaiter().GetResult();
    }

    // Exercise actual pipe impersonation with a random user-only pipe. Never
    // connect to the machine service or touch the real controller setting.
    static async Task CheckControllerPipe(BrokerRequest request)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var current = WindowsIdentity.GetCurrent();
        string sid = current.User!.Value;
        var name = "Happy.test." + Guid.NewGuid().ToString("N");
        using var server = new NamedPipeServerStream(
            name,
            PipeDirection.InOut,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.FirstPipeInstance | PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly,
            65536,
            4096
        );
        using var client = new NamedPipeClientStream(
            ".",
            name,
            PipeAccessRights.ReadWrite | PipeAccessRights.Synchronize,
            PipeOptions.Asynchronous,
            TokenImpersonationLevel.Impersonation,
            HandleInheritability.None
        );
        var accept = server.WaitForConnectionAsync(timeout.Token);
        await client.ConnectAsync(timeout.Token);
        await accept;
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(request);
        byte[] word = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(word, payload.Length);
        var receive = BrokerServer.ReadRequest(server, timeout.Token);
        await client.WriteAsync(word, timeout.Token);
        await client.WriteAsync(payload, timeout.Token);
        Expect(await receive == request, "read a complete local request");
        if (BrokerServer.Authorized(current, sid))
        {
            using var identity = BrokerServer.Authenticate(server, sid);
            Expect(
                identity.User?.Value == sid && !BrokerServer.Authorized(identity, null),
                "recheck a real caller token following revocation"
            );
        }
        Fails<UnauthorizedAccessException>(
            () => BrokerServer.Authenticate(server, null),
            "a pipe opened before revocation cannot authorize another command"
        );
    }
}
