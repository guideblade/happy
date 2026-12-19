using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Happy.Desktop;

namespace Happy.Tests;

internal static partial class Tests
{
    static void CheckAccentPicker(HwndSource source)
    {
        var file = Path.Combine(Path.GetTempPath(), $"happy-accent-{Guid.NewGuid():N}.txt");
        var preference = new AccentPreference(file);
        var theme = AccentTheme.Current;
        var previous = theme.Accent;
        try
        {
            var gold = Color.FromRgb(0xFF, 0xBC, 0x26);
            Expect(
                preference.Load() == gold && !File.Exists(file),
                "use #FFBC26 without saving a preference for an untouched account"
            );
            File.WriteAllText(file, "invalid");
            Expect(preference.Load() == gold, "malformed color falls back to gold");
            File.WriteAllText(file, "#25B7F5");
            Expect(
                preference.Load() == Color.FromRgb(0x25, 0xB7, 0xF5),
                "preserve an explicitly saved sky accent across the default change"
            );
            File.WriteAllText(file, "#FF0033");
            Expect(
                preference.Load() == Color.FromRgb(255, 0, 51),
                "preserve a saved crimson accent"
            );
            theme.SetAccent(gold);
            var picker = new AccentPicker(preference);
            source.RootVisual = picker;
            picker.UpdateLayout();
            var button = new Button { Style = (Style)picker.FindResource("Primary") };
            var banner = (LinearGradientBrush)picker.FindResource("BannerOn");
            var card = (SolidColorBrush)picker.FindResource("SelectedCard");
            var fill = (SolidColorBrush)picker.FindResource("SelectedFill");
            var accent = (SolidColorBrush)picker.FindResource("Accent");
            var icon = (SolidColorBrush)picker.FindResource("AccentIcon");
            picker.HexInput.Text = " #21ccea ";
            var cyan = Color.FromRgb(33, 204, 234);
            Expect(preference.Load() == cyan, "save the exact custom RGB choice");
            Expect(
                ((SolidColorBrush)button.Background).Color == cyan,
                "recolor an existing button"
            );
            Expect(icon.Color == theme.Icon && icon.Color.B > icon.Color.R, "recolor icons");
            foreach (string invalid in new[] { "123", "#AABBCCDD", "#GG1122", "##AABBCC" })
            {
                picker.HexInput.Text = invalid;
                Expect(
                    theme.Accent == cyan && preference.Load() == cyan,
                    "ignore invalid hex input"
                );
            }

            var overlay = new Border { Focusable = true };
            FocusManager.SetIsFocusScope(overlay, true);
            picker.HexInput.Text = "#A3";
            void LeaveInput(IInputElement target) =>
                picker.HexInput.RaiseEvent(
                    new KeyboardFocusChangedEventArgs(
                        Keyboard.PrimaryDevice,
                        Environment.TickCount,
                        picker.HexInput,
                        target
                    )
                    {
                        RoutedEvent = Keyboard.LostKeyboardFocusEvent,
                    }
                );
            LeaveInput(overlay);
            Expect(picker.HexInput.Text == "#A3", "keep a color draft under a temporary overlay");
            LeaveInput(button);
            Expect(picker.HexInput.Text == AccentTheme.Hex(cyan), "normalize on ordinary blur");

            // Bright yellows must stay exact on frames without tinting the panels olive.
            foreach (var bright in new[] { Color.FromRgb(255, 237, 0), Color.FromRgb(216, 255, 0) })
            {
                picker.HexInput.Text = AccentTheme.Hex(bright);
                Expect(
                    accent.Color == bright && icon.Color == bright && theme.Text == bright,
                    "preserve bright accents on frames, glyphs and labels"
                );
                foreach (
                    var surface in new[] { card.Color, fill.Color, banner.GradientStops[2].Color }
                )
                    Expect(
                        surface.R == surface.G && surface.B >= surface.R,
                        "neutral selection surfaces"
                    );
            }
            picker.HexInput.Text = "FFFFFF";
            Expect(theme.OnAccent.R < 32, "dark ink on a white switch");
            picker.HexInput.Text = "#000000";
            Expect(
                theme.OnAccent == Colors.White
                    && accent.Color == Colors.Black
                    && icon.Color.R > 140
                    && theme.Text.R > 180,
                "preserve black and lift foregrounds for dark backgrounds"
            );
            foreach (RadioButton preset in picker.Swatches.Children)
            {
                preset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var expected = ((SolidColorBrush)preset.Background).Color;
                Expect(
                    preference.Load() == expected && preset.IsChecked == true,
                    "select and save each preset"
                );
                Expect(
                    picker.HexInput.Text == AccentTheme.Hex(expected),
                    "show the selected hex code"
                );
            }
            picker.ResetAccent.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Expect(preference.Load() == gold && theme.Accent == gold, "reset the saved accent");
            Expect(
                accent.Color == gold && picker.HexInput.Text == "#FFBC26",
                "reset the live accent"
            );

            void Press(UIElement target, Key key) =>
                target.RaiseEvent(
                    new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key)
                    {
                        RoutedEvent = Keyboard.KeyDownEvent,
                    }
                );
            var initial = Hsv.FromRgb(theme.Accent);
            Press(picker.HueStrip, Key.Left);
            Expect(Hsv.FromRgb(theme.Accent).Hue < initial.Hue, "arrow keys change hue");
            Press(picker.Field, Key.Left);
            Expect(
                Hsv.FromRgb(theme.Accent).Saturation < initial.Saturation,
                "horizontal arrows adjust saturation"
            );
            Press(picker.Field, Key.Down);
            Expect(
                Hsv.FromRgb(theme.Accent).Value < initial.Value
                    && preference.Load() == theme.Accent,
                "vertical arrows save brightness"
            );
        }
        finally
        {
            source.RootVisual = null;
            theme.SetAccent(previous);
            File.Delete(file);
        }
    }
}
