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
    readonly PolicyEditor writer = new(
        PolicyStore.Save,
        PolicyStore.SaveCatalogs,
        PolicyStore.ReviewToken
    );
    CompiledPolicy plan = null!;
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
        Notice.ToolTip = null;
        System.Windows.Automation.AutomationProperties.SetHelpText(Notice, "");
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
        bool snowfall = SnowPreference.Load();
        SnowfallToggle.IsChecked = snowfall;
        Snow.SetEnabled(snowfall);
        RefreshSnowfall();
        SnowfallToggle.Checked += ChangeSnowfall;
        SnowfallToggle.Unchecked += ChangeSnowfall;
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
        // Recheck the local date at midnight and after clock changes or sleep.
        clock.Tick += (_, _) => RefreshSnowfall();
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

    internal void RefreshSnowfall()
    {
        bool inSeason = Snowfall.InSeason(Snow.LocalNow());
        if ((SnowfallCard.Visibility == Visibility.Visible) == inSeason)
            return;
        SnowfallCard.Visibility = inSeason ? Visibility.Visible : Visibility.Collapsed;
        Snow.Refresh();
    }

    void ChangeSnowfall(object sender, RoutedEventArgs e)
    {
        bool enabled = SnowfallToggle.IsChecked == true;
        if (enabled == Snow.Preference)
            return;
        try
        {
            SnowPreference.Save(enabled);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SnowfallToggle.IsChecked = !enabled;
            Say(Tr("Couldn’t save the snowfall setting."), true);
            return;
        }
        Snow.SetEnabled(enabled);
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
        PolicyEditor.Result? latest;
        try
        {
            latest = await Task.Run(() =>
            {
                if (!PolicyStore.HasChanged(snapshot) && !PolicyStore.HasCatalogChanges(snapshot))
                    return null;
                var loaded = PolicyStore.Load();
                return new PolicyEditor.Result(
                    loaded,
                    PolicyStore.ReviewToken(snapshot) == PolicyStore.ReviewToken(loaded)
                        ? null
                        : loaded.Compile()
                );
            });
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
        PublishPolicy(latest);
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
        if (tab == SecurityTab)
            RefreshZapret();
    }

    void Page(object sender, RoutedEventArgs e) => ShowPage((Button)sender);

    FontFamily RouteFont(string key) =>
        policy.Names.ContainsKey(key) ? AppFonts.UserText : AppFonts.Body;

    void Render(CompiledPolicy? prepared = null)
    {
        plan = prepared ?? policy.Compile();
        legacyId = plan.Id;
        id = plan.Revision;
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
        RenderProfiles();
        if (RulesPage.Visibility != Visibility.Visible)
        {
            var snapshot = policy;
            var current = plan;
            preparingRules = Task.Run(() => new RuleIndex(snapshot, current));
        }
        RenderRules();
        Refresh();
    }

    void RenderProfiles()
    {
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
    }

    void Filter(object sender, TextChangedEventArgs e)
    {
        if (RulesList != null)
        {
            searchClosed.Clear();
            RenderRules();
        }
    }

    void PublishPolicy(PolicyEditor.Result result)
    {
        var copy = result.Document;
        if (result.Plan == null)
        {
            policy = copy;
            RenderProfiles();
            return;
        }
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
        Render(result.Plan);
    }

    async Task PublishCatalogsAsync(
        Policy snapshot,
        IReadOnlyDictionary<string, Subscription> updates
    )
    {
        if (busy || snapshot != policy || exiting)
            throw new IOException(PolicyStore.ChangedMessage);
        busy = true;
        try
        {
            var result = await writer.Catalogs(snapshot, updates);
            if (!exiting && snapshot == policy)
                PublishPolicy(result);
        }
        finally
        {
            busy = false;
            Refresh();
        }
    }

    async void Change(Action<Policy> update)
    {
        try
        {
            await ChangeAsync(update);
        }
        catch (Exception ex)
        {
            Say(Problem(ex.Message), true);
        }
    }

    async Task ChangeAsync(Action<Policy> update, bool background = false)
    {
        if (busy)
            throw new Exception(Tr("Wait for the current operation to finish."));
        var snapshot = policy;
        string previousId = legacyId;
        busy = true;
        try
        {
            var result = await writer.Edit(snapshot, update);
            if (exiting || snapshot != policy)
                return;
            PublishPolicy(result);
        }
        finally
        {
            busy = false;
            Refresh();
        }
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
