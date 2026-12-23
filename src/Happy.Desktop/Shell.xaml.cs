using System.Net.NetworkInformation;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Happy.Desktop;

public partial class Shell : Window
{
    Policy policy;
    bool busy;
    bool controls;
    bool refreshOnReturn;
    bool checkingAccess;
    bool readingPolicy;
    bool policyReadFailed;
    string id = "";
    string legacyId = "";
    string lastMode = "";
    Machine.Counts? recent;
    readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromSeconds(1) };

    readonly Dictionary<string, SolidColorBrush> colors = [];

    SolidColorBrush Color(string hex)
    {
        if (!colors.TryGetValue(hex, out var brush))
        {
            brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            colors.Add(hex, brush);
        }
        return brush;
    }

    void Say(string s, bool err = false)
    {
        Notice.Text = s;
        ShowNotice(err);
    }

    void Say(string prefix, string name, string suffix, bool err = false)
    {
        AppFonts.SetText(
            Notice,
            (prefix, AppFonts.Body),
            (name, AppFonts.UserText),
            (suffix, AppFonts.Body)
        );
        ShowNotice(err);
    }

    string? failedRefresh;

    void ShowNotice(bool err)
    {
        failedRefresh = null;
        Notice.Foreground = err ? Paint("DangerText") : Color("#C9CADD");
        MessageBoxBar.Background = err ? Paint("DangerFill") : Color("#242427");
        MessageBoxBar.Visibility = Visibility.Visible;
        Motion.Reveal(MessageBoxBar);
    }

    public Shell()
    {
        policy = PolicyStore.Load();
        inbox = ListInbox.Load();
        controls = Machine.ControlsEnabled();
        AccentTheme.Current.SetAccent(AccentPreference.Local.Load());
        InitializeComponent();
        LogPlot.Selected += SelectLogTime;
        LogPlot.ViewChanged += UpdateLogCaption;
        InitializeLogSettings();
        LogsPage.IsVisibleChanged += (_, _) => UpdateLogSession();
        StateChanged += (_, _) => UpdateLogSession();
        EnableWebLinks(this);
        LanguagePicker.SelectedIndex = Ru ? 1 : 0;
        LanguagePicker.SelectionChanged += ChangeLanguage;

        DarkCaption(this);
        DrawStatus();
        ShowVersion();
        InitializeAppUpdates();
        InitializeEarlyUpdatesCode();
        ShowPage(ProfilesTab);
        Render();
        // A tray launch can spend its whole lifetime without a Loaded event.
        if (recording.Mode == LogMode.Always)
            UpdateLogSession();
        copyFeedback.Tick += (_, _) => ClearCopyFeedback();
        NetworkChange.NetworkAddressChanged += NetworkChanged;
        NetworkChange.NetworkAvailabilityChanged += NetworkChanged;
        SystemEvents.PowerModeChanged += PowerChanged;
        Closed += (_, _) =>
        {
            CancelSiteCheck();
            StopLogs();
            logArchive.Dispose();
            clock.Stop();
            copyFeedback.Stop();
            NetworkChange.NetworkAddressChanged -= NetworkChanged;
            NetworkChange.NetworkAvailabilityChanged -= NetworkChanged;
            SystemEvents.PowerModeChanged -= PowerChanged;
            ipLookup.Invalidate();
        };
        _ = new SublevelHost(this, LogoFace, Overlay, Sidebar, EditorPane);
        InitializeSidebarShortcuts();
        PreviewKeyDown += ToolKey;
        TestHost.TextChanged += (_, _) => CancelSiteCheck();
        SiteProfile.SelectionChanged += (_, _) => CancelSiteCheck();
        // Windows can activate a minimized window before completing a taskbar
        // restore. Keep process startup and waits out of that message entirely.
        Deactivated += (_, _) => refreshOnReturn = true;
        Activated += (_, _) =>
            Dispatcher.InvokeAsync(RefreshSharedPolicy, DispatcherPriority.Background);
        clock.Tick += RefreshStatus;
        clock.Start();
        // Warm the initial, collapsed headers after the first frame. Later
        // subscription checks only mark hidden rows dirty.
        Dispatcher.InvokeAsync(
            () =>
            {
                if (rulesDirty && RulesList.Children.Count == 0)
                    BuildRuleTable();
            },
            DispatcherPriority.ApplicationIdle
        );
    }

    void ChangeLanguage(object sender, SelectionChangedEventArgs e)
    {
        if (LanguagePicker.SelectedIndex < 0 || Ru == (LanguagePicker.SelectedIndex == 1))
            return;
        UiLanguage.Current.Set(LanguagePicker.SelectedIndex == 1);
        ShowRecordingSettings();
        ShowLogRetention();
        MessageBoxBar.Visibility = Visibility.Collapsed;
        ColorsPanel.RefreshLanguage();
        RefreshStartup();
        Counters.Children.Clear();
        DrawStatus();
        ShowVersion();
        ShowAppUpdate();
        shown = null;
        ruleIndex = null;
        spotifyState = null;
        // Relabel the existing selection without restarting capture or reviewing
        // the recording against an identical policy.
        if (logRoutes != null)
            DisplayLogTime(logClock());
        RenderPolicyViews();
        if (!UiLanguage.Current.Save())
            Say(Tr("Couldn’t save the language for next time."), true);
    }

    async void RefreshSharedPolicy()
    {
        bool CanRefresh() =>
            !exiting && clock.IsEnabled && EditorIdle() && !editingLogRule && siteCheck == null;

        if (readingPolicy || !CanRefresh())
            return;
        readingPolicy = true;
        var snapshot = policy;
        Policy? latest;
        try
        {
            latest = await Task.Run(() =>
                PolicyStore.HasChanged(snapshot) ? PolicyStore.Load() : null
            );
            policyReadFailed = false;
        }
        catch (Exception)
        {
            if (snapshot == policy && CanRefresh() && !policyReadFailed)
            {
                policyReadFailed = true;
                Say(Tr("Couldn’t refresh shared routing settings. Happy will try again."), true);
            }
            return;
        }
        finally
        {
            readingPolicy = false;
        }
        // A dialog may have opened or a local save completed during the read.
        if (latest == null || snapshot != policy || !CanRefresh())
            return;
        policy = latest;
        InvalidateIp();
        Render();
    }

    async void RefreshStatus(object? sender, EventArgs e)
    {
        RefreshSharedPolicy();
        Refresh();
        TickRouteHealth();
        TickAppUpdates();
        PollLogs();
        if (ProfilesPage.IsVisible)
            RefreshExpirations(DateTimeOffset.UtcNow);
        SampleTraffic();
        if (BlockingPage.IsVisible && IsActive)
            RefreshSpotify();
        if (
            !refreshOnReturn
            || checkingAccess
            || busy
            || !IsActive
            || WindowState == WindowState.Minimized
        )
            return;

        refreshOnReturn = false;
        if (SettingsPage.IsVisible)
            RefreshStartup();
        checkingAccess = true;
        try
        {
            var approved = await Task.Run(Machine.ControlsEnabled);
            if (!IsLoaded || busy || refreshOnReturn || controls == approved)
                return;
            controls = approved;
            Refresh();
        }
        finally
        {
            checkingAccess = false;
        }
    }

    void ShowPage(Button tab)
    {
        bool wasTools = TestPage.Visibility == Visibility.Visible;
        Button[] b =
        [
            ProfilesTab,
            RulesTab,
            TestTab,
            SecurityTab,
            SettingsTab,
            BlockingTab,
            LogsTab,
        ];
        FrameworkElement[] pages =
        [
            ProfilesPage,
            RulesPage,
            TestPage,
            SecurityPage,
            SettingsPage,
            BlockingPage,
            LogsPage,
        ];
        for (int i = 0; i < b.Length; i++)
        {
            var active = b[i] == tab;
            b[i].Background = active ? Paint("SelectedRow") : Brushes.Transparent;
            b[i].Foreground = active ? Paint("AccentText") : Color("#B7B7BE");
            if (active)
                Motion.Show(pages[i]);
            else
                pages[i].Visibility = Visibility.Collapsed;
        }
        if (tab == RulesTab && rulesDirty)
            RenderRules();
        if (tab == TestTab && !wasTools)
            ShowTool(IpPane.Visibility == Visibility.Visible);
        if (tab != TestTab && wasTools)
            ResetIp();
        if (tab == BlockingTab)
        {
            RenderBlocking();
            RefreshSpotify();
        }
        if (tab == SettingsTab)
            RefreshStartup();
    }

    void Page(object sender, RoutedEventArgs e) => ShowPage((Button)sender);

    FontFamily RouteFont(string key) =>
        policy.Names.ContainsKey(key) ? AppFonts.UserText : AppFonts.Body;

    void Render()
    {
        legacyId = policy.Id;
        id = Engine.Revision(policy);
        RefreshLogRules();
        RenderPolicyViews();
    }

    void RenderPolicyViews()
    {
        RefreshSiteProfiles();
        Remember.IsChecked = policy.RememberMappings;
        DefaultText.FontFamily = RouteFont(policy.DefaultRoute);
        DefaultChevron.Visibility = Visibility.Visible;
        DefaultButton.ToolTip = Tr("Choose where traffic goes by default");
        string defaultName = RouteLabel(policy, policy.DefaultRoute);
        CountryFlags.SetText(DefaultText, defaultName);
        System.Windows.Automation.AutomationProperties.SetName(
            DefaultButton,
            Tr("Default route · ") + defaultName
        );
        expiryLabels.Clear();
        clearPings.Clear();
        healthRows.Clear();
        SyncRouteHealth();
        ProfilesList.Children.Clear();
        if (policy.Profiles.Count == 0)
            ProfilesList.Children.Add(
                Card(
                    policy.HasDirectDefault
                        ? Info(
                            Tr("No VPN routes"),
                            Tr(
                                "Direct uses your regular internet connection. Sites can see your public IP address."
                            )
                        )
                        : Info(Tr("Add your first route"), Tr("Nothing here yet"))
                )
            );
        foreach (var kv in policy.Profiles.OrderByDescending(x => x.Key == policy.DefaultRoute))
            ProfileRow(kv.Key, kv.Value);
        if (RulesPage.Visibility != Visibility.Visible)
        {
            var snapshot = policy;
            preparingRules = Task.Run(() => new RuleIndex(snapshot));
        }
        RenderRules();
        Refresh();
    }

    void Filter(object sender, TextChangedEventArgs e)
    {
        if (RulesList != null)
        {
            searchClosed.Clear();
            RenderRules();
        }
    }

    void Change(Action<Policy> update, bool background = false)
    {
        if (busy)
            throw new Exception(Tr("Wait for the current operation to finish."));
        var copy = JsonSerializer.Deserialize<Policy>(policy.Serialize())!;
        update(copy);
        // Save validates before writing. Compare the revisions already computed
        // for the banner instead of walking every subscribed rule again.
        string previousId = legacyId;
        PolicyStore.Save(copy, policy);
        if (
            copy.DefaultRoute != policy.DefaultRoute
            || copy.UserDefaults.Count != policy.UserDefaults.Count
            || copy.UserDefaults.Any(pair =>
                policy.UserDefaults.GetValueOrDefault(pair.Key) != pair.Value
            )
            || policy.Profiles.Any(pair => copy.Profiles.GetValueOrDefault(pair.Key) != pair.Value)
        )
            InvalidateIp();
        policy = copy;
        Render();
        if (background)
            return;
        if (legacyId == previousId)
        {
            Say(Tr("Saved. Routing is unchanged."));
            return;
        }
        Say(
            Apply.Visibility == Visibility.Visible
                ? Tr("Saved. Apply changes to update all routes. Connections may briefly drop.")
                : Tr("Saved locally. No network settings changed.")
        );
    }
}
