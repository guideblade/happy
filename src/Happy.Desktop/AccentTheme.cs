using System.ComponentModel;
using System.Globalization;
using System.Windows.Media;

namespace Happy.Desktop;

public sealed class AccentTheme : INotifyPropertyChanged
{
    public static readonly Color Default = Color.FromRgb(0x25, 0xB7, 0xF5);
    public static AccentTheme Current { get; } = new();
    public event PropertyChangedEventHandler? PropertyChanged;

    public Color Accent { get; private set; } = Default;
    public Color OnAccent => InkFor(Accent);
    public Color Icon => ReadableTint(.34);
    public Color Text => ReadableTint(.5);

    public void SetAccent(Color color)
    {
        if (Accent == color)
            return;
        Accent = color;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    internal Color Tint(double amount) => Mix(Accent, Colors.White, amount);

    // Keep bright accents exact. For small marks on graphite, add only
    // as much white as is needed to reach the target relative luminance.
    Color ReadableTint(double minimum)
    {
        if (Luminance(Accent) >= minimum)
            return Accent;
        double low = 0,
            high = 1;
        for (int i = 0; i < 8; i++)
        {
            double mid = (low + high) / 2;
            if (Luminance(Tint(mid)) < minimum)
                low = mid;
            else
                high = mid;
        }
        return Tint(high);
    }

    static Color Mix(Color a, Color b, double amount)
    {
        byte Channel(byte x, byte y) => (byte)Math.Round(x + (y - x) * amount);
        return Color.FromRgb(Channel(a.R, b.R), Channel(a.G, b.G), Channel(a.B, b.B));
    }

    static double Luminance(Color color)
    {
        static double Linear(byte channel)
        {
            double value = channel / 255d;
            return value <= .04045 ? value / 12.92 : Math.Pow((value + .055) / 1.055, 2.4);
        }

        return .2126 * Linear(color.R) + .7152 * Linear(color.G) + .0722 * Linear(color.B);
    }

    internal static Color InkFor(Color color) =>
        Luminance(color) > .22 ? Color.FromRgb(16, 16, 17) : Colors.White;

    internal static string Hex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    internal static bool TryParse(string text, out Color color)
    {
        color = Default;
        var hex = text.Trim().AsSpan();
        if (hex.StartsWith("#"))
            hex = hex[1..];
        if (
            hex.Length != 6
            || !int.TryParse(
                hex,
                NumberStyles.AllowHexSpecifier,
                CultureInfo.InvariantCulture,
                out int rgb
            )
        )
            return false;
        color = Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        return true;
    }
}

// Appearance is per-user and independent of the protected routing policy.
internal sealed class AccentPreference(string path)
{
    public static AccentPreference Local { get; } =
        new(Path.Combine(PolicyStore.Home, "accent.txt"));

    public Color Load()
    {
        try
        {
            if (File.Exists(path) && AccentTheme.TryParse(File.ReadAllText(path), out var color))
                return color;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return AccentTheme.Default;
    }

    public bool Save(Color color)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, AccentTheme.Hex(color));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
