using System.Net.Http;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;

namespace Happy.Platform;

static partial class Machine
{
    public static string Root =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "RouteLock"
        );
    static string Private => Path.Combine(Root, "Private");
    static string Guard => Path.Combine(Root, "Guard.exe");
    static string SwitchPath => Path.Combine(Root, "Switch.exe");
    static string LogOwner => Path.Combine(Private, "logs.sid");
    static string RuleMarker => Path.Combine(Root, "rules.ready");
    static string ReadyFile => Path.Combine(Root, "ready.txt");
    static string ScopeFile => Path.Combine(Private, "rules.scope");
    internal static bool RulesEnabled => File.Exists(RuleMarker);
    static string Config => Path.Combine(Private, "config.bin");
    public static string StateFile => Path.Combine(Root, "status.txt");
    public static string InstallLog => Path.Combine(PolicyStore.Home, "setup-status.txt");
    public static bool Installed => File.Exists(Guard) && File.Exists(ReadyFile);

    internal const string ScopedUpdateMessage =
        "Update the router or reconnect Happy before applying app or account rules.";

    // These engines support scoped edits before an upgrade and after rollback.
    // Two builds with identical Guard binaries can still have different engines.
    static readonly string[] PreviousScopedEngines =
    [
        RouterVersion.Zapret132,
        RouterVersion.BeforeZapret,
    ];

    internal static (bool UpdateAvailable, bool ScopedReady) RouterSupport(
        string guard,
        string engine,
        bool userDefaults
    )
    {
        bool currentGuard = guard == Native.Hash;
        bool observer = currentGuard || ObserverHashes.Contains(guard);
        bool compatible = observer || guard is PreviousGuard or ReplacementGuard;
        bool scoped = engine == Engine.Hash || PreviousScopedEngines.Contains(engine);
        // The first SID-aware Guard predates account defaults.
        bool supportsDefaults =
            currentGuard
            || guard
                is LocalObserver130
                    or LocalObserverLan
                    or LocalObserverDualStack
                    or LocalObserver131
                    or LocalObserver132
                    or LocalObserver140
            || PublishedRouters.Any(build => build.Guard == guard && build.AccountDefaults);
        return (
            compatible && (!currentGuard || engine != Engine.Hash),
            scoped && observer && (!userDefaults || supportsDefaults)
        );
    }

    // Private is inaccessible to the editor. The protected public marker is
    // written last, after the engine and any authorized worker are in place.
    internal static (bool UpdateAvailable, bool ScopedReady) RouterStatus(bool userDefaults = false)
    {
        try
        {
            using var guard = File.OpenRead(Guard);
            return RouterSupport(
                Convert.ToHexString(SHA256.HashData(guard)),
                File.Exists(ReadyFile) ? File.ReadAllText(ReadyFile) : "",
                userDefaults
            );
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return default;
        }
    }

    internal static bool RequiresScopedRouter(Policy policy) =>
        CompiledPolicy.NeedsCurrentRouter(policy.UserDefaults.Count, policy.EnabledPersonalRules());

    internal static bool RouterUpdateAvailable => RouterStatus().UpdateAvailable;

    internal static bool MissingScopedRouter(Policy policy) =>
        RequiresScopedRouter(policy) && !RouterStatus(policy.UserDefaults.Count > 0).ScopedReady;

    public record Counts(uint Missing, uint Dns, uint Denied, uint Reset, uint Timeout);

    static RouterHeartbeat Heartbeat() => RouterHeartbeat.Read(StateFile, out _);

    internal static ApplyReview Review(Policy snapshot, string target) =>
        ApplyReview.Capture(PolicyStore.ReviewToken(snapshot), target, Heartbeat());

    internal static string AppliedRevision(string expected)
    {
        var status = Heartbeat();
        if (
            status.Mode is not ("ON" or "TRIAL")
            || status.State is not ("READY" or "DIRECT")
            || status.Revision != expected
        )
            throw new IOException(
                "The active configuration changed. Review the current settings and try again."
            );
        return status.Revision;
    }

    static RouterHeartbeat ReadStatus(out string[] fields)
    {
        if (File.Exists(StateFile))
            return RouterHeartbeat.Read(StateFile, out fields);
        fields = [];
        return new(Installed ? "IDLE" : "NEW", "", "", "", 0);
    }

    internal static RouterHeartbeat RefreshStatus() => ReadStatus(out _);

    public static (string Mode, string State, int Seconds, string Rev, Counts? Totals) State()
    {
        var status = ReadStatus(out var s);
        Counts? totals = null;
        if (
            s.Length >= 9
            && uint.TryParse(s[4], out var missing)
            && uint.TryParse(s[5], out var dns)
            && uint.TryParse(s[6], out var denied)
            && uint.TryParse(s[7], out var reset)
            && uint.TryParse(s[8], out var timeout)
        )
            totals = new(missing, dns, denied, reset, timeout);
        return (
            status.Mode,
            status.State,
            int.TryParse(s.ElementAtOrDefault(2), out var n) ? n : 0,
            status.Revision,
            totals
        );
    }

    static void Secure()
    {
        Directory.CreateDirectory(Root);
        if (File.GetAttributes(Root).HasFlag(FileAttributes.ReparsePoint))
            throw new Exception("Unexpected installation folder.");
        var acl = new DirectorySecurity();
        acl.SetAccessRuleProtection(true, false);
        foreach (
            var sid in new[]
            {
                WellKnownSidType.BuiltinAdministratorsSid,
                WellKnownSidType.LocalSystemSid,
            }
        )
            acl.AddAccessRule(
                new FileSystemAccessRule(
                    new SecurityIdentifier(sid, null),
                    FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                    PropagationFlags.None,
                    AccessControlType.Allow
                )
            );
        var folder = new DirectoryInfo(Private);
        if (folder.Exists && folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new Exception("Invalid service folder.");
        if (!folder.Exists)
            folder.Create(acl);
        else
            folder.SetAccessControl(acl);
    }

    // Setup replaces the editor independently of the machine service. These builds
    // use the same control protocol. Only accept their exact hashes in Program Files.
    // Copy() still requires the current build's hash for every newly provisioned file.
    // The GitHub Windows runner and local MSVC build have different image hashes.
    // Each published pair was checked against the installer named by its digest.
    // Only add builds with the compatible switch protocol and observation stream.
    internal sealed record PublishedRouter(
        string Version,
        string Installer,
        string Guard,
        string Switch,
        bool AccountDefaults
    );

    internal static readonly PublishedRouter[] PublishedRouters =
    [
        new(
            "1.3.2",
            "5799F8ABCC5CC82E6E5EF3882205B399BFC20D4ABEC90457DFFEACFBE359E49E",
            "81E53A4DB4621BB18FA171987E0D996BC37BD6C30BF61526905931D7CC918800",
            "0D3DC4503E37C1F9CE707DCBBAEB98CCDABD4F17C55D4DA1C7BDA62CBF75ED22",
            AccountDefaults: true
        ),
        new(
            "1.3.1",
            "46B4AE6CAB9A112A9183BFBFF00416158BD739722C3EB783C35918814743A3D9",
            "C59C1C7290604DBEFF617221AF3F50533AAAE4F4722B1A7831DF11A5C45D7000",
            "0B57621F1F3EAF6FFA49FD1044DE75486E876CF061489B11CA855B89F8870AAB",
            AccountDefaults: true
        ),
        new(
            "1.3.0",
            "542C950CEA501D2A66B814644A51A0B9AD6AFDD5F1BA8C401407EC633D1F0524",
            "ABCAFDF2813CD7B4143DB159A30E8E9B154CC3427247DE4BD56167D0DF82ED07",
            "22173425B07581EBE8DAE0A502B910345D2A6C162B0C7A5E0557D14340FE6FF3",
            AccountDefaults: true
        ),
        new(
            "1.2.1",
            "4FBF4DF6E19B07D4451E5FC429C28347862E06515AF00FC92CFA7B53766641F6",
            "003C37BFF020F5614CAA6869C8FCDB5EE0E99EF6A51CD4AF5DB19860C1A4ED90",
            "F0E3AE7825E492D24414093D0F3E15B5737D4E5F39D6FA1F924158F4108A2D7A",
            AccountDefaults: false
        ),
    ];
    internal const string LocalObserver140 =
        "D12B6A6BE8BD07438BE7CCE97843D164ED76794B0FBE09C4FAE927F9F2C349E6";
    internal const string LocalObserver132 =
        "804DB156D5E19A007C5F39D51E802B27BCBACEB81F0A996A0045922846FD2BC3";
    internal const string LocalSwitch132 =
        "F7C6AFCABBE39116F5A6B2779010EBCA31C82B74E2AD1660856C79F12979AE43";
    internal const string LocalObserver131 =
        "027B8215B908E8019387A6395892C28DB6ED1143686D5B333EB2D1F606F015CD";
    internal const string LocalObserverDualStack =
        "D72134FBCD2EA9213D1D11FC0805D751513D1D1283FF1CA50915FBDA42E062D7";
    internal const string LocalObserverLan =
        "DBAAC27DF0BC9E4D5200388D73AA4FE13CFA4DD5ECC58A6DC902D4A64348B1CB";
    internal const string LocalObserver130 =
        "6AA14987903A2C7539C79837C2489660F122FD936294D4521F0FCE2D4555197F";
    const string LocalObserver121 =
        "5B12111430223819F94C6A409105E2E42E24D201B62C13E90C8BE84385AFAB1B";
    const string FirstObserver = "1C2760BAC45EBCEC662449050FF18222D05F0FAD046A058C6C9A88B8CD27AEA3";
    const string FirstAccountObserver =
        "3586E705E689F4B6D87DB74B83ACA5EAFDAE1E2000727651CE74F32CAB4B15EA";
    const string Observer110 = "59B0649AD9D1A604204055C82709B9A8204E3183EF4C91D31B4C87BFC1834D75";
    const string LocalObserver110 =
        "CB208568254AD8CC4559FAD973ADD04A294495A7334AD6BAA3F748CD685E4733";
    const string PreviousGuard = "FCBEFB92DB2683826CF7C161BD9DDD03A8375AFEA691A34A911165EA6F4CFF79";
    const string ReplacementGuard =
        "67BB2098D2E65F7E018B794465F20D355D1434E9D7F7CD9692943A0862EDDC91";

    static readonly string[] ObserverHashes =
    [
        .. PublishedRouters.Select(build => build.Guard),
        LocalObserver140,
        LocalObserver132,
        LocalObserver131,
        LocalObserverDualStack,
        LocalObserverLan,
        LocalObserver130,
        LocalObserver121,
        FirstAccountObserver,
        Observer110,
        LocalObserver110,
        FirstObserver,
    ];

    static void VerifyInstalledGuard() =>
        Engine.Verify(Guard, Native.Hash, [.. ObserverHashes, PreviousGuard, ReplacementGuard]);

    internal static bool NeedsRouterUpdate()
    {
        try
        {
            Engine.Verify(Guard, PreviousGuard, ReplacementGuard);
            return true;
        }
        catch
        {
            return false;
        }
    }

    static int RunGuard(string command)
    {
        // The previous installed service is still usable for recovery before the first new trial.
        try
        {
            VerifyInstalledGuard();
        }
        catch when (command == "rescue")
        {
            try
            {
                Engine.Verify(
                    Guard,
                    "428F0A18CCEDDEF5EE66C907DF16D0586D50FBF0FF1AA8A99CAC0884FD89A8C0"
                );
            }
            catch
            {
                Engine.Verify(
                    Guard,
                    "F347371AB9301B9AFF5A910F616CD192216258E800CF4CA4DE0BE68EA640B154"
                );
            }
        }
        using var proc = Process.Start(
            new ProcessStartInfo(Guard, command)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Root,
            }
        )!;
        if (!proc.WaitForExit(35000))
            throw new Exception(
                "Windows did not respond. Check status and use Emergency unlock if needed."
            );
        return proc.ExitCode;
    }

    // The broker holds the configuration mutex. No permission to start the
    // legacy Switch service is needed or granted to an editor.
    static int StartRouter(string revision)
    {
        if (!RuleUpdate.Hex(revision, 16))
            return 87;
        Engine.Verify(SwitchPath, Native.SwitchHash);
        using var proc = Process.Start(
            new ProcessStartInfo(SwitchPath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Root,
                ArgumentList = { "admin-on", revision },
            }
        )!;
        if (!proc.WaitForExit(40000))
            throw new IOException(
                "Switch timed out. Check the current status before trying again."
            );
        return proc.ExitCode;
    }

    internal static bool ControlsEnabled()
    {
        try
        {
            using var account = WindowsIdentity.GetCurrent();
            return BrokerServer.Authorized(account, BrokerServer.ControllerSid())
                && Broker.SendAsync(new("check")).GetAwaiter().GetResult() == 0;
        }
        catch
        {
            return false;
        }
    }

    internal static int VerifyControls() =>
        Broker.SendAsync(new("verify")).GetAwaiter().GetResult();

    internal static bool Routine(string action) => action is "on" or "off" or "pause" or "resume";

    internal static string? ToggleAction(string mode) =>
        mode switch
        {
            "ON" or "SEALED" or "TRIAL" => "off",
            "IDLE" or "OFF" or "NEW" => "on",
            _ => null,
        };

    internal static bool Reached(
        string action,
        string mode,
        string state,
        string active,
        string expected
    ) =>
        action switch
        {
            "on" or "resume" => mode == "ON" && state == "READY" && active == expected,
            "pause" => mode == "ON" && state == "DIRECT" && active == expected,
            "off" => mode == "OFF",
            _ => false,
        };

    // Scoped rule edits can use an older observer, but a new connection
    // needs the current Guard to capture on-link destinations.
    internal static bool CanReuseRouter((bool UpdateAvailable, bool ScopedReady) status) =>
        status.ScopedReady && !status.UpdateAvailable;

    internal static async Task<bool> Power(string action, string revision, ApplyReview? review)
    {
        if (!Routine(action))
            throw new ArgumentException("Unknown switch action.");
        if (action is "on" or "resume" && Engine.OtherTunnelActive())
            throw new Exception("Disconnect the other VPN before connecting with Happy.");
        if (action == "on" && review?.Target != revision)
            throw new IOException(PolicyStore.ChangedMessage);
        var request = Command(action, review);
        if (request.Expected is { } active)
            revision = active.Revision;
        await Request(request);
        for (int i = 0; i < 60; i++)
        {
            var s = State();
            if (Reached(action, s.Mode, s.State, s.Rev, revision))
                return true;
            await Task.Delay(250);
        }
        throw new Exception("Could not confirm the requested state.");
    }

    static bool HasObserver()
    {
        try
        {
            Engine.Verify(Guard, Native.Hash, ObserverHashes);
            return true;
        }
        catch
        {
            return false;
        }
    }

    static void Copy(string name, string dest, string hash)
    {
        var source = Path.Combine(Engine.Here, name);
        Engine.Verify(source, hash);
        var t = Path.Combine(dest, name);
        if (File.Exists(t))
        {
            using var stream = File.OpenRead(t);
            if (Convert.ToHexString(SHA256.HashData(stream)) == hash)
                return;
        }
        var tmp = Path.Combine(dest, Guid.NewGuid().ToString("N") + ".tmp");
        File.Copy(source, tmp);
        Engine.Verify(tmp, hash);
        File.Move(tmp, t, true);
    }

    static string PingFile => Path.Combine(Root, "ping.bin");

    internal static PingGateway? ReadPingGateway()
    {
        try
        {
            var data = ProtectedData.Unprotect(
                File.ReadAllBytes(PingFile),
                null,
                DataProtectionScope.CurrentUser
            );
            try
            {
                var gateway = JsonSerializer.Deserialize<PingGateway>(data);
                return
                    gateway is { Port: > 0 and <= 65535, Password: not null }
                    && RuleUpdate.Hex(gateway.Password, 64)
                    ? gateway
                    : null;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(data);
            }
        }
        catch (Exception e)
            when (e
                    is IOException
                        or CryptographicException
                        or UnauthorizedAccessException
                        or JsonException
            )
        {
            return null;
        }
    }

    static void SavePingGateway(PingGateway? gateway, WindowsIdentity caller)
    {
        if (gateway == null)
        {
            File.Delete(PingFile);
            return;
        }
        // Only the account that approved the profiles may use this local listener.
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(gateway);
        try
        {
            string tmp = Path.Combine(Root, Guid.NewGuid().ToString("N") + ".tmp");
            File.WriteAllBytes(
                tmp,
                WindowsIdentity.RunImpersonated(caller.AccessToken, () =>
                    ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser)
                )
            );
            File.Move(tmp, PingFile, true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(data);
        }
    }

    static bool CurrentRuleWorker()
    {
        using var worker = File.OpenRead(Path.Combine(Private, "RuleHost.dll"));
        return Convert.ToHexString(SHA256.HashData(worker)) == RuleHashes.Files["RuleHost.dll"];
    }

    static byte[] CompileConfig(
        CompiledPolicy plan,
        out PingGateway? gateway,
        out string scope,
        bool provisioning = false
    )
    {
        gateway = plan.HasTcpPing ? PingGateway.Create() : null;
        // Older guards only drain errors on the watchdog tick.
        bool observe = provisioning || HasObserver();
        var active = Engine.Plan(plan, ping: gateway, observeTraffic: observe);
        var direct = Engine.Plan(plan, true, observeTraffic: observe);
        Engine.Check(active);
        Engine.Check(direct);
        scope = plan.Scope;
        // Provisioning installs the new worker. An older live worker still needs a bare digest.
        if (provisioning || RulesEnabled && CurrentRuleWorker())
            scope = new RuleUpdate.Boundary(active.EditableStart, direct.EditableStart).Stamp(
                scope
            );
        var config = Encoding.UTF8.GetBytes(
            plan.Revision
                + "\n"
                + active.Router
                + "\n"
                + direct.Router
                + "\n"
                + active.Compatibility
        );
        try
        {
            if (config.Length > 15990000)
                throw new Exception("Service configuration too large.");
            return ProtectedData.Protect(config, null, DataProtectionScope.LocalMachine);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(config);
        }
    }

    const string ProbeHost = "www.gstatic.com";

    static bool Ready(string revision)
    {
        var s = State();
        return s.Mode == "ON" && s.State == "READY" && s.Rev == revision;
    }

    internal static bool PoolsMatch(IPAddress[] addresses, bool updated)
    {
        var v4 = Rule.Net(updated ? Engine.SyntheticV4 : Engine.RetiredV4);
        var v6 = Rule.Net(updated ? Engine.SyntheticV6 : Engine.RetiredV6);
        return addresses.Any(v4.Contains)
            && addresses.Any(v6.Contains)
            && addresses.All(ip => v4.Contains(ip) || v6.Contains(ip));
    }

    // Test the live tunnel with a new connection, never a proxy or a physical interface override.
    static bool Healthy(string revision, bool updated)
    {
        try
        {
            if (!Ready(revision))
                return false;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var addresses = Dns.GetHostAddressesAsync(ProbeHost, timeout.Token)
                .WaitAsync(timeout.Token)
                .GetAwaiter()
                .GetResult();
            if (!PoolsMatch(addresses, updated))
                return false;
            using var c = new HttpClient(
                new HttpClientHandler
                {
                    UseProxy = false,
                    UseCookies = false,
                    AllowAutoRedirect = false,
                }
            );
            using var response = c.GetAsync(
                    "https://" + ProbeHost + "/generate_204",
                    HttpCompletionOption.ResponseHeadersRead,
                    timeout.Token
                )
                .WaitAsync(timeout.Token)
                .GetAwaiter()
                .GetResult();
            return response.StatusCode == HttpStatusCode.NoContent && Ready(revision);
        }
        catch
        {
            return false;
        }
    }

    internal static bool Preflight(Func<bool> ready, Func<bool> probe, Action wait)
    {
        for (int i = 0; i < 3; i++)
        {
            if (!ready())
                return false;
            if (probe())
                return true;
            if (i < 2)
                wait();
        }
        return false;
    }

    internal static bool CanUpdate(Policy p)
    {
        var revision = p.Id;
        using var account = WindowsIdentity.GetCurrent();
        var userSid = account.User?.Value;
        var fallback = p.DefaultFor(userSid);
        return p.Profiles.ContainsKey(fallback)
            && p.Lookup(Path.Combine(Engine.Here, "Happy.exe"), ProbeHost, userSid) == fallback
            && Preflight(
                () => Ready(revision) && !Engine.OtherTunnelActive(),
                () => Healthy(revision, false),
                () => Thread.Sleep(800)
            );
    }

    static bool ReloadAndVerify(string revision, bool updated, WindowsIdentity caller)
    {
        if (RunGuard("apply") != 0)
            return false;
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < TimeSpan.FromSeconds(25))
        {
            Thread.Sleep(600);
            if (
                WindowsIdentity.RunImpersonated(caller.AccessToken, () =>
                    Healthy(revision, updated)
                )
            )
                return true;
        }
        return false;
    }

    internal const int Unchanged = 7101,
        Restored = 7102,
        RecoveryUnverified = 7103,
        RestoreFailed = 7104;

    // The service stays alive across tunnel restarts, independent of the UI.
    internal static int SwapAndVerify(
        string path,
        byte[] encrypted,
        Func<bool, bool> reload,
        Func<IDisposable>? commit = null
    )
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var backup = temp + ".previous";
        try
        {
            using (
                var f = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)
            )
            {
                f.Write(encrypted);
                f.Flush(true);
            }
            using (commit?.Invoke())
                File.Replace(temp, path, backup);
        }
        catch
        {
            if (File.Exists(backup))
                return RestoreFailed;
            try
            {
                File.Delete(temp);
            }
            catch { }
            return Unchanged;
        }
        bool success = false;
        try
        {
            success = reload(true);
        }
        catch { }
        if (success)
        {
            try
            {
                File.Delete(backup);
            }
            catch { }
            return 0;
        }
        try
        {
            File.Move(backup, path, true);
        }
        catch
        {
            return RestoreFailed;
        }
        try
        {
            if (reload(false))
                return Restored;
        }
        catch { }
        return RecoveryUnverified;
    }

    static void VerifyRouter(bool scoped)
    {
        var path = Path.Combine(Private, Engine.CoreName);
        Engine.Verify(
            path,
            Engine.Hash,
            scoped
                ? PreviousScopedEngines
                : [.. PreviousScopedEngines, RouterVersion.PreviousHash, Engine.LegacyHash]
        );
    }

    static bool StoredRevisionMatches(string previous, bool scoped = false)
    {
        foreach (var path in new[] { Root, Private, Config })
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                return false;
        VerifyInstalledGuard();
        VerifyRouter(scoped);
        Engine.Verify(Path.Combine(Private, Xray.FileName), Xray.Hash);
        byte[] old = ProtectedData.Unprotect(
            File.ReadAllBytes(Config),
            null,
            DataProtectionScope.LocalMachine
        );
        try
        {
            return old.AsSpan().StartsWith(Encoding.ASCII.GetBytes(previous + "\n"));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(old);
        }
    }

    static bool ConfirmReload(
        (string Mode, string State, string Rev) expected,
        RouterHeartbeat previous
    ) => RouterHeartbeat.Confirm(expected, previous, () =>
        {
            Thread.Sleep(350);
            return Heartbeat();
        });

    static bool ReloadRoutes(string mode, string state, string revision)
    {
        var previous = Heartbeat();
        if (previous.Mode is "OFF" or "IDLE" or "NEW" || RunGuard("apply") != 0)
            return false;
        return ConfirmReload((mode, state, revision), previous);
    }

    // The configuration mutex is held until the replacement or its rollback
    // has started. Never authorize the new rule scope against the old config.
    internal static int SwapRoutes(
        string path,
        byte[] encrypted,
        string? scopeFile,
        string scope,
        Func<bool, bool> reload,
        Action publishGateway,
        Func<IDisposable>? commit = null
    )
    {
        string? previousScope = null;
        if (scopeFile != null)
        {
            previousScope = File.ReadAllText(scopeFile);
            File.WriteAllText(scopeFile, "");
        }
        var result = SwapAndVerify(
            path,
            encrypted,
            updated =>
            {
                if (!reload(updated))
                    return false;
                if (updated)
                {
                    if (scopeFile != null)
                        File.WriteAllText(scopeFile, scope);
                    publishGateway();
                }
                return true;
            },
            commit
        );
        if (scopeFile != null && result is Unchanged or Restored or RecoveryUnverified)
            File.WriteAllText(scopeFile, previousScope);
        return result;
    }

    static int ApplyRoutes(
        Policy p,
        CompiledPolicy plan,
        ApplyReview review,
        WindowsIdentity caller
    )
    {
        var before = State();
        if (
            before.Mode is not ("ON" or "TRIAL")
            || before.State is not ("READY" or "DIRECT")
            || !RuleUpdate.Hex(before.Rev, 16)
            || !StoredRevisionMatches(before.Rev, plan.RequiresCurrentRouter)
        )
            return Unchanged;
        var target = plan.Revision;
        if (target == before.Rev)
            return 0;
        var encrypted = CompileConfig(plan, out var gateway, out var scope);
        var current = State();
        if (
            (current.Mode, current.State, current.Rev) != (before.Mode, before.State, before.Rev)
            || (before.State == "DIRECT") != File.Exists(Path.Combine(Private, "pause"))
            || Review(p, target) != review
        )
            return Unchanged;
        return SwapRoutes(
            Config,
            encrypted,
            RulesEnabled ? ScopeFile : null,
            scope,
            updated => ReloadRoutes(before.Mode, before.State, updated ? target : before.Rev),
            () => SavePingGateway(gateway, caller),
            () => LockReviewed(caller, review)
        );
    }

    static int UpdateDns(Policy p, CompiledPolicy plan, ApplyReview review, WindowsIdentity caller)
    {
        try
        {
            var previous = plan.Id;
            var current = plan.Revision;
            if (Ready(current))
                return 0;
            if (!Ready(previous) || File.Exists(Path.Combine(Private, "pause")))
                return Unchanged;
            if (!StoredRevisionMatches(previous, plan.RequiresCurrentRouter))
                return Unchanged;
            var encrypted = CompileConfig(plan, out var gateway, out var scope);
            if (
                !WindowsIdentity.RunImpersonated(caller.AccessToken, () => CanUpdate(p))
                || Review(p, current) != review
                || !Ready(previous)
            )
                return Unchanged;
            return SwapRoutes(
                Config,
                encrypted,
                RulesEnabled ? ScopeFile : null,
                scope,
                updated => ReloadAndVerify(updated ? current : previous, updated, caller),
                () => SavePingGateway(gateway, caller),
                () => LockReviewed(caller, review)
            );
        }
        catch
        {
            return Unchanged;
        }
    }

    const string EarlyUpdatesOn = "early-updates-on";
    const string EarlyUpdatesOff = "early-updates-off";
    const string SettingsKey = @"SOFTWARE\Happy";
    const string EarlyUpdatesValue = "EarlyUpdates";

    static RegistryKey OpenMachineKey() =>
        RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);

    internal static bool EarlyUpdatesEnabled() => EarlyUpdatesEnabled(null);

    internal static bool EarlyUpdatesEnabled(RegistryKey? root)
    {
        try
        {
            using var machine = root == null ? OpenMachineKey() : null;
            using var settings = (root ?? machine!).OpenSubKey(SettingsKey);
            // Registry DWORDs are Int32. Never coerce a string or QWORD to an opt-in.
            return settings?.GetValue(
                EarlyUpdatesValue,
                null,
                RegistryValueOptions.DoNotExpandEnvironmentNames
            )
                is 1;
        }
        catch (Exception ex)
            when (ex
                    is IOException
                        or UnauthorizedAccessException
                        or System.Security.SecurityException
                        or ObjectDisposedException
            )
        {
            return false;
        }
    }

    internal static Task SetEarlyUpdates(bool enabled) =>
        Request(enabled ? EarlyUpdatesOn : EarlyUpdatesOff);

    internal static void SetEarlyUpdates(RegistryKey root, bool enabled)
    {
        using var settings = root.CreateSubKey(SettingsKey);
        settings.SetValue(EarlyUpdatesValue, enabled ? 1 : 0, RegistryValueKind.DWord);
    }

    internal const int ReviewChanged = 7105;

    // The editor may explicitly elevate these recovery operations. Routine
    // actions cannot be retried via an administrator account or a stale CLI.
    public static int Admin(string action, string? requester = null, string? reviewed = null)
    {
        if (requester != null || reviewed != null || action is not ("rescue" or "repair"))
            return 87;
        using var account = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(account).IsInRole(WindowsBuiltInRole.Administrator))
            return 5;
        if (action == "rescue")
            return RunGuard(action);
        return WithConfigurationLock(() =>
            RecoverRouterUpgrade() switch
            {
                0 => Unchanged,
                Restored => 7211,
                var result => result,
            }
        );
    }

    internal static int WithConfigurationLock(Func<int> command)
    {
        using var exclusive = new Mutex(false, @"Global\RouteLock.Configuration");
        try
        {
            if (!exclusive.WaitOne(0))
                return 170;
        }
        catch (AbandonedMutexException) { }
        try
        {
            return command();
        }
        finally
        {
            exclusive.ReleaseMutex();
        }
    }

    // Called under the configuration mutex while disconnected. An empty marker
    // means installed without a reviewed plan. A missing marker forces another
    // approved provision even if a previous config.bin is still present.
    internal static int ProvisionCold(string marker, Func<int> install, Action? commit)
    {
        File.Delete(marker);
        int result = install();
        if (result != 0)
            return result;
        commit?.Invoke();
        string temp = marker + "." + Guid.NewGuid().ToString("N");
        try
        {
            using (
                var file = new FileStream(
                    temp,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None
                )
            )
            {
                if (commit != null)
                    file.Write(Encoding.ASCII.GetBytes(Engine.Hash));
                file.Flush(true);
            }
            File.Move(temp, marker);
            return 0;
        }
        finally
        {
            File.Delete(temp);
        }
    }

    static int InstallCold()
    {
        // Install the marker-aware controller before replacing anything it can launch.
        Copy("Switch.exe", Root, Native.SwitchHash);
        Copy(Engine.CoreName, Private, Engine.Hash);
        Copy(Xray.FileName, Private, Xray.Hash);
        Copy("Guard.exe", Root, Native.Hash);
        int result = RunGuard("install");
        if (result == 0)
            RefreshZapretPackage();
        if (result == 0)
            foreach (var pair in RuleHashes.Files)
                Copy(pair.Key, Private, pair.Value);
        return result;
    }

    static BrokerRequest Command(string action, ApplyReview? review) =>
        BrokerRequest.NeedsTarget(action)
            ? new(action, Expected: BrokerTarget.Capture(Heartbeat()))
            : new(action, review?.Encode());

    public static Task Request(string action, ApplyReview? review = null) =>
        Request(Command(action, review));

    internal static async Task<int> SendRequest(BrokerRequest request)
    {
        try
        {
            return await Broker.SendAsync(request);
        }
        catch (UnauthorizedAccessException)
        {
            return 5;
        }
        catch (Exception e)
            when (e is IOException or TimeoutException or OperationCanceledException)
        {
            throw new IOException(
                "The Happy control service is unavailable. Run Happy Setup to repair it.",
                e
            );
        }
    }

    static async Task<int> Recover(string action)
    {
        if (action is not ("repair" or "rescue"))
            throw new ArgumentException(nameof(action));
        try
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!)
            {
                WorkingDirectory = Engine.Here,
                UseShellExecute = true,
                Verb = "runas",
                ArgumentList = { "--admin", action },
            };
            using var proc = Process.Start(start)!;
            await proc.WaitForExitAsync();
            return proc.ExitCode;
        }
        catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1223)
        {
            throw new OperationCanceledException("Administrator prompt cancelled.", e);
        }
    }

    static async Task Request(BrokerRequest request)
    {
        var action = request.Action;
        int code;
        if (action is "rescue" or "repair")
            code = await Recover(action);
        else
        {
            if (!request.Valid())
                throw new IOException(PolicyStore.ChangedMessage);
            if (
                action is "apply" or "dns-update"
                && await Task.Run(() => MissingScopedRouter(PolicyStore.Load()))
            )
                throw new Exception(ScopedUpdateMessage);
            code = await SendRequest(request);
        }
        if (code == ReviewChanged || code == RuleUpdate.Stale)
            throw new IOException(PolicyStore.ChangedMessage);
        if (code == 5)
            throw new UnauthorizedAccessException(
                "This account does not have permission to control Happy."
            );
        if (code == 170)
            throw new IOException(
                "The router is busy or its state changed. Check Connection and try again."
            );
        if (ZapretAction(action) && code != 0)
            throw new IOException($"Zapret setup failed (0x{code:X8}).");
        if (action is EarlyUpdatesOn or EarlyUpdatesOff && code != 0)
            throw new IOException($"Could not save update settings (0x{code:X8}).");
        if (code == 7210)
            throw new IOException(
                "The router update was interrupted. Use Repair before trying again."
            );
        if (code == 7211)
            throw new IOException(
                "Happy restored the previous router files. Review Connection before trying again."
            );
        if (code == 7212)
            throw new IOException(
                "Account access was removed. Run Happy Setup to remove the old switch service."
            );
        if (action == "repair" && code == Unchanged)
            throw new IOException("There is no pending router recovery.");
        if (action == "router-update" && code != 0)
            throw new Exception(
                code switch
                {
                    Restored => "The router update failed. The previous router is running again.",
                    RecoveryUnverified or RestoreFailed =>
                        "Could not verify router recovery. Check Connection before continuing.",
                    _ => "Could not start the router update. Check Connection and try again.",
                }
            );
        if (action is "apply" or "pause" or "resume" && code is Unchanged or Restored)
            throw new Exception(
                code == Restored
                    ? "Could not apply changes. Previous settings restored."
                    : "Could not apply changes. Check the connection and try again."
            );
        if (code == Unchanged)
            throw new Exception(
                "DNS update skipped. Check that the saved default VPN is active and the Google connectivity check is reachable. No changes were applied."
            );
        if (code == Restored)
            throw new Exception(
                "The DNS update failed its checks. The previous configuration is back online."
            );
        if (code == RecoveryUnverified)
            throw new Exception(
                "Previous settings restored, but the VPN connection could not be verified. Check Connection."
            );
        if (code == RestoreFailed)
            throw new Exception(
                "Configuration recovery failed. Check Connection before continuing. The previous settings were kept in the service folder."
            );
        if (code != 0)
            throw new Exception(
                $"Windows returned 0x{code:X8}. Check the connection status. If internet is blocked, use Emergency unlock."
            );
    }
}
