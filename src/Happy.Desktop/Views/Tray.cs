using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace Happy.Desktop;

public partial class Shell
{
    TrayIcon? tray;
    TrayMenu? trayMenu;
    SessionTime? session;
    bool exiting;
    long editorActivation;
    string trayStatus = "Happy";
    (string Status, long SessionMinutes, long TotalMinutes)? shown;

    internal void EnableTray(bool startHidden = false)
    {
        Application.Current.SessionEnding += (_, _) => exiting = true;
        // Create the message target without showing or activating the editor.
        // A tray-only launch may run for days before WPF raises Loaded.
        var handle = new WindowInteropHelper(this).EnsureHandle();
        tray = new TrayIcon(HwndSource.FromHwnd(handle)!);
        tray.Open += RestoreEditor;
        tray.Menu += OpenMenu;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Handled || !IsActive || !ExitShortcut(e.Key, Keyboard.Modifiers, e.IsRepeat))
                return;
            e.Handled = true;
            ExitEditor();
        };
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
                e.Cancel = !CanExitEditor() || !ConfirmExit() || !CanExitEditor();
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
        LoadSession();
        StartSubscriptions();
        if (!startHidden || !tray.Available)
            Show();
    }

    async void LoadSession()
    {
        var loaded = await Task.Run(SessionTime.Open);
        if (exiting)
            return;
        session = loaded;
        Refresh();
    }

    void RefreshSession(string mode, bool ready, bool paused, bool directDefault)
    {
        if (session == null)
            return;
        session.Observe(mode, DateTimeOffset.UtcNow, Environment.TickCount64);
        var usage = session.Value;
        trayStatus = mode switch
        {
            "ON" when paused => Tr("VPNs paused"),
            "ON" when ready && directDefault => Tr("Routing on"),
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
        menu.Update(trayStatus, SessionClock.Text, Lifetime.Text, CanExitEditor());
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
        editorActivation++;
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

    internal static bool ExitShortcut(Key key, ModifierKeys modifiers, bool repeat) =>
        !repeat && key == Key.Q && modifiers == (ModifierKeys.Control | ModifierKeys.Shift);

    internal void RequestInstallExit()
    {
        bool Idle() => CanExitEditor() && EditorIdle() && lastMode != "TRIAL";
        bool Confirm()
        {
            RestoreEditor();
            long activation = editorActivation;
            return Idle() && ConfirmExit() && activation == editorActivation;
        }

        // This request belongs to an external installer. Do not start a second
        // installer from a cached automatic update on the way out.
        if (EditorReservation.ConfirmInstallExit(EditorReservation.ExitRequest, Idle, Confirm))
            CloseEditor();
    }

    // A pending background download can be cancelled. A shared-policy write or
    // an owned editor must survive both a tray exit and the no-tray fallback.
    bool CanExitEditor() =>
        !exiting
        && !busy
        && !handoffPending
        && !editingLogRule
        && !changingEarlyUpdates
        && applying == null
        && !OwnedWindows.Cast<Window>().Any(w => w.IsVisible);

    async void ExitEditor()
    {
        if (!CanExitEditor() || !ConfirmExit() || !CanExitEditor())
            return;
        long activation = editorActivation;
        if (CanInstallAutomatically() && await InstallAppUpdate("exit") != InstallOutcome.Skipped)
            return;
        // The editor may have been restored or a new task may have started while
        // checking the installer. Never discard an edit on an abandoned handoff.
        if (activation != editorActivation || !CanExitEditor())
            return;
        CloseEditor();
    }

    void CloseEditor()
    {
        exiting = true;
        Close();
    }
}
