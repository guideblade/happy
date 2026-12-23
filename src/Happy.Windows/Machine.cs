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
    const string PowerOnlyHash = "19B41EA10750E57C3A889737C37C125323FB333D1C28869D3347C50BB5D316E1";
    static string RuleMarker => Path.Combine(Root, "rules.ready");
    static string ReadyFile => Path.Combine(Root, "ready.txt");
    static string ScopeFile => Path.Combine(Private, "rules.scope");
    internal static bool RulesEnabled => File.Exists(RuleMarker);
    static string Config => Path.Combine(Private, "config.bin");
    public static string StateFile => Path.Combine(Root, "status.txt");
    public static string InstallLog => Path.Combine(PolicyStore.Home, "setup-status.txt");
    public static bool Installed => File.Exists(Guard) && File.Exists(ReadyFile);

    internal const string ScopedUpdateMessage =
        "Update the router or disconnect and reconnect Happy before applying account-specific rules.";

    // Private is inaccessible to the editor. The protected public marker is
    // written last, after the engine and any authorized worker are in place.
    static bool ScopedRouterReady(bool userDefaults = false)
    {
        try
        {
            if (File.ReadAllText(ReadyFile) != Engine.Hash)
                return false;
            if (!userDefaults)
                return true;
            // The first SID-aware installation used the same router binary,
            // but its Guard and rule worker predate account defaults. Both
            // helpers are provisioned together before writing the marker.
            using var guard = File.OpenRead(Guard);
            return Convert.ToHexString(SHA256.HashData(guard)) == Native.Hash;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static bool RequiresScopedRouter(Policy policy) =>
        policy.UserDefaults.Count > 0 || policy.EnabledPersonalRules().Any(r => r.UserSid != null);

    internal static bool NeedsScopedRouterUpdate(Policy policy) =>
        MissingScopedRouter(policy) && State() is { Mode: "ON", State: "DIRECT" or "READY" };

    internal static bool MissingScopedRouter(Policy policy) =>
        RequiresScopedRouter(policy) && !ScopedRouterReady(policy.UserDefaults.Count > 0);

    public record Counts(uint Missing, uint Dns, uint Denied, uint Reset, uint Timeout);

    public static (string Mode, string State, int Seconds, string Rev, Counts? Totals) State()
    {
        try
        {
            if (!File.Exists(StateFile))
                return (Installed ? "IDLE" : "NEW", "", 0, "", null);
            var s = File.ReadAllText(StateFile).Trim().Split(' ');
            if (
                (s[0] == "ON" || s[0] == "TRIAL")
                && (DateTime.UtcNow - File.GetLastWriteTimeUtc(StateFile)).TotalSeconds > 6
            )
                return ("STALE", "", 0, "", null);
            Counts? totals = null;
            if (
                s.Length == 9
                && uint.TryParse(s[4], out var missing)
                && uint.TryParse(s[5], out var dns)
                && uint.TryParse(s[6], out var denied)
                && uint.TryParse(s[7], out var reset)
                && uint.TryParse(s[8], out var timeout)
            )
                totals = new(missing, dns, denied, reset, timeout);
            return (
                s[0],
                s.ElementAtOrDefault(1) ?? "",
                int.TryParse(s.ElementAtOrDefault(2), out var n) ? n : 0,
                s.ElementAtOrDefault(3) ?? "",
                totals
            );
        }
        catch
        {
            return ("UNKNOWN", "", 0, "", null);
        }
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
    const string FirstObserver = "1C2760BAC45EBCEC662449050FF18222D05F0FAD046A058C6C9A88B8CD27AEA3";
    const string FirstAccountObserver =
        "3586E705E689F4B6D87DB74B83ACA5EAFDAE1E2000727651CE74F32CAB4B15EA";
    const string Observer110 = "59B0649AD9D1A604204055C82709B9A8204E3183EF4C91D31B4C87BFC1834D75";
    const string LocalObserver110 =
        "CB208568254AD8CC4559FAD973ADD04A294495A7334AD6BAA3F748CD685E4733";
    const string PreviousGuard = "FCBEFB92DB2683826CF7C161BD9DDD03A8375AFEA691A34A911165EA6F4CFF79";
    const string ReplacementGuard =
        "67BB2098D2E65F7E018B794465F20D355D1434E9D7F7CD9692943A0862EDDC91";

    static void VerifyInstalledGuard() =>
        Engine.Verify(
            Guard,
            Native.Hash,
            FirstAccountObserver,
            Observer110,
            LocalObserver110,
            FirstObserver,
            PreviousGuard,
            ReplacementGuard
        );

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

    internal static int RunSwitch(string verb, string? revision = null)
    {
        try
        {
            Engine.Verify(
                SwitchPath,
                Native.SwitchHash,
                "BDECB14DFEA4C918B02B41D91C606E5691588CF5D585880AD929A2DA3A8C9276",
                "63F3D491E934D50D707FA374A2C2BA7808C451E5D8273C49B5D06F8E22A860F0",
                "EB707A7E831A7985B6A8EC0698FC16D8A200E1440A6FB24AC41A39CCB4411594",
                "77FAEDB2300F3466CD8B008289D9F06AADFDA398607913BC230F05FB5F37A436"
            );
        }
        catch when (verb != "rules")
        {
            Engine.Verify(SwitchPath, PowerOnlyHash);
        }
        var start = new ProcessStartInfo(SwitchPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Root,
        };
        start.ArgumentList.Add(verb);
        if (revision != null)
            start.ArgumentList.Add(revision);
        using var proc = Process.Start(start)!;
        if (!proc.WaitForExit(verb == "rules" ? 85000 : 40000))
            throw new Exception("Switch timed out. Check the current status before trying again.");
        return proc.ExitCode;
    }

    internal static bool ControlsEnabled()
    {
        try
        {
            return File.Exists(SwitchPath) && RunSwitch("check") == 0;
        }
        catch
        {
            return false;
        }
    }

    internal static int VerifyControls()
    {
        var s = State();
        return ControlsEnabled() && s.Rev.Length == 16 ? RunSwitch("verify", s.Rev) : 5;
    }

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

    internal enum PowerApproval
    {
        Access,
        RouterUpdate,
        ChangedSettings,
    }

    internal static async Task<bool> Power(
        string action,
        string revision,
        bool enabled,
        Func<PowerApproval, bool> confirmAdmin
    )
    {
        if (!Routine(action))
            throw new ArgumentException("Unknown switch action.");
        if (action is "on" or "resume" && Engine.OtherTunnelActive())
            throw new Exception("Disconnect the other VPN before connecting with Happy.");
        var policy = action == "off" ? null : PolicyStore.Load();
        if (policy != null && Engine.Revision(policy) != revision)
            throw new Exception("Saved settings changed in another window. Reopen Happy first.");
        if (action == "resume" && MissingScopedRouter(policy!))
            throw new Exception(ScopedUpdateMessage);
        // Existing sessions keep running. On the next connection provision the
        // new observer and its account ACL together, even with switch access.
        PowerApproval? approval = PowerApproval.Access;
        if (enabled)
            approval = await Task.Run<PowerApproval?>(() =>
            {
                if (!ControlsEnabled())
                    return PowerApproval.Access;
                if (action == "on" && (!HasObserver() || MissingScopedRouter(policy!)))
                    return PowerApproval.RouterUpdate;
                return null;
            });
        // Only a previously approved revision may be started without elevation.
        if (approval == null)
        {
            int result = await Task.Run(() => RunSwitch(action, action == "off" ? "-" : revision));
            if (result == 1306 && action == "on" && RulesEnabled)
            {
                var saved = PolicyStore.Load();
                if (Engine.Revision(saved) != revision)
                    throw new Exception("Reopen Happy to load the latest settings.");
                if (await RuleClient.TryUpdate(saved, "stage"))
                    result = await Task.Run(() => RunSwitch("on", revision));
            }
            if (result == 1306 && action == "on")
                approval = PowerApproval.ChangedSettings;
            else if (result != 0)
                throw new Exception(
                    $"Switch returned Windows error {result}. Check the status above. Emergency unlock remains available."
                );
        }
        if (approval is { } reason)
        {
            if (!confirmAdmin(reason))
                return false;
            await Request(action == "off" ? "rescue" : action);
        }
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
            Engine.Verify(
                Guard,
                Native.Hash,
                FirstAccountObserver,
                Observer110,
                LocalObserver110,
                FirstObserver
            );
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

    static void SavePingGateway(PingGateway? gateway)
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
                ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser)
            );
            File.Move(tmp, PingFile, true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(data);
        }
    }

    static byte[] CompileConfig(Policy p, out PingGateway? gateway)
    {
        gateway = p.HasTcpPing ? PingGateway.Create() : null;
        // Older guards only drain errors on the watchdog tick.
        bool observe = HasObserver();
        var active = Engine.Plan(p, ping: gateway, observeTraffic: observe);
        var direct = Engine.Plan(p, true, observeTraffic: observe);
        Engine.Check(active);
        Engine.Check(direct);
        var config = Encoding.UTF8.GetBytes(
            Engine.Revision(p)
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

    static bool ReloadAndVerify(string revision, bool updated)
    {
        if (RunGuard("apply") != 0)
            return false;
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < TimeSpan.FromSeconds(25))
        {
            Thread.Sleep(600);
            if (Healthy(revision, updated))
                return true;
        }
        return false;
    }

    internal const int Unchanged = 7101,
        Restored = 7102,
        RecoveryUnverified = 7103,
        RestoreFailed = 7104;

    // The local elevated process stays alive across tunnel restarts, independent of the UI.
    internal static int SwapAndVerify(string path, byte[] encrypted, Func<bool, bool> reload)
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
        if (scoped)
            Engine.Verify(path, Engine.Hash);
        else
            Engine.Verify(path, Engine.Hash, Engine.LegacyHash);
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

    internal static bool ConfirmReload(
        (string Mode, string State, string Rev) expected,
        Func<(string Mode, string State, string Rev)> next
    )
    {
        int matches = 0;
        for (var i = 0; i < 42; i++)
        {
            var status = next();
            if (status.Mode is "OFF" or "IDLE" or "NEW")
                return false;
            // Span more than one service heartbeat. A brief READY before an engine
            // exits, a stale revision or an alternating WAIT/ERROR isn't a commit.
            matches = status == expected ? matches + 1 : 0;
            if (matches >= 6)
                return true;
        }
        return false;
    }

    static bool ReloadRoutes(string mode, string state, string revision)
    {
        if (State().Mode is "OFF" or "IDLE" or "NEW" || RunGuard("apply") != 0)
            return false;
        return ConfirmReload((mode, state, revision), () =>
        {
            Thread.Sleep(350);
            var s = State();
            return (s.Mode, s.State, s.Rev);
        });
    }

    // The configuration mutex is held until the replacement or its rollback
    // has started. Never authorize the new rule scope against the old config.
    internal static int SwapRoutes(
        string path,
        byte[] encrypted,
        string? scopeFile,
        string scope,
        Func<bool, bool> reload,
        Action publishGateway
    )
    {
        string? previousScope = null;
        if (scopeFile != null)
        {
            previousScope = File.ReadAllText(scopeFile);
            File.WriteAllText(scopeFile, "");
        }
        var result = SwapAndVerify(path, encrypted, updated =>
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
        });
        if (scopeFile != null && result is Unchanged or Restored or RecoveryUnverified)
            File.WriteAllText(scopeFile, previousScope);
        return result;
    }

    static int ApplyRoutes(Policy p)
    {
        var before = State();
        if (
            before.Mode is not ("ON" or "TRIAL")
            || before.State is not ("READY" or "DIRECT")
            || !RuleUpdate.Hex(before.Rev, 16)
            || !StoredRevisionMatches(before.Rev, RequiresScopedRouter(p))
        )
            return Unchanged;
        var target = Engine.Revision(p);
        if (target == before.Rev)
            return 0;
        var encrypted = CompileConfig(p, out var gateway);
        var current = State();
        if (
            (current.Mode, current.State, current.Rev) != (before.Mode, before.State, before.Rev)
            || (before.State == "DIRECT") != File.Exists(Path.Combine(Private, "pause"))
            || PolicyStore.Load().Id != p.Id
        )
            return Unchanged;
        return SwapRoutes(
            Config,
            encrypted,
            RulesEnabled ? ScopeFile : null,
            p.Scope,
            updated => ReloadRoutes(before.Mode, before.State, updated ? target : before.Rev),
            () => SavePingGateway(gateway)
        );
    }

    static int UpdateDns(Policy p)
    {
        try
        {
            var previous = p.Id;
            var current = Engine.Revision(p);
            if (Ready(current))
                return 0;
            if (!Ready(previous) || File.Exists(Path.Combine(Private, "pause")))
                return Unchanged;
            if (!StoredRevisionMatches(previous, RequiresScopedRouter(p)))
                return Unchanged;
            var encrypted = CompileConfig(p, out var gateway);
            if (!CanUpdate(p) || PolicyStore.Load().Id != previous || !Ready(previous))
                return Unchanged;
            var result = SwapAndVerify(Config, encrypted, updated =>
                ReloadAndVerify(updated ? current : previous, updated)
            );
            if (result == 0)
                SavePingGateway(gateway);
            return result;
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

    public static int Admin(string action, string? requester = null)
    {
        if (
            !new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(
                WindowsBuiltInRole.Administrator
            )
        )
            return 5;
        // This approval is independent of the router and its configuration lock.
        if (action is EarlyUpdatesOn or EarlyUpdatesOff)
        {
            using var machine = OpenMachineKey();
            SetEarlyUpdates(machine, action == EarlyUpdatesOn);
            return 0;
        }
        if (
            action
            is not (
                "install"
                or "trial"
                or "keep"
                or "apply"
                or "rescue"
                or "pause"
                or "resume"
                or "clear-cache"
                or "dns-update"
                or "router-update"
                or "controls"
                or "revoke"
                or "on"
                or "rule-controls"
                or "revoke-rules"
            )
        )
            return 87;
        if (action == "rescue")
            return RunGuard(action);
        using var exclusive = new Mutex(false, @"Global\RouteLock.Configuration");
        try
        {
            if (!exclusive.WaitOne(0))
                return 170;
        }
        catch (AbandonedMutexException) { }
        try
        {
            if (action == "router-update")
            {
                using var account = WindowsIdentity.GetCurrent();
                if (account.User == null || account.User.Value != requester)
                    return 5;
                return UpgradeRouter(requester);
            }
            return Change(action);
        }
        finally
        {
            exclusive.ReleaseMutex();
        }
    }

    static int Change(string action)
    {
        if (action is "revoke" or "revoke-rules" or "controls")
        {
            File.Delete(RuleMarker);
            File.Delete(ScopeFile);
            if (action == "revoke")
                return RunSwitch("revoke");
            if (action == "revoke-rules")
                return 0;
        }
        if (action is "controls" or "rule-controls")
        {
            if (!Installed || File.GetAttributes(Root).HasFlag(FileAttributes.ReparsePoint))
                return 87;
            if (File.GetAttributes(Private).HasFlag(FileAttributes.ReparsePoint))
                return 87;
            VerifyInstalledGuard();
            VerifyRouter(false);
            Engine.Verify(Path.Combine(Private, Xray.FileName), Xray.Hash);
            if (action == "rule-controls")
            {
                var saved = PolicyStore.Load();
                if (RequiresScopedRouter(saved))
                    VerifyRouter(true);
                var old = ProtectedData.Unprotect(
                    File.ReadAllBytes(Config),
                    null,
                    DataProtectionScope.LocalMachine
                );
                bool matching;
                try
                {
                    matching = old.AsSpan()
                        .StartsWith(Encoding.ASCII.GetBytes(Engine.Revision(saved) + "\n"));
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(old);
                }
                if (!matching)
                    return RuleUpdate.Stale;
                foreach (var pair in RuleHashes.Files)
                    Copy(pair.Key, Private, pair.Value);
                Copy("Switch.exe", Root, Native.SwitchHash);
                int result = RunSwitch("setup");
                if (result != 0)
                    return result;
                File.WriteAllText(ScopeFile, saved.Scope);
                File.WriteAllText(RuleMarker, "RouteLock rule access v1");
                return 0;
            }
            Copy("Switch.exe", Root, Native.SwitchHash);
            return RunSwitch("setup");
        }
        if (action == "dns-update")
            return UpdateDns(PolicyStore.Load());
        if (action == "clear-cache")
        {
            if (State().Mode is not ("IDLE" or "OFF"))
                return 170;
            foreach (var db in new[] { Engine.MapPath, Engine.OldMapPath })
            {
                if (!File.Exists(db))
                    continue;
                foreach (string path in new[] { Root, Private, db })
                    if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                        return 87;
                File.Delete(db);
                if (File.Exists(db))
                    return 5;
            }
            return 0;
        }
        if (action is "install" or "trial" or "on")
        {
            if (
                action == "on"
                && (ToggleAction(State().Mode) != "on" || Engine.OtherTunnelActive())
            )
                return 170;
            Secure();
            Copy(Engine.CoreName, Private, Engine.Hash);
            Copy(Xray.FileName, Private, Xray.Hash);
            Copy("Guard.exe", Root, Native.Hash);
            Copy("Switch.exe", Root, Native.SwitchHash);
            var r = RunGuard("install");
            if (r != 0)
                return r;
            if (RulesEnabled)
                foreach (var pair in RuleHashes.Files)
                    Copy(pair.Key, Private, pair.Value);
            File.WriteAllText(ReadyFile, Engine.Hash);
            if (action == "install")
                return 0;
        }
        if (action == "keep")
            return RunGuard(action);
        if (action is "trial" or "apply" or "resume" or "on")
        {
            if (Engine.OtherTunnelActive())
                return 170;
            var p = PolicyStore.Load();
            p.Validate();
            if (action is "trial" or "on" && !p.CanStartRouting)
                return 87;
            if (action == "apply")
                return Ready(p.Id) && p.Profiles.ContainsKey(p.DefaultRoute)
                    ? UpdateDns(p)
                    : ApplyRoutes(p);
            if (action == "resume")
                VerifyRouter(RequiresScopedRouter(p));
            var enc = CompileConfig(p, out var gateway);
            var tmp = Path.Combine(Private, Guid.NewGuid().ToString("N") + ".tmp");
            File.WriteAllBytes(tmp, enc);
            if (action is "trial" or "on")
            {
                using var account = WindowsIdentity.GetCurrent();
                File.WriteAllText(
                    Path.Combine(Private, "logs.sid"),
                    account.User!.Value,
                    Encoding.ASCII
                );
            }
            if (RulesEnabled)
                File.WriteAllText(ScopeFile, "");
            File.Move(tmp, Config, true);
            SavePingGateway(gateway);
            if (RulesEnabled)
                File.WriteAllText(ScopeFile, p.Scope);
            if (action == "on")
                return RunSwitch("admin-on", Engine.Revision(p));
        }
        var pause = Path.Combine(Private, "pause");
        if (action == "pause")
            File.WriteAllText(pause, "pause");
        else if (File.Exists(pause))
            File.Delete(pause);
        return RunGuard(action == "trial" ? "trial" : "apply");
    }

    public static async Task Request(string action)
    {
        if (
            action is "apply" or "resume" or "dns-update" or "rule-controls"
            && MissingScopedRouter(PolicyStore.Load())
        )
            throw new Exception(ScopedUpdateMessage);
        try
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!)
            {
                WorkingDirectory = Engine.Here,
                UseShellExecute = true,
                Verb = "runas",
                ArgumentList = { "--admin", action },
            };
            if (action == "router-update")
            {
                using var account = WindowsIdentity.GetCurrent();
                start.ArgumentList.Add(account.User!.Value);
            }
            using var proc = Process.Start(start)!;
            await proc.WaitForExitAsync();
            if (action is EarlyUpdatesOn or EarlyUpdatesOff && proc.ExitCode != 0)
                throw new IOException($"Could not save update settings (0x{proc.ExitCode:X8}).");
            if (action == "router-update" && proc.ExitCode != 0)
                throw new Exception(
                    proc.ExitCode switch
                    {
                        Restored =>
                            "The router update failed. The previous router is running again.",
                        RecoveryUnverified or RestoreFailed =>
                            "Could not verify router recovery. Check Connection before continuing.",
                        _ => "Could not start the router update. Check Connection and try again.",
                    }
                );
            if (proc.ExitCode == RuleUpdate.Stale)
                throw new Exception("Apply your pending settings first, then approve rule access.");
            if (action == "apply" && proc.ExitCode is Unchanged or Restored)
                throw new Exception(
                    proc.ExitCode == Restored
                        ? "Could not apply changes. Previous settings restored."
                        : "Could not apply changes. Check the connection and try again."
                );
            if (proc.ExitCode == Unchanged)
                throw new Exception(
                    "DNS update skipped. Check that the saved default VPN is active and the Google connectivity check is reachable. No changes were applied."
                );
            if (proc.ExitCode == Restored)
                throw new Exception(
                    "The DNS update failed its checks. The previous configuration is back online."
                );
            if (proc.ExitCode == RecoveryUnverified)
                throw new Exception(
                    "Previous settings restored, but the VPN connection could not be verified. Check Connection."
                );
            if (proc.ExitCode == RestoreFailed)
                throw new Exception(
                    "Configuration recovery failed. Check Connection before continuing. The previous settings were kept in the service folder."
                );
            if (proc.ExitCode != 0)
                throw new Exception(
                    $"Windows returned 0x{proc.ExitCode:X8}. Check the connection status. If internet is blocked, use Emergency unlock."
                );
        }
        catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1223)
        {
            if (action is EarlyUpdatesOn or EarlyUpdatesOff)
                throw new OperationCanceledException("Administrator prompt cancelled.", e);
            throw new Exception("Administrator prompt cancelled.");
        }
    }
}
