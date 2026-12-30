namespace Happy.Platform;

static partial class Machine
{
    internal static bool CanUpgradeRouter(
        string mode,
        string state,
        string revision,
        bool paused
    ) => mode == "ON" && state == (paused ? "DIRECT" : "READY") && RuleUpdate.Hex(revision, 16);

    // Change only the two observation settings in each protected router plan.
    // The active revision may deliberately differ from the editor's pending
    // settings. Keep the gateway, worker scope, credentials and rules intact.
    internal static string EnableObservation(string config, string revision)
    {
        var parts = config.Split('\n', 4);
        if (parts.Length != 4 || !RuleUpdate.Hex(revision, 16) || parts[0] != revision)
            throw new InvalidDataException();
        for (int i = 1; i <= 2; i++)
        {
            var plan = JsonNode.Parse(parts[i]);
            if (
                plan?["log"] is not JsonObject log
                || log["level"]?.ToString() is not ("error" or "debug")
                || log["output"] != null
                || log["disabled"]?.GetValue<bool>() != false
                || plan["route"] is not JsonObject route
                || plan["inbounds"] is not JsonArray inbound
                || !inbound.Any(x =>
                    x?["type"]?.ToString() == "tun" && x["tag"]?.ToString() == "tun-in"
                )
            )
                throw new InvalidDataException();
            log["level"] = "debug";
            route["find_process"] = true;
            parts[i] = plan.ToJsonString();
        }
        return string.Join('\n', parts);
    }

    static byte[] ObserverConfig(string revision)
    {
        var old = ProtectedData.Unprotect(
            File.ReadAllBytes(Config),
            null,
            DataProtectionScope.LocalMachine
        );
        try
        {
            var amended = EnableObservation(new UTF8Encoding(false, true).GetString(old), revision);
            var parts = amended.Split('\n', 4);
            Engine.Check(parts[1]);
            Engine.Check(parts[2]);
            var bytes = Encoding.UTF8.GetBytes(amended);
            try
            {
                if (bytes.Length > 15990000)
                    throw new InvalidDataException();
                return ProtectedData.Protect(bytes, null, DataProtectionScope.LocalMachine);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bytes);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(old);
        }
    }

    static bool UpgradeControl(string helper, string command)
    {
        Engine.Verify(helper, Native.Hash);
        using var proc = Process.Start(
            new ProcessStartInfo(helper, command)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Root,
            }
        )!;
        proc.WaitForExit();
        return proc.ExitCode == 0;
    }

    static bool RestartUpgrade(string helper, string revision, bool paused, bool updated)
    {
        var previous = Heartbeat();
        if (!UpgradeControl(helper, "upgrade-start"))
            return false;
        // The stopped service leaves SEALED in place until the replacement
        // publishes its first update. Never accept it as a healthy heartbeat.
        if (previous.Mode == "SEALED")
            for (int i = 0; i < 30 && Heartbeat().Mode == "SEALED"; i++)
                Thread.Sleep(100);
        return ConfirmReload(("ON", paused ? "DIRECT" : "READY", revision), previous)
            && UpgradeControl(helper, "upgrade-check")
            && (
                !updated
                || (
                    Heartbeat().Launch is { Length: 32 } launch
                    && TrafficMonitor.VerifySession(revision, paused, launch)
                )
            );
    }

    // Runs only from the broker under the existing configuration mutex.
    // The staged helper handles SCM while neither installed image can be relied on.
    static int UpgradeRouter(string requester, BrokerTarget expected)
    {
        string helper = Path.Combine(Root, Guid.NewGuid().ToString("N") + ".exe");
        string pause = Path.Combine(Private, "pause");
        string sid = Path.Combine(Private, "logs.sid");
        var before = State();
        bool paused = before.State == "DIRECT";
        bool Stable()
        {
            var now = State();
            return expected == BrokerTarget.Capture(Heartbeat())
                && now.Rev == before.Rev
                && CanUpgradeRouter(now.Mode, now.State, now.Rev, File.Exists(pause))
                && now.State == before.State;
        }
        try
        {
            if (!Stable() || !RouterUpdateAvailable || !StoredRevisionMatches(before.Rev))
                return Unchanged;
            var config = ObserverConfig(before.Rev);
            File.Copy(Path.Combine(Engine.Here, "Guard.exe"), helper);
            Engine.Verify(helper, Native.Hash);
            using var files = new RouterFiles();
            files.Stage(Guard, File.ReadAllBytes(helper));
            bool hasSwitch = File.Exists(SwitchPath);
            bool hasWorker = RulesEnabled;
            if (hasSwitch)
                files.StageComponent(
                    Path.Combine(Engine.Here, "Switch.exe"),
                    SwitchPath,
                    Native.SwitchHash
                );
            void StageComponent(string name, string hash) =>
                files.StageComponent(
                    Path.Combine(Engine.Here, name),
                    Path.Combine(Private, name),
                    hash
                );
            StageComponent(Engine.CoreName, Engine.Hash);
            if (hasWorker)
                foreach (var pair in RuleHashes.Files.OrderBy(p => p.Key, StringComparer.Ordinal))
                    StageComponent(pair.Key, pair.Value);
            // A 1.3.2 router may still name the administrator who elevated on
            // the controller's behalf. Both sides of the journal must restore
            // the confirmed controller, including after an interrupted swap.
            if (ReadMarker(sid) != requester)
                File.WriteAllText(sid, requester, Encoding.ASCII);
            files.Stage(sid, Encoding.ASCII.GetBytes(requester));
            files.Stage(Config, config);
            files.Stage(ReadyFile, Encoding.ASCII.GetBytes(Engine.Hash));
            if (!UpgradeControl(helper, "upgrade-check") || !Stable() || !RouterUpdateAvailable)
                return Unchanged;
            files.Begin(Root, before.Rev, paused, hasSwitch, hasWorker);
            return files.Activate(
                () => UpgradeControl(helper, "upgrade-stop"),
                updated => RestartUpgrade(helper, before.Rev, paused, updated)
            );
        }
        finally
        {
            try
            {
                File.Delete(helper);
            }
            catch (IOException) { }
        }
    }

    // Pre-stage and back up each file on its own volume, before the interruption.
    // Replace Guard first, and restore it last. An older Guard must never inherit
    // the new, verbose router stream. No power switch or unlock path is involved.
    internal sealed partial class RouterFiles : IDisposable
    {
        readonly List<(string Path, string Next, string? Backup)> files = [];
        bool retain;

        internal void StageComponent(string source, string path, string hash)
        {
            var temp = Prepare(path);
            File.Copy(source, temp);
            Engine.Verify(temp, hash);
        }

        string Prepare(string path)
        {
            var temp = path + "." + transaction;
            string? backup = File.Exists(path) ? temp + ".previous" : null;
            if (backup != null && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException();
            files.Add((path, temp, backup));
            if (backup != null)
                File.Copy(path, backup);
            return temp;
        }

        internal void Stage(string path, byte[] bytes)
        {
            var temp = Prepare(path);
            using var stream = new FileStream(
                temp,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None
            );
            stream.Write(bytes);
            stream.Flush(true);
        }

        internal int Activate(Func<bool> stop, Func<bool, bool> start)
        {
            int result = ActivateCore(stop, start);
            if (journal != null && result is 0 or Restored)
            {
                File.Delete(journal);
                journal = null;
            }
            return result;
        }

        int ActivateCore(Func<bool> stop, Func<bool, bool> start)
        {
            int installed = 0;
            bool attemptedStart = false;
            try
            {
                if (stop())
                {
                    foreach (var file in files)
                    {
                        File.Move(file.Next, file.Path, true);
                        installed++;
                    }
                    attemptedStart = true;
                    if (start(true))
                        return 0;
                }
            }
            catch
            { /* Recover below, even if the first replacement failed. */
            }

            retain = true;
            try
            {
                if (attemptedStart && !stop())
                    return RecoveryUnverified;
                for (int i = installed - 1; i >= 0; --i)
                {
                    var file = files[i];
                    if (file.Backup != null)
                        File.Move(file.Backup, file.Path, true);
                    else
                        File.Delete(file.Path);
                }
                retain = false;
                return start(false) ? Restored : RecoveryUnverified;
            }
            catch
            {
                return retain ? RestoreFailed : RecoveryUnverified;
            }
        }

        public void Dispose()
        {
            if (journal != null)
                return; // An interrupted or unconfirmed transaction still needs its backups.
            foreach (var file in files)
            {
                try
                {
                    File.Delete(file.Next);
                    if (!retain && file.Backup != null)
                        File.Delete(file.Backup);
                }
                catch (IOException) { }
            }
        }
    }
}
