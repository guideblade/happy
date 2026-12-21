using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace Happy.Desktop;

public static class AppFonts
{
    // Use the same faces in the installed editor and in hosts loading Happy.dll.
    static readonly Uri Root = new("pack://application:,,,/Happy;component/");
    public static FontFamily Body { get; } =
        new(Root, "./Fonts/#Cal Sans Text UI 10pt UI, ./Fonts/#SN Pro, Segoe UI, Segoe UI Symbol");
    public static FontFamily Heading { get; } =
        new(Root, "./Fonts/#Cal Sans Display, ./Fonts/#SN Pro, Segoe UI, Segoe UI Symbol");
    public static FontFamily UserText { get; } =
        new(Root, "./Fonts/#SN Pro, Segoe UI, Segoe UI Symbol");
    public static FontFamily Technical { get; } =
        new(Root, "./Fonts/#JetBrains Mono, Consolas, ./Fonts/#SN Pro, Segoe UI, Segoe UI Symbol");

    internal static void SetValue(
        TextBlock label,
        string prefix,
        string value,
        string suffix = ""
    ) => SetText(label, (prefix, Body), (value, Technical), (suffix, Body));

    internal static void SetText(TextBlock label, params (string Text, FontFamily Face)[] parts)
    {
        // Keep the whole string available to Text bindings and accessibility.
        // Appending separate runs can leave Text with only the first fragment.
        label.Text = string.Concat(parts.Select(part => part.Text));
        if (label.Text.Contains('\uD83C'))
        {
            label.Inlines.Clear();
            foreach (var (text, face) in parts)
                CountryFlags.Append(label.Inlines, text, label.FontSize, face);
            return;
        }
        if (label.Inlines.FirstInline is not Run { NextInline: null } line)
            return;

        // Work backwards so splitting a run leaves the preceding offsets intact.
        int offset = label.Text.Length;
        for (int i = parts.Length - 1; i >= 0; i--)
        {
            var (text, face) = parts[i];
            offset -= text.Length;
            if (text.Length == 0 || face == Body)
                continue;
            var start = line.ContentStart.GetPositionAtOffset(offset);
            var end = start.GetPositionAtOffset(text.Length);
            new TextRange(start, end).ApplyPropertyValue(TextElement.FontFamilyProperty, face);
        }
    }
}
