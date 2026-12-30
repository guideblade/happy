using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Happy.Desktop;

public partial class Shell
{
    const string UpdateRateLimit = "GitHub rate limit. Retry at {0}.";
    const string UpdateCheckFailed = "Couldn’t check for updates. Try again later.";
    const string UpdateVerificationFailed = "Couldn’t verify this release. Try again later.";
    const string UpdateDownloadFailed = "Couldn’t download the update. Try again later.";
    const string OccupiedSessions = "Exit Happy in Windows sessions {0} before installing.";
    string blockingSessions = "";
    bool handoffPending;
    bool retriedMissingRelease;

    enum InstallOutcome
    {
        Skipped,
        Deferred,
        Started,
    }

    UpdateMode updateMode = UpdateMode.Check;
    AppRelease? appRelease;
    CancellationTokenSource? updateWork;
    DateTimeOffset nextUpdateCheck;
    DateTimeOffset? lastUpdateCheck;
    bool updatesStarted,
        updateReady;
    int downloadPercent;
    string updateActivity = "";
    string updateError = "";
    int earlyKeyIndex;
    long lastEarlyKey;
    bool earlyUpdates;
    bool changingEarlyUpdates;

    void InitializeEarlyUpdatesCode()
    {
        SettingsPage.IsVisibleChanged += (_, _) =>
        {
            earlyKeyIndex = 0;
            if (!SettingsPage.IsVisible)
                EarlyUpdatesRow.Visibility = Visibility.Collapsed;
        };
        Deactivated += (_, _) => earlyKeyIndex = 0;
        PreviewMouseDown += (_, _) => earlyKeyIndex = 0;
        PreviewKeyDown += EarlyUpdatesKey;
    }

    // FocusCues runs before routed key events. Typing on the page should not
    // outline the last clicked button or the entire scroll viewer.
    internal bool IsEarlyUpdatesKey(Key key, ModifierKeys modifiers, object? target) =>
        key is >= Key.A and <= Key.Z
        && SettingsPage.IsVisible
        && !Overlay.IsVisible
        && (modifiers & ~ModifierKeys.Shift) == 0
        && target is not (TextBoxBase or PasswordBox or ComboBox or ComboBoxItem);

    // Track only the matched prefix. The code reveals a control and never changes a preference.
    void EarlyUpdatesKey(object sender, KeyEventArgs e)
    {
        const string code = "EARLYBIRD";
        if (e.Key is Key.LeftShift or Key.RightShift)
            return;
        if (!IsEarlyUpdatesKey(e.Key, Keyboard.Modifiers, e.OriginalSource))
        {
            earlyKeyIndex = 0;
            return;
        }
        if (e.IsRepeat)
            return;
        long now = Environment.TickCount64;
        if (now - lastEarlyKey > 10000)
            earlyKeyIndex = 0;
        lastEarlyKey = now;
        if (e.Key != Key.A + (code[earlyKeyIndex] - 'A'))
        {
            earlyKeyIndex = e.Key == Key.E ? 1 : 0;
            return;
        }
        if (++earlyKeyIndex != code.Length)
            return;
        earlyKeyIndex = 0;
        Motion.Show(EarlyUpdatesRow);
        SettingsPage.UpdateLayout();
        UpdatesCard.BringIntoView(
            new Rect(
                0,
                0,
                UpdatesCard.ActualWidth,
                UpdatesCard.ActualHeight + BorderMetrics.CardGap
            )
        );
    }

    void InitializeAppUpdates()
    {
        UpdateModePicker.SelectedIndex = (int)updateMode;
        ShowAppUpdate();
    }

    internal void StartAppUpdates()
    {
        updateMode = AppUpdates.Load(AppUpdates.Folder);
        InitializeEarlyUpdates();
        InitializeAppUpdates();
        UpdateModePicker.SelectionChanged += UpdatePreferenceChanged;
        ContentRendered += ShowMissedReleases;
        Closed += (_, _) => updateWork?.Cancel();
        nextUpdateCheck = DateTimeOffset.UtcNow.AddSeconds(15);
        updatesStarted = true;
    }

    void InitializeEarlyUpdates()
    {
        earlyUpdates = Machine.EarlyUpdatesEnabled();
        EarlyUpdatesToggle.IsChecked = earlyUpdates;
        EarlyUpdatesToggle.Checked += EarlyUpdatesChanged;
        EarlyUpdatesToggle.Unchecked += EarlyUpdatesChanged;
    }

    async void EarlyUpdatesChanged(object sender, RoutedEventArgs e)
    {
        bool enabled = EarlyUpdatesToggle.IsChecked == true;
        if (enabled == earlyUpdates || changingEarlyUpdates)
            return;
        changingEarlyUpdates = true;
        updateActivity = "Waiting for Windows administrator approval…";
        ShowAppUpdate();
        bool saved = false;
        try
        {
            await Machine.SetEarlyUpdates(enabled);
            saved = true;
        }
        catch (OperationCanceledException) { }
        catch
        {
            Say(Tr("Couldn’t save update settings."), true);
        }
        finally
        {
            changingEarlyUpdates = false;
            updateActivity = "";
            RefreshEarlyUpdates();
            ShowAppUpdate();
        }
        if (saved && earlyUpdates != enabled)
            Say(Tr("Couldn’t save update settings."), true);
    }

    void RefreshEarlyUpdates()
    {
        bool previous = earlyUpdates;
        earlyUpdates = Machine.EarlyUpdatesEnabled();
        if (EarlyUpdatesToggle.IsChecked != earlyUpdates)
            EarlyUpdatesToggle.IsChecked = earlyUpdates;
        if (previous == earlyUpdates)
            return;
        if (
            EarlyUpdatesToggle.IsVisible
            && EarlyUpdatesToggle.Template?.FindName("Thumb", EarlyUpdatesToggle)
                is FrameworkElement thumb
        )
            Motion.SlideThumb(thumb);
        // An administrator in another session may have changed the shared policy.
        updateWork?.Cancel();
        appRelease = null;
        updateReady = false;
        lastUpdateCheck = null;
        if (updateError != UpdateRateLimit)
        {
            updateError = "";
            nextUpdateCheck = DateTimeOffset.UtcNow;
        }
        ShowAppUpdate();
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
        if (updateError != UpdateRateLimit)
            nextUpdateCheck = DateTimeOffset.UtcNow;
        ShowAppUpdate();
    }

    // A successful check authorizes a manual download for an hour, independent
    // of release publication time and the next scheduled background check.
    bool RecentUpdateCheck(DateTimeOffset now) =>
        lastUpdateCheck is { } at && now >= at && now - at <= TimeSpan.FromHours(1);

    void TickAppUpdates()
    {
        if (!updatesStarted || exiting || changingEarlyUpdates)
            return;
        RefreshEarlyUpdates();
        if (updateWork != null)
            return;
        var now = DateTimeOffset.UtcNow;
        if (updateMode != UpdateMode.Manual && now >= nextUpdateCheck)
            _ = FetchAppUpdate(check: true);
        else if (appRelease is { } release && !release.IsAvailable(now))
        {
            AcceptAppUpdate(null, release.AvailableAt);
            ShowAppUpdate();
        }
        else if (
            !updateReady
            && UpdateAction.Visibility == Visibility.Visible
            && !RecentUpdateCheck(now)
        )
            ShowAppUpdate();
        else if (!IsVisible && CanInstallAutomatically())
            _ = InstallAppUpdate("tray");
    }

    void CheckUpdatesNow(object sender, RoutedEventArgs e) => _ = FetchAppUpdate(check: true);

    void OpenLatestRelease(object sender, RoutedEventArgs e) =>
        ShowWebLink(this, new Uri("https://github.com/guideblade/happy/releases/latest"));

    void SidebarUpdateClicked(object sender, RoutedEventArgs e)
    {
        ShowPage(SettingsTab);
        SettingsPage.UpdateLayout();
        UpdatesCard.BringIntoView();
        // Use the same eligibility checks and download or restart action as Settings.
        if (UpdateAction.IsVisible && UpdateAction.IsEnabled)
            UpdateAction.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    void UpdateClicked(object sender, RoutedEventArgs e)
    {
        var now = DateTimeOffset.UtcNow;
        if (appRelease?.IsAvailable(now) != true || (!updateReady && !RecentUpdateCheck(now)))
        {
            ShowAppUpdate();
            return;
        }
        if (updateReady)
            _ = InstallAppUpdate("restart");
        else
            _ = FetchAppUpdate(check: false);
    }

    void UpdateFailed(GitHubRateLimitException limit) =>
        UpdateFailed(UpdateRateLimit, limit.RetryAt);

    void UpdateFailed(string message, DateTimeOffset? retryAt = null)
    {
        appRelease = null;
        updateReady = false;
        lastUpdateCheck = null;
        updateError = message;
        nextUpdateCheck = retryAt ?? DateTimeOffset.UtcNow.AddHours(1);
    }

    void AcceptAppUpdate(AppRelease? release, DateTimeOffset? retryAt)
    {
        retriedMissingRelease = false;
        appRelease = release;
        updateReady = false;
        var now = DateTimeOffset.UtcNow;
        lastUpdateCheck = now;
        nextUpdateCheck = now.AddDays(1);
        if (updateMode != UpdateMode.Manual && retryAt is { } retry && retry < nextUpdateCheck)
            nextUpdateCheck = retry;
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
        AppUpdates.DownloadProof? proof = null;
        try
        {
            if (check)
            {
                appRelease = null;
                updateReady = false;
                lastUpdateCheck = null;
                updateActivity = "Checking GitHub…";
                ShowAppUpdate();
                var (found, retryAt, fresh) = await AppUpdates.Check(timed.Token);
                proof = fresh;
                timed.Token.ThrowIfCancellationRequested();
                AcceptAppUpdate(found, retryAt);
                if (found == null)
                    return;
            }

            if (appRelease is { } candidate)
            {
                if (!candidate.IsAvailable(DateTimeOffset.UtcNow))
                {
                    AcceptAppUpdate(null, candidate.AvailableAt);
                    return;
                }
                if (!check)
                {
                    updateActivity = "Verifying installer…";
                    ShowAppUpdate();
                }
                bool cached = await candidate.IsCached(AppUpdates.Folder, timed.Token);
                timed.Token.ThrowIfCancellationRequested();
                updateReady = cached;
            }

            if (
                appRelease is { } release
                && release.IsAvailable(DateTimeOffset.UtcNow)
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
                await release.Download(AppUpdates.Folder, progress, timed.Token, proof);
                timed.Token.ThrowIfCancellationRequested();
                updateReady = true;
            }
            nextUpdateCheck = DateTimeOffset.UtcNow.AddDays(1);
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested) { }
        catch (GitHubRateLimitException limit)
        {
            UpdateFailed(limit);
        }
        catch (System.Net.Http.HttpRequestException ex)
            when (check && !downloading && ex.StatusCode == HttpStatusCode.NotFound)
        {
            // GitHub can expose the new tag briefly before the signing job finishes.
            // Recheck once sooner, then use the normal hourly failure interval.
            UpdateFailed(
                UpdateVerificationFailed,
                retriedMissingRelease ? null : DateTimeOffset.UtcNow.AddMinutes(5)
            );
            retriedMissingRelease = true;
        }
        catch (UpdateTransferException) when (downloading)
        {
            // Keep the offer until its original expiry. A manual retry still
            // revalidates the release and never inherits the one-check proof.
            updateError = UpdateDownloadFailed;
            nextUpdateCheck = DateTimeOffset.UtcNow.AddHours(1);
        }
        catch (Exception ex)
        {
            UpdateFailed(
                ex is InvalidDataException ? UpdateVerificationFailed
                : downloading ? UpdateDownloadFailed
                : UpdateCheckFailed
            );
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
        && !editingLogRule
        && !changingEarlyUpdates
        && !scanning
        && checking.Count == 0
        && !Overlay.IsVisible
        && trayMenu?.IsOpen != true
        && !OwnedWindows.Cast<Window>().Any(w => w.IsVisible);

    bool CanInstallAutomatically() =>
        updatesStarted
        && !changingEarlyUpdates
        && !exiting
        && updateReady
        && updateWork == null
        && updateError == ""
        && appRelease is { } release
        && release.IsAvailable(DateTimeOffset.UtcNow)
        && release.Automatic(updateMode, UpdateMode.Install, AppUpdates.Current)
        && lastMode != "TRIAL"
        && EditorIdle();

    async Task<InstallOutcome> InstallAppUpdate(string after)
    {
        if (
            updateWork != null
            || !updateReady
            || appRelease is not { } release
            || !release.IsAvailable(DateTimeOffset.UtcNow)
            || exiting
        )
            return InstallOutcome.Skipped;
        using var work = new CancellationTokenSource();
        long activation = editorActivation;
        var requestedMode = updateMode;
        bool requestedEarly = earlyUpdates;
        handoffPending = true;
        updateWork = work;
        updateActivity = "Verifying installer…";
        updateError = "";
        ShowAppUpdate();
        bool verified = false;
        bool launched = false;
        try
        {
            // Keep a read-only sharing lock through CreateProcess. A user can
            // restore the editor or change preferences during the asynchronous hash.
            using var installer = await release.VerifyInstaller(AppUpdates.Folder, work.Token);
            using var timed = CancellationTokenSource.CreateLinkedTokenSource(work.Token);
            timed.CancelAfter(TimeSpan.FromSeconds(30));
            await AppUpdates.Revalidate(release, timed.Token);
            timed.Token.ThrowIfCancellationRequested();
            verified = true;
            bool MayClose() =>
                EditorReservation.CanClose(
                    EditorIdle() && (after == "restart" || lastMode != "TRIAL"),
                    exiting,
                    work.IsCancellationRequested,
                    activation != editorActivation || after == "tray" && IsVisible
                );
            bool Eligible() =>
                updateReady
                && ReferenceEquals(appRelease, release)
                && updateMode == requestedMode
                && earlyUpdates == requestedEarly
                && Machine.EarlyUpdatesEnabled() == requestedEarly
                && release.IsAvailable(DateTimeOffset.UtcNow)
                && (
                    after == "restart"
                    || release.Automatic(updateMode, UpdateMode.Install, AppUpdates.Current)
                );
            if (!Eligible())
                return InstallOutcome.Skipped;
            if (!MayClose())
            {
                if (after == "restart")
                    updateError = "Finish the current task before installing.";
                return InstallOutcome.Deferred;
            }
            using var reservation = EditorReservation.Reserve(
                PolicyStore.SharedHome,
                out var sessions
            );
            if (reservation == null)
            {
                blockingSessions = string.Join(", ", sessions);
                updateError =
                    sessions.Length > 0
                        ? OccupiedSessions
                        : "Exit Happy in other Windows sessions before installing.";
                if (after == "exit")
                    RestoreEditor();
                return InstallOutcome.Deferred;
            }
            // Setup acquires a compatible read gate and signals before waiting for our
            // PID. No other editor may start between verification and file replacement.
            using var accepted = EditorReservation.Acknowledgment(out string ticket);
            using var approval = EditorReservation.Approval(ticket);
            using var setup = Process.Start(
                new ProcessStartInfo(installer.Name)
                {
                    UseShellExecute = true,
                    WorkingDirectory = AppUpdates.Folder,
                    ArgumentList =
                    {
                        "/VERYSILENT",
                        "/NORESTART",
                        "/SUPPRESSMSGBOXES",
                        "/SP-",
                        Ru ? "/LANG=ru" : "/LANG=en",
                        $"/HAPPYPID={Environment.ProcessId}",
                        "/HAPPYHANDOFF=" + ticket,
                        "/HAPPYCONFIRM=1",
                        "/HAPPYUPDATE=" + after,
                    },
                }
            ) ?? throw new IOException();
            launched = true;
            if (!await Task.Run(() => accepted.WaitOne(TimeSpan.FromSeconds(20))))
                throw new IOException();
            // Setup already holds the approval handle. A later, unrelated exit
            // cannot approve a handoff cancelled while waiting for elevation.
            if (!EditorReservation.ApproveUpdate(approval, MayClose(), Eligible()))
            {
                updateError = "Finish the current task before installing.";
                return InstallOutcome.Deferred;
            }
            CloseEditor();
            return InstallOutcome.Started;
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested) { }
        catch (GitHubRateLimitException limit)
        {
            UpdateFailed(limit);
        }
        catch (System.ComponentModel.Win32Exception ex)
            when (verified && ex.NativeErrorCode == 1223)
        {
            // A declined elevation prompt must not start another automatic attempt.
            updateError = "Installation cancelled. Choose Install and restart to try again.";
        }
        catch (Exception)
        {
            UpdateFailed(verified ? "Couldn’t start the installer." : UpdateVerificationFailed);
        }
        finally
        {
            handoffPending = false;
            updateActivity = "";
            updateWork = null;
            if (!exiting)
                ShowAppUpdate();
        }
        return launched ? InstallOutcome.Deferred : InstallOutcome.Skipped;
    }

    void ShowAppUpdate()
    {
        var now = DateTimeOffset.UtcNow;
        bool updateAvailable = appRelease?.IsAvailable(now) == true;
        bool working = updateActivity != "";
        EarlyUpdatesToggle.IsEnabled = !working;
        bool offer = updateAvailable && (updateReady || RecentUpdateCheck(now));
        bool showCheck = !offer && !(working && updateAvailable);
        bool manualDownload =
            !working
            && !offer
            && updateError
                is UpdateRateLimit
                    or UpdateCheckFailed
                    or UpdateVerificationFailed
                    or UpdateDownloadFailed;
        LatestReleaseButton.Visibility = manualDownload ? Visibility.Visible : Visibility.Collapsed;
        CheckUpdateButton.Visibility = showCheck ? Visibility.Visible : Visibility.Collapsed;
        CheckUpdateButton.IsEnabled = showCheck && !working;
        UpdateIndicator.Visibility = updateAvailable ? Visibility.Visible : Visibility.Collapsed;
        UpdateAction.IsEnabled = offer && !working;
        UpdateAction.Visibility = offer && !working ? Visibility.Visible : Visibility.Collapsed;
        UpdateAction.Content = updateReady ? Tr("Install and restart") : Tr("Download update");
        SidebarUpdate.Content = updateReady ? Tr("Update") : Tr("Download update");
        UpdateStatus.Foreground = Paint(
            updateError != "" ? "DangerText"
            : updateAvailable ? "AccentText"
            : "Muted"
        );
        UpdateStatus.Text =
            working
                ? Tr(updateActivity)
                    + (updateActivity == "Downloading update" ? $" · {downloadPercent}%" : "")
            : updateError == UpdateRateLimit
                ? string.Format(
                    Tr(UpdateRateLimit),
                    nextUpdateCheck.ToLocalTime().ToString("HH:mm:ss", DisplayCulture)
                )
            : updateError == OccupiedSessions
                ? string.Format(Tr(OccupiedSessions), blockingSessions)
            : updateError != "" ? Tr(updateError)
            : appRelease == null || !updateAvailable
                ? lastUpdateCheck != null ? Tr("Happy is up to date.")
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
