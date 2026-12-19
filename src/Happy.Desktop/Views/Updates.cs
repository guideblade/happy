using System.Windows;
using System.Windows.Controls;

namespace Happy.Desktop;

public partial class Shell
{
    UpdateMode updateMode = UpdateMode.Check;
    AppRelease? appRelease;
    CancellationTokenSource? updateWork;
    DateTime nextUpdateCheck;
    bool updatesStarted,
        updateReady,
        checkedForUpdate;
    int downloadPercent;
    string updateActivity = "";
    string updateError = "";

    void InitializeAppUpdates()
    {
        UpdateModePicker.SelectedIndex = (int)updateMode;
        ShowAppUpdate();
    }

    internal void StartAppUpdates()
    {
        updateMode = AppUpdates.Load(AppUpdates.Folder);
        InitializeAppUpdates();
        UpdateModePicker.SelectionChanged += UpdatePreferenceChanged;
        ContentRendered += ShowMissedReleases;
        Closed += (_, _) => updateWork?.Cancel();
        nextUpdateCheck = DateTime.UtcNow.AddSeconds(15);
        updatesStarted = true;
    }

    void UpdatePreferenceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (UpdateModePicker.SelectedIndex < 0 || UpdateModePicker.SelectedIndex == (int)updateMode)
            return;
        var selected = (UpdateMode)UpdateModePicker.SelectedIndex;
        try
        {
            AppUpdates.Save(AppUpdates.Folder, selected);
        }
        catch
        {
            UpdateModePicker.SelectedIndex = (int)updateMode;
            Say(Tr("Couldn’t save update settings."), true);
            return;
        }
        updateMode = selected;
        updateWork?.Cancel();
        nextUpdateCheck = DateTime.UtcNow;
        ShowAppUpdate();
    }

    void TickAppUpdates()
    {
        if (!updatesStarted || exiting || updateWork != null)
            return;
        if (updateMode != UpdateMode.Manual && DateTime.UtcNow >= nextUpdateCheck)
            _ = FetchAppUpdate(check: true);
        else if (!IsVisible && CanInstallAutomatically())
            _ = InstallAppUpdate("tray");
    }

    void CheckUpdatesNow(object sender, RoutedEventArgs e) => _ = FetchAppUpdate(check: true);

    void UpdateClicked(object sender, RoutedEventArgs e)
    {
        if (updateReady)
            _ = InstallAppUpdate("restart");
        else
            _ = FetchAppUpdate(check: false);
    }

    async Task FetchAppUpdate(bool check)
    {
        if (updateWork != null || exiting)
            return;
        using var work = new CancellationTokenSource();
        using var timed = CancellationTokenSource.CreateLinkedTokenSource(work.Token);
        timed.CancelAfter(TimeSpan.FromSeconds(30));
        updateWork = work;
        updateError = "";
        bool downloading = false;
        try
        {
            if (check)
            {
                updateActivity = "Checking GitHub…";
                ShowAppUpdate();
                var found = await AppUpdates.Check(timed.Token);
                bool cached = found != null && await found.IsCached(AppUpdates.Folder, timed.Token);
                timed.Token.ThrowIfCancellationRequested();
                appRelease = found;
                updateReady = cached;
            }

            if (
                appRelease is { } release
                && !updateReady
                && (
                    !check || release.Automatic(updateMode, UpdateMode.Download, AppUpdates.Current)
                )
            )
            {
                downloading = true;
                downloadPercent = 0;
                updateActivity = "Downloading update";
                ShowAppUpdate();
                timed.CancelAfter(TimeSpan.FromMinutes(15));
                var progress = new Progress<int>(value =>
                {
                    if (updateWork != work || downloadPercent == value)
                        return;
                    downloadPercent = value;
                    ShowAppUpdate();
                });
                await release.Download(AppUpdates.Folder, progress, timed.Token);
                work.Token.ThrowIfCancellationRequested();
                updateReady = true;
            }
            checkedForUpdate = true;
            nextUpdateCheck = DateTime.UtcNow.AddDays(1);
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested) { }
        catch (Exception ex)
        {
            updateError =
                ex is InvalidDataException ? "Couldn’t verify this release. Try again later."
                : downloading ? "Couldn’t download the update. Try again later."
                : "Couldn’t check for updates. Try again later.";
            nextUpdateCheck = DateTime.UtcNow.AddHours(1);
        }
        finally
        {
            updateActivity = "";
            updateWork = null;
            if (!exiting)
                ShowAppUpdate();
        }
    }

    bool EditorIdle() =>
        !busy
        && applying == null
        && !refreshingFeeds
        && !scanning
        && checking.Count == 0
        && !Overlay.IsVisible
        && trayMenu?.IsOpen != true
        && !OwnedWindows.Cast<Window>().Any(w => w.IsVisible);

    bool CanInstallAutomatically() =>
        updatesStarted
        && !exiting
        && updateReady
        && updateWork == null
        && updateError == ""
        && appRelease?.Automatic(updateMode, UpdateMode.Install, AppUpdates.Current) == true
        && lastMode != "TRIAL"
        && EditorIdle();

    async Task InstallAppUpdate(string after)
    {
        if (updateWork != null || !updateReady || appRelease is not { } release || exiting)
            return;
        using var work = new CancellationTokenSource();
        updateWork = work;
        updateActivity = "Verifying installer…";
        updateError = "";
        ShowAppUpdate();
        try
        {
            // Keep a read-only sharing lock through CreateProcess. A user can
            // restore the editor or change preferences during the asynchronous hash.
            using var installer = await release.VerifyInstaller(AppUpdates.Folder, work.Token);
            if (exiting || work.IsCancellationRequested || after == "tray" && IsVisible)
                return;
            if (
                after != "restart"
                && !release.Automatic(updateMode, UpdateMode.Install, AppUpdates.Current)
            )
                return;
            if (!EditorIdle() || after != "restart" && lastMode == "TRIAL")
            {
                if (after == "restart")
                    updateError = "Finish the current task before installing.";
                return;
            }
            using var setup = Process.Start(
                new ProcessStartInfo(installer.Name)
                {
                    UseShellExecute = false,
                    WorkingDirectory = AppUpdates.Folder,
                    ArgumentList =
                    {
                        "/VERYSILENT",
                        "/NORESTART",
                        "/SUPPRESSMSGBOXES",
                        "/SP-",
                        Ru ? "/LANG=ru" : "/LANG=en",
                        $"/HAPPYPID={Environment.ProcessId}",
                        "/HAPPYUPDATE=" + after,
                    },
                }
            ) ?? throw new IOException();
            exiting = true;
            Close();
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested) { }
        catch (Exception ex)
        {
            updateReady = ex is not (InvalidDataException or FileNotFoundException);
            updateError = updateReady
                ? "Couldn’t start the installer."
                : "Couldn’t verify this release. Try again later.";
        }
        finally
        {
            updateActivity = "";
            updateWork = null;
            if (!exiting)
                ShowAppUpdate();
        }
    }

    void ShowAppUpdate()
    {
        bool available = appRelease != null;
        bool working = updateActivity != "";
        CheckUpdateButton.IsEnabled = !working;
        UpdateIndicator.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
        UpdateAction.Visibility = available && !working ? Visibility.Visible : Visibility.Collapsed;
        UpdateAction.Content = updateReady ? Tr("Install and restart") : Tr("Download update");
        UpdateStatus.Foreground = Paint(
            updateError != "" ? "DangerText"
            : available ? "AccentText"
            : "Muted"
        );
        UpdateStatus.Text =
            working
                ? Tr(updateActivity)
                    + (updateActivity == "Downloading update" ? $" · {downloadPercent}%" : "")
            : updateError != "" ? Tr(updateError)
            : appRelease == null
                ? checkedForUpdate ? Tr("Happy is up to date.")
                    : ""
            : (
                updateReady ? Tr("Ready to install")
                : appRelease.Version.Major > AppUpdates.Current.Major ? Tr("Major update available")
                : Tr("Update available")
            )
                + " · "
                + appRelease.Version;
        UpdateResult.Visibility =
            UpdateStatus.Text == "" ? Visibility.Collapsed : Visibility.Visible;
    }
}
