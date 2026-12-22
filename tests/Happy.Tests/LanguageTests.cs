using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using Happy.Desktop;

namespace Happy.Tests;

internal static partial class Tests
{
    static void CheckWebLinks()
    {
        var label = new TextBlock { Text = "Sources" };
        const string first = "https://example.org/list?q=a%20b&v=1#intro";
        const string second = "https://example.org/support";
        Shell.AppendWebLinks(
            label,
            first,
            "",
            second,
            "http://example.org",
            "https://localhost",
            "file:///test",
            "https://name@example.org"
        );
        var links = label.Inlines.OfType<Hyperlink>().ToArray();
        Expect(
            links.Select(h => h.NavigateUri.AbsoluteUri).SequenceEqual([first, second])
                && links.All(h => ((Run)h.Inlines.FirstInline).Text == h.NavigateUri.AbsoluteUri),
            "only allowed links are clickable and each displays its full destination"
        );
        Expect(
            Words.Tr("Copy link") == "Скопировать ссылку"
                && Words.Tr("Link copied") == "Ссылка скопирована"
                && Words.Tr("Open in browser") == "Открыть в браузере",
            "localized link actions"
        );
    }

    static void CheckSubscriptionSummary()
    {
        var summary = new TextBlock();
        Shell.SetProfileSummary(summary, "VLESS", "Xray", 2);
        Expect(
            summary.Text == "VLESS   ·   Xray   ·   2 сохранённых правила",
            "equal spacing between profile fields"
        );
        var separators = summary
            .Inlines.OfType<System.Windows.Documents.Run>()
            .Where(run => run.Text.Contains('·'))
            .ToArray();
        Expect(
            separators.Length == 2 && separators.All(run => run.FontFamily != AppFonts.Technical),
            "use the same proportional face for both separators"
        );
        var quota = new SubscriptionInfo { TotalBytes = 1024, UsedBytes = 256 };
        var ring = Shell.Quota(quota);
        Expect(
            ring is { Remaining: .75, Label: "75" }
                && ring.Value.Details.Contains("(75%)")
                && ring.Value.Details.Contains("Осталось 768")
                && ring.Value.Details.Contains("Использовано 256"),
            "tooltip and ring show remaining allowance"
        );
        Expect(
            Shell.Quota(quota with { UsedBytes = 0 }) is { Remaining: 1, Label: "100" },
            "unspent allowance"
        );
        Expect(
            Shell.Quota(quota with { UsedBytes = 1023 }) is { Label: "0" } tiny
                && tiny.Details.Contains("(<1%)"),
            "small remaining allowance"
        );
        Expect(
            Shell.Quota(quota with { UsedBytes = 2048 }) is { Remaining: 0, Label: "0" },
            "clamp exhausted allowance"
        );
        Expect(
            Shell.Quota(quota with { TotalBytes = 0 }) is { Remaining: 1, Label: "∞" },
            "unlimited stays full"
        );
        Expect(
            Shell.Quota(quota with { TotalBytes = null }) == null
                && Shell.Quota(quota with { UsedBytes = null }) == null,
            "do not fabricate missing counters"
        );
    }

    static void CheckLanguage(HwndSource source, ResourceDictionary theme)
    {
        // Vary one guard at a time. Inactive and unstable states must still
        // reject an otherwise actionable pending change.
        Expect(
            Shell.CanApply("ON", "READY", true, false)
                && Shell.CanApply("ON", "DIRECT", true, false)
                && Shell.CanApply("TRIAL", "READY", true, false)
                && Shell.CanApply("ON", "READY", false, true)
                && !Shell.CanApply("ON", "READY", false, false)
                && !Shell.CanApply("ON", "READY", true, false, updating: true)
                && !Shell.CanApply("STALE", "READY", true, false)
                && !Shell.CanApply("TRIAL", "WAIT", true, false),
            "Apply requires a change or DNS upgrade on a stable connection outside an update"
        );

        var path = Path.Combine(Path.GetTempPath(), $"happy-language-{Guid.NewGuid():N}.txt");
        var current = UiLanguage.Current;
        var previous = current.Russian;
        try
        {
            var setting = new UiLanguage(path);
            setting.Load();
            Expect(!setting.Russian, "English is the default");
            setting.Set(true);
            Expect(setting.Save(), "save Russian");
            var restored = new UiLanguage(path);
            restored.Load();
            Expect(restored.Russian, "restore Russian on restart");
            File.WriteAllText(path, "??");
            restored.Load();
            Expect(!restored.Russian, "unknown settings fall back to English");

            current.Set(false);
            Expect(
                Words.DomainEntry("=example.org", Words.Tr("Covered"))
                    == "example.org ·\u00a0Exact ·\u00a0Covered",
                "compact English domain labels"
            );
            var start = new DateTimeOffset(2027, 3, 1, 12, 0, 0, TimeSpan.Zero);
            Expect(
                Shell.TimeLeft(start, start) == "Expired"
                    && Shell.TimeLeft(start, start.AddMinutes(1)) == "Less than a day left"
                    && Shell.TimeLeft(start, start.AddDays(1)) == "1 day left"
                    && Shell.TimeLeft(start, start.AddDays(5)) == "5 days left"
                    && Shell.TimeLeft(start, start.AddYears(1)) == "1 year left"
                    && Shell.TimeLeft(start, start.AddYears(1).AddDays(2))
                        == "1 year and 2 days left",
                "expiry uses calendar years across leap day and handles partial days"
            );
            Expect(
                Words.Problem("Choose a unique profile name (up to 60 characters).")
                    == "Choose a unique route name (up to 60 characters).",
                "use route names even for earlier engine errors"
            );
            current.Set(true);
            Expect(
                Shell.TimeLeft(start, start.AddDays(21)) == "Остался 21 день"
                    && Shell.TimeLeft(start, start.AddYears(2).AddDays(11))
                        == "Осталось 2 года и 11 дней"
                    && Shell.TimeLeft(start, start.AddDays(4)) == "Осталось 4 дня",
                "Russian expiry plurals"
            );
            current.Set(false);
            var tray = new TrayMenu();
            var toggle = new ToggleButton { Style = (Style)theme["GroupSwitch"] };
            source.RootVisual = toggle;
            toggle.UpdateLayout();
            var thumb = (FrameworkElement)toggle.Template.FindName("Thumb", toggle);
            static bool ShowsText(DependencyObject item)
            {
                if (
                    item is TextBlock { IsVisible: true } label
                    && !string.IsNullOrWhiteSpace(label.Text)
                )
                    return true;
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(item); i++)
                    if (ShowsText(VisualTreeHelper.GetChild(item, i)))
                        return true;
                return false;
            }
            Expect(toggle.IsVisible && !ShowsText(toggle), "no text on the unchecked switch");
            Expect(
                new ToolTip { Style = (Style)theme[typeof(ToolTip)] }.Padding
                    == new Thickness(12, 8, 12, 8),
                "shared tooltip insets"
            );
            Expect(
                Equals(toggle.ToolTip, "Turn on")
                    && thumb.HorizontalAlignment == HorizontalAlignment.Left
                    && AutomationProperties.GetName(tray.ExitEditor) == "Exit Happy",
                "English controls"
            );
            current.Set(true);
            Expect(
                Words.Tr("Home") == "Главная"
                    && Words.Tr("Connection") == "Подключение"
                    && Words.Tr("Connected") == "Подключено"
                    && Words.Tr("Disconnected") == "Отключено"
                    && Words.Tr("Routing link") == "Ссылка маршрутизации",
                "localized navigation, banner and imports"
            );
            CheckWebLinks();
            CheckSubscriptionSummary();
            Expect(
                Words.Tr("What’s new?") == "Что нового?"
                    && Words.Tr("Update history") == "История обновлений"
                    && Words.Tr("Don’t show again") == "Больше не показывать"
                    && ReleaseNotes
                        .History.SelectMany(note => note.Changes)
                        .All(text => Words.Tr(text) != text),
                "all release notes are available in Russian"
            );
            Expect(Words.ServerCount(56) == "56 серверов", "Russian catalog count");
            toggle.UpdateLayout();
            Expect(
                Equals(toggle.ToolTip, "Включить")
                    && AutomationProperties.GetName(tray.ExitEditor) == "Выйти из Happy",
                "live language bindings on existing controls"
            );
            toggle.IsChecked = true;
            toggle.UpdateLayout();
            Expect(toggle.IsVisible && !ShowsText(toggle), "no text on the checked switch");
            Expect(
                Equals(toggle.ToolTip, "Выключить")
                    && thumb.HorizontalAlignment == HorizontalAlignment.Right,
                "localized checked tooltip and thumb position"
            );
            Expect(
                Words.RuleCountText(1) == "1 правило"
                    && Words.RuleCountText(22) == "22 правила"
                    && Words.RuleCountText(111) == "111 правил"
                    && Words.ServerCount(21) == "21 сервер",
                "Russian number agreement"
            );
            var usage = Usage.Empty with { Total = TimeSpan.FromMinutes(121) };
            Expect(
                usage.Statistic == "Вы пользуетесь Happy уже 2 часа и 1 минуту.",
                "localized usage"
            );
            var policy = new Policy();
            policy.Names.Add("my-profile", "Direct");
            Expect(
                Words.RouteLabel(policy, "my-profile") == "Direct"
                    && Words.RouteLabel(policy, "Direct") == "Напрямую",
                "preserve user text and localize built-in routes"
            );
            Expect(
                Words.DomainEntry("=example.org", Words.Tr("Covered"))
                    == "example.org ·\u00a0Точный\u00a0хост ·\u00a0Есть\u00a0правило"
                    && Words.DomainEntry("example.org", Words.Tr("Disabled"))
                        == "example.org ·\u00a0Выключено"
                    && Words.DomainEntry("example.org") == "example.org",
                "compact Russian domain labels preserve the host"
            );
            Expect(
                Words.Problem("Invalid domain.") == "Некорректный домен.",
                "translated validation errors"
            );
            Expect(
                Words
                    .Problem("Rule update returned 12. Check the active state before trying again.")
                    .Contains("12.")
                    && Words
                        .Problem("The subscription provider returned HTTP 404.")
                        .EndsWith("404."),
                "preserve diagnostic codes"
            );
            Expect(
                Policy.Kinds.All(k => k == "IP / CIDR" || Words.Tr(k) != k)
                    && BlockPack.Catalog.All(pack => Words.Tr(pack.Name) != pack.Name),
                "cover the rule types and catalog"
            );
            current.Set(false);
            toggle.UpdateLayout();
            Expect(
                Equals(toggle.ToolTip, "Turn off")
                    && AutomationProperties.GetName(tray.ExitEditor) == "Exit Happy"
                    && Words.Tr("Settings") == "Settings",
                "switch back without stale labels"
            );
        }
        finally
        {
            current.Set(previous);
            source.RootVisual = null;
            File.Delete(path);
        }
    }
}
