using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace Happy.Desktop;

internal enum LogMode
{
    OnOpen,
    Always,
    Manual,
}

internal readonly record struct RecordingSettings(LogMode Mode, int Delay)
{
    const string FileName = "log-recording.txt";
    internal const int Never = -1;
    internal static readonly int[] Delays = [0, 1, 5, 10, 15, 30, 60, Never];
    internal int EffectiveDelay => Mode == LogMode.Always ? Never : Delay;

    internal static RecordingSettings Load(string home)
    {
        try
        {
            var text = File.ReadAllText(Path.Combine(home, FileName));
            if (
                text.Split(' ') is [var name, var minutes]
                && Enum.TryParse<LogMode>(name, out var mode)
                && Enum.IsDefined(mode)
                && mode.ToString() == name
                && int.TryParse(minutes, CultureInfo.InvariantCulture, out int delay)
                && Delays.Contains(delay)
            )
                return new(mode, delay);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        // Missing or invalid preferences must never opt someone into background recording.
        return new(LogMode.OnOpen, 15);
    }

    internal void Save(string home)
    {
        if (!Enum.IsDefined(Mode) || !Delays.Contains(Delay))
            throw new ArgumentException("Invalid recording settings.");
        AppUpdates.SaveSetting(home, FileName, FormattableString.Invariant($"{Mode} {Delay}"));
    }

    internal static string DelayLabel(int minutes) =>
        minutes switch
        {
            Never => Tr("Never"),
            0 => Tr("Immediately"),
            1 => Tr("After 1 minute"),
            60 => Tr("After 1 hour"),
            _ => Ru ? $"Через {minutes} минут" : $"After {minutes} minutes",
        };
}

internal static class LogRetention
{
    const string FileName = "log-retention.txt";
    internal static readonly int[] Options = [30, 60, 180, 360, 720, 1440, 10080, 43200, 0];

    public static int Load(string home)
    {
        try
        {
            string saved = File.ReadAllText(Path.Combine(home, FileName));
            if (
                int.TryParse(
                    saved,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out int minutes
                ) && Options.Contains(minutes)
            )
                return minutes;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return 60;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        // An unreadable preference cannot authorize deleting an existing archive.
        return 0;
    }

    public static void Save(string home, int minutes)
    {
        if (!Options.Contains(minutes))
            throw new ArgumentOutOfRangeException(nameof(minutes));
        AppUpdates.SaveSetting(home, FileName, minutes.ToString(CultureInfo.InvariantCulture));
    }

    public static string Label(int minutes) =>
        minutes switch
        {
            0 => Tr("Keep all"),
            30 => Ru ? "30 минут" : "30 minutes",
            60 => Ru ? "1 час" : "1 hour",
            >= 10080 => minutes / 1440 + (Ru ? " дней" : " days"),
            _ => minutes / 60 + (Ru ? Plural(minutes / 60, " час", " часа", " часов") : " hours"),
        };
}

public partial class Shell
{
    readonly LogArchive logArchive = new(Path.Combine(PolicyStore.Home, "Logs"));
    DateTimeOffset nextLogCleanup;
    RecordingSettings recording;
    int logMinutes;

    void InitializeLogSettings()
    {
        recording = RecordingSettings.Load(PolicyStore.Home);
        logMinutes = LogRetention.Load(PolicyStore.Home);
        logEntries.Retention = logMinutes == 0 ? null : TimeSpan.FromMinutes(logMinutes);
        ShowRecordingSettings();
        ShowLogRetention();
    }

    void ShowRecordingSettings()
    {
        LogModePicker.SelectionChanged -= ChangeRecording;
        LogDelayPicker.SelectionChanged -= ChangeRecording;
        LogModePicker.SelectedIndex = (int)recording.Mode;
        LogDelayPicker.ItemsSource = RecordingSettings
            .Delays.Select(RecordingSettings.DelayLabel)
            .ToArray();
        LogDelayPicker.SelectedIndex = Array.IndexOf(
            RecordingSettings.Delays,
            recording.EffectiveDelay
        );
        LogDelayPicker.IsEnabled = recording.Mode != LogMode.Always;
        LogModePicker.SelectionChanged += ChangeRecording;
        LogDelayPicker.SelectionChanged += ChangeRecording;
    }

    void ChangeRecording(object sender, SelectionChangedEventArgs e)
    {
        if (LogModePicker.SelectedIndex < 0 || LogDelayPicker.SelectedIndex < 0)
            return;
        // Always overrides the delay without overwriting the user's last choice.
        var next =
            sender == LogModePicker
                ? recording with
                {
                    Mode = (LogMode)LogModePicker.SelectedIndex,
                }
                : recording with
                {
                    Delay = RecordingSettings.Delays[LogDelayPicker.SelectedIndex],
                };
        if (recording == next)
            return;
        try
        {
            next.Save(PolicyStore.Home);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowRecordingSettings();
            Say(Tr("Couldn’t save recording settings."), true);
            return;
        }
        if (next.Mode != recording.Mode)
            logRequested = false;
        recording = next;
        if (sender == LogModePicker)
            ShowRecordingSettings();
        UpdateLogSession();
    }

    void ShowLogRetention()
    {
        LogRetentionPicker.SelectionChanged -= ChangeLogRetention;
        LogRetentionPicker.ItemsSource = LogRetention.Options.Select(LogRetention.Label).ToArray();
        LogRetentionPicker.SelectedIndex = Array.IndexOf(LogRetention.Options, logMinutes);
        LogRetentionPicker.SelectionChanged += ChangeLogRetention;
    }

    void ChangeLogRetention(object sender, SelectionChangedEventArgs e)
    {
        if (LogRetentionPicker.SelectedIndex < 0)
            return;
        int minutes = LogRetention.Options[LogRetentionPicker.SelectedIndex];
        if (minutes == logMinutes)
            return;
        if (
            minutes != 0
            && (logMinutes == 0 || minutes < logMinutes)
            && Directory.Exists(logArchive.Root)
            && !Ask(Tr("Shorten retention and delete older recordings?"), "Shorten retention", true)
        )
        {
            ShowLogRetention();
            return;
        }
        try
        {
            LogRetention.Save(PolicyStore.Home, minutes);
            logMinutes = minutes;
            logEntries.Retention = minutes == 0 ? null : TimeSpan.FromMinutes(minutes);
            nextLogCleanup = default;
            PollLogs();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowLogRetention();
            Say(Tr("Couldn’t save the retention setting."), true);
        }
    }

    void CleanupRecordings(DateTimeOffset now)
    {
        if (now < nextLogCleanup)
            return;
        nextLogCleanup = now.AddMinutes(1);
        logArchive.Expire(logEntries.ArchiveCutoff(now));
    }

    internal static ProcessStartInfo LogFolderStartInfo(string folder)
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!Path.IsPathFullyQualified(windows))
            throw new DirectoryNotFoundException();
        return new ProcessStartInfo(Path.Combine(windows, "explorer.exe"))
        {
            UseShellExecute = false,
            ArgumentList = { Path.GetFullPath(folder) },
        };
    }

    void OpenLogFolder(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(logArchive.Root);
            using var explorer = Process.Start(LogFolderStartInfo(logArchive.Root));
            if (explorer != null)
                return;
        }
        catch (Exception ex)
            when (ex
                    is IOException
                        or UnauthorizedAccessException
                        or System.ComponentModel.Win32Exception
                        or InvalidOperationException
                        or System.Security.SecurityException
            )
        {
            // Let the user copy the path even if Explorer is unavailable.
        }
        ShowLogFolderPath(logArchive.Root);
    }

    void ShowLogFolderPath(string folder)
    {
        var (window, box) = Dialog(Tr("Couldn’t open the recordings folder."));
        var path = new TextBox
        {
            Text = folder,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = AppFonts.UserText,
            Margin = new Thickness(0, 16, 0, 16),
        };
        System.Windows.Automation.AutomationProperties.SetName(path, Tr("Logs"));
        System.Windows.Automation.AutomationProperties.SetAutomationId(path, "LogFolder");
        box.Children.Add(path);
        var close = NavigationButton(Tr("Close"), window.Close);
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.IsCancel = true;
        box.Children.Add(close);
        window.ContentRendered += (_, _) =>
        {
            path.Focus();
            path.SelectAll();
        };
        window.ShowDialog();
    }

    async void DeleteLogFiles(object sender, RoutedEventArgs e)
    {
        if (
            !Ask(
                Tr(
                    "Delete all saved Happy recordings, including protected history?"
                ),
                "Delete recordings",
                true
            )
        )
            return;
        DeleteRecordings.IsEnabled = false;
        try
        {
            // Serialize deletion after all previously captured events. Later
            // decisions can still enter the live table and start a fresh file.
            if (logMonitor != null)
                ReadLogBatch(logClock());
            bool cleared = await logArchive.ClearAsync();
            Say(
                cleared
                    ? Tr("Saved recordings deleted.")
                    : Tr("Some recordings couldn’t be deleted."),
                !cleared
            );
        }
        finally
        {
            DeleteRecordings.IsEnabled = true;
        }
    }
}
