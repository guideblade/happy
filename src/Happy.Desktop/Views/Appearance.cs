using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using ShapePath = System.Windows.Shapes.Path;

namespace Happy.Desktop;

public partial class Shell
{
    const string Shield = "M12 2Q16 5 21 5V11Q21 19 12 23Q3 19 3 11V5Q8 5 12 2Z";
    const string CheckMark = " M8 12L11 15L16 9";
    const string Server =
        "M4 2H20Q22 2 22 4V8Q22 10 20 10H4Q2 10 2 8V4Q2 2 4 2Z M4 14H20Q22 14 22 16V20Q22 22 20 22H4Q2 22 2 20V16Q2 14 4 14Z M6 6H8 M6 18H8";
    const string Globe =
        "M2 12A10 10 0 1 1 22 12A10 10 0 1 1 2 12 M2 12H22 M12 2C6 6 6 18 12 22C18 18 18 6 12 2";
    const string Pin =
        "M12 22 Q4 14 4 9 A8 8 0 1 1 20 9 Q20 14 12 22Z M9 9 A3 3 0 1 1 15 9 A3 3 0 1 1 9 9";
    const string Edit = "M15 4L19 8M3 21L5 15L17 3Q18 2 19 3L21 5Q22 6 21 7L9 19Z M13 21H22";
    const string Trash = "M3 6H21 M9 6V3H15V6M6 6L7 21H17L18 6M10 10V17M14 10V17";
    const string RefreshSymbol =
        "M21 9A9 9 0 0 0 5 6L2 9M2 3V9H8M3 15A9 9 0 0 0 19 18L22 15M22 21V15H16";
    const string Activity = "M1 12H6L10 2L14 22L18 12H23";
    const string AppSymbol = "M3 3H21V21H3ZM3 9H21M8 9V21";
    const string Ban = "M2 12A10 10 0 1 1 22 12A10 10 0 1 1 2 12 M5 5L19 19";
    const string Network = "M9 2H15V8H9Z M3 16H9V22H3Z M15 16H21V22H15Z M12 8V12 M6 16V12H18V16";
    const string Arrow = "M6 9L12 15L18 9";

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    static void DarkCaption(Window window)
    {
        window.SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            int enabled = 1,
                fill = 0x111010,
                ink = 0xF5F4F4;
            try
            {
                if (DwmSetWindowAttribute(hwnd, 20, ref enabled, 4) != 0)
                    DwmSetWindowAttribute(hwnd, 19, ref enabled, 4);
                DwmSetWindowAttribute(hwnd, 35, ref fill, 4);
                DwmSetWindowAttribute(hwnd, 36, ref ink, 4);
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        };
    }

    Brush Paint(string key) => (Brush)FindResource(key);

    Style Theme(string key) => (Style)FindResource(key);

    readonly Dictionary<string, Geometry> icons = [];

    Geometry IconGeometry(string path)
    {
        if (!icons.TryGetValue(path, out var geometry))
        {
            geometry = Geometry.Parse(path);
            geometry.Freeze();
            icons.Add(path, geometry);
        }
        return geometry;
    }

    ShapePath Glyph(string path, double size, Brush stroke) =>
        new()
        {
            Width = size,
            Height = size,
            Stroke = stroke,
            StrokeThickness = size >= 18 ? 1.7 : 1.45,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Stretch = Stretch.Uniform,
            Data = IconGeometry(path),
            VerticalAlignment = VerticalAlignment.Center,
        };

    static StackPanel Line(params UIElement[] items)
    {
        var box = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        foreach (var e in items)
            box.Children.Add(e);
        return box;
    }

    void DrawStatus()
    {
        foreach (
            string label in new[]
            {
                Tr("Stale IPs"),
                Tr("DNS errors"),
                Tr("Denied"),
                Tr("Resets"),
                Tr("Timeouts"),
            }
        )
        {
            var group = new StackPanel();
            var number = new TextBlock
            {
                Text = "—",
                FontSize = 18,
                FontFamily = AppFonts.Technical,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            System.Windows.Documents.Typography.SetNumeralAlignment(
                number,
                FontNumeralAlignment.Tabular
            );
            group.Children.Add(number);
            group.Children.Add(
                new TextBlock
                {
                    Text = label,
                    Style = Theme("Fine"),
                    FontSize = 12,
                    Margin = new Thickness(0, 2, 0, 0),
                }
            );
            Counters.Children.Add(
                new Border
                {
                    BorderBrush = Paint("Line"),
                    BorderThickness =
                        Counters.Children.Count == 0 ? new Thickness() : BorderMetrics.Left,
                    Padding = new Thickness(14, 8, 14, 8),
                    Child = group,
                }
            );
        }
    }

    void Diagnostics(bool running)
    {
        Stats.Text =
            recent == null
                ? (running ? Tr("Waiting for router status…") : Tr("No session observed yet"))
            : running ? Tr("Current session")
            : Tr("Last session");
        uint[]? values = recent is { } t ? [t.Missing, t.Dns, t.Denied, t.Reset, t.Timeout] : null;
        for (int i = 0; i < Counters.Children.Count; i++)
        {
            var number = (TextBlock)((StackPanel)((Border)Counters.Children[i]).Child).Children[0];
            number.Text = values?[i].ToString() ?? "—";
        }
    }

    string? previousStyle;

    void Banner(bool ready, bool idle, bool trial, bool paused, bool updating)
    {
        double opacity = updating ? .72 : 1;
        if ((double)StatusBar.GetAnimationBaseValue(OpacityProperty) != opacity)
        {
            double before = StatusBar.Opacity;
            StatusBar.Opacity = opacity;
            Motion.Play(
                StatusBar,
                OpacityProperty,
                Motion.Enabled ? Motion.Transition(before, opacity) : null
            );
        }
        // Avoid a second fade from the disabled button template.
        if (updating && !PowerSwitch.IsEnabled)
            PowerSwitch.Opacity = 1;
        else
            PowerSwitch.ClearValue(OpacityProperty);
        Wave.SetConnected(ready && !paused && !idle);
        var variant =
            idle ? "off"
            : trial ? "trial"
            : ready ? "active"
            : paused ? "paused"
            : "waiting";
        if (variant == previousStyle)
            return;
        previousStyle = variant;
        bool warning = !idle && !ready && !trial;
        Signal.Background =
            idle ? Color("#515158")
            : trial ? Color("#446BC2")
            : ready ? Paint("Accent")
            : Color("#9B5422");
        StatusBar.Background = Paint(
            idle ? "BannerOff"
            : warning ? "BannerWait"
            : "BannerOn"
        );
        Knob.Fill = ready && !trial && !idle ? Paint("OnAccent") : Brushes.White;
        StatusBar.BorderBrush =
            idle ? Color("#39393D")
            : warning ? Color("#624931")
            : Paint("Accent");
        Wave.Opacity =
            idle ? .28
            : warning ? .15
            : 1;
        ShieldIcon.Data = IconGeometry(
            Shield
                + (
                    ready ? CheckMark
                    : warning ? " M12 8V13 M12 16V16.5"
                    : " M8 12H16"
                )
        );
        ShieldIcon.Stroke =
            idle ? Color("#CACADB")
            : warning ? Color("#FFB774")
            : Paint("AccentIcon");
        ShieldBox.Background =
            idle ? Color("#2D2D31")
            : warning ? Color("#4D3727")
            : Paint("SelectedFill");
    }

    void Dismiss(object sender, RoutedEventArgs e) => Motion.Dismiss(MessageBoxBar);

    bool Ask(string message, string action = "Confirm", bool danger = false) =>
        Ask(new TextBlock { Text = message }, action, danger);

    bool AskAbout(
        string prefix,
        string value,
        string suffix,
        string action = "Confirm",
        bool danger = false,
        FontFamily? face = null
    )
    {
        var message = new TextBlock();
        AppFonts.SetText(
            message,
            (prefix, AppFonts.Body),
            (value, face ?? AppFonts.UserText),
            (suffix, AppFonts.Body)
        );
        return Ask(message, action, danger);
    }

    bool Ask(TextBlock message, string action, bool danger)
    {
        action = Tr(action);
        var (w, box) = Dialog(action == Tr("Confirm") ? Tr("Confirm change") : action);
        message.TextWrapping = TextWrapping.Wrap;
        message.LineHeight = 22;
        message.Foreground = Color("#D5D6E4");
        message.Margin = new Thickness(0, 14, 0, 20);
        box.Children.Add(message);
        bool yes = false;
        var cancel = Btn(Tr("Cancel"), w.Close);
        cancel.IsCancel = true;
        cancel.IsDefault = true;
        var proceed = Btn(
            action,
            () =>
            {
                yes = true;
                w.Close();
            },
            true
        );
        if (danger)
        {
            proceed.Foreground = Brushes.White;
            proceed.Background = Paint("DangerButton");
        }
        var actions = Line(cancel, proceed);
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        box.Children.Add(actions);
        w.ContentRendered += (_, _) => cancel.Focus();
        w.ShowDialog();
        return yes;
    }

    Button IconButton(string caption, string symbol, Action action, bool navigation = false)
    {
        var b = Btn(caption, action);
        b.Style = Theme(navigation ? "NavigationFlat" : "Flat");
        b.Padding = new Thickness(BorderMetrics.IconPadding);
        b.Margin = new Thickness(3, 0, 0, 0);
        b.MinHeight = 30;
        b.Content = Glyph(symbol, 15, Color("#B5B5BE"));
        b.ToolTip = caption;
        AutomationProperties.SetName(b, caption);
        return b;
    }

    static SmoothBorder Chip(string label, Brush text, Brush fill, double size = 12) =>
        new()
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8, 3, 8, 3),
            Background = fill,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new TextBlock
            {
                Text = label,
                FontSize = size,
                TextTrimming = TextTrimming.CharacterEllipsis,
                FontWeight = FontWeights.SemiBold,
                Foreground = text,
            },
        };

    readonly List<Action> clearPings = [];
    (string Mode, string State, string Revision) pingConnection;

    void ObservePingConnection(string mode, string state, string revision)
    {
        if (pingConnection == (mode, state, revision))
            return;
        pingConnection = (mode, state, revision);
        ResetNetworkMeasurements();
    }

    void ResetNetworkMeasurements()
    {
        ResetRouteHealth();
        ClearRefreshRecovery();
        CancelSiteCheck();
        ResetTraffic();
        resetBatch?.Invoke();
        foreach (var reset in clearPings)
            reset();
    }

    // Keep the measured action slot stable, including when retrying a long error.
    // Only the opacity of the dots changes while a measurement is in progress.
    static void ShowPingProgress(Button button, TextBlock label, bool pending)
    {
        var row = (StackPanel)button.Content;
        if (!pending)
        {
            if (row.Children.Count > 2)
                row.Children.RemoveAt(2);
            label.Visibility = Visibility.Visible;
            button.ClearValue(WidthProperty);
            button.IsEnabled = true;
            return;
        }
        button.IsEnabled = false;
        if (button.ActualWidth > 0)
            button.Width = button.ActualWidth;
        label.Visibility = Visibility.Collapsed;
        var dots = Line();
        dots.Margin = label.Margin;
        for (int i = 0; i < 3; i++)
        {
            var dot = new System.Windows.Shapes.Ellipse
            {
                Fill = label.Foreground,
                Width = 3,
                Height = 3,
                Margin = new Thickness(1.5, 0, 1.5, 0),
            };
            dots.Children.Add(dot);
            if (i == 0 || !Motion.Enabled)
                continue;
            var cycle = new DoubleAnimationUsingKeyFrames
            {
                Duration = TimeSpan.FromMilliseconds(900),
                RepeatBehavior = RepeatBehavior.Forever,
            };
            cycle.KeyFrames.Add(
                new DiscreteDoubleKeyFrame(.18, KeyTime.FromTimeSpan(TimeSpan.Zero))
            );
            cycle.KeyFrames.Add(
                new DiscreteDoubleKeyFrame(
                    1,
                    KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(i * 300))
                )
            );
            dot.BeginAnimation(OpacityProperty, cycle);
        }
        row.Children.Add(dots);
    }

    Button PingButton(string key, string name, bool wireGuard)
    {
        var label = new TextBlock { Text = Tr("Ping"), Margin = new Thickness(7, 0, 0, 0) };
        var button = new Button
        {
            Content = Line(Glyph(Activity, 15, Paint("AccentIcon")), label),
            Margin = new Thickness(6, 0, 0, 0),
            MinWidth = 78,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = wireGuard
                ? Tr("Measure ICMP ping to the server over the current route.")
                : Tr("Measure how long www.gstatic.com takes to respond through this VPN."),
        };
        var tip = button.ToolTip;
        var title = Tr("Ping") + " · " + name;
        AutomationProperties.SetName(button, title);
        CancellationTokenSource? request = null;
        clearPings.Add(() =>
        {
            request?.Cancel();
            label.Text = Tr("Ping");
            button.ToolTip = tip;
            AutomationProperties.SetName(button, title);
        });
        button.Unloaded += (_, _) => request?.Cancel();
        button.Click += async (_, _) =>
        {
            if (request != null || !policy.Profiles.TryGetValue(key, out var payload))
                return;
            using var pending = new CancellationTokenSource();
            request = pending;
            ShowPingProgress(button, label, true);
            ServerPing.Result result = default;
            try
            {
                result = await Task.Run(() => ServerPing.MeasureAsync(key, payload, pending.Token));
            }
            catch (Exception)
            {
                // Never surface a profile or network exception in the editor.
            }
            finally
            {
                request = null;
                ShowPingProgress(button, label, false);
                if (pending.IsCancellationRequested)
                    label.Text = Tr("Ping");
                else if (result.Elapsed is { } time)
                    AppFonts.SetValue(
                        label,
                        "",
                        time.TotalMilliseconds < 1
                            ? "<1"
                            : time.TotalMilliseconds.ToString("F0", DisplayCulture),
                        Tr(" ms")
                    );
                else
                    label.Text = PingFailure(result.Reason);
                button.ToolTip =
                    result.Elapsed == null && !pending.IsCancellationRequested
                        ? PingHint(result.Reason)
                        : tip;
                if (
                    !pending.IsCancellationRequested
                    && result.Reason == ServerPing.Failure.OtherTunnel
                )
                    Say(PingHint(result.Reason));
                AutomationProperties.SetName(button, title + " · " + label.Text);
                if (!pending.IsCancellationRequested)
                    RecordRoutePing(key, payload, result);
            }
        };
        return button;
    }

    internal static void SetProfileSummary(TextBlock label, string kind, string? engine, int rules)
    {
        // Keep both separators in the UI font so monospaced spaces don't widen the first gap.
        const string dot = "   ·   ";
        var last = (dot + RuleCountText(rules, true), AppFonts.Body);
        if (engine == null)
            AppFonts.SetText(label, (kind, AppFonts.Technical), last);
        else
            AppFonts.SetText(
                label,
                (kind, AppFonts.Technical),
                (dot, AppFonts.Body),
                (engine, engine == "Xray" ? AppFonts.Technical : AppFonts.Body),
                last
            );
    }

    void ProfileRow(string key, string payload)
    {
        bool selected = policy.DefaultRoute == key;
        string name = RouteLabel(policy, key);
        var actions = Line();
        if (!selected)
        {
            var setDefault = Btn(Tr("Set default"), () => Change(q => q.DefaultRoute = key));
            setDefault.ToolTip = Tr("Set the Global default for accounts that inherit it");
            actions.Children.Add(setDefault);
        }
        actions.Children.Add(PingButton(key, name, Profile.Kind(payload) == "WireGuard"));
        actions.Children.Add(
            IconButton(Tr("Edit ") + name, Edit, () => ProfileForm(key), navigation: true)
        );
        actions.Children.Add(IconButton(Tr("Remove ") + name, Trash, () =>
            {
                if (
                    AskAbout(
                        Tr("Remove "),
                        name,
                        Tr("? Its rules will change to Block."),
                        Tr("Remove route"),
                        true
                    )
                )
                    Change(q => q.Remove(key));
            }));
        var icon = new SmoothBorder
        {
            Width = 36,
            Height = 36,
            CornerRadius = new CornerRadius(14),
            Margin = new Thickness(0, 0, 12, 0),
            Background = selected ? Paint("SelectedFill") : Color("#26262B"),
            Child = Glyph(Server, 18, selected ? Paint("AccentIcon") : Color("#C0C0CC")),
        };
        var profileName = new TextBlock
        {
            FontFamily = AppFonts.UserText,
            FontWeight = FontWeights.SemiBold,
            FontSize = 16,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        CountryFlags.SetText(profileName, name);
        TooltipWhenTrimmed(profileName);
        if (selected)
            AutomationProperties.SetItemStatus(profileName, Tr("DEFAULT"));
        var info = new StackPanel
        {
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        info.Children.Add(profileName);
        string? engine = null;
        try
        {
            if (Xray.Setting(payload) != null)
                engine = "Xray";
        }
        catch
        {
            engine = Tr("Check settings");
        }
        int n = policy.Rules.Count(x => x.Via == key);
        var summary = new TextBlock { Style = Theme("Fine"), Margin = new Thickness(0, 3, 0, 0) };
        SetProfileSummary(summary, Profile.Kind(payload), engine, n);
        info.Children.Add(summary);
        var top = new DockPanel();
        DockPanel.SetDock(icon, Dock.Left);
        top.Children.Add(icon);
        top.Children.Add(info);
        var group = new StackPanel();
        var header = Row(top, actions);
        const double inset = BorderMetrics.RowInset;
        double end = BorderMetrics.EndIcon(inset);
        header.Margin = new Thickness(inset, 12, end, 12);
        group.Children.Add(header);
        if (policy.Feeds.TryGetValue(key, out var feed))
        {
            var current = feed.Selected(payload);
            var server = current ?? feed.RoutingBaseline?.Selected(payload);
            var servers = NavigationButton(Tr("Servers"), () => ChooseServer(key));
            var count = ServerCount(feed.Nodes.Count);
            servers.Content = Line(
                new TextBlock { Text = count, Margin = new Thickness(0, 0, 10, 0) },
                Glyph(Arrow, 11, Paint("AccentIcon"))
            );
            servers.ToolTip = Tr("Choose a server");
            AutomationProperties.SetName(servers, count + " · " + name);
            var pick = Line(
                servers,
                IconButton(Tr("Refresh ") + name, RefreshSymbol, () => UpdateFeed(key))
            );
            var text = Info(
                server?.Name ?? Tr("Server outside current list"),
                SubscriptionStatus(feed, current == null)
            );
            var serverName = (TextBlock)text.Children[0];
            serverName.FontSize = 14;
            if (server != null)
            {
                serverName.FontFamily = AppFonts.UserText;
                CountryFlags.SetText(serverName, server.Name);
            }
            var location = new DockPanel();
            var pin = Glyph(Pin, 16, Paint("Muted"));
            pin.Margin = BorderMetrics.LeadingNarrowIcon(11);
            location.Children.Add(pin);
            location.Children.Add(text);
            group.Children.Add(new Border { Style = Theme("Divider") });
            var details = Row(location, pick);
            details.Margin = new Thickness(inset, 8, end, 12);
            group.Children.Add(details);
            AddRouteHealth(group, key, feed, payload, inset, end);
            if (feed.Details is { } metadata)
                AddSubscriptionInfo(group, metadata);
        }
        var card = Card(group);
        card.Padding = new Thickness();
        if (selected)
        {
            card.BorderBrush = Paint("Accent");
            card.Background = Paint("SelectedCard");
        }
        ProfilesList.Children.Add(card);
    }

    static void TooltipWhenTrimmed(TextBlock label)
    {
        string original = CountryFlags.GetText(label) ?? label.Text;
        label.ToolTip = original;
        label.ToolTipOpening += (_, e) => e.Handled = !IsTrimmed(label, original);
    }

    internal static bool IsTrimmed(TextBlock label, string original)
    {
        var text = new FormattedText(
            original,
            CultureInfo.CurrentUICulture,
            label.FlowDirection,
            new Typeface(label.FontFamily, label.FontStyle, label.FontWeight, label.FontStretch),
            label.FontSize,
            label.Foreground,
            VisualTreeHelper.GetDpi(label).PixelsPerDip
        );
        return text.Width > label.ActualWidth + 1;
    }

    // A leaf reserves the disclosure slot so its name follows the same
    // nesting step as the name of its parent.
    static void AddRuleName(
        DockPanel cell,
        UIElement glyph,
        StackPanel caption,
        UIElement? arrow = null,
        Brush? fill = null
    )
    {
        if (arrow != null)
            cell.Children.Add(arrow);
        cell.Children.Add(
            new SmoothBorder
            {
                Width = BorderMetrics.RuleIconSize,
                Height = BorderMetrics.RuleIconSize,
                Margin = BorderMetrics.RuleIconMargin(arrow != null),
                Background = fill,
                CornerRadius = BorderMetrics.ControlCorner,
                Child = glyph,
            }
        );
        cell.Children.Add(caption);
    }

    // Edit always hugs the table edge. Optional actions grow toward the name.
    static StackPanel RuleRowActions(Button? edit = null, Button? secondary = null)
    {
        var actions = Line();
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        actions.Margin = BorderMetrics.RuleActionsMargin;
        if (secondary != null)
            actions.Children.Add(secondary);
        if (edit != null)
            actions.Children.Add(edit);
        return actions;
    }

    Border RuleRow(Rule rule, string match, int depth)
    {
        var actions = RuleRowActions(
            IconButton(Tr("Edit ") + match, Edit, () => RuleForm(rule, false), navigation: true),
            IconButton(Tr("Remove ") + match, Trash, () =>
            {
                if (
                    AskAbout(
                        Tr("Remove the rule for "),
                        match,
                        "?",
                        Tr("Remove rule"),
                        true,
                        AppFonts.Technical
                    )
                )
                    Change(q => q.Forget(rule));
            })
        );
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(
            new ColumnDefinition
            {
                Width = new GridLength(
                    BorderMetrics.RouteColumn.Value + BorderMetrics.EnabledColumn.Value
                ),
            }
        );
        row.ColumnDefinitions.Add(BorderMetrics.RuleActionsColumn());
        var info = Info(
            match,
            rule.Type == "Domain" ? Tr("Domain and all subdomains") : Tr(rule.Type)
        );
        var main = (TextBlock)info.Children[0];
        var sub = (TextBlock)info.Children[1];
        main.FontSize = 13;
        main.FontFamily = AppFonts.Technical;
        main.TextWrapping = TextWrapping.NoWrap;
        main.TextTrimming = TextTrimming.CharacterEllipsis;
        if (rule.Type == "App")
        {
            main.Text = Path.GetFileName(match);
            sub.Text = match;
            sub.FontFamily = AppFonts.Technical;
        }
        TooltipWhenTrimmed(main);
        sub.TextTrimming = TextTrimming.CharacterEllipsis;
        sub.TextWrapping = TextWrapping.NoWrap;
        TooltipWhenTrimmed(sub);
        sub.FontSize = 12;
        sub.Margin = new Thickness(0, 1, 0, 0);
        var glyph = Glyph(
            rule.Type switch
            {
                "App" => AppSymbol,
                "IP / CIDR" => Network,
                "Exact host" => Pin,
                _ => Globe,
            },
            17,
            Color("#A7A7AE")
        );
        var destination = new DockPanel();
        AddRuleName(destination, glyph, info);
        row.Children.Add(destination);
        var route = RouteBadge(rule.Via);
        route.MaxWidth = 134;
        Grid.SetColumn(route, 1);
        row.Children.Add(route);
        Grid.SetColumn(actions, 2);
        row.Children.Add(actions);
        var entry = new Border
        {
            BorderBrush = Paint("Line"),
            BorderThickness = BorderMetrics.Top,
            Padding = new Thickness(BorderMetrics.InlineInset(depth), 8, 0, 9),
            Child = row,
            Background = Brushes.Transparent,
        };
        Hover.SetKind(entry, HoverKind.Row);
        return entry;
    }
}
