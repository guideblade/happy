namespace Happy.Desktop;

internal sealed record ReleaseNote(Version Version, params string[] Changes);

internal static class ReleaseNotes
{
    internal const int PageSize = 3;
    const string SeenFile = "last-seen.txt";
    const string HideFile = "hide-release-notes.txt";

    // Keep older entries bundled so a skipped release is readable offline.
    internal static readonly ReleaseNote[] History =
    [
        new(
            new Version(1, 4, 0),
            "Approve one Windows account during setup to manage routing, servers, Zapret and verified updates without repeated administrator prompts.",
            "Fixed Direct connections timing out with Zapret on. Use Update router in Logs to apply the fix."
        ),
        new(
            new Version(1, 3, 2),
            "Happy can now download and manage Zapret for Direct connections. Turn it on in Connection.",
            "Happy checks for updates without using GitHub’s API in most cases. If a check fails, you can open the official download page from Settings."
        ),
        new(
            new Version(1, 3, 1),
            "Devices on the same private subnet can now reach TCP servers on this PC when Windows Firewall allows it. If you’re already connected, choose Update router in Logs."
        ),
        new(new Version(1, 3, 0), "Happy New Year!"),
        new(
            new Version(1, 2, 1),
            "All Windows accounts on this PC now share VPNs and routing rules. You can still set exceptions for each account.",
            "Happy warns you when a server repeatedly fails connection checks and suggests a matching replacement when available.",
            "Happy explains why Windows needs administrator approval before you connect or apply changes."
        ),
        new(
            new Version(1, 2, 0),
            "Happy now installs once for all Windows users on this PC.",
            "Filter apps by installation scope and set routing rules for individual Windows accounts.",
            "Hold Ctrl to see sidebar shortcuts.",
            "Visual updates to the interface."
        ),
        new(
            new Version(1, 1, 0),
            "Added a connection log and local log files. By default, Happy deletes logs older than one hour.",
            "Fixed a bug that prevented agents from using Happy with computeruse.",
            "Selected apps now appear at the top of the list when you edit rules.",
            "Replaced Inter with SN Pro.",
            "Visual updates to the interface."
        ),
        new(
            new Version(1, 0, 1),
            "With autostart enabled, Happy now stays in the tray when you sign in to Windows.",
            "Trust a domain list to save future updates without review.",
            "New subscriptions refresh on the provider’s schedule or once a day. Fixed a bug that made you choose your server again after refreshing a subscription.",
            "Added update history.",
            "Visual updates to the interface."
        ),
    ];

    internal static ReleaseNote[] Since(
        Version seen,
        Version current,
        IEnumerable<ReleaseNote>? history = null
    ) =>
        (history ?? History)
            .Where(note => note.Version > seen && note.Version <= current)
            .OrderByDescending(note => note.Version)
            .ToArray();

    internal static ReleaseNote[] Pending(string folder, Version current) =>
        Seen(folder) is { } seen && !PopupDisabled(folder) ? Since(seen, current) : [];

    internal static bool PopupDisabled(string folder) =>
        bool.TryParse(Read(folder, HideFile), out var disabled) && disabled;

    internal static bool SetPopupDisabled(string folder, bool disabled) =>
        Save(folder, HideFile, disabled.ToString());

    internal static Version? Seen(string folder) =>
        Version.TryParse(Read(folder, SeenFile), out var version)
        && version.Build >= 0
        && version.Revision == -1
            ? version
            : null;

    internal static bool Remember(string folder, Version version) =>
        (Seen(folder) is { } seen && version <= seen) || Save(folder, SeenFile, version.ToString());

    static string? Read(string folder, string name)
    {
        try
        {
            return File.ReadAllText(Path.Combine(folder, name));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }

    static bool Save(string folder, string name, string value)
    {
        try
        {
            AppUpdates.SaveSetting(folder, name, value);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // The incoming editor runs from Setup's temporary folder before replacement.
    // Seed the first upgrade from 1.0, which has no read marker. Never advance an
    // existing marker when several installs happen before the editor is opened.
    internal static void RememberPreviousInstall()
    {
        var old = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs",
            "RouteLock",
            "Happy.dll"
        );
        var shared = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "Happy",
            "Happy.dll"
        );
        if (File.Exists(shared))
            old = shared;
        if (!File.Exists(old) || Seen(AppUpdates.Folder) != null)
            return;
        try
        {
            var info = FileVersionInfo.GetVersionInfo(old);
            if (info.ProductName == "Happy" && info.FileVersion != null)
                Remember(
                    AppUpdates.Folder,
                    new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart)
                );
        }
        catch (Exception ex)
            when (ex
                    is IOException
                        or UnauthorizedAccessException
                        or System.ComponentModel.Win32Exception
            ) { }
    }
}
