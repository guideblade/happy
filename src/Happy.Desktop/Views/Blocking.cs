using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Running = Happy.Desktop.SpotifyCompanion.Running;

namespace Happy.Desktop;

public partial class Shell
{
    readonly Dictionary<string, ToggleButton> blockSwitches = [];

    bool ConfirmSensitiveList() =>
        Ask(
            Tr(BlockPack.Risk) + Tr("\n\nEnable this list for the next apply?"),
            Tr("Enable blocking"),
            true
        );

    void RenderBlocking()
    {
        string? focus = blockSwitches.FirstOrDefault(p => p.Value.IsKeyboardFocused).Key;
        blockSwitches.Clear();
        BlockingLists.Children.Clear();

        foreach (var group in BlockPack.Catalog.GroupBy(p => p.Section))
        {
            var rows = BlockSection(
                Tr(group.Key),
                group.First().Sensitive ? Tr(BlockPack.Risk) : null
            );
            foreach (var pack in group)
                AddBlockRow(rows, policy.Lists.FirstOrDefault(l => l.Pack == pack.Id), pack);
        }
        var addList = NavigationButton(Tr("Add list"), () => PreviewBlockList(null));
        addList.ContentTemplate = (DataTemplate)FindResource("AddAction");
        var custom = BlockSection(Tr("Custom lists"), null, addList);
        foreach (var list in policy.Lists.Where(l => l.Pack == BlockPack.Custom))
            AddBlockRow(custom, list, null);
        if (custom.Children.Count == 1)
            custom.Children.Add(
                new TextBlock
                {
                    Style = Theme("Fine"),
                    Text = Tr("Paste domains or subscribe to a public GitHub file."),
                    Margin = new Thickness(15, 0, 15, 13),
                }
            );
        var exceptions = Row(
            Info(
                Tr("Exceptions"),
                Tr(
                    "Personal domain and exact host rules override blocking lists. Manage them in Routing rules."
                )
            ),
            NavigationButton(Tr("Add rule"), () => RuleForm(null, false))
        );
        BlockingLists.Children.Add(Card(exceptions));
        if (focus != null && blockSwitches.TryGetValue(focus, out var replacement))
            replacement.Loaded += (_, _) => replacement.Focus();
    }

    StackPanel BlockSection(string title, string? warning = null, Button? action = null)
    {
        var rows = new StackPanel();
        var card = Card(rows);
        card.Padding = new Thickness(0);
        BlockingLists.Children.Add(card);
        var heading = new StackPanel();
        heading.Children.Add(new TextBlock { Text = title, Style = Theme("Title") });
        if (warning != null)
            heading.Children.Add(
                new TextBlock
                {
                    Text = warning,
                    Style = Theme("Fine"),
                    Margin = new Thickness(0, 5, 0, 0),
                    Foreground = Color("#FFBEA2"),
                }
            );
        FrameworkElement header = action == null ? heading : Row(heading, action);
        header.Margin = new Thickness(15, 11, 15, 11);
        rows.Children.Add(header);
        return rows;
    }

    void AddBlockRow(StackPanel rows, DomainList? list, BlockPack? pack)
    {
        var tools = Line();
        var name = list == null ? Tr(pack!.Name) : ListName(list);
        var description = pack != null ? Tr(pack.Publisher) : Tr("Custom");
        if (list == null)
        {
            var install = NavigationButton(Tr("Install"), () => PreviewBlockList(pack));
            AutomationProperties.SetName(install, Tr("Install ") + name);
            install.ToolTip = Tr("Preview domains before installing");
            tools.Children.Add(install);
        }
        else
        {
            description =
                (pack != null && list.Name != pack.Name ? Tr(pack.Name) + "   ·   " : "")
                + DomainCount(list.Entries.Length)
                + "   ·   "
                + ListStatus(list);
            if (Pending(list) != null)
                tools.Children.Add(NavigationButton(Tr("Review"), () => ReviewUpdate(list), true));
            else if (list.Source != "")
            {
                var refresh = IconButton(Tr("Refresh ") + name, RefreshSymbol, () =>
                    _ = CheckList(list, true)
                );
                refresh.IsEnabled = !checking.Contains(list.Id);
                tools.Children.Add(refresh);
            }
            var manage = NavigationButton(Tr("Manage"), () => ManageList(list));
            AutomationProperties.SetName(manage, Tr("Manage ") + name);
            tools.Children.Add(manage);
            var toggle = GroupSwitch(
                list.Id,
                name,
                list.Enabled,
                (q, on) => q.Lists.Single(l => l.Id == list.Id).Enabled = on,
                blockSwitches,
                pack?.Sensitive == true ? ConfirmSensitiveList : null
            );
            AutomationProperties.SetHelpText(
                toggle,
                list.Enabled ? Tr("Disable this blocking list") : Tr("Enable this blocking list")
            );
            toggle.Margin = new Thickness(14, 0, 0, 0);
            tools.Children.Add(toggle);
        }
        var info = Info(name, description);
        var caption = (TextBlock)info.Children[0];
        caption.FontSize = 14;
        if (list != null && list.Name != pack?.Name)
            caption.FontFamily = AppFonts.UserText;
        var detail = (TextBlock)info.Children[1];
        detail.Margin = new Thickness(0, 2, 0, 0);
        detail.FontSize = 12;
        var urls = pack == null ? list?.Source : string.Join("\n", pack.Sources);
        detail.ToolTip =
            list == null
                ? urls
                : Tr("Installed data from ")
                    + list.Fetched.ToLocalTime().ToString("g")
                    + (string.IsNullOrEmpty(urls) ? "" : "\n" + urls);
        var row = Row(info, tools);
        row.Margin = new Thickness(15, 10, 15, 10);
        rows.Children.Add(new Border { Style = Theme("Divider") });
        rows.Children.Add(row);
    }

    void PreviewBlockList(BlockPack? pack)
    {
        var (w, box) = Dialog(pack == null ? Tr("Add a custom blocking list") : Tr(pack.Name));
        var input = new TextBox
        {
            AcceptsReturn = true,
            Height = 110,
            MaxLength = 524288,
            VerticalContentAlignment = VerticalAlignment.Top,
            FontFamily = AppFonts.Technical,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        if (pack == null)
        {
            Field(box, "BlockSource", Tr("Public GitHub file URL or one domain per line"), input);
            box.Children.Add(Note(Tr("Use a raw file or release URL for updates.")));
        }
        else
        {
            AddSource(
                box,
                Note(
                    Tr(pack.Publisher) + DomainSeparator + (pack.Category ?? Tr("Domain filters"))
                ),
                pack.Sources
            );
            if (pack.Sensitive)
                box.Children.Add(
                    new TextBlock
                    {
                        Text = Tr(BlockPack.Risk),
                        Foreground = Color("#FFBEA2"),
                        Style = Theme("Fine"),
                        Margin = new Thickness(0, 10, 0, 0),
                    }
                );
        }
        var message = Note("", optional: true);
        box.Children.Add(message);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(listStop.Token);
        w.Closing += (_, _) => stop.Cancel();
        DomainList? preview = null;
        var cancel = Btn(Tr("Cancel"), w.Close);
        cancel.IsCancel = true;
        var next = new Button
        {
            Style = Theme("Primary"),
            Content = Tr("Preview domains"),
            Margin = new Thickness(8, 0, 0, 0),
        };
        var actions = Line(cancel, next);
        actions.Margin = new Thickness(0, 15, 0, 0);
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        box.Children.Add(actions);
        async void LoadPreview()
        {
            next.IsEnabled = input.IsEnabled = false;
            next.Content = Tr("Loading…");
            message.Text = "";
            var token = stop.Token;
            try
            {
                var list = pack?.Create()
                    ?? new DomainList { Name = Tr("Custom list"), Pack = BlockPack.Custom };
                if (pack == null)
                {
                    string value = input.Text.Trim();
                    if (value.Contains("://") && !value.Contains('\n'))
                        list.Source = DomainSources.CheckSource(value).AbsoluteUri;
                    else
                    {
                        await Task.Run(
                            () => DomainSources.Parse(list, Encoding.UTF8.GetBytes(value)),
                            token
                        );
                        list.Literal = list.Entries;
                        list.Daily = false;
                    }
                }
                if (list.Source != "")
                    await DomainSources.Fetch(list, token);
                if (token.IsCancellationRequested)
                    return;
                preview = list;
                CloseSourceDialog(w);
            }
            catch (Exception ex)
            {
                if (token.IsCancellationRequested)
                    return;
                message.Text = ListError(ex);
                message.Foreground = Color("#FFBEA2");
                next.Content = Tr("Preview domains");
                next.IsEnabled = input.IsEnabled = true;
            }
        }
        next.Click += (_, _) => LoadPreview();
        if (pack != null)
            w.ContentRendered += (_, _) => LoadPreview();
        w.ShowDialog();
        if (preview != null)
            ListForm(preview, true);
    }

    bool spotifyChecking,
        spotifyBusy;
    (bool Installed, string? Version, Running Status)? spotifyState;

    async void RefreshSpotify()
    {
        if (spotifyChecking || spotifyBusy || listStop.IsCancellationRequested)
            return;
        spotifyChecking = true;
        try
        {
            var app = SpotifyCompanion.Current;
            var state = await Task.Run(() =>
                (app.HasFiles, app.Installed()?.Version, app.Status())
            );
            if (spotifyBusy || listStop.IsCancellationRequested || spotifyState == state)
                return;
            spotifyState = state;
            RenderSpotify(state.Item1, state.Item2, state.Item3);
        }
        catch (Exception)
        {
            spotifyState = null;
            SpotifyPanel.Content = Card(
                Info("Spotify", Tr("Could not read the BurntSushi installation."))
            );
        }
        finally
        {
            spotifyChecking = false;
        }
    }

    void RenderSpotify(bool installed, string? version, Running running)
    {
        var tools = Line();
        var app = SpotifyCompanion.Current;
        var description = installed
            ? version == null
                ? Tr("BurntSushi needs repair")
                : "BurntSushi " + version
            : Tr("BurntSushi   ·   Optional desktop companion from GitHub");
        if (running == Running.Managed)
            description += Tr("   ·   Running");
        else if (running == Running.Other)
            description += Tr("   ·   Another copy is running");
        else if (installed && version != null)
            description += Tr("   ·   Stopped");
        if (installed)
        {
            if (version != null && running == Running.Stopped)
                tools.Children.Add(
                    Btn(
                        Tr("Start"),
                        () =>
                        {
                            if (
                                Ask(
                                    Tr(
                                        "Start BurntSushi? This third-party app modifies Spotify while it runs. It stays open independently of Happy. Exit it from its own tray icon."
                                    ),
                                    Tr("Start BurntSushi")
                                )
                            )
                                RunSpotify(Tr("Starting…"), () =>
                                {
                                    app.Start();
                                    return Task.FromResult(
                                        Tr("Started BurntSushi. Use its tray icon to exit.")
                                    );
                                });
                        },
                        true
                    )
                );
            var remove = IconButton(Tr("Remove BurntSushi"), Trash, () =>
            {
                if (Ask(Tr("Remove Happy’s copy of BurntSushi?"), Tr("Remove BurntSushi"), true))
                    RunSpotify(Tr("Removing…"), () =>
                    {
                        app.Remove();
                        return Task.FromResult(Tr("Removed Happy’s copy of BurntSushi."));
                    });
            });
            remove.IsEnabled = running != Running.Managed;
            tools.Children.Add(remove);
        }
        string label = installed ? Tr("Update") : Tr("Install");
        var update = Btn(label, () =>
        {
            if (
                Ask(
                    Tr(
                        "Download the latest stable BurntSushi.exe from OpenByteDev/burnt-sushi on GitHub?"
                    ),
                    label + " BurntSushi"
                )
            )
                RunSpotify(Tr("Checking GitHub…"), () => app.InstallLatest(listStop.Token));
        });
        update.IsEnabled = running != Running.Managed;
        update.ToolTip = Tr("Check the latest stable GitHub release and install it if needed");
        AutomationProperties.SetName(update, label + Tr(" BurntSushi for Spotify"));
        tools.Children.Insert(installed ? tools.Children.Count - 1 : 0, update);
        if (running == Running.Managed)
            description += Tr(". Exit from its tray icon to update or remove.");
        var icon = Glyph(
            "M9 18V5L21 2V15 M9 18A3.5 3 0 1 1 2 18A3.5 3 0 1 1 9 18 M21 15A3.5 3 0 1 1 14 15A3.5 3 0 1 1 21 15",
            19,
            Paint("AccentIcon")
        );
        icon.Margin = new Thickness(0, 0, 13, 0);
        var row = Row(Info("Spotify", description), tools);
        row.Children.Insert(1, icon);
        SpotifyPanel.Content = Card(row);
    }

    async void RunSpotify(string progress, Func<Task<string>> operation)
    {
        if (spotifyBusy)
            return;
        spotifyBusy = true;
        SpotifyPanel.Content = Card(Info("Spotify", progress));
        try
        {
            var result = await Task.Run(operation);
            if (!listStop.IsCancellationRequested)
                Say(result);
        }
        catch (Exception ex)
        {
            if (!listStop.IsCancellationRequested)
                Say(
                    "BurntSushi · "
                        + (
                            ex is InvalidOperationException or KeyNotFoundException or JsonException
                                ? Tr("Unexpected GitHub release details.")
                                : ListError(ex)
                        ),
                    true
                );
        }
        finally
        {
            spotifyBusy = false;
            spotifyState = null;
            RefreshSpotify();
        }
    }
}
