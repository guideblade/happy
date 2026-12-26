using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace Happy.Desktop;

public partial class Shell
{
    void SelectDefault(object sender, RoutedEventArgs e) => EditDefaultRoute(AppScope.Global);

    static string DirectDefaultNotice(bool global) =>
        global
            ? Tr(
                "Unmatched traffic uses your regular internet connection without a VPN, even when Happy can’t identify the Windows account. Sites can see your public IP address."
            )
            : Tr(
                "When Happy identifies this Windows account, unmatched traffic bypasses the VPN. Sites can see your public IP address."
            );

    void EditDefaultRoute(AppScope scope)
    {
        if (busy)
            return;
        bool global = scope == AppScope.Global;
        var (w, box) = Dialog(
            global ? Tr("Default route") : Tr("Default route · ") + ScopeLabel(scope)
        );
        var options = policy
            .Names.OrderBy(x => x.Value, StringComparer.CurrentCultureIgnoreCase)
            .Append(new KeyValuePair<string, string>("Direct", Tr("Direct  ·  no VPN")))
            .Append(new KeyValuePair<string, string>("Block", Tr("Block unmatched traffic")))
            .ToList();
        if (!global)
            options.Insert(
                0,
                new("", Tr("Use Global") + " · " + RouteLabel(policy, policy.DefaultRoute))
            );
        var current = global
            ? policy.DefaultRoute
            : policy.UserDefaults.GetValueOrDefault(scope.Id, "");
        var choice = new ChoiceBox
        {
            ItemsSource = options,
            SelectedValuePath = "Key",
            Style = Theme("NamedChoice"),
            SelectedValue = current,
        };
        Field(box, "DefaultRoute", Tr("When no routing rule matches"), choice);
        var help = new TextBlock { Style = Theme("Fine"), Margin = new Thickness(0, 10, 0, 0) };
        void Explain()
        {
            var selected = choice.SelectedValue as string;
            bool direct = selected == "Direct" || selected == "" && policy.DefaultRoute == "Direct";
            help.Foreground = direct || selected == "Block" ? Color("#F7BF81") : Paint("Muted");
            var inherit = Tr("This account follows the global default whenever it changes.");
            help.Text = selected switch
            {
                _ when direct => (selected == "" ? inherit + " " : "")
                    + DirectDefaultNotice(global),
                "" => inherit,
                "Block" => Tr("Unmatched traffic using this default stays offline."),
                null => Tr("Select a default route."),
                _ => Tr(
                    "Unmatched apps and sites use this VPN. If it fails, their traffic stays blocked."
                ),
            };
        }
        choice.SelectionChanged += (_, _) => Explain();
        Explain();
        box.Children.Add(help);
        Finish(
            w,
            box,
            async () =>
            {
                if (choice.SelectedValue is not string route)
                    throw new Exception(Tr("Select a default route."));
                if (route != current)
                    await ChangeAsync(q =>
                    {
                        if (global)
                            q.DefaultRoute = route;
                        else if (route == "")
                            q.UserDefaults.Remove(scope.Id);
                        else
                            q.UserDefaults[scope.Id] = route;
                    });
            },
            Tr("Save default")
        );
    }

    void AddProfile(object sender, RoutedEventArgs e) => ChooseSource();

    void ChooseSource()
    {
        if (busy)
            return;
        var (w, box) = Dialog(Tr("Add VPN route"));
        box.Children.Add(
            new TextBlock
            {
                Text = Tr("Each route uses one server at a time."),
                Style = Theme("Fine"),
                Margin = new Thickness(0, 5, 0, 8),
            }
        );
        Action? next = null;
        void Option(string name, string detail, string symbol, Action select)
        {
            var option = NavigationButton(name, () =>
            {
                next = select;
                w.Close();
            });
            option.Margin = new Thickness(0, 10, 0, 0);
            option.Padding = new Thickness(16, 15, 16, 15);
            option.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            option.Background = Paint("Panel");
            var text = Info(name, detail);
            ((TextBlock)text.Children[0]).FontSize = 14;
            ((TextBlock)text.Children[1]).FontWeight = FontWeights.Normal;
            var left = new DockPanel();
            left.Children.Add(
                new SmoothBorder
                {
                    CornerRadius = new CornerRadius(14),
                    Background = Paint("SelectedFill"),
                    Width = 36,
                    Height = 36,
                    Margin = new Thickness(0, 0, 13, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = Glyph(symbol, 18, Paint("AccentIcon")),
                }
            );
            left.Children.Add(text);
            option.Content = Row(left, Glyph(ClosedSymbol, 13, Paint("Muted")));
            System.Windows.Automation.AutomationProperties.SetName(option, name + ". " + detail);
            box.Children.Add(option);
        }
        Option(
            Tr("Subscription link"),
            Tr("Choose a server from a list your provider updates."),
            Globe,
            AddFeed
        );
        Option(
            Tr("Single server"),
            Tr("Import one server from a VLESS link, JSON or WireGuard file."),
            Server,
            () => ProfileForm(null)
        );
        var cancel = Btn(Tr("Cancel"), w.Close);
        cancel.IsCancel = true;
        cancel.HorizontalAlignment = HorizontalAlignment.Right;
        cancel.Margin = new Thickness(0, 17, 0, 0);
        box.Children.Add(cancel);
        w.ShowDialog();
        next?.Invoke();
    }

    async Task<Subscription> LoadSubscription(
        string url,
        bool registered,
        RefreshPath? path = null,
        Func<bool>? ready = null,
        Action? claimRegistration = null
    )
    {
        bool RouteReady() =>
            (ready?.Invoke() ?? true) && (path == null || HasAppliedRoutes(path.Revision));
        Task<Subscription> Fetch(bool register) =>
            path?.Vpn is { } via
                ? FetchThroughVpn(url, register, via, RouteReady)
                : Subscription.Fetch(url, register, listStop.Token, RouteReady);
        try
        {
            return await Fetch(registered);
        }
        catch (DeviceRequired ex)
        {
            if (
                !AskAbout(
                    Tr("Register Happy with "),
                    ex.Host,
                    Tr(
                        "? This provider requires a device ID and may count this installation as one device. Happy will send a stable ID unique to this provider on import and refresh. Your PC name, hardware serial number and identifiers from other apps stay private."
                    ),
                    face: AppFonts.Technical
                )
            )
                throw new Exception(Tr("Registration cancelled. No device ID was sent."));
            claimRegistration?.Invoke();
            return await Fetch(true);
        }
    }

    async void AddFeed()
    {
        if (busy)
            return;
        var (w, box) = Dialog(Tr("New route from a subscription"));
        var name = new TextBox { MaxLength = 60 };
        Field(box, "RouteName", Tr("Route name"), name);
        var link = new PasswordBox { MinHeight = 36, Padding = new Thickness(10, 7, 10, 7) };
        Field(box, "SubscriptionUrl", Tr("HTTPS subscription URL"), link);
        box.Children.Add(
            new TextBlock
            {
                Text = Tr(
                    "Happy encrypts the link and server list on this PC. New subscriptions refresh on the provider’s schedule or once a day. You can change this in Edit."
                ),
                Style = (Style)FindResource("Fine"),
                Margin = new Thickness(0, 12, 0, 0),
            }
        );
        string? url = null;
        Finish(
            w,
            box,
            () =>
            {
                if (
                    string.IsNullOrWhiteSpace(name.Text)
                    || !link.Password.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                )
                    throw new Exception(Tr("Enter a name and a valid HTTPS address."));
                url = link.Password;
                return Task.CompletedTask;
            },
            Tr("Load servers")
        );
        if (url == null)
            return;
        try
        {
            busy = true;
            Say(Tr("Loading the provider’s server list…"));
            var feed = await LoadSubscription(url, false);
            busy = false;
            ServerPicker(feed, null, name.Text);
        }
        catch (Exception ex)
        {
            Say(Problem(ex.Message), true);
        }
        finally
        {
            busy = false;
        }
    }

    async void UpdateFeed(string k, RefreshPath? path = null)
    {
        if (busy)
            return;
        var snapshot = policy;
        var revision = id;
        IDisposable? registration = null;
        var router = RefreshRoute.Current();
        try
        {
            busy = true;
            Say(Tr("Refreshing "), RouteLabel(policy, k), "…");
            var old = policy.Feeds[k];
            bool Ready() => router.CanRequest(snapshot);
            IDisposable Claim(bool registered) =>
                PolicyStore.TryClaimRefresh(old.Source, registered)
                ?? throw new ProviderNotice("This subscription is already being refreshed.");
            using var claim = Claim(old.Registered);
            var loaded = await LoadSubscription(old.Source, old.Registered, path, Ready, () =>
                registration = Claim(true)
            );
            var fresh = await Task.Run(() => loaded.RefreshCatalog(old, snapshot.Profiles[k]));
            if (exiting || policy != snapshot)
                return;
            if (RefreshRoute.Current() != router)
                throw new ProviderNotice("Routing changed. Try refreshing again.");
            busy = false;
            if (fresh.Registered != old.Registered)
                await ChangeAsync(q => q.Feeds[k] = fresh);
            else
                await PublishCatalogsAsync(
                    snapshot,
                    new Dictionary<string, Subscription> { [k] = fresh }
                );
            ClearRefreshFailure(k);
            nextAttempt.Remove(k);
            ShowRefreshResult(fresh, policy.Profiles[k]);
        }
        catch (Exception ex)
        {
            if (exiting || policy != snapshot)
                return;
            if (path == null && ex is ProviderNotice { ConnectionFailed: true })
                OfferRefreshRecovery(k, revision);
            Say(
                Tr("Subscription refresh failed for "),
                RouteLabel(policy, k),
                ". " + Problem(ex.Message),
                true
            );
            failedRefresh = k;
            RefreshEvidence(k, router.Revision, CurrentAccount(), path?.Vpn);
        }
        finally
        {
            registration?.Dispose();
            busy = false;
        }
    }

    void ShowRefreshResult(Subscription feed, string payload)
    {
        Say(
            feed.Selected(payload) == null
                ? Tr(
                    "Server list updated. Happy kept your connection settings. If your VPN works, no action is needed. If you can’t connect, choose a server from the new list."
                )
                : Tr("List updated. The selected server is unchanged.")
        );
    }

    void ChooseServer(string k) => ServerPicker(policy.Feeds[k], k, RouteLabel(policy, k));

    void ServerPicker(Subscription feed, string? key, string name)
    {
        var (w, box) = Dialog(Tr("  ·  Servers"), name);
        var current = key == null ? null : feed.Selected(policy.Profiles[key]);
        var suggested =
            key != null && RouteFailing(key) ? SuggestedServer(feed, policy.Profiles[key]) : null;
        if (key != null && current == null)
        {
            if (feed.RoutingBaseline?.Selected(policy.Profiles[key]) is { } saved)
            {
                var label = Note("");
                label.FontFamily = AppFonts.UserText;
                label.Foreground = Paint("AccentText");
                CountryFlags.SetText(label, Tr("Saved server") + "  ·  " + saved.Name);
                box.Children.Add(label);
            }
            box.Children.Add(
                new TextBlock
                {
                    Text =
                        suggested != null
                            ? Tr(
                                "The server with the same name has new settings. Review your choice, click “Use server”, then apply changes."
                            )
                            : Tr(
                                "No server in the updated list matches your saved settings. If your VPN works, you can close this window. If you can’t connect, choose a server below."
                            ),
                    Style = Theme("Fine"),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 8, 0, 0),
                }
            );
        }
        else if (key != null && RouteFailing(key))
            box.Children.Add(
                Note(
                    Tr(
                        "The saved server failed connection checks. Try “Ping all” or choose another server."
                    )
                )
            );
        var search = new TextBox();
        var searchRow = new DockPanel();
        var pingAll = new Button
        {
            Content = Tr("Ping all"),
            ToolTip = Tr("Test www.gstatic.com through each VPN configuration."),
            Margin = new Thickness(8, 0, 0, 0),
            MinWidth = 98,
        };
        DockPanel.SetDock(pingAll, Dock.Right);
        searchRow.Children.Add(pingAll);
        searchRow.Children.Add(search);
        Field(
            box,
            "ServerSearch",
            Ru
                ? $"Поиск по серверам ({feed.Nodes.Count})"
                : Tr("Search ") + ServerCount(feed.Nodes.Count),
            search,
            searchRow
        );
        var list = new ListBox
        {
            Height = Math.Clamp(SystemParameters.WorkArea.Height - 390, 130, 320),
            ItemTemplate = (DataTemplate)FindResource("ServerName"),
            FontFamily = AppFonts.UserText,
            Margin = new Thickness(0, 9, 0, 8),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        System.Windows.Automation.AutomationProperties.SetName(list, ServerCount(feed.Nodes.Count));
        System.Windows.Automation.AutomationProperties.SetAutomationId(list, "Servers");
        TextSearch.SetTextPath(list, nameof(Node.Name));
        var rows = feed.Nodes.Select(node => new ServerRow(node)).ToList();
        list.ItemsSource = rows;
        list.SelectedItem = rows.FirstOrDefault(row => row.Server == (current ?? suggested));
        var pingNote = new TextBlock
        {
            Style = Theme("Fine"),
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(0, 6, 0, 0),
        };
        var fastest = new ActionCheckBox
        {
            Content = Tr("Fastest first"),
            Margin = new Thickness(8, 6, 0, 0),
            Visibility = Visibility.Collapsed,
        };
        var measurements = new DockPanel();
        DockPanel.SetDock(fastest, Dock.Right);
        measurements.Children.Add(fastest);
        measurements.Children.Add(pingNote);
        box.Children.Add(measurements);
        list.IsSynchronizedWithCurrentItem = false;
        fastest.Checked += (_, _) =>
        {
            list.Items.SortDescriptions.Add(
                new System.ComponentModel.SortDescription(
                    nameof(ServerRow.Milliseconds),
                    System.ComponentModel.ListSortDirection.Ascending
                )
            );
            if (list.Items.Count > 0)
                list.ScrollIntoView(list.Items[0]);
        };
        fastest.Unchecked += (_, _) => list.Items.SortDescriptions.Clear();
        WireBatch(w, pingAll, pingNote, fastest, rows, key, feed);
        if (list.SelectedItem != null)
            list.Loaded += (_, _) => list.ScrollIntoView(list.SelectedItem);
        search.TextChanged += (_, _) =>
        {
            var filter = search.Text.Trim();
            list.Items.Filter = item =>
                ((ServerRow)item).Name.Contains(filter, StringComparison.OrdinalIgnoreCase);
            if (list.Items.Count == 1)
                list.SelectedIndex = 0;
        };
        box.Children.Add(WithEmptyState(list, Tr("No matching servers")));
        if (feed.Skipped > 0)
            box.Children.Add(
                new TextBlock
                {
                    Text = SkippedEntries(feed.Skipped) + ".",
                    Style = (Style)FindResource("Fine"),
                }
            );
        var extra = new ActionCheckBox
        {
            Content = Tr("Use as a separate route"),
            Margin = new Thickness(0, 6, 0, 5),
            Visibility = key == null ? Visibility.Collapsed : Visibility.Visible,
        };
        var newName = new TextBox { MaxLength = 60 };
        var nameField = new StackPanel { Visibility = Visibility.Collapsed };
        Field(nameField, "RouteName", Tr("Route name"), newName);
        extra.Checked += (_, _) =>
        {
            Motion.Show(nameField);
            newName.Text = (name + " · " + (list.SelectedItem as ServerRow)?.Name).Trim()[
                ..Math.Min(
                    60,
                    (name + " · " + (list.SelectedItem as ServerRow)?.Name).Trim().Length
                )
            ];
        };
        extra.Unchecked += (_, _) => Motion.Dismiss(nameField);
        box.Children.Add(extra);
        box.Children.Add(nameField);
        Finish(
            w,
            box,
            async () =>
            {
                if (list.SelectedItem is not ServerRow chosen)
                    throw new Exception(Tr("Select a server."));
                bool separate = extra.IsChecked == true;
                await ChangeAsync(q =>
                {
                    var dest = q.Put(
                        separate ? null : key,
                        separate ? newName.Text : name,
                        chosen.Server.Data
                    );
                    q.Feeds[dest] =
                        key != null && !separate && chosen.Server.Data == policy.Profiles[key]
                            ? feed
                            : feed.ForSelection();
                });
            },
            Tr("Use server")
        );
    }

    void ProfileForm(string? key)
    {
        var (w, box) = Dialog(
            key == null ? Tr("New route from a single server") : Tr("Edit VPN route")
        );
        var name = new TextBox { Text = key == null ? "" : policy.Names[key], MaxLength = 60 };
        Field(box, "RouteName", Tr("Route name"), name);
        string? value = null;
        var secret = new PasswordBox
        {
            MinHeight = 36,
            Padding = new Thickness(10, 7, 10, 7),
            MaxLength = 65536,
        };
        bool subscription = key != null && policy.Feeds.ContainsKey(key);
        var interval = subscription ? RefreshPicker(box, policy.Feeds[key!]) : null;
        bool registered = subscription && policy.Feeds[key!].Registered;
        var consent = new ActionCheckBox
        {
            Content = Tr("Send device ID on refresh"),
            IsChecked = registered,
            Margin = new Thickness(0, 14, 0, 6),
        };
        if (registered)
        {
            box.Children.Add(consent);
            box.Children.Add(
                new TextBlock
                {
                    Text = Tr("If unchecked, Happy will ask before sending the ID again."),
                    Margin = new Thickness(32, 0, 0, 0),
                    Style = (Style)FindResource("Fine"),
                }
            );
        }
        if (!subscription)
            Field(
                box,
                "RouteLink",
                key == null
                    ? Tr("VLESS link")
                    : Tr("New VLESS link (leave empty to keep current settings)"),
                secret
            );
        var state = new TextBlock
        {
            Style = (Style)FindResource("Fine"),
            Margin = new Thickness(0, 9, 0, 0),
            Text = Tr("Or import a VLESS link, server JSON or a WireGuard .conf file."),
        };
        var actions = new WrapPanel { Margin = new Thickness(-6, 10, 0, 0) };
        void LoadSecret(string data)
        {
            Profile.Parse(data, Guid.NewGuid().ToString("N"));
            secret.Clear();
            value = data;
            state.Text =
                Profile.Kind(data)
                + Tr(" configuration loaded. Save to store it encrypted on this PC.");
        }
        actions.Children.Add(Btn(Tr("From clipboard"), () =>
            {
                try
                {
                    LoadSecret(Clipboard.GetText());
                }
                catch
                {
                    state.Text = Tr("No supported server configuration on the clipboard.");
                }
            }));
        actions.Children.Add(NavigationButton(Tr("From file"), () =>
            {
                var d = new OpenFileDialog
                {
                    Filter = Tr("VPN settings|*.json;*.conf;*.txt|All files|*.*"),
                };
                if (d.ShowDialog(w) == true)
                    try
                    {
                        LoadSecret(File.ReadAllText(d.FileName));
                    }
                    catch
                    {
                        state.Text = Tr("Could not read a server configuration from this file.");
                    }
            }));
        if (!subscription)
        {
            box.Children.Add(actions);
            box.Children.Add(state);
        }
        Finish(w, box, () =>
            ChangeAsync(q =>
            {
                var data =
                    secret.Password.Length > 0
                        ? secret.Password
                        : value ?? (key != null ? q.Profiles[key] : "");
                string k = q.Put(key, name.Text, data);
                if (interval?.SelectedValue is int hours)
                    q.Feeds[k].RefreshHours = hours;
                if (registered)
                    q.Feeds[k].Registered = consent.IsChecked == true;
            })
        );
    }
}
