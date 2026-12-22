using System.Security.Principal;
using Microsoft.Win32;

namespace Happy.Desktop;

internal static class LegacyInstall
{
    const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Uninstall =
        @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Happy.Windows.x64_is1";
    const StringComparison CI = StringComparison.OrdinalIgnoreCase;

    // Setup calls this as the initiating user. Retry on ordinary launch for
    // other accounts and installs started from an already elevated process.
    internal static bool Migrate()
    {
        try
        {
            var app = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "Happy",
                "Happy.exe"
            );
            if (!app.Equals(Environment.ProcessPath, CI))
                return false;
            using var identity = WindowsIdentity.GetCurrent();
            if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                return false;

            var old = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs",
                "RouteLock"
            );
            var exe = Path.Combine(old, "Happy.exe");
            using (var run = Registry.CurrentUser.OpenSubKey(Run, writable: true))
            {
                if (
                    run?.GetValue("Happy", null, RegistryValueOptions.DoNotExpandEnvironmentNames)
                        is string command
                    && run.GetValueKind("Happy") == RegistryValueKind.String
                    && (
                        command.Equals($"\"{exe}\"", CI)
                        || command.Equals($"\"{exe}\" --sign-in", CI)
                    )
                )
                    run.SetValue("Happy", $"\"{app}\" --sign-in");
            }

            var editor = Path.Combine(old, "Happy.dll");
            if (!File.Exists(editor))
            {
                ImportUpdate();
                return true;
            }
            if (!Regular(old))
                return false;
            var previous = FileVersionInfo.GetVersionInfo(editor);
            if (previous.ProductName != "Happy")
                return false;

            var menu = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                "Happy"
            );
            if (Directory.Exists(menu) && Regular(menu))
            {
                RetireShortcut(menu, "Happy", exe);
                var guard = Path.Combine(old, "Guard.exe");
                RetireShortcut(menu, "Happy Emergency Unlock", guard);
                RetireShortcut(menu, "Happy — Аварийная разблокировка", guard);
                RemoveIfEmpty(menu);
            }

            // Never run the old uninstaller or interpret uninstall commands.
            // Earlier developer builds kept backups and unrelated files here.
            using (var entry = Registry.CurrentUser.OpenSubKey(Uninstall))
            {
                if (
                    entry?.GetValue("InstallLocation") is string location
                    && Path.TrimEndingDirectorySeparator(location).Equals(old, CI)
                    && entry.SubKeyCount == 0
                )
                    Registry.CurrentUser.DeleteSubKey(Uninstall, false);
            }
            foreach (
                var name in new[]
                {
                    "Happy.exe",
                    "Happy.deps.json",
                    "Happy.runtimeconfig.json",
                    "Happy.Core.dll",
                    "Happy.Windows.dll",
                    "Guard.exe",
                    "Switch.exe",
                    "RuleHost.exe",
                    "RuleHost.dll",
                    "RuleHost.deps.json",
                    "RuleHost.runtimeconfig.json",
                    "sing-box.exe",
                    "xray.exe",
                    "LICENSE-sing-box.txt",
                    "LICENSE-Xray.txt",
                    "LICENSE-Wintun.txt",
                    "LICENSE",
                    "Guide.md",
                    "GPL-3.0.txt",
                    "ThirdParty.md",
                    "unins000.exe",
                    "unins000.dat",
                    "unins000.msg",
                    "Happy.dll",
                }
            )
                File.Delete(Path.Combine(old, name));
            RemoveIfEmpty(old);
            ImportUpdate(previous);
            return true;
        }
        catch (Exception e)
            when (e
                    is IOException
                        or UnauthorizedAccessException
                        or System.Security.SecurityException
                        or System.ComponentModel.Win32Exception
                        or System.Runtime.InteropServices.COMException
                        or ArgumentException
            )
        {
            // A locked legacy copy must never prevent the shared editor from starting.
            return false;
        }
    }

    // Only the unelevated, installed editor reaches here. A legacy per-user
    // install can report its own migration without sharing it with other users.
    static void ImportUpdate(FileVersionInfo? legacy = null)
    {
        try
        {
            using var settings = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Happy");
            var receipt =
                settings?.GetValue(
                    "AppUpdate",
                    null,
                    RegistryValueOptions.DoNotExpandEnvironmentNames
                ) as string;
            var now = DateTimeOffset.UtcNow;
            var current = AppUpdates.Current;
            if (receipt == null && legacy != null)
            {
                var previous = new Version(
                    legacy.FileMajorPart,
                    legacy.FileMinorPart,
                    legacy.FileBuildPart
                );
                if (previous < current)
                    receipt = FormattableString.Invariant(
                        $"{now.ToFileTime()}|{previous}|{current}"
                    );
            }
            LogAppUpdate.Import(PolicyStore.Home, receipt, current, now);
        }
        catch (Exception e)
            when (e
                    is IOException
                        or UnauthorizedAccessException
                        or System.Security.SecurityException
                        or ArgumentException
            )
        {
            // Missing or read-only Logs must never prevent installation or startup.
        }
    }

    static bool Regular(string path)
    {
        for (DirectoryInfo? dir = new(path); dir != null; dir = dir.Parent)
            if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                return false;
        return true;
    }

    static void RetireShortcut(string menu, string label, string target)
    {
        var link = Path.Combine(menu, label + ".lnk");
        if (File.Exists(link) && target.Equals(AppCatalog.Shortcut(link), CI))
            File.Delete(link);
    }

    static void RemoveIfEmpty(string folder)
    {
        if (!Directory.EnumerateFileSystemEntries(folder).Any())
            Directory.Delete(folder);
    }
}
