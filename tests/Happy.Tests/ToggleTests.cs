using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using Happy.Desktop;

namespace Happy.Tests;

internal static partial class Tests
{
    sealed class ToggleProbe : ActionCheckBox
    {
        public void Activate() => OnClick();
    }

    static void CheckAutomationChoices(HwndSource source)
    {
        var box = new ChoiceBox
        {
            DisplayMemberPath = "Label",
            SelectedValuePath = "Key",
            ItemsSource = new[]
            {
                new { Key = "auto", Label = "Default" },
                new { Key = "direct", Label = "Direct" },
                new { Key = "Dire", Label = "Work" },
                new { Key = "b", Label = "Work" },
            },
            SelectedIndex = 0,
        };
        source.RootVisual = box;
        var peer = UIElementAutomationPeer.CreatePeerForElement(box)!;
        var value = (IValueProvider)peer.GetPattern(PatternInterface.Value)!;
        Expect(
            peer.GetPattern(PatternInterface.ExpandCollapse) is IExpandCollapseProvider
                && peer.GetPattern(PatternInterface.Selection) is ISelectionProvider
                && value.Value == "Default",
            "choices keep native patterns and expose the current display text"
        );
        int changes = 0;
        box.SelectionChanged += (_, _) => changes++;
        value.SetValue("Direct");
        Expect(
            (string)box.SelectedValue == "direct" && value.Value == "Direct" && changes == 1,
            "automation selects a visible label through the ordinary selection handler"
        );
        // A key that also prefixes a visible label must not select either row.
        foreach (string invalid in new[] { "Dire", "Work", "" })
            Fails<ArgumentException>(
                () => value.SetValue(invalid),
                "reject missing or ambiguous choices"
            );
        box.IsEnabled = false;
        Fails<ElementNotEnabledException>(() => value.SetValue("Default"), "disabled choice");
        Expect(
            value.IsReadOnly && changes == 1 && value.Value == "Direct",
            "failed choices preserve the selection"
        );
        var disabled = new ChoiceBox
        {
            Items =
            {
                "A",
                new ComboBoxItem { Content = "B", IsEnabled = false },
            },
            SelectedIndex = 0,
        };
        var other = (IValueProvider)
            UIElementAutomationPeer
                .CreatePeerForElement(disabled)!
                .GetPattern(PatternInterface.Value)!;
        Fails<ElementNotEnabledException>(() => other.SetValue("B"), "disabled option");
        Expect(other.Value == "A", "a disabled option cannot be selected");
        source.RootVisual = null;
    }

    static void CheckAutomationToggles(HwndSource source, ResourceDictionary theme)
    {
        var box = new ActionCheckBox();
        source.RootVisual = new Grid { Resources = theme, Children = { box } };
        box.ApplyTemplate();
        Expect(
            box.Style?.BasedOn == theme[typeof(CheckBox)]
                && box.Template.FindName("Box", box) is Border,
            "action checkboxes keep Happy's checkbox style"
        );

        var peer = UIElementAutomationPeer.CreatePeerForElement(box);
        Expect(peer is CheckBoxAutomationPeer, "action checkboxes keep their native peer");
        var toggle = (IToggleProvider)peer!.GetPattern(PatternInterface.Toggle)!;
        var actions = new List<bool>();
        bool cancel = false;
        box.Click += (_, _) =>
        {
            actions.Add(box.IsChecked == true);
            if (cancel)
                box.IsChecked = false;
        };
        box.IsChecked = true;
        box.IsChecked = false;
        Expect(actions.Count == 0, "syncing a saved preference does not commit it");
        toggle.Toggle();
        toggle.Toggle();
        Expect(
            actions.SequenceEqual([true, false]),
            "TogglePattern commits both directions exactly once"
        );
        cancel = true;
        toggle.Toggle();
        Expect(
            box.IsChecked == false && actions.SequenceEqual([true, false, true]),
            "declining a toggle restores state without a second action"
        );
        cancel = false;
        actions.Clear();
        foreach (var key in new[] { Key.Add, Key.Add, Key.Subtract })
            box.RaiseEvent(
                new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key)
                {
                    RoutedEvent = Keyboard.KeyDownEvent,
                }
            );
        Expect(
            actions.SequenceEqual([true, false]),
            "keyboard check and uncheck only commit changes"
        );

        var probe = new ToggleProbe();
        int clicks = 0;
        probe.Click += (_, _) => clicks++;
        probe.Activate();
        Expect(clicks == 1 && probe.IsChecked == true, "normal activation invokes one action");
        source.RootVisual = null;
    }
}
