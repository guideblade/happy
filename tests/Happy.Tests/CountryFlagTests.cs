using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Happy.Desktop;

namespace Happy.Tests;

internal static partial class Tests
{
    static void CheckCountryFlags()
    {
        var label = new TextBlock { FontSize = 14 };
        var name = "🇳🇱 Амстердам · 🇺🇸🇷🇺 Россия 🇳🇱";
        CountryFlags.SetText(label, name);
        var flags = label.Inlines.OfType<InlineUIContainer>().Select(i => (Image)i.Child).ToArray();
        Expect(
            flags.Select(AutomationProperties.GetName).SequenceEqual(["NL", "US", "RU", "NL"]),
            "multiple country flags in order"
        );
        Expect(
            flags.All(i =>
                i.Source is BitmapSource { PixelWidth: 72, PixelHeight: 72, IsFrozen: true }
            )
                && flags.First().Source == flags.Last().Source,
            "reuse packaged flag bitmaps"
        );
        Expect(
            CountryFlags.GetText(label) == name && AutomationProperties.GetName(label) == name,
            "preserve original server name"
        );
        Expect(
            string.Concat(label.Inlines.OfType<Run>().Select(r => r.Text))
                == " Амстердам ·  Россия ",
            "preserve surrounding text"
        );
        CountryFlags.SetText(label, "🇿🇿 🇳 🏁");
        Expect(
            label.Text == "🇿🇿 🇳 🏁",
            "unknown pairs, single indicators and other emoji stay readable"
        );
        CountryFlags.SetText(label, "🌅 ⚡ 🏳️ 🚩 🏴 🏳️‍🌈");
        Expect(
            label.Inlines.OfType<InlineUIContainer>().Count() == 5
                && label.Inlines.OfType<Run>().Last().Text.Contains("🏳️‍🌈"),
            "subscription symbols leave composite emoji intact"
        );
        CountryFlags.SetText(label, "⚡ Fast");
        Expect(label.Inlines.OfType<InlineUIContainer>().Count() == 1, "standalone speed marker");
        CountryFlags.SetText(label, "🇦🇺 Sydney");
        CountryFlags.SetText(label, "US NL RU IN IT");
        Expect(
            label.Text == "US NL RU IN IT" && !label.Inlines.OfType<InlineUIContainer>().Any(),
            "recycling keeps literal letters intact"
        );
        var theme = new ResourceDictionary
        {
            Source = new Uri("/Happy;component/Dark.xaml", UriKind.Relative),
        };
        var picker = (DockPanel)((DataTemplate)theme["ServerName"]).LoadContent();
        var row = (TextBlock)picker.Children[1];
        var latency = (TextBlock)picker.Children[0];
        var server = new Node { Name = "🇷🇺 Москва" };
        using var source = new HwndSource(
            new HwndSourceParameters("Server picker test", 320, 40) { WindowStyle = 0 }
        );
        source.RootVisual = picker;
        var choice = new Shell.ServerRow(server);
        picker.DataContext = choice;
        choice.Set(new ServerPing.Result(TimeSpan.FromMilliseconds(42)));
        row.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Expect(
            row.Inlines.OfType<InlineUIContainer>().Count() == 1
                && server.Name == "🇷🇺 Москва"
                && latency.Text.StartsWith("42"),
            "picker decorates names without editing the node"
        );
        picker.DataContext = new Shell.ServerRow(new Node { Name = "Server 2" });
        row.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Expect(
            !row.Inlines.OfType<InlineUIContainer>().Any()
                && row.Text == "Server 2"
                && latency.Text == "",
            "recycled server template"
        );
        AppFonts.SetText(
            label,
            ("VPN · 🇳🇱 Netherlands", AppFonts.UserText),
            (" · Servers", AppFonts.Body)
        );
        Expect(
            label.Inlines.OfType<InlineUIContainer>().Count() == 1
                && label.Inlines.OfType<Run>().Last().FontFamily == AppFonts.Body,
            "mixed dialog headings"
        );
        Expect(
            Shell.LicenseText("Flags/NOTICE.txt").Contains("CC BY 4.0"),
            "embedded Twemoji attribution"
        );
    }
}
