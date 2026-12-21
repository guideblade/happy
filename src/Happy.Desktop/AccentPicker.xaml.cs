using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Happy.Desktop;

internal readonly record struct Hsv(double Hue, double Saturation, double Value)
{
    public static Hsv FromRgb(Color color, double lastHue = 0)
    {
        var rgb = System.Drawing.Color.FromArgb(color.R, color.G, color.B);
        double max = Math.Max(color.R, Math.Max(color.G, color.B));
        double min = Math.Min(color.R, Math.Min(color.G, color.B));
        return new(max == min ? lastHue : rgb.GetHue(), max == 0 ? 0 : 1 - min / max, max / 255);
    }

    public Color ToRgb()
    {
        double h = Hue / 60;
        double c = Value * Saturation;
        double x = c * (1 - Math.Abs(h % 2 - 1));
        double m = Value - c;
        byte Channel(double n) => (byte)Math.Round((n + m) * 255);
        var high = Channel(c);
        var mid = Channel(x);
        var low = Channel(0);
        return h switch
        {
            < 1 => Color.FromRgb(high, mid, low),
            < 2 => Color.FromRgb(mid, high, low),
            < 3 => Color.FromRgb(low, high, mid),
            < 4 => Color.FromRgb(low, mid, high),
            < 5 => Color.FromRgb(mid, low, high),
            _ => Color.FromRgb(high, low, mid),
        };
    }
}

public sealed class AccentSurface : Grid
{
    public bool IsHue { get; set; }
    internal event Action<Hsv>? Changed;
    Hsv current;

    protected override AutomationPeer OnCreateAutomationPeer() =>
        IsHue ? new HuePeer(this) : new FieldPeer(this);

    internal void Display(Hsv value)
    {
        var old = current;
        current = value;
        if (UIElementAutomationPeer.FromElement(this) is not { } peer)
            return;
        if (IsHue && old.Hue != value.Hue)
            peer.RaisePropertyChangedEvent(
                RangeValuePatternIdentifiers.ValueProperty,
                old.Hue,
                value.Hue
            );
        if (!IsHue && (old.Saturation != value.Saturation || old.Value != value.Value))
            peer.RaisePropertyChangedEvent(
                ValuePatternIdentifiers.ValueProperty,
                Format(old),
                Format(value)
            );
    }

    void Apply(Hsv value)
    {
        if (!IsEnabled)
            throw new ElementNotEnabledException();
        Changed?.Invoke(value);
    }

    sealed class HuePeer(AccentSurface owner)
        : FrameworkElementAutomationPeer(owner),
            IRangeValueProvider
    {
        AccentSurface Surface => (AccentSurface)Owner;

        protected override string GetClassNameCore() => "Hue";

        protected override AutomationControlType GetAutomationControlTypeCore() =>
            AutomationControlType.Slider;

        public override object? GetPattern(PatternInterface patternInterface) =>
            patternInterface == PatternInterface.RangeValue
                ? this
                : base.GetPattern(patternInterface);

        public double Minimum => 0;
        public double Maximum => 360;
        public double SmallChange => 1;
        public double LargeChange => 10;
        public double Value => Surface.current.Hue;
        public bool IsReadOnly => !Surface.IsEnabled;

        public void SetValue(double value)
        {
            if (!double.IsFinite(value) || value < Minimum || value > Maximum)
                throw new ArgumentOutOfRangeException(nameof(value));
            Surface.Apply(Surface.current with { Hue = value });
        }
    }

    // Both axes are set together so changing brightness never resets saturation.
    static string Format(Hsv color) =>
        FormattableString.Invariant($"{color.Saturation * 100:0.###}, {color.Value * 100:0.###}");

    sealed class FieldPeer(AccentSurface owner)
        : FrameworkElementAutomationPeer(owner),
            IValueProvider
    {
        AccentSurface Surface => (AccentSurface)Owner;

        protected override string GetClassNameCore() => "SaturationBrightness";

        protected override AutomationControlType GetAutomationControlTypeCore() =>
            AutomationControlType.Custom;

        protected override string GetHelpTextCore() =>
            Ru
                ? "Насыщенность и яркость в процентах через запятую, например 80, 60. Используйте стрелки для изменения."
                : "Saturation and brightness in percent, separated by a comma, for example 80, 60. Use the arrow keys to adjust.";

        public override object? GetPattern(PatternInterface patternInterface) =>
            patternInterface == PatternInterface.Value ? this : base.GetPattern(patternInterface);

        public string Value => Format(Surface.current);
        public bool IsReadOnly => !Surface.IsEnabled;

        public void SetValue(string value)
        {
            static double Percent(string part)
            {
                if (
                    !double.TryParse(
                        part.Trim(),
                        System.Globalization.NumberStyles.AllowDecimalPoint,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out double number
                    )
                    || !double.IsFinite(number)
                    || number is < 0 or > 100
                )
                    throw new ArgumentOutOfRangeException(nameof(part));
                return number / 100;
            }
            if (value?.Split(',') is not [var saturation, var brightness])
                throw new ArgumentException(GetHelpTextCore(), nameof(value));
            Surface.Apply(
                Surface.current with
                {
                    Saturation = Percent(saturation),
                    Value = Percent(brightness),
                }
            );
        }
    }
}

public partial class AccentPicker : UserControl
{
    static readonly string DefaultHex = AccentTheme.Hex(AccentTheme.Default);
    static readonly (string Name, string Hex)[] Presets =
    [
        ("Crimson", "#FF0033"),
        ("Orange", "#FF7835"),
        ("Gold", "#FFBC26"),
        ("Lime", "#A3D539"),
        ("Green", "#25C77C"),
        ("Teal", "#17C2B8"),
        ("Sky", "#25B7F5"),
        ("Blue", "#387BFF"),
        ("Indigo", "#7061FF"),
        ("Purple", "#B45BFF"),
        ("Pink", "#F34BA4"),
        ("Silver", "#B9BFCE"),
    ];

    readonly AccentPreference preference;
    Hsv selection;
    bool updating;

    public AccentPicker()
        : this(AccentPreference.Local) { }

    internal AccentPicker(AccentPreference preference)
    {
        this.preference = preference;
        InitializeComponent();
        HueStrip.Changed += ApplySelection;
        Field.Changed += ApplySelection;
        foreach (var (_, hex) in Presets)
        {
            var swatch = new RadioButton
            {
                Style = (Style)FindResource("Swatch"),
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)),
            };
            // SelectionItemPattern sets IsChecked directly. Preview synchronizes
            // the radio group after applying the color and must not save it again.
            swatch.Checked += (_, _) =>
            {
                var color = ((SolidColorBrush)swatch.Background).Color;
                if (color != AccentTheme.Current.Accent)
                    Choose(color);
            };
            Swatches.Children.Add(swatch);
        }
        RefreshLanguage();
        selection = Hsv.FromRgb(AccentTheme.Current.Accent);
        Preview();
    }

    internal void RefreshLanguage()
    {
        ResetAccent.ToolTip = Ru ? $"Восстановить {DefaultHex}" : $"Restore {DefaultHex}";
        for (int i = 0; i < Presets.Length; i++)
        {
            var (name, hex) = Presets[i];
            var swatch = (RadioButton)Swatches.Children[i];
            swatch.ToolTip = $"{Tr(name)}  {hex}";
            AutomationProperties.SetName(swatch, Tr(name));
        }
        Feedback.Text = "";
    }

    void Choose(Color color, bool typing = false)
    {
        selection = Hsv.FromRgb(color, selection.Hue);
        Preview(typing);
        Save();
    }

    void Preview(bool typing = false)
    {
        var color = selection.ToRgb();
        HueStrip.Display(selection);
        Field.Display(selection);
        AccentTheme.Current.SetAccent(color);
        PureHue.Color = new Hsv(selection.Hue, 1, 1).ToRgb();
        HueMarker.Background = new SolidColorBrush(PureHue.Color);
        PositionMarkers();
        foreach (RadioButton preset in Swatches.Children)
            preset.IsChecked = ((SolidColorBrush)preset.Background).Color == color;
        if (!typing)
            FormatHex();
        Feedback.Text = "";
    }

    void Save()
    {
        if (!preference.Save(AccentTheme.Current.Accent))
            Feedback.Text = Tr("Couldn’t save this color for next time.");
    }

    void Reset(object sender, RoutedEventArgs e) => Choose(AccentTheme.Default);

    void FormatHex()
    {
        updating = true;
        HexInput.Text = AccentTheme.Hex(AccentTheme.Current.Accent);
        updating = false;
    }

    void TypeHex(object sender, TextChangedEventArgs e)
    {
        if (updating)
            return;
        if (AccentTheme.TryParse(HexInput.Text, out var color))
            Choose(color, true);
        else
            Feedback.Text = Ru
                ? $"Введите шесть цифр в формате HEX, например {DefaultHex}."
                : $"Enter six hex digits, like {DefaultHex}.";
    }

    void FinishHex(object sender, KeyboardFocusChangedEventArgs e)
    {
        // A temporary focus scope can return to a partially typed color.
        if (e.NewFocus is DependencyObject next && FocusManager.GetIsFocusScope(next))
            return;
        if (!AccentTheme.TryParse(HexInput.Text, out _))
            Feedback.Text = "";
        FormatHex();
    }

    void HexKey(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape))
            return;
        e.Handled = true;
        if (e.Key == Key.Escape || AccentTheme.TryParse(HexInput.Text, out _))
        {
            if (e.Key == Key.Escape)
                Feedback.Text = "";
            FormatHex();
        }
        HexInput.SelectAll();
    }

    void PositionMarkers()
    {
        PointMarker.RenderTransform = new TranslateTransform(
            selection.Saturation * Field.ActualWidth - PointMarker.Width / 2,
            (1 - selection.Value) * Field.ActualHeight - PointMarker.Height / 2
        );
        HueMarker.RenderTransform = new TranslateTransform(
            selection.Hue / 360 * HueStrip.ActualWidth - HueMarker.Width / 2,
            (HueStrip.ActualHeight - HueMarker.Height) / 2
        );
    }

    void ResizePicker(object sender, SizeChangedEventArgs e) => PositionMarkers();

    void BeginPick(object sender, MouseButtonEventArgs e)
    {
        var surface = (Grid)sender;
        surface.Focus();
        if (surface.CaptureMouse())
            DragPick(sender, e);
    }

    void DragPick(object sender, MouseEventArgs e)
    {
        var surface = (Grid)sender;
        if (!surface.IsMouseCaptured)
            return;
        var point = e.GetPosition(surface);
        double x = Math.Clamp(point.X / surface.ActualWidth, 0, 1);
        selection =
            surface == HueStrip
                ? selection with
                {
                    Hue = x * 360,
                }
                : selection with
                {
                    Saturation = x,
                    Value = Math.Clamp(1 - point.Y / surface.ActualHeight, 0, 1),
                };
        Preview();
    }

    void EndPick(object sender, MouseButtonEventArgs e) => ((Grid)sender).ReleaseMouseCapture();

    void SavePick(object sender, MouseEventArgs e) => Save();

    void ApplySelection(Hsv value)
    {
        selection = value;
        Preview();
        Save();
    }

    void Adjust(object sender, KeyEventArgs e)
    {
        int dx =
            e.Key == Key.Left ? -1
            : e.Key == Key.Right ? 1
            : 0;
        int dy =
            e.Key == Key.Down ? -1
            : e.Key == Key.Up ? 1
            : 0;
        if (dx == 0 && dy == 0)
            return;
        e.Handled = true;
        int step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
        ApplySelection(
            sender == HueStrip
                ? selection with
                {
                    Hue = Math.Clamp(selection.Hue + (dx + dy) * step, 0, 360),
                }
                : selection with
                {
                    Saturation = Math.Clamp(selection.Saturation + dx * step / 100d, 0, 1),
                    Value = Math.Clamp(selection.Value + dy * step / 100d, 0, 1),
                }
        );
    }
}
