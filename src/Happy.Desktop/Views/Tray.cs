using System.Windows;
using System.Windows.Interop;

namespace Happy.Desktop;

public partial class Shell
{
    TrayIcon? tray;
    TrayMenu? trayMenu;
    SessionTime? session;
    bool exiting;
    string trayStatus = "Happy";
    (string Status, long SessionMinutes, long TotalMinutes)? shown;

    internal void EnableTray(bool startHidden = false)
    {
        Application.Current.SessionEnding += (_, _) => exiting = true;
        SourceInitialized += (_, _) =>
        {
            var source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)!;
            tray = new TrayIcon(source);
            tray.Open += RestoreEditor;
            tray.Menu += OpenMenu;
        };
        Loaded += LoadSession;
        if (startHidden)
            ContentRendered += HideAfterUpdate;
        Closing += (_, e) =>
        {
            if (exiting)
                return;
            if (tray is { Available: true })
            {
                e.Cancel = true;
                Hide();
            }
            else
                e.Cancel = busy || !ConfirmExit();
        };
        Closed += (_, _) =>
        {
            exiting = true;
            if (trayMenu != null)
                trayMenu.IsOpen = false;
            tray?.Dispose();
            session?.Observe(lastMode, DateTimeOffset.UtcNow, Environment.TickCount64);
            session?.Flush();
        };
    }

    void HideAfterUpdate(object? sender, EventArgs e)
    {
        ContentRendered -= HideAfterUpdate;
        if (tray is { Available: true })
            Hide();
    }

    async void LoadSession(object sender, RoutedEventArgs e)
    {
        Loaded -= LoadSession;
        var loaded = await Task.Run(SessionTime.Open);
        if (exiting)
            return;
        session = loaded;
        Refresh();
    }

    void RefreshSession(string mode, bool ready, bool paused)
    {
        if (session == null)
            return;
        session.Observe(mode, DateTimeOffset.UtcNow, Environment.TickCount64);
        var usage = session.Value;
        trayStatus = mode switch
        {
            "ON" when paused => Tr("VPNs paused"),
            "ON" when ready => Tr("Connected"),
            "ON" => Tr("Waiting for tunnel"),
            "TRIAL" => Tr("Temporary test"),
            "NEW" or "OFF" or "IDLE" => Tr("Disconnected"),
            "SEALED" => Tr("Router stopped"),
            "ERROR" => Tr("Service error"),
            _ => Tr("Status unavailable"),
        };
        bool running = mode is "ON" or "TRIAL";
        var current = (
            trayStatus,
            running ? usage.Session.Ticks / TimeSpan.TicksPerMinute : -1L,
            usage.Total.Ticks / TimeSpan.TicksPerMinute
        );
        if (shown == current)
            return;
        shown = current;
        SessionClock.Text = running ? usage.Clock : "00:00";
        TimerBadge.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        Lifetime.Text = usage.Statistic;
        tray?.Update(
            running ? $"Happy · {trayStatus} · {SessionClock.Text}" : $"Happy · {trayStatus}"
        );
        if (trayMenu is { IsOpen: true })
            UpdateMenu(trayMenu);
    }

    void UpdateMenu(TrayMenu menu)
    {
        menu.Update(
            trayStatus,
            SessionClock.Text,
            Lifetime.Text,
            !busy && !OwnedWindows.Cast<Window>().Any(w => w.IsVisible)
        );
    }

    void OpenMenu()
    {
        if (exiting)
            return;
        if (trayMenu == null)
        {
            trayMenu = new TrayMenu();
            trayMenu.ShowEditor.Click += (_, _) => RestoreEditor();
            trayMenu.ExitEditor.Click += (_, _) => Dispatcher.InvokeAsync(ExitEditor);
        }
        Refresh();
        UpdateMenu(trayMenu);
        trayMenu.IsOpen = true;
    }

    internal void RestoreEditor()
    {
        if (exiting)
            return;
        if (trayMenu != null)
            trayMenu.IsOpen = false;
        if (!IsVisible)
            Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        var target = OwnedWindows.Cast<Window>().LastOrDefault(w => w.IsVisible) ?? this;
        target.Activate();
    }

    bool ConfirmExit() => Ask(Tr("The app and its tray icon will close."), Tr("Exit Happy"));

    async void ExitEditor()
    {
        if (exiting || busy || OwnedWindows.Cast<Window>().Any(w => w.IsVisible))
            return;
        if (!ConfirmExit())
            return;
        if (CanInstallAutomatically())
            await InstallAppUpdate("exit");
        if (exiting)
            return;
        exiting = true;
        Close();
    }
}
