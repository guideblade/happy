using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Happy.Desktop;

// Windows displays regional indicator pairs as letters. Decorate presentation
// only, leaving subscription names, editable text and route identifiers intact.
public static class CountryFlags
{
    static readonly Dictionary<string, BitmapSource?> Images = new();

    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
        "Text",
        typeof(string),
        typeof(CountryFlags),
        new PropertyMetadata(null, TextChanged)
    );

    public static string? GetText(DependencyObject target) =>
        (string?)target.GetValue(TextProperty);

    public static void SetText(DependencyObject target, string? text) =>
        target.SetValue(TextProperty, text);

    static void TextChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        string text = (string?)args.NewValue ?? "";
        if (target is TextBlock label)
        {
            AutomationProperties.SetName(label, text);
            // TextBlock does not reliably synchronize Text after direct Inline edits.
            // Set the full string first, including when a virtualized row is reused.
            label.Text = text;
            if (text.AsSpan().IndexOfAny('\uD83C', '\uD83D', '⚡') < 0)
                return;
            label.Inlines.Clear();
            Append(label.Inlines, text, label.FontSize);
        }
        else if (target is Span span)
        {
            span.Inlines.Clear();
            Append(span.Inlines, text, span.FontSize);
        }
    }

    static BitmapSource? Load(string code)
    {
        if (Images.TryGetValue(code, out var image))
            return image;
        using var stream = typeof(CountryFlags).Assembly.GetManifestResourceStream(
            $"Happy.Flags.{code}.png"
        );
        if (stream == null)
            return Images[code] = null;
        var bitmap = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        bitmap.Freeze();
        return Images[code] = bitmap;
    }

    static bool Indicator(string text, int index, out char letter)
    {
        letter = default;
        if (!Rune.TryGetRuneAt(text, index, out var rune) || rune.Value is < 0x1F1E6 or > 0x1F1FF)
            return false;
        letter = (char)('A' + rune.Value - 0x1F1E6);
        return true;
    }

    internal static void Append(
        InlineCollection inlines,
        string text,
        double fontSize,
        FontFamily? font = null
    )
    {
        void AddText(string value)
        {
            if (value.Length == 0)
                return;
            var run = new Run(value);
            if (font != null)
                run.FontFamily = font;
            inlines.Add(run);
        }

        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            int flagStart = i;
            string code;
            if (
                i + 3 < text.Length
                && Indicator(text, i, out var a)
                && Indicator(text, i + 2, out var b)
            )
            {
                code = string.Concat(a, b);
                i += 3;
            }
            else if (
                Rune.TryGetRuneAt(text, i, out var rune)
                && rune.Value is 0x1F305 or 0x1F3F3 or 0x1F3F4 or 0x1F6A9 or 0x26A1
            )
            {
                // Leave composite emoji (e.g. a rainbow flag) as a single text element.
                int end = i + rune.Utf16SequenceLength;
                if (end < text.Length && text[end] == '\uFE0F')
                    end++;
                if (System.Globalization.StringInfo.GetNextTextElementLength(text, i) != end - i)
                    continue;
                code = rune.Value.ToString("x");
                i = end - 1;
            }
            else
                continue;
            if (Load(code) is not { } source)
                continue;
            AddText(text[start..flagStart]);
            double size = Math.Round(fontSize * 1.25);
            var flag = new Image
            {
                Source = source,
                Width = size,
                Height = size,
                IsHitTestVisible = false,
            };
            AutomationProperties.SetName(flag, code.Length == 2 ? code : text[flagStart..(i + 1)]);
            RenderOptions.SetBitmapScalingMode(flag, BitmapScalingMode.HighQuality);
            inlines.Add(
                new InlineUIContainer(flag) { BaselineAlignment = BaselineAlignment.Center }
            );
            if (i + 1 < text.Length && text[i + 1] == '\uFE0F')
                i++;
            start = i + 1;
        }
        AddText(text[start..]);
    }
}
