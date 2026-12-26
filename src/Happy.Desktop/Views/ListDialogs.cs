using System.Net.Http;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Happy.Desktop;

public partial class Shell
{
    static string ListError(Exception ex) =>
        ex switch
        {
            OperationCanceledException => Tr("The download timed out."),
            HttpRequestException h => h.StatusCode.HasValue
                ? Tr("GitHub returned HTTP ") + (int)h.StatusCode.Value + "."
                : Tr("Could not connect to GitHub."),
            JsonException or InvalidOperationException or FormatException => Tr(
                "Check the format of the routing link or file."
            ),
            _ => Problem(ex.Message),
        };

    TextBlock Note(string text, bool optional = false) =>
        new()
        {
            Text = text,
            Style = Theme(optional ? "OptionalNote" : "Fine"),
            Margin = new Thickness(0, BorderMetrics.RelatedGap, 0, 0),
        };

    void AddSource(Panel box, TextBlock? label, params string[] addresses)
    {
        if (label != null)
            box.Children.Add(label);
        foreach (var address in addresses.Where(a => !string.IsNullOrEmpty(a)))
        {
            var link = Note("");
            AppendWebLinks(link, address);
            box.Children.Add(link);
        }
    }

    static string ListOrigin(DomainList list) =>
        list.Source == "" ? Tr("Local domains")
        : list.Source == DomainSources.Community ? "V2Fly · domain-list-community"
        : new Uri(list.Source).Host;

    static string RangeLabel(DomainList list) =>
        list.Tags.Length switch
        {
            0 => list.Source == "" ? Tr("Imported domains") : Tr("Domain text file"),
            1 => list.Tags[0],
            _ => Ru
                ? $"Категорий GeoSite: {list.Tags.Length}"
                : list.Tags.Length + " GeoSite categories",
        };

    ComboBox RouteSelect(string current)
    {
        var routes = policy
            .Names.Concat(
                new Dictionary<string, string>
                {
                    { "Direct", Tr("Direct  ·  no VPN") },
                    { "Block", Tr("Block") },
                }
            )
            .ToList();
        return new ChoiceBox
        {
            ItemsSource = routes,
            SelectedValuePath = "Key",
            Style = Theme("NamedChoice"),
            SelectedValue = current,
        };
    }

    // A list download can finish while the user is choosing what to do with a
    // source link. Closing the owner immediately would also dismiss that prompt.
    static void CloseSourceDialog(Window owner)
    {
        if (owner.OwnedWindows.OfType<Window>().FirstOrDefault(w => w.IsVisible) is { } prompt)
            prompt.Closed += (_, _) => owner.Dispatcher.InvokeAsync(owner.Close);
        else
            owner.Close();
    }

    void Subscribe(object sender, RoutedEventArgs e)
    {
        var (w, box) = Dialog(Tr("Subscribe to a domain list"));
        w.Width = Math.Min(610, SystemParameters.WorkArea.Width - 24);
        var kind = new ChoiceBox
        {
            ItemsSource = ListCatalog.Sources,
            DisplayMemberPath = nameof(ListSource.Label),
            SelectedIndex = 0,
        };
        ListSource Selected() => (ListSource)kind.SelectedItem;
        Field(box, "ListSource", Tr("Source"), kind);
        var description = Note("");
        var address = new TextBox
        {
            MaxLength = 524288,
            FontFamily = AppFonts.Technical,
            TextWrapping = TextWrapping.Wrap,
            Height = 78,
            VerticalContentAlignment = VerticalAlignment.Top,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        var input = new StackPanel();
        box.Children.Add(input);
        var inputLabel = new TextBlock { Margin = new Thickness(0, 12, 0, 6) };
        LabelField(address, "ListAddress", inputLabel);
        input.Children.Add(inputLabel);
        input.Children.Add(address);
        var tags = new TextBox { FontFamily = AppFonts.Technical };
        var tagPanel = new StackPanel();
        box.Children.Add(tagPanel);
        Field(
            tagPanel,
            "Categories",
            Tr("GeoSite categories   ·   separate names with commas"),
            tags
        );
        box.Children.Add(description);
        var addressPreview = new StackPanel();
        box.Children.Add(addressPreview);
        var warning = Note("", optional: true);
        warning.Foreground = Color("#FFBEA2");
        box.Children.Add(warning);
        var stop = new CancellationTokenSource();
        DomainList? preview = null;
        w.Closing += (_, _) => stop.Cancel();
        var cancel = Btn(Tr("Cancel"), w.Close);
        cancel.IsCancel = true;
        var next = new Button { Style = Theme("Primary"), Margin = new Thickness(8, 0, 0, 0) };
        var actions = Line(cancel, next);
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        actions.Margin = new Thickness(0, 12, 0, 0);
        box.Children.Add(actions);
        void Setup()
        {
            var source = Selected();
            description.Text = source.Description;
            input.Visibility = source.NeedsAddress ? Visibility.Visible : Visibility.Collapsed;
            inputLabel.Text =
                source.Format == ListFormat.RoutingLink
                    ? Tr("Routing link")
                    : Tr("Public HTTPS file URL");
            tagPanel.Visibility =
                source.Format == ListFormat.GeoSite ? Visibility.Visible : Visibility.Collapsed;
            address.Clear();
            tags.Text = source.Categories;
            warning.Text = "";
            addressPreview.Children.Clear();
            AddSource(addressPreview, null, source.Url);
            next.Content = Tr("Preview domains");
        }
        kind.SelectionChanged += (_, _) => Setup();
        Setup();
        address.TextChanged += (_, _) =>
        {
            if (Selected().Format != ListFormat.RoutingLink)
                return;
            addressPreview.Children.Clear();
            try
            {
                var list = DomainSources.ParseRoutingLink(address.Text);
                var sourceName = Note("");
                AppFonts.SetText(
                    sourceName,
                    (ListName(list), AppFonts.UserText),
                    (DomainSeparator + RangeLabel(list), AppFonts.Technical)
                );
                AddSource(addressPreview, sourceName, list.Source);
            }
            catch { }
        };
        next.Click += async (_, _) =>
        {
            try
            {
                var list = Selected().Preview(address.Text, tags.Text);
                if (list.Name == "Domain list")
                    list.Name = Tr(list.Name);
                list.Daily = list.Source != "";
                warning.Text = "";
                next.Content = Tr("Loading…");
                next.IsEnabled = kind.IsEnabled = tags.IsEnabled = address.IsEnabled = false;
                await DomainSources.Fetch(list, stop.Token);
                if (stop.IsCancellationRequested)
                    return;
                preview = list;
                CloseSourceDialog(w);
            }
            catch (Exception ex)
            {
                if (!stop.IsCancellationRequested)
                {
                    warning.Text = ListError(ex);
                    next.Content = Tr("Preview domains");
                    next.IsEnabled = kind.IsEnabled = tags.IsEnabled = address.IsEnabled = true;
                }
            }
        };
        w.ShowDialog();
        if (preview != null)
            ListForm(preview, true);
    }

    internal static void ShowEntries(StackPanel box, IEnumerable<string> items, int height = 170)
    {
        var entries = items.ToArray();
        string label = Tr("Filter domains");
        var frame = new Grid { Margin = new Thickness(0, 11, 0, 6) };
        var search = new TextBox { Padding = new Thickness(12, 8, 71, 8) };
        AutomationProperties.SetName(search, label);
        AutomationProperties.SetAutomationId(search, "DomainSearch");
        frame.Children.Add(search);
        var count = new TextBlock
        {
            Margin = new Thickness(0, 0, 14, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            FontFamily = AppFonts.Technical,
            HorizontalAlignment = HorizontalAlignment.Right,
            FontSize = 12,
        };
        count.SetResourceReference(TextBlock.ForegroundProperty, "AccentText");
        var hint = new TextBlock
        {
            Text = label,
            DataContext = search,
            // Align with the text editor's two-unit inset inside its padding.
            Margin = new Thickness(search.Padding.Left + 2, 0, search.Padding.Right, 0),
        };
        hint.SetResourceReference(StyleProperty, "InputHint");
        frame.Children.Add(hint);
        frame.Children.Add(count);
        box.Children.Add(frame);
        var results = new ListBox { Height = height, FontFamily = AppFonts.Technical };
        AutomationProperties.SetName(results, Tr("Domains"));
        AutomationProperties.SetAutomationId(results, "DomainResults");
        box.Children.Add(WithEmptyState(results, Tr("No matching domains")));
        void Update()
        {
            string query = search.Text.Trim().Replace('\u00a0', ' ');
            bool phrase = query.Contains(' ');
            var filtered =
                query.Length == 0
                    ? entries
                    : entries
                        .Where(s =>
                            (phrase ? s.Replace('\u00a0', ' ') : s).Contains(
                                query,
                                StringComparison.OrdinalIgnoreCase
                            )
                        )
                        .ToArray();
            results.ItemsSource = filtered;
            count.Text = filtered.Length.ToString("N0");
        }
        search.TextChanged += (_, _) => Update();
        Update();
    }

    void BrowseList(DomainList list)
    {
        var (w, box) = Dialog("", list.Name);
        var origin = Note(ListOrigin(list) + DomainSeparator + RangeLabel(list));
        AddSource(box, origin, list.Source);
        if (list.Tags.Length > 1)
            box.Children.Add(Note(string.Join(", ", list.Tags)));
        var active = plan.Contributions[list.Id].ToHashSet();
        ShowEntries(
            box,
            list.Entries.Select(s =>
                DomainEntry(
                    s,
                    active.Contains(DomainList.Match(s, list.Via)) ? null
                        : list.Enabled ? Tr("Covered")
                        : Tr("Disabled")
                )
            ),
            258
        );
        var done = NavigationButton(Tr("Close"), w.Close);
        done.IsCancel = true;
        done.HorizontalAlignment = HorizontalAlignment.Right;
        done.Margin = new Thickness(0, 14, 0, 0);
        box.Children.Add(done);
        w.ShowDialog();
    }

    void ManageList(DomainList list) => ListForm(list, false);

    CheckBox TrustOption(StackPanel box, DomainList list)
    {
        var trust = new ActionCheckBox
        {
            Content = Tr("Trust future updates to this list"),
            IsChecked = list.TrustUpdates,
            Margin = new Thickness(0, 9, 0, 0),
        };
        if (list.Source != "")
        {
            box.Children.Add(trust);
            var hint = Note(
                Tr(
                    "Save changes without review. They take effect when you choose Apply changes or connect again."
                )
            );
            hint.Margin = new Thickness(32, 4, 0, 0);
            box.Children.Add(hint);
        }
        return trust;
    }

    void ListForm(DomainList list, bool create)
    {
        var pack = BlockPack.Find(list.Pack);
        var (w, box) = Dialog(
            list.IsBlocking ? (create ? Tr("Preview blocking list") : Tr("Manage blocking list"))
            : create ? Tr("Preview subscription")
            : Tr("Manage subscription")
        );
        w.Width = Math.Min(620, SystemParameters.WorkArea.Width - 24);
        var label = Note(ListOrigin(list) + DomainSeparator + RangeLabel(list));
        if (list.IsBlocking)
        {
            label.Text =
                (pack != null ? Tr(pack.Publisher) : Tr("Custom list"))
                + DomainSeparator
                + (list.Source == "" ? Tr("Local snapshot") : RangeLabel(list));
        }
        AddSource(box, label, pack?.Sources ?? [list.Source]);
        if (list.Tags.Length > 1)
            box.Children.Add(Note(string.Join(", ", list.Tags)));
        if (list.IsBlocking)
            box.Children.Add(
                Note(
                    Tr(
                        "Only whole domains and exact hosts are supported. Browser filters, modifiers and exceptions are skipped."
                    )
                )
            );
        string displayName = ListName(list);
        var name = new TextBox { Text = displayName, MaxLength = 60 };
        var via = RouteSelect(list.Via);
        var main = new StackPanel();
        Field(main, "ListName", list.IsBlocking ? Tr("List name") : Tr("Group name"), name);
        var right = new StackPanel { Width = 209, Margin = new Thickness(12, 0, 0, 0) };
        Field(right, "Route", Tr("Route through"), via);
        box.Children.Add(list.IsBlocking ? main : Row(main, right));
        var enabled = new ActionCheckBox
        {
            Content = list.IsBlocking ? Tr("Block these domains") : Tr("Use these domains"),
            IsChecked = list.Enabled,
            Margin = new Thickness(0, 14, 0, 0),
        };
        box.Children.Add(enabled);
        var daily = new ActionCheckBox
        {
            Content = Tr("Check daily, including in the tray"),
            IsChecked = list.Daily,
            Margin = new Thickness(0, 9, 0, 0),
        };
        if (list.Source != "")
        {
            box.Children.Add(daily);
        }
        var trust = TrustOption(box, list);
        var copy = JsonSerializer.Deserialize<Policy>(policy.Serialize())!;
        if (create)
            copy.Lists.Add(
                JsonSerializer.Deserialize<DomainList>(JsonSerializer.SerializeToUtf8Bytes(list))!
            );
        copy.Lists.Single(x => x.Id == list.Id).Enabled = true;
        var effective = copy.ListContributions()[list.Id].ToHashSet();
        var summary = Note(
            DomainCount(list.Entries.Length)
                + "    ·    "
                + effective.Count.ToString("N0")
                + Tr(" when enabled    ·    ")
                + SkippedEntries(list.Skipped)
        );
        summary.Foreground = Paint("AccentText");
        box.Children.Add(summary);
        ShowEntries(
            box,
            list.Entries.Select(s =>
                DomainEntry(
                    s,
                    effective.Contains(DomainList.Match(s, list.Via)) ? null : Tr("Covered")
                )
            ),
            148
        );
        var alert = Note("", optional: true);
        alert.Foreground = Color("#FFCA9E");
        box.Children.Add(alert);
        void Guidance()
        {
            if (list.IsBlocking)
            {
                alert.Text =
                    enabled.IsChecked != true
                        ? Tr("This list will be disabled. Other matching rules will still apply.")
                    : pack?.Sensitive == true ? Tr(BlockPack.Risk)
                    : "";
                return;
            }
            alert.Text =
                enabled.IsChecked == false
                    ? Tr(
                        "This subscription will be disabled. Other matching rules or the default will apply."
                    )
                : via.SelectedValue as string == "Direct"
                    ? Tr(
                        "Direct exposes your ordinary IP to matching domains across all apps. Personal domain rules remain in force."
                    )
                : Tr("Your own domain rules take priority. Other destinations keep their routes.");
        }
        via.SelectionChanged += (_, _) => Guidance();
        enabled.Click += (_, _) => Guidance();
        Guidance();
        if (!create)
        {
            var remove = Btn(list.IsBlocking ? Tr("Remove list") : Tr("Unsubscribe"), async () =>
            {
                if (
                    !AskAbout(
                        Tr("Remove the “"),
                        ListName(list),
                        Tr("” list and all its matches?"),
                        list.IsBlocking ? Tr("Remove list") : Tr("Unsubscribe"),
                        true
                    )
                )
                    return;
                try
                {
                    w.Writing = true;
                    box.IsEnabled = false;
                    await ChangeAsync(q => q.Lists.RemoveAll(l => l.Id == list.Id));
                    SaveInbox();
                    w.Writing = false;
                    w.Close();
                }
                catch (Exception error)
                {
                    w.Writing = false;
                    box.IsEnabled = true;
                    Say(Problem(error.Message), true);
                }
            });
            remove.Foreground = Paint("DangerText");
            remove.HorizontalAlignment = HorizontalAlignment.Left;
            remove.Margin = new Thickness(0, 10, 0, 0);
            box.Children.Add(remove);
        }
        Finish(
            w,
            box,
            () =>
                ChangeAsync(q =>
                {
                    var updated = JsonSerializer.Deserialize<DomainList>(
                        JsonSerializer.SerializeToUtf8Bytes(list)
                    )!;
                    updated.Name = name.Text.Trim() == displayName ? list.Name : name.Text.Trim();
                    updated.Via = list.IsBlocking ? "Block" : (string)via.SelectedValue;
                    if (
                        pack?.Sensitive == true
                        && updated.Enabled
                        && (create || !list.Enabled)
                        && !ConfirmSensitiveList()
                    )
                        throw new Exception(Tr("The list was left unchanged."));
                    updated.Enabled = enabled.IsChecked == true;
                    updated.Daily = daily.IsChecked == true;
                    updated.TrustUpdates = trust.IsChecked == true;
                    if (create)
                    {
                        if (
                            q.Lists.Any(s =>
                                s.IsBlocking == updated.IsBlocking
                                && s.Source == updated.Source
                                && s.Tags.Order().SequenceEqual(updated.Tags.Order())
                                && s.Literal.Order().SequenceEqual(updated.Literal.Order())
                            )
                        )
                            throw new Exception(
                                list.IsBlocking
                                    ? Tr("This list is already installed. Use Manage to change it.")
                                    : Tr(
                                        "Already subscribed to these domains. Use the group’s refresh or edit button."
                                    )
                            );
                        q.Lists.Add(updated);
                    }
                    else
                        q.Lists[q.Lists.FindIndex(l => l.Id == list.Id)] = updated;
                }),
            create ? (list.IsBlocking ? Tr("Install") : Tr("Save subscription")) : Tr("Save")
        );
    }

    void ReviewUpdate(DomainList list)
    {
        var change = Pending(list);
        if (change?.Changes == null)
            return;
        var (w, box) = Dialog(Tr("Review domain changes"));
        w.Width = Math.Min(610, SystemParameters.WorkArea.Width - 24);
        if (BlockPack.Find(list.Pack)?.Sensitive == true)
            box.Children.Add(Note(Tr(BlockPack.Risk)));
        var added = change.Changes.Except(list.Entries).ToArray();
        var removed = list.Entries.Except(change.Changes).ToArray();
        var summary = Note("");
        AppFonts.SetText(
            summary,
            (ListName(list), AppFonts.UserText),
            ("    →    ", AppFonts.Body),
            (RouteLabel(policy, list.Via), RouteFont(list.Via))
        );
        box.Children.Add(summary);
        box.Children.Add(
            Note(ListOrigin(list) + DomainSeparator + change.Checked.ToLocalTime().ToString("g"))
        );
        var stat = Note(
            added.Length
                + Tr(" added    ·    ")
                + removed.Length
                + Tr(" removed    ·    ")
                + SkippedEntries(change.Skipped)
        );
        stat.Foreground = Paint("AccentText");
        box.Children.Add(stat);
        ShowEntries(
            box,
            added
                .Select(s => "+   " + DomainEntry(s))
                .Concat(removed.Select(s => "−   " + DomainEntry(s))),
            240
        );
        var trust = TrustOption(box, list);
        var dismiss = Btn(Tr("Skip this update"), () =>
        {
            inbox[list.Id] = change with { Changes = null, SkippedHash = change.Hash };
            SaveInbox();
            RenderRules();
            w.Close();
        });
        dismiss.HorizontalAlignment = HorizontalAlignment.Left;
        dismiss.Margin = new Thickness(0, 10, 0, 0);
        box.Children.Add(dismiss);
        Finish(
            w,
            box,
            async () =>
            {
                if (Pending(list) != change)
                    throw new Exception(Tr("The available update changed. Reopen the review."));
                await ChangeAsync(q =>
                {
                    int i = q.Lists.FindIndex(l => l.Id == list.Id);
                    q.Lists[i] = change.Approved(q.Lists[i]);
                    q.Lists[i].TrustUpdates = trust.IsChecked == true;
                });
                SaveInbox();
            },
            Tr("Approve update")
        );
    }
}
