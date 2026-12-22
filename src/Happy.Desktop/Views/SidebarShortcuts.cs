using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace Happy.Desktop;

public partial class Shell
{
    public static readonly DependencyProperty SidebarKeyProperty =
        DependencyProperty.RegisterAttached(
            "SidebarKey",
            typeof(string),
            typeof(Shell),
            new PropertyMetadata("")
        );

    public static string GetSidebarKey(DependencyObject target) =>
        (string)target.GetValue(SidebarKeyProperty);

    public static void SetSidebarKey(DependencyObject target, string value) =>
        target.SetValue(SidebarKeyProperty, value);

    readonly Dictionary<string, Button> sidebarKeys = [];
    internal bool SidebarHints { get; private set; }

    void InitializeSidebarShortcuts()
    {
        // Number the two groups from the outside in. Transient update actions
        // must never renumber Home or become keyboard installation shortcuts.
        sidebarKeys.Add("1", ProfilesTab);
        sidebarKeys.Add("2", RulesTab);
        sidebarKeys.Add("3", BlockingTab);
        sidebarKeys.Add("4", SecurityTab);
        sidebarKeys.Add("0", SettingsTab);
        sidebarKeys.Add("9", LogsTab);
        sidebarKeys.Add("8", TestTab);
        sidebarKeys.Add("`", DefaultButton);
        foreach (var (label, button) in sidebarKeys)
            AutomationProperties.SetAcceleratorKey(button, "Ctrl+" + label);

        void RefreshHints() =>
            SetSidebarHints(
                IsActive
                    && Sidebar.IsVisible
                    && !Overlay.IsVisible
                    && Keyboard.Modifiers == ModifierKeys.Control
            );

        // A context menu or dropdown may receive Ctrl-up on its own input route.
        // Observe modifier changes in this WPF dispatcher, but only dispatch
        // commands from the editor's own routed key events.
        void ObserveModifiers(object sender, PreProcessInputEventArgs e)
        {
            if (
                e.StagingItem.Input is KeyEventArgs key
                && (
                    key.RoutedEvent == Keyboard.PreviewKeyDownEvent
                    || key.RoutedEvent == Keyboard.PreviewKeyUpEvent
                )
            )
                RefreshHints();
        }

        var input = InputManager.Current;
        input.PreProcessInput += ObserveModifiers;
        Closed += (_, _) => input.PreProcessInput -= ObserveModifiers;
        PreviewKeyDown += (_, e) => SidebarKeyDown(e, Keyboard.Modifiers);
        Activated += (_, _) => RefreshHints();
        Deactivated += (_, _) => SetSidebarHints(false);
        Sidebar.IsVisibleChanged += (_, _) => RefreshHints();
        Overlay.IsVisibleChanged += (_, _) => RefreshHints();
    }

    void SidebarKeyDown(KeyEventArgs e, ModifierKeys modifiers)
    {
        if (e.Handled || SidebarTarget(e.Key, modifiers) is not { } button)
            return;
        e.Handled = true;
        if (!e.IsRepeat)
        {
            if (button == SettingsTab)
                SettingsTab.Focus();
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
    }

    void SetSidebarHints(bool visible)
    {
        if (SidebarHints == visible)
            return;
        SidebarHints = visible;
        foreach (var (label, button) in sidebarKeys)
            SetSidebarKey(button, visible ? label : "");
        RefreshIpShortcuts();
    }

    internal Button? SidebarTarget(Key key, ModifierKeys modifiers)
    {
        if (modifiers != ModifierKeys.Control || Overlay.IsVisible)
            return null;
        int digit = Digit(key);
        string? label =
            key == Key.Oem3 ? "`"
            : digit >= 0 ? digit.ToString()
            : null;
        return
            label != null
            && sidebarKeys.TryGetValue(label, out var target)
            && target.IsVisible
            && target.IsEnabled
            ? target
            : null;
    }

    internal bool IsSidebarShortcut(Key key, ModifierKeys modifiers) =>
        SidebarTarget(key, modifiers) != null;
}
