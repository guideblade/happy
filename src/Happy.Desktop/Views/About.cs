using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Happy.Desktop;

internal sealed record EditorVersion(string Version, string Build, string Platform)
{
    internal static EditorVersion Current { get; } = Read(typeof(Shell).Assembly);

    // A test host, installer or launcher can have its own unrelated version.
    static EditorVersion Read(Assembly editor) =>
        Parse(
            editor.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                ?? editor.GetName().Version?.ToString(3)
                ?? Tr("Unknown")
        );

    internal static EditorVersion Parse(string info)
    {
        var parts = info.Split('+', 2);
        var revision = parts.Length == 2 ? parts[1].Split('.').Last() : "";
        string build = revision.Length >= 7 && revision.All(Uri.IsHexDigit) ? revision[..7] : "";
        return new(
            parts[0],
            build,
            "Windows " + RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()
        );
    }

    internal string Report =>
        "Happy " + Version + (Build == "" ? "" : " (" + Build + ")") + " · " + Platform;
}

public partial class Shell
{
    void ShowVersion()
    {
        AboutLinks.Children.Clear();
        AddWebLinkIcon(
            AboutLinks,
            "Telegram",
            "M2 11L22 3L18 21L10 15L16 9L8 14Z M10 15V19L13 17",
            new Uri("https://t.me/sentientmode")
        );
        AddWebLinkIcon(
            AboutLinks,
            "GitHub",
            "M2 12A10 10 0 1 1 22 12A10 10 0 1 1 2 12M2 12H22M12 2C6 6 6 18 12 22C18 18 18 6 12 2",
            new Uri("https://github.com/guideblade/happy")
        );
        var version = EditorVersion.Current;
        AppFonts.SetText(
            VersionLine,
            (Tr("Version "), AppFonts.Body),
            (version.Version, AppFonts.Technical),
            (version.Build == "" ? "" : Tr("   ·   Build "), AppFonts.Body),
            (version.Build, AppFonts.Technical),
            ("   ·   " + version.Platform, AppFonts.Body)
        );
        CopyVersionButton.ToolTip = version.Report;
    }

    async void CopyVersion(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(EditorVersion.Current.Report);
        }
        catch (ExternalException)
        {
            Say(Tr("Clipboard is busy. Try again."), true);
            return;
        }
        if (VersionCopiedLabel.Visibility == Visibility.Visible)
            return;
        ShowVersionCopied(true);
        await Task.Delay(1600);
        ShowVersionCopied(false);
    }

    void ShowVersionCopied(bool copied)
    {
        CopyVersionLabel.Visibility = copied ? Visibility.Hidden : Visibility.Visible;
        VersionCopiedLabel.Visibility = copied ? Visibility.Visible : Visibility.Hidden;
        CopyVersionButton.SetCurrentValue(
            AutomationProperties.NameProperty,
            copied ? VersionCopiedLabel.Text : CopyVersionLabel.Text
        );
    }

    internal static string LicenseText(string file)
    {
        if (file.StartsWith("Fonts/", StringComparison.Ordinal) || file == "Flags/NOTICE.txt")
        {
            var uri = new Uri("pack://application:,,,/Happy;component/" + file);
            using var reader = new StreamReader(Application.GetResourceStream(uri).Stream);
            return reader.ReadToEnd();
        }
        return File.ReadAllText(Path.Combine(AppContext.BaseDirectory, file));
    }

    void ShowLicenses(object sender, RoutedEventArgs e)
    {
        var (window, box) = Dialog(Tr("Third-party licenses"));
        window.Width = Math.Min(670, SystemParameters.WorkArea.Width - 24);
        var notices = new Dictionary<string, string>
        {
            ["sing-box"] = "LICENSE-sing-box.txt",
            ["Xray-core"] = "LICENSE-Xray.txt",
            ["Wintun"] = "LICENSE-Wintun.txt",
            ["Cal Sans"] = "Fonts/CalSans-OFL.txt",
            ["SN Pro"] = "Fonts/SNPro-OFL.txt",
            ["JetBrains Mono"] = "Fonts/JetBrainsMono-OFL.txt",
            ["Twemoji"] = "Flags/NOTICE.txt",
        };
        var selection = new ChoiceBox
        {
            ItemsSource = notices.Keys,
            Margin = new Thickness(0, 16, 0, 12),
        };
        AutomationProperties.SetName(selection, Tr("Component"));
        AutomationProperties.SetAutomationId(selection, "LicenseComponent");
        box.Children.Add(selection);
        var text = new TextBox
        {
            FontFamily = AppFonts.UserText,
            FontSize = 13,
            Height = Math.Clamp(SystemParameters.WorkArea.Height - 310, 160, 360),
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalContentAlignment = VerticalAlignment.Top,
        };
        AutomationProperties.SetName(text, Tr("License text"));
        AutomationProperties.SetAutomationId(text, "LicenseText");
        box.Children.Add(text);
        selection.SelectionChanged += (_, _) =>
        {
            if (selection.SelectedItem is not string name)
                return;
            try
            {
                text.Text = LicenseText(notices[name]);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                text.Text = Tr("Could not read ") + notices[name] + Tr(" from this installation.");
            }
            text.ScrollToHome();
        };
        selection.SelectedIndex = 0;
        var close = NavigationButton(Tr("Close"), window.Close);
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.Margin = new Thickness(0, 16, 0, 0);
        close.IsCancel = true;
        box.Children.Add(close);
        window.ShowDialog();
    }
}
