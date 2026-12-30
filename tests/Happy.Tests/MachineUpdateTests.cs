using System.IO.Pipes;
using Happy.Desktop;

namespace Happy.Tests;

internal static partial class Tests
{
    static void TestMachineUpdate(
        Version installed,
        byte[] content,
        Func<AppRelease> first,
        Func<AppRelease> second
    )
    {
        var offer = first();
        var ticket = Guid.NewGuid().ToString("N");
        var target = new UpdateTarget(offer.Version, offer.Size, offer.Hash, ticket);
        Expect(UpdateTarget.Parse(target.Encode()) == target, "typed installer request round trip");
        foreach (
            var invalid in new[]
            {
                target.Encode() + "|/DIR=C:\\Other",
                target.Encode().Replace(ticket, "../Happy"),
                target.Encode().Replace(offer.Hash, "other"),
                target.Encode().Replace("1.3.3", "1.3.3.0"),
                (target with { Size = 0 }).Encode(),
                (target with { Size = AppRelease.MaxBytes + 1L }).Encode(),
            }
        )
            Fails<InvalidDataException>(
                () => UpdateTarget.Parse(invalid),
                "invalid update metadata"
            );
        var now = DateTimeOffset.UtcNow;
        foreach (
            var changed in new AppRelease?[]
            {
                null,
                second(),
                offer with
                {
                    Commit = null,
                },
                offer with
                {
                    TagObject = null,
                },
                offer with
                {
                    Hash = new string('0', 64),
                },
                offer with
                {
                    Size = offer.Size + 1,
                },
                offer with
                {
                    AvailableAt = now.AddHours(1),
                },
                offer with
                {
                    Published = now.AddMinutes(-1),
                },
            }
        )
            Fails<InvalidDataException>(
                () => target.Check(changed, installed, false, now),
                "require fresh signed evidence for this exact available release"
            );

        using var ready = EditorReservation.Acknowledgment(out var consent);
        using var approval = EditorReservation.Approval(consent);
        Expect(
            !UpdateHandoff.ApprovedExit(consent, () => ready.WaitOne(0)),
            "an unrelated editor exit after cancellation never authorizes an update"
        );
        Expect(
            UpdateHandoff.ApprovedExit(consent, () => approval.Set())
                && !UpdateHandoff.ApprovedExit(consent, () => true),
            "the helper consumes exactly one live editor approval"
        );
        using var done = UpdateHandoff.ResultEvent(ticket, false);
        using var success = UpdateHandoff.ResultEvent(ticket, true);
        Expect(
            done.Set() && done.WaitOne(0) && !success.WaitOne(0),
            "completion of failed Setup is distinct from success"
        );
        Fails<IOException>(
            () => UpdateHandoff.ResultEvent(ticket, false).Dispose(),
            "event collision"
        );

        var stage = Directory.CreateTempSubdirectory("Happy service update ");
        try
        {
            string folder = MachineUpdate.ProtectedFolder(Path.Combine(stage.FullName, "Update"));
            Expect(MachineUpdate.ProtectedFolder(folder) == folder, "reuse only protected staging");
            Fails<UnauthorizedAccessException>(
                () => MachineUpdate.ProtectedFolder(stage.FullName),
                "reject a pre-existing directory with inherited permissions"
            );
            string package = Path.Combine(folder, "Happy-Setup.exe");
            string pending = Path.Combine(folder, "pending.bin");
            int launches = 0;
            var current = installed;
            int Dispatch(
                Stream pipe,
                Func<AppRelease> discover,
                bool revoked = false,
                bool replaced = false,
                CancellationToken token = default
            )
            {
                bool authorized = false;
                return MachineUpdate
                    .Stage(
                        target,
                        pipe,
                        folder,
                        _ => Task.FromResult<AppRelease?>(discover()),
                        launch =>
                        {
                            if (revoked)
                                return 5;
                            if (replaced)
                                current = target.Version;
                            authorized = true;
                            return launch();
                        },
                        () => current,
                        () => false,
                        (path, version) =>
                        {
                            Expect(
                                path == pending && target.Version == version,
                                "check the identity of the verified installer before consent"
                            );
                            Fails<InvalidDataException>(
                                () => MachineUpdate.CheckProduct(path, version),
                                "the synthetic payload is not a real Happy installer"
                            );
                        },
                        start =>
                        {
                            Expect(
                                authorized
                                    && !start.UseShellExecute
                                    && start.WorkingDirectory == folder
                                    && start.FileName == package
                                    && start.ArgumentList.SequenceEqual([
                                        "/VERYSILENT",
                                        "/NORESTART",
                                        "/SUPPRESSMSGBOXES",
                                        "/SP-",
                                        "/HAPPYMACHINE=1",
                                        "/HAPPYDISPATCH=" + ticket,
                                    ]),
                                "only fixed unattended options on the verified machine copy"
                            );
                            Expect(
                                File.ReadAllBytes(package).SequenceEqual(content),
                                "the machine copy matches the signed package"
                            );
                            Fails<IOException>(
                                () => File.WriteAllBytes(package, [1]),
                                "the installer remains read-locked through process creation"
                            );
                            launches++;
                            current = target.Version;
                            return 0;
                        },
                        token
                    )
                    .GetAwaiter()
                    .GetResult();
            }

            // Exercise both ends of the real duplex protocol without installing
            // a service, running an installer, or using the release signing key.
            int Exchange(
                Func<AppRelease> discover,
                bool revoked = false,
                bool replaced = false,
                bool cancelled = false
            )
            {
                string pipeName = "Happy.Tests.Update." + Guid.NewGuid().ToString("N");
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                using var server = new NamedPipeServerStream(
                    pipeName,
                    PipeDirection.InOut,
                    1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly
                );
                var upload = Task.Run(async () =>
                {
                    using var client = new NamedPipeClientStream(
                        ".",
                        pipeName,
                        PipeDirection.InOut,
                        PipeOptions.Asynchronous
                    );
                    await client.ConnectAsync(deadline.Token);
                    using var cache = new MemoryStream(content);
                    try
                    {
                        await UpdateHandoff.Upload(
                            cache,
                            client,
                            () =>
                            {
                                if (cancelled)
                                    throw new OperationCanceledException();
                            },
                            deadline.Token
                        );
                        client.WaitForPipeDrain();
                    }
                    catch (OperationCanceledException) when (cancelled) { }
                });
                server.WaitForConnectionAsync(deadline.Token).GetAwaiter().GetResult();
                try
                {
                    return Dispatch(server, discover, revoked, replaced, deadline.Token);
                }
                finally
                {
                    upload.GetAwaiter().GetResult();
                }
            }

            File.WriteAllText(pending, "interrupted transfer");
            using var truncated = new MemoryStream(content[..^1]);
            Fails<EndOfStreamException>(() => Dispatch(truncated, first), "truncated package");
            byte[] corrupt = [.. content];
            corrupt[0] ^= 1;
            using var altered = new MemoryStream(corrupt);
            Fails<InvalidDataException>(() => Dispatch(altered, first), "substituted installer");
            Fails<EndOfStreamException>(
                () => Exchange(first, cancelled: true),
                "disconnected helper cannot commit"
            );
            Expect(!File.Exists(pending) && !File.Exists(package), "discard unapproved staging");
            Expect(Exchange(first, revoked: true) == 5, "recheck revocation after transfer");
            Fails<InvalidDataException>(
                () => Exchange(first, replaced: true),
                "recheck the installed version at launch"
            );
            Expect(launches == 0, "no launch on a failed handoff");
            current = installed;
            Expect(Exchange(first) == 0 && launches == 1, "first signed update");
            var next = second();
            target = target with { Version = next.Version };
            Expect(
                Exchange(second) == 0 && launches == 2,
                "second signed update reuses protected staging"
            );
            target = target with { Version = offer.Version };
            using var replay = new MemoryStream(content);
            Fails<InvalidDataException>(() => Dispatch(replay, first), "reject a signed downgrade");
            Expect(!File.Exists(pending) && launches == 2, "replay leaves no executable request");
        }
        finally
        {
            stage.Delete(true);
        }
    }
}
