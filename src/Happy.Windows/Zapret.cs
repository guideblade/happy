namespace Happy.Platform;

static partial class Machine
{
    // The editor can read these markers. Only an administrator can replace
    // them. Never take an executable path or command line from a marker.
    static string ZapretEnabled => Path.Combine(Root, "zapret.txt");
    static string ZapretInstalled => Path.Combine(Root, "zapret-installed.txt");
    static string ZapretRuntime => Path.Combine(Root, "zapret-state.txt");
    static string ZapretHome => Path.Combine(Private, "Zapret");

    internal sealed record ZapretInfo(bool Enabled, bool Installed, string Version, string State);

    static string ReadMarker(string path)
    {
        try
        {
            using var file = File.Open(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete
            );
            if (file.Length is < 1 or > 256)
                return "";
            using var reader = new StreamReader(file);
            return reader.ReadToEnd().Trim();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    static TimeSpan MarkerAge(string file)
    {
        try
        {
            return DateTime.UtcNow - File.GetLastWriteTimeUtc(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return TimeSpan.MaxValue;
        }
    }

    internal static ZapretInfo ZapretStatus()
    {
        if (!File.Exists(ZapretEnabled))
        {
            string installed = File.Exists(ZapretInstalled) ? ReadMarker(ZapretInstalled) : "";
            return new(false, installed.Length > 0, installed, "off");
        }
        var age = MarkerAge(ZapretRuntime);
        var sinceChange = MarkerAge(ZapretEnabled);
        return DescribeZapret(
            ReadMarker(ZapretEnabled),
            ReadMarker(ZapretRuntime),
            ReadMarker(ReadyFile) == Engine.Hash,
            Heartbeat() is { Mode: "ON" or "TRIAL", State: "READY" or "DIRECT" },
            age,
            sinceChange,
            RouterStillRunning
        );
    }

    static bool RouterStillRunning(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return string.Equals(
                process.ProcessName,
                Path.GetFileNameWithoutExtension(Engine.CoreName),
                StringComparison.OrdinalIgnoreCase
            );
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return false;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // A restricted account may only have the protected heartbeat.
            return true;
        }
    }

    internal static ZapretInfo DescribeZapret(
        string version,
        string runtime,
        bool current,
        bool active,
        TimeSpan age,
        TimeSpan sinceChange,
        Func<int, bool>? routerRunning = null
    )
    {
        var state = runtime.Split(' ');
        bool fresh =
            age.TotalSeconds is >= -1 and < 15
            && age <= sinceChange
            && state is [_, _, "running" or "failed"]
            && state[0] == version
            && int.TryParse(state[1], out int pid)
            && pid > 0
            && (routerRunning == null || routerRunning(pid));
        string status =
            active && !current ? "upgrade"
            : version != ZapretPackage.Version ? "update"
            : !active ? "waiting"
            : fresh ? state[2]
            : sinceChange.TotalSeconds < 15 ? "starting"
            : "failed";
        return new(true, true, version, status);
    }

    internal static Task SetZapret(string action) =>
        Request(
            action switch
            {
                "enable" => "zapret-enable",
                "disable" => "zapret-disable",
                "update" => "zapret-update",
                "retry" => "zapret-retry",
                "remove" => "zapret-remove",
                _ => throw new ArgumentOutOfRangeException(nameof(action)),
            }
        );

    static bool ZapretAction(string action) =>
        action
            is "zapret-enable"
                or "zapret-disable"
                or "zapret-update"
                or "zapret-retry"
                or "zapret-remove";

    static void WriteZapretMarker(string file)
    {
        var temp = Path.Combine(Root, Path.GetRandomFileName());
        try
        {
            using (
                var output = new FileStream(
                    temp,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None
                )
            )
            {
                output.Write(Encoding.ASCII.GetBytes(ZapretPackage.Version));
                output.Flush(true);
            }
            File.Move(temp, file, true);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    static void RequirePlainFolder(string folder)
    {
        if (
            (File.GetAttributes(folder) & (FileAttributes.Directory | FileAttributes.ReparsePoint))
            != FileAttributes.Directory
        )
            throw new InvalidDataException("Unexpected managed folder.");
    }

    // Managed packages have a flat layout. Do not traverse subdirectories or
    // junctions, delete other installations or uninstall a shared driver.
    internal static void DeleteZapretFolder(string folder)
    {
        RequirePlainFolder(folder);
        var files = Directory.GetFileSystemEntries(folder);
        foreach (var file in files)
        {
            if (
                (
                    File.GetAttributes(file)
                    & (FileAttributes.Directory | FileAttributes.ReparsePoint)
                ) != 0
            )
                throw new InvalidDataException();
            // Check for an in-use executable or DLL before deleting any data.
            using var probe = File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        foreach (var file in files)
            File.Delete(file);
        Directory.Delete(folder);
    }

    internal static void StageZapret(string home, Action<string> extract, Func<string, bool> verify)
    {
        RequirePlainFolder(home);
        var target = Path.Combine(home, ZapretPackage.Version);
        var temp = Path.Combine(home, Guid.NewGuid().ToString("N"));
        var backup = Path.Combine(home, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            extract(temp);
            if (!verify(temp))
                throw new InvalidDataException();
            if (Directory.Exists(target))
            {
                RequirePlainFolder(target);
                Directory.Move(target, backup);
            }
            try
            {
                Directory.Move(temp, target);
            }
            catch
            {
                if (Directory.Exists(backup))
                    Directory.Move(backup, target);
                throw;
            }
            if (Directory.Exists(backup))
                DeleteZapretFolder(backup);
        }
        finally
        {
            if (Directory.Exists(temp))
                DeleteZapretFolder(temp);
        }
    }

    // Called under the same machine lock as router installation. Never ask
    // the privileged process to open a path supplied by the desktop user.
    static int ChangeZapret(string action)
    {
        Secure();
        if (action == "zapret-disable")
        {
            File.Delete(ZapretEnabled);
            return 0;
        }
        if (action == "zapret-remove")
        {
            if (File.Exists(ZapretEnabled))
                return 170;
            // The watcher polls every two seconds. Give it time to release the
            // driver and exit before removing files after a quick toggle off.
            for (
                int i = 0;
                MarkerAge(ZapretRuntime).TotalSeconds < 15
                    && ReadMarker(ZapretRuntime).EndsWith(" running", StringComparison.Ordinal);
                i++
            )
            {
                if (i == 40)
                    return 170;
                Thread.Sleep(100);
            }
            if (Directory.Exists(ZapretHome))
            {
                RequirePlainFolder(ZapretHome);
                foreach (var folder in Directory.GetDirectories(ZapretHome))
                {
                    string name = Path.GetFileName(folder);
                    if (Version.TryParse(name, out _) || Guid.TryParseExact(name, "N", out _))
                        DeleteZapretFolder(folder);
                }
            }
            File.Delete(ZapretInstalled);
            File.Delete(ZapretRuntime);
            return 0;
        }
        if (
            action is not ("zapret-enable" or "zapret-update" or "zapret-retry")
            || action != "zapret-enable" && !File.Exists(ZapretEnabled)
        )
            return 87;
        Directory.CreateDirectory(ZapretHome);
        RequirePlainFolder(ZapretHome);
        if (!ZapretPackage.Verify(Path.Combine(ZapretHome, ZapretPackage.Version)))
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            var package = ZapretPackage.Download(timeout.Token).GetAwaiter().GetResult();
            StageZapret(
                ZapretHome,
                folder => ZapretPackage.Extract(package, folder),
                ZapretPackage.Verify
            );
        }
        WriteZapretMarker(ZapretInstalled);
        WriteZapretMarker(ZapretEnabled);
        return 0;
    }

    // A reviewed package travels with a router version. Keep optional
    // component failures independent of VPN startup and router recovery.
    static void RefreshZapretPackage()
    {
        if (!File.Exists(ZapretEnabled) || ReadMarker(ZapretEnabled) == ZapretPackage.Version)
            return;
        try
        {
            ChangeZapret("zapret-update");
        }
        catch (Exception)
        { /* The old marker keeps Update available in Connection. */
        }
    }
}
