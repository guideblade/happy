using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32;

namespace Happy.Platform;

// App names and file metadata are search hints only. The rule identity is always the
// confirmed path, including when two installations share a name and icon.
internal sealed record AppEntry(
    string File,
    string Name,
    string Source = "",
    bool Running = false,
    string Product = "",
    string Company = "",
    string Aliases = ""
)
{
    public string Exe => Path.GetFileName(File);
    public string Folder => Path.GetDirectoryName(File) ?? "";
    public string Detail => Exe + (Folder.Length == 0 ? "  ·  All locations" : "  ·  " + Folder);
    public string Badge => Running ? "Running" : Source;
    public string Description => Name + "   " + File;
    public bool Shared => AppCatalog.Shared(Exe);

    static bool InOrder(string text, string term)
    {
        int index = 0;
        foreach (char c in text)
        {
            if (
                char.ToUpperInvariant(c) == char.ToUpperInvariant(term[index])
                && ++index == term.Length
            )
                return true;
        }
        return false;
    }

    public int Score(string[] words)
    {
        int rank = 0;
        foreach (var term in words)
        {
            const StringComparison ci = StringComparison.OrdinalIgnoreCase;
            if (
                Name.Equals(term, ci)
                || Exe.Equals(term, ci)
                || Path.GetFileNameWithoutExtension(File).Equals(term, ci)
            )
                continue;
            if (Name.StartsWith(term, ci) || Exe.StartsWith(term, ci))
                rank += 1;
            else if (Name.Contains(term, ci) || Exe.Contains(term, ci))
                rank += 2;
            else if ((Aliases + " " + Product).Contains(term, ci))
                rank += 3;
            else if (
                new string(
                    Name.Split([' ', '.', '-', '_'], StringSplitOptions.RemoveEmptyEntries)
                        .Select(s => s[0])
                        .ToArray()
                ).StartsWith(term, ci)
            )
                rank += 4;
            else if (Folder.Contains(term, ci))
                rank += 5;
            else if (term.Length >= 3 && InOrder(Name, term))
                rank += 6;
            else
                return -1;
        }
        return rank;
    }

    public static IEnumerable<AppEntry> Search(IEnumerable<AppEntry> apps, string query)
    {
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return apps.Select(a => (app: a, rank: a.Score(words)))
            .Where(x => x.rank >= 0)
            .OrderBy(x => x.rank)
            .ThenByDescending(x => x.app.Running && x.app.Source != "")
            .ThenByDescending(x => x.app.Source != "")
            .ThenByDescending(x => x.app.Running)
            .ThenBy(x => x.app.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(x => x.app.File, StringComparer.OrdinalIgnoreCase)
            .Select(x => x.app);
    }

    public static AppEntry Manual(string path) => new(path, Path.GetFileNameWithoutExtension(path));
}

internal static class AppCatalog
{
    static readonly StringComparer CI = StringComparer.OrdinalIgnoreCase;
    static readonly HashSet<string> shared = new(CI)
    {
        "rundll32.exe",
        "cmd.exe",
        "wscript.exe",
        "cscript.exe",
        "powershell.exe",
        "pwsh.exe",
        "explorer.exe",
        "svchost.exe",
        "conhost.exe",
        "dllhost.exe",
        "msiexec.exe",
        "mshta.exe",
        "runtimebroker.exe",
        "applicationframehost.exe",
        "msedgewebview2.exe",
        "java.exe",
        "javaw.exe",
        "python.exe",
        "pythonw.exe",
        "node.exe",
        "dotnet.exe",
        "mmc.exe",
        "wt.exe",
        "wsl.exe",
    };

    public static bool Shared(string file) => shared.Contains(file);

    static bool Installer(string file) =>
        file.StartsWith("unins", StringComparison.OrdinalIgnoreCase)
        || CI.Equals(file, "setup.exe")
        || CI.Equals(file, "install.exe");

    static readonly EnumerationOptions LocalFiles = new()
    {
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Offline,
    };
    static readonly EnumerationOptions Subfolders = new()
    {
        IgnoreInaccessible = true,
        RecurseSubdirectories = true,
        MaxRecursionDepth = 12,
        AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Offline,
    };

    // Check the drive before touching a shortcut or registry target. Never follow UNC
    // links, open shell URIs or use the working directory for a relative path.
    internal static bool Local(string? path)
    {
        if (
            path is not { Length: >= 3 }
            || !char.IsAsciiLetter(path[0])
            || path[1] != ':'
            || path[2] != '\\'
            || path.AsSpan(2).Contains(':')
        )
            return false;
        return new DriveInfo(path[..3]).DriveType == DriveType.Fixed;
    }

    static string? Existing(string? value)
    {
        if (value == null)
            return null;
        string path = Environment.ExpandEnvironmentVariables(value.Trim().Trim('"'));
        if (!Local(path) || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return null;
        path = Path.GetFullPath(path);
        if (
            !File.Exists(path)
            || (
                File.GetAttributes(path)
                & (FileAttributes.Offline | FileAttributes.ReparsePoint | FileAttributes.Directory)
            ) != 0
        )
            return null;
        return path;
    }

    static string Tidy(string? value) =>
        value is not { Length: > 0 and <= 128 } || value.Any(char.IsControl) ? "" : value.Trim();

    static AppEntry Describe(string path, string source, string? label, bool running)
    {
        string product = "",
            company = "",
            description = "";
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            product = Tidy(info.ProductName);
            company = Tidy(info.CompanyName);
            description = Tidy(info.FileDescription);
        }
        catch { }
        string name = Tidy(label);
        if (name.Length == 0)
            name = description.Length > 0 ? description : product;
        if (name.Length == 0 || name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            name = Path.GetFileNameWithoutExtension(path);
        return new(path, name, source, running, product, company, description);
    }

    [
        ComImport,
        Guid("000214F9-0000-0000-C000-000000000046"),
        InterfaceType(ComInterfaceType.InterfaceIsIUnknown)
    ]
    interface IShellLinkW
    {
        [PreserveSig]
        int GetPath(
            [Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file,
            int length,
            IntPtr data,
            uint flags
        );

        void GetIDList();

        void SetIDList();

        void GetDescription();

        void SetDescription();

        void GetWorkingDirectory();

        void SetWorkingDirectory();

        [PreserveSig]
        int GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int length);
    }

    // Read, never Resolve, launch or save. A Squirrel shortcut points at a launcher.
    // Only interpret --processStart with a simple file name under a version directory.
    internal static string? StartFile(string args)
    {
        var m = Regex.Match(
            args,
            "^\\s*--processStart\\s+\"?([\\w.-]+\\.exe)\"?(?:\\s|$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
        );
        return m.Success ? m.Groups[1].Value : null;
    }

    // Don't resolve foreign shortcut variables against the editor's profile.
    internal static string? ProfileTarget(string? path, string? profile)
    {
        if (profile == null || path == null || !path.Contains('%'))
            return path;
        var value = path.Replace("%USERPROFILE%", profile, StringComparison.OrdinalIgnoreCase)
            .Replace(
                "%LOCALAPPDATA%",
                Path.Combine(profile, @"AppData\Local"),
                StringComparison.OrdinalIgnoreCase
            )
            .Replace(
                "%APPDATA%",
                Path.Combine(profile, @"AppData\Roaming"),
                StringComparison.OrdinalIgnoreCase
            );
        return value.Contains('%') ? null : value;
    }

    internal static string? Shortcut(string link) => ReadShortcut(link, null);

    static string? ReadShortcut(string link, string? profile)
    {
        object com = Activator.CreateInstance(
            Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"))!
        )!;
        try
        {
            ((IPersistFile)com).Load(link, 0);
            var shell = (IShellLinkW)com;
            var text = new StringBuilder(32768);
            if (shell.GetPath(text, text.Capacity, IntPtr.Zero, 4) != 0)
                return null; // SLGP_RAWPATH
            string? target = Existing(ProfileTarget(text.ToString(), profile));
            if (target == null)
                return null;
            var file = Path.GetFileName(target);
            if (Shared(file) || Installer(file))
                return null;
            if (!CI.Equals(file, "Update.exe"))
                return target;
            text.Clear();
            if (
                shell.GetArguments(text, text.Capacity) != 0
                || StartFile(text.ToString()) is not string exe
                || Shared(exe)
            )
                return null;
            return Directory
                .EnumerateDirectories(Path.GetDirectoryName(target)!, "app-*", LocalFiles)
                .OrderByDescending(d =>
                    Version.TryParse(Path.GetFileName(d)[4..], out var v) ? v : new Version()
                )
                .Select(d => Existing(Path.Combine(d, exe)))
                .FirstOrDefault(x => x != null);
        }
        finally
        {
            Marshal.ReleaseComObject(com);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern Microsoft.Win32.SafeHandles.SafeProcessHandle OpenProcess(
        uint rights,
        bool inherit,
        int id
    );

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern bool QueryFullProcessImageName(
        Microsoft.Win32.SafeHandles.SafeProcessHandle handle,
        int flags,
        StringBuilder text,
        ref int size
    );

    // This is a per-dialog, best-effort snapshot. Ignore inaccessible processes, broken
    // shortcuts and packages with no concrete executable. No titles or process arguments.
    internal static List<AppEntry> Scan(
        IEnumerable<string> configured,
        CancellationToken cancel,
        IProgress<List<AppEntry>>? progress = null
    )
    {
        var apps = new Dictionary<string, AppEntry>(CI);
        var elapsed = Stopwatch.StartNew();
        void Add(string? value, string source = "", string? label = null, bool running = false)
        {
            if (cancel.IsCancellationRequested)
                return;
            try
            {
                if (Existing(value) is not string path || Installer(Path.GetFileName(path)))
                    return;
                if (apps.TryGetValue(path, out var prev))
                {
                    string title = Tidy(label);
                    apps[path] = prev with
                    {
                        Running = prev.Running || running,
                        Source = prev.Source == "" ? source : prev.Source,
                        Name = prev.Source == "" && title != "" ? title : prev.Name,
                        Aliases = prev.Aliases + " " + title,
                    };
                }
                else
                    apps[path] = Describe(path, source, label, running);
                if (progress != null && elapsed.ElapsedMilliseconds >= 350)
                {
                    progress.Report(apps.Values.ToList());
                    elapsed.Restart();
                }
            }
            catch { }
        }
        foreach (string path in configured)
            Add(path, "In rules");
        try
        {
            var text = new StringBuilder(32768);
            foreach (var process in Process.GetProcesses())
            {
                using (process)
                    try
                    {
                        if (cancel.IsCancellationRequested)
                            continue;
                        using var handle = OpenProcess(0x1000, false, process.Id); // QUERY_LIMITED_INFORMATION
                        int len = text.Capacity;
                        text.Clear();
                        if (
                            !handle.IsInvalid && QueryFullProcessImageName(handle, 0, text, ref len)
                        )
                            Add(text.ToString(), running: true);
                    }
                    catch { }
            }
        }
        catch { }
        var folders = new List<(string Root, bool Menu, string? Profile)>();
        var hives = new List<(RegistryHive Hive, string Prefix, string? Profile)>
        {
            (RegistryHive.CurrentUser, "", null),
            (RegistryHive.LocalMachine, "", null),
        };
        foreach (
            var folder in new[]
            {
                Environment.SpecialFolder.Programs,
                Environment.SpecialFolder.CommonPrograms,
                Environment.SpecialFolder.DesktopDirectory,
                Environment.SpecialFolder.CommonDesktopDirectory,
            }
        )
        {
            try
            {
                string root = Environment.GetFolderPath(
                    folder,
                    Environment.SpecialFolderOption.DoNotVerify
                );
                if (!Local(root))
                    continue;
                bool menu =
                    folder
                    is Environment.SpecialFolder.Programs
                        or Environment.SpecialFolder.CommonPrograms;
                folders.Add((root, menu, null));
            }
            catch { }
        }
        var current = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var (root, user) in AppScope.Profiles)
        {
            if (CI.Equals(current, root))
                continue;
            folders.Add(
                (
                    Path.Combine(root, @"AppData\Roaming\Microsoft\Windows\Start Menu\Programs"),
                    true,
                    root
                )
            );
            folders.Add((Path.Combine(root, "Desktop"), false, root));
            hives.Add((RegistryHive.Users, user.Id + "\\", root));
        }
        foreach (var (root, menu, profile) in folders)
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                if (
                    !Local(root)
                    || (
                        File.GetAttributes(root)
                        & (FileAttributes.ReparsePoint | FileAttributes.Offline)
                    ) != 0
                )
                    continue;
                foreach (
                    string item in Directory.EnumerateFiles(
                        root,
                        "*",
                        menu ? Subfolders : LocalFiles
                    )
                )
                {
                    cancel.ThrowIfCancellationRequested();
                    try
                    {
                        string name = Path.GetFileNameWithoutExtension(item);
                        if (CI.Equals(Path.GetExtension(item), ".lnk"))
                            Add(ReadShortcut(item, profile), menu ? "Start menu" : "Desktop", name);
                        else if (CI.Equals(Path.GetExtension(item), ".exe"))
                            Add(item, menu ? "Start menu" : "Desktop");
                    }
                    catch { }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch { }
        }
        foreach (var (hive, prefix, profile) in hives)
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var key = RegistryKey.OpenBaseKey(hive, view);
                using var paths = key.OpenSubKey(
                    prefix + @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths"
                );
                if (paths == null)
                    continue;
                foreach (string app in paths.GetSubKeyNames())
                {
                    cancel.ThrowIfCancellationRequested();
                    try
                    {
                        using var item = paths.OpenSubKey(app);
                        var target =
                            item?.GetValue(
                                "",
                                null,
                                RegistryValueOptions.DoNotExpandEnvironmentNames
                            ) as string;
                        Add(ProfileTarget(target, profile), "Installed");
                    }
                    catch { }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch { }
        }
        try
        {
            using var packages = Registry.CurrentUser.OpenSubKey(
                @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages"
            );
            foreach (string id in packages?.GetSubKeyNames() ?? [])
            {
                cancel.ThrowIfCancellationRequested();
                try
                {
                    using var package = packages!.OpenSubKey(id);
                    if (package?.GetValue("PackageRootFolder") is not string root || !Local(root))
                        continue;
                    using var xml = XmlReader.Create(
                        Path.Combine(root, "AppxManifest.xml"),
                        new XmlReaderSettings
                        {
                            DtdProcessing = DtdProcessing.Prohibit,
                            XmlResolver = null,
                            MaxCharactersInDocument = 2_000_000,
                        }
                    );
                    var doc = XDocument.Load(xml);
                    XNamespace ns = doc.Root!.Name.Namespace;
                    foreach (
                        var node in doc.Root.Element(ns + "Applications")
                            ?.Elements(ns + "Application")
                            ?? []
                    )
                    {
                        string? relative = node.Attribute("Executable")?.Value;
                        var visual = node.Elements()
                            .FirstOrDefault(x => x.Name.LocalName == "VisualElements");
                        if (
                            string.IsNullOrEmpty(relative)
                            || Path.IsPathRooted(relative)
                            || relative.Contains("..")
                            || visual?.Attribute("AppListEntry")?.Value == "none"
                        )
                            continue;
                        var title = visual?.Attribute("DisplayName")?.Value;
                        Add(
                            Path.Combine(root, relative),
                            "Packaged",
                            title?.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)
                            == true
                                ? null
                                : title
                        );
                    }
                }
                catch { }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch { }
        return apps.Values.ToList();
    }

    public static Task<List<AppEntry>> Load(
        string[] configured,
        CancellationToken token,
        IProgress<List<AppEntry>> progress
    )
    {
        var result = new TaskCompletionSource<List<AppEntry>>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        var thread = new Thread(() =>
        {
            try
            {
                result.TrySetResult(Scan(configured, token, progress));
            }
            catch (OperationCanceledException)
            {
                result.TrySetCanceled(token);
            }
            catch (Exception e)
            {
                result.TrySetException(e);
            }
        })
        {
            IsBackground = true,
            Name = "App discovery",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return result.Task;
    }

    public static bool Related(AppEntry app, AppEntry candidate)
    {
        if (
            app.Shared
            || candidate.Shared
            || CI.Equals(app.File, candidate.File)
            || app.Folder.Length <= 3
        )
            return false;
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (
            CI.Equals(app.Folder, windows)
            || app.Folder.StartsWith(windows + "\\", StringComparison.OrdinalIgnoreCase)
        )
            return false;
        bool product = app.Product.Length > 0 && CI.Equals(app.Product, candidate.Product);
        bool company = app.Company.Length > 0 && CI.Equals(app.Company, candidate.Company);
        if (!product && !company)
            return false;
        return CI.Equals(app.Folder, candidate.Folder)
            || candidate.Folder.StartsWith(app.Folder + "\\", StringComparison.OrdinalIgnoreCase)
            || app.Folder.StartsWith(candidate.Folder + "\\", StringComparison.OrdinalIgnoreCase);
    }

    // Only inspect siblings of a selected program. Never turn suggestions into rules.
    public static List<AppEntry> Siblings(AppEntry app, CancellationToken cancel)
    {
        List<AppEntry> found = [];
        try
        {
            if (
                app.Shared
                || !Local(app.Folder)
                || app.Folder.Length <= 3
                || (app.Company == "" && app.Product == "")
                || app.Folder.StartsWith(
                    Environment.SystemDirectory,
                    StringComparison.OrdinalIgnoreCase
                )
                || CI.Equals(
                    app.Folder,
                    Environment.GetFolderPath(Environment.SpecialFolder.Windows)
                )
            )
                return found;
            foreach (
                var path in Directory.EnumerateFiles(app.Folder, "*.exe", LocalFiles).Take(100)
            )
            {
                if (cancel.IsCancellationRequested)
                    break;
                if (CI.Equals(path, app.File) || Installer(Path.GetFileName(path)))
                    continue;
                var other = Describe(path, "Nearby", null, false);
                if (Related(app, other))
                    found.Add(other);
            }
        }
        catch { }
        return found;
    }
}
