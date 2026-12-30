using System.Security.Principal;
using System.Windows;

namespace Happy.Desktop;

static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args is ["--broker-service"])
            return Broker.Dispatch(token => BrokerServer.RunAsync(token, MachineUpdate.Install));
        if (args is ["--handoff-update", ..])
            return UpdateHandoff.Run(args);
        if (args is ["--migrate-install"])
            return LegacyInstall.Migrate() ? 0 : 1;
        if (
            args
            is ["--prepare-routing" or "--verify-routing" or "--verify-user", _]
                or ["--import-routing"]
        )
        {
            try
            {
                var folder = Path.Combine(AppContext.BaseDirectory, "Routing");
                if (args[0] == "--verify-user")
                {
                    using var user = WindowsIdentity.GetCurrent();
                    return
                        user.User?.Value == args[1]
                        && !new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator)
                        ? 0
                        : 1;
                }
                if (args[0] == "--verify-routing")
                    return PolicyStore.VerifyRouting(
                        PolicyStore.SharedHome,
                        new SecurityIdentifier(args[1])
                    )
                        ? 0
                        : 1;
                string legacy = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    "Happy Routing"
                );
                if (args[0] == "--prepare-routing")
                    PolicyStore.Prepare(folder, new SecurityIdentifier(args[1]));
                else if (Directory.Exists(legacy))
                    SharedPolicy.ImportShared(legacy, folder);
                else
                {
                    var status = Machine.State();
                    PolicyStore.Migrate(
                        folder,
                        PolicyStore.Home,
                        status.Mode is "NEW" or "OFF" or "IDLE" ? null : status.Rev
                    );
                }
                return 0;
            }
            catch
            {
                return 1;
            }
        }
        if (args is ["--backup-before-install"])
        {
            try
            {
                UserBackups.Capture(PolicyStore.Home, update: true);
                ReleaseNotes.RememberPreviousInstall();
                return 0;
            }
            catch
            {
                return 1;
            }
        }
        if (
            args
            is ["--admin", _]
                or ["--admin", "router-update", _]
                or ["--admin", _, "--review", _]
        )
        {
            try
            {
                return Machine.Admin(
                    args[1],
                    args.ElementAtOrDefault(2),
                    args.ElementAtOrDefault(3)
                );
            }
            catch (Exception e)
            {
                return e.HResult == 0 ? 1 : e.HResult;
            }
        }
        if (args.Length == 1 && args[0] == "--verify-controls")
        {
            try
            {
                var result = Machine.VerifyControls();
                Console.WriteLine("Read-only switch check returned " + result + ".");
                return result;
            }
            catch
            {
                Console.WriteLine("Switch verification unavailable.");
                return 1;
            }
        }
        if (args.Length == 1 && args[0] == "--verify-rules")
        {
            try
            {
                var saved = PolicyStore.Load();
                var review = Machine.Review(saved, Engine.Revision(saved));
                var result = Broker
                    .SendAsync(new BrokerRequest("rules-dry", review.Encode()))
                    .GetAwaiter()
                    .GetResult();
                Console.WriteLine("Read-only rule validation returned " + result + ".");
                return result;
            }
            catch
            {
                Console.WriteLine("Could not run rule verification.");
                return 1;
            }
        }
        if (args.Length == 1 && args[0] == "--check-dns-update")
        {
            try
            {
                if (Machine.CanUpdate(PolicyStore.Load()))
                {
                    Console.WriteLine(
                        "Current router, default VPN HTTPS and dual-stack DNS checks passed."
                    );
                    return 0;
                }
            }
            catch { }
            Console.WriteLine("DNS update preflight unavailable. Nothing was changed.");
            return 4;
        }
        if (args is ["--restore-policy", var number])
        {
            if (!int.TryParse(number, out int slot) || slot is < 1 or > 5)
                return 87;
            try
            {
                UiLanguage.Current.Load();
                var before = PolicyStore.Load();
                if (
                    MessageBox.Show(
                        string.Format(
                            Tr(
                                "Restore shared routing backup {0} for every Windows account? Happy will back up your current settings and leave the running connection unchanged."
                            ),
                            slot
                        ),
                        "Happy",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Question,
                        MessageBoxResult.No
                    ) != MessageBoxResult.Yes
                )
                    return 1223;
                PolicyStore.Restore(slot, before);
                MessageBox.Show(
                    Tr("Backup restored. Review the saved settings before applying."),
                    "Happy"
                );
                return 0;
            }
            catch
            {
                MessageBox.Show(
                    Tr("Could not restore this backup. Review the current settings and try again."),
                    "Happy"
                );
                return 1;
            }
        }
        if (args.Length > 0 && args[0] == "--check-installed")
        {
            try
            {
                var p = PolicyStore.Load();
                var plan = p.Compile();
                // Syntax validation never starts a listener or saves this sample gateway.
                var sample = plan.HasTcpPing ? new PingGateway(49152, new string('0', 64)) : null;
                Engine.Check(Engine.Plan(plan, ping: sample));
                Engine.Check(Engine.Plan(plan, true));
                Engine.Verify(Path.Combine(Engine.Here, "Guard.exe"), Native.Hash);
                Engine.Verify(Path.Combine(Engine.Here, "Switch.exe"), Native.SwitchHash);
                var status = Machine.State();
                Console.WriteLine(
                    "Controller available: "
                        + Machine.ControlsEnabled()
                        + ". Active configuration matches: "
                        + (status.Rev == plan.Revision && !Machine.MissingScopedRouter(p))
                );
                Console.WriteLine(
                    "Validated "
                        + p.Profiles.Count
                        + " encrypted routes, "
                        + p.Rules.Count
                        + " rules, normal and paused engine configuration. Service installed: "
                        + Machine.Installed
                );
                return 0;
            }
            catch
            {
                Console.WriteLine("Local verification failed");
                return 2;
            }
        }
        if (args.Length > 0 && args[0] == "--check-default")
        {
            try
            {
                var p = PolicyStore.Load();
                if (!p.Profiles.ContainsKey(p.DefaultRoute))
                {
                    Console.WriteLine(
                        "The Global default is not a VPN. No connectivity check was sent."
                    );
                    return 3;
                }
                Engine.Probe(p, p.DefaultRoute).GetAwaiter().GetResult();
                Console.WriteLine(
                    "Default route reached HTTPS 204 through isolated loopback proxy."
                );
                return 0;
            }
            catch
            {
                Console.WriteLine("The default VPN could not complete the connectivity check.");
                return 3;
            }
        }
        // Only the interactive editor owns the tray. The separate command-line
        // and elevated actions above must still be able to run while it is open.
        using var wake = new EventWaitHandle(
            false,
            EventResetMode.AutoReset,
            @"Local\Happy.Desktop."
                + System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value,
            out bool first
        );
        bool startHidden = args is [EditorStartup.Argument] or ["--updated-in-tray"];
        if (!first)
        {
            if (!startHidden)
                wake.Set();
            return 0;
        }
        var app = new Application();
        _ = new FocusCues();
        _ = new Hover();
        try
        {
            UiLanguage.Current.Load();
            if (
                BrokerServer.ControllerSid() is { Length: > 0 } controller
                && WindowsIdentity.GetCurrent().User?.Value != controller
            )
            {
                if (!startHidden)
                    MessageBox.Show(
                        Tr(
                            "Only the Windows account selected during setup can open these routing settings."
                        ),
                        "Happy"
                    );
                return 1;
            }
            using var editor = EditorReservation.Enter(PolicyStore.SharedHome);
            if (editor == null)
            {
                if (!startHidden)
                    MessageBox.Show(Tr("Happy is being updated. Try again in a moment."), "Happy");
                return 0;
            }
            LegacyInstall.Migrate();
            EditorStartup.Current.Upgrade();
            var shell = new Shell();
            app.Startup += (_, _) =>
            {
                shell.StartAppUpdates();
                shell.EnableTray(startHidden);
            };
            var activation = ThreadPool.RegisterWaitForSingleObject(
                wake,
                (_, _) => shell.Dispatcher.InvokeAsync(shell.RestoreEditor),
                null,
                Timeout.Infinite,
                false
            );
            using var request = EditorReservation.ListenForExit();
            var installation =
                request == null
                    ? null
                    : ThreadPool.RegisterWaitForSingleObject(
                        request,
                        (_, _) => shell.Dispatcher.InvokeAsync(shell.RequestInstallExit),
                        null,
                        Timeout.Infinite,
                        false
                    );
            try
            {
                return app.Run();
            }
            finally
            {
                installation?.Unregister(null);
                activation.Unregister(null);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                Tr(
                    "The window could not open. Use Happy Emergency Unlock from Start if necessary. Error type "
                ) + ex.GetType().Name,
                "Happy"
            );
            return 1;
        }
    }
}
