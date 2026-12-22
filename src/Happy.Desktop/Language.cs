using System.ComponentModel;
using System.Globalization;
using System.Windows.Data;

namespace Happy.Desktop;

// Only translate presentation strings. Policy identifiers and user-provided names
// must round-trip unchanged, even when a profile is named "Direct".
internal static class Words
{
    static readonly Lazy<Dictionary<string, string>> RussianText = new(() =>
    {
        using var stream = typeof(Words).Assembly.GetManifestResourceStream("Happy.Russian.json")!;
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!;
    });

    internal static bool Ru => UiLanguage.Current.Russian;
    internal static CultureInfo DisplayCulture =>
        Ru ? CultureInfo.GetCultureInfo("ru-RU") : CultureInfo.InvariantCulture;

    internal static string Tr(string text) =>
        Ru ? RussianText.Value.GetValueOrDefault(text, text) : text;

    internal static string ScopeLabel(AppScope scope) =>
        scope == AppScope.All ? Tr("All scopes")
        : scope == AppScope.Global ? Tr("Global")
        : scope == AppScope.Unknown ? Tr("Unknown")
        : scope.Name;

    internal static AppScope RuleScopeFor(string? sid) =>
        sid == null
            ? AppScope.Global
            : AppScope.Options.FirstOrDefault(s => s.Id == sid) ?? new AppScope(sid, sid);

    internal static string RouteLabel(Policy policy, string key) =>
        policy.Names.TryGetValue(key, out var name) ? name : Tr(policy.Label(key));

    internal static string ListName(DomainList list) =>
        list.Name == BlockPack.Find(list.Pack)?.Name || list.Name == "Imported domains"
            ? Tr(list.Name)
            : list.Name;

    // Wrap before the dot, keeping the dot and its label on the same line.
    internal const string DomainSeparator = " ·\u00a0";

    internal static string DomainEntry(string entry, string? status = null)
    {
        static string Suffix(string text) => DomainSeparator + text.Replace(' ', '\u00a0');
        string label = entry.StartsWith('=') ? entry[1..] + Suffix(Tr("Exact")) : entry;
        return status == null ? label : label + Suffix(status);
    }

    internal static string Plural(long n, string one, string few, string many) =>
        (n % 100) is >= 11 and <= 14
            ? many
            : (n % 10) switch
            {
                1 => one,
                2 or 3 or 4 => few,
                _ => many,
            };

    internal static string RuleCountText(int n, bool saved = false)
    {
        var unit = Ru
            ? saved
                ? Plural(n, "сохранённое правило", "сохранённых правила", "сохранённых правил")
                : Plural(n, "правило", "правила", "правил")
            : (saved ? "saved " : "") + (n == 1 ? "rule" : "rules");
        return $"{n.ToString("N0", DisplayCulture)} {unit}";
    }

    internal static string DomainCount(int n) =>
        n.ToString("N0", DisplayCulture)
        + " "
        + (
            Ru ? Plural(n, "домен", "домена", "доменов")
            : n == 1 ? "domain"
            : "domains"
        );

    internal static string ServerCount(int n) =>
        n
        + " "
        + (
            Ru ? Plural(n, "сервер", "сервера", "серверов")
            : n == 1 ? "server"
            : "servers"
        );

    internal static string SkippedEntries(int n) =>
        Ru ? $"Пропущено неподдерживаемых записей: {n}" : $"{n} unsupported entries skipped";

    internal static string SelectedCount(int n) => Ru ? $"Выбрано: {n}" : $"{n} selected";

    // Keep diagnostic numbers and host/category names intact at the boundary
    // with the language-independent router and import libraries.
    internal static string Problem(string message)
    {
        // Keep the router's existing error contract at the UI boundary.
        message = message switch
        {
            "Invalid profile or route." => "Invalid route configuration.",
            "The provider did not accept the device ID. No profile was changed." =>
                "The provider did not accept the device ID. Your routes are unchanged.",
            "Turn on the Block group before removing this profile so its rules stay blocked." =>
                "Turn on the Block group before removing this route so its rules stay blocked.",
            "Choose a unique profile name (up to 60 characters)." =>
                "Choose a unique route name (up to 60 characters).",
            "One or more routes have no profile." => "One or more rules refer to a missing route.",
            "The router rejected these rules. Check the destinations and profiles." =>
                "The router rejected these rules. Check the destinations and routes.",
            "The engine rejected this configuration. Check profile settings and rule formats." =>
                "The engine rejected this configuration. Check route settings and rule formats.",
            "Choose a profile first." => "Choose a route first.",
            "FinalMask requires a supported VLESS TCP / REALITY profile." =>
                "FinalMask requires a supported VLESS TCP / REALITY route.",
            _ => message,
        };
        if (!Ru)
            return message;
        if (RussianText.Value.TryGetValue(message, out var translated))
            return translated;
        foreach (
            var prefix in new[]
            {
                "The subscription provider returned HTTP ",
                "Missing GeoSite categories in this file — ",
                "HTTPS check failed (",
            }
        )
            if (message.StartsWith(prefix, StringComparison.Ordinal))
                return Tr(prefix)
                    + message[prefix.Length..]
                        .Replace(" engine exit ", Tr(" engine exit "))
                        .Replace(
                            ". Check the source and category names.",
                            Tr(". Check the source and category names.")
                        )
                        .Replace(
                            "). Private-only networks may block this test.",
                            Tr("). Private-only networks may block this test.")
                        );
        static string Code(string value, string prefix) => value[prefix.Length..].Split('.', 2)[0];
        const string switchError = "Switch returned Windows error ";
        const string windowsError = "Windows returned ";
        const string ruleError = "Rule update returned ";
        if (message.StartsWith(switchError, StringComparison.Ordinal))
            return $"Ошибка Windows при переключении ({Code(message, switchError)}). Проверьте статус. Аварийная разблокировка доступна.";
        if (message.StartsWith("Windows returned 0x", StringComparison.Ordinal))
            return $"Код Windows {Code(message, windowsError)}. Проверьте состояние подключения. Если интернет заблокирован, используйте аварийную разблокировку.";
        if (message.StartsWith(ruleError, StringComparison.Ordinal))
            return $"Код обновления правил: {Code(message, ruleError)}. Проверьте статус перед повторной попыткой.";
        return message;
    }
}

public sealed class UiLanguage : INotifyPropertyChanged
{
    internal static readonly UiLanguage Current = new(
        Path.Combine(PolicyStore.Home, "language.txt")
    );
    readonly string path;

    internal UiLanguage(string path) => this.path = path;

    public event PropertyChangedEventHandler? PropertyChanged;
    public bool Russian { get; private set; }

    internal void Set(bool russian)
    {
        if (Russian == russian)
            return;
        Russian = russian;
        PropertyChanged?.Invoke(this, new(nameof(Russian)));
    }

    internal void Load()
    {
        try
        {
            Set(File.Exists(path) && File.ReadAllText(path).Trim() == "ru");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Set(false);
        }
    }

    internal bool Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, Russian ? "ru" : "en");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

// A live binding also updates labels inside templates and the existing tray menu.
public sealed class UiExtension : Binding
{
    static readonly Translation Translator = new();

    public UiExtension(string text)
        : base(nameof(UiLanguage.Russian))
    {
        Source = UiLanguage.Current;
        Mode = BindingMode.OneWay;
        Converter = Translator;
        ConverterParameter = text;
    }

    sealed class Translation : IValueConverter
    {
        public object Convert(
            object value,
            Type targetType,
            object parameter,
            CultureInfo culture
        ) => Words.Tr((string)parameter);

        public object ConvertBack(
            object value,
            Type targetType,
            object parameter,
            CultureInfo culture
        ) => throw new NotSupportedException();
    }
}
