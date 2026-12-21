using System.ComponentModel;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;

namespace Happy.Desktop;

// Keep Selection and ExpandCollapse native. Also expose the visible choice as
// a value for clients that work with the collapsed control.
public sealed class ChoiceBox : ComboBox
{
    protected override AutomationPeer OnCreateAutomationPeer() => new ChoicePeer(this);

    internal string Label(object? item)
    {
        if (item is ComboBoxItem option)
            item = option.Content;
        if (item is string text)
            return text;
        if (item == null)
            return "";
        var path = string.IsNullOrEmpty(DisplayMemberPath)
            ? TextSearch.GetTextPath(this)
            : DisplayMemberPath;
        // Happy uses simple display properties, never the backing record or key.
        return TypeDescriptor.GetProperties(item)[path]?.GetValue(item) as string ?? "";
    }

    sealed class ChoicePeer(ChoiceBox box) : ComboBoxAutomationPeer(box), IValueProvider
    {
        public override object? GetPattern(PatternInterface pattern) =>
            pattern == PatternInterface.Value ? this : base.GetPattern(pattern);

        protected override ItemAutomationPeer CreateItemAutomationPeer(object item) =>
            new OptionPeer(item, this, box);

        bool IValueProvider.IsReadOnly => !box.IsEnabled;
        string IValueProvider.Value => box.Label(box.SelectedItem);

        void IValueProvider.SetValue(string value)
        {
            if (!box.IsEnabled)
                throw new ElementNotEnabledException();
            if (string.IsNullOrWhiteSpace(value))
                throw new ArgumentException("Empty choice.", nameof(value));
            // A route can have the same name as a built-in choice. Never guess.
            int match = -1;
            for (int i = 0; i < box.Items.Count; i++)
            {
                if (box.Label(box.Items[i]) != value)
                    continue;
                if (match >= 0)
                    throw new ArgumentException("Ambiguous choice.", nameof(value));
                match = i;
            }
            if (match < 0)
                throw new ArgumentException("Unknown choice.", nameof(value));
            if (
                box.ItemContainerGenerator.ContainerFromIndex(match)
                    is ComboBoxItem { IsEnabled: false }
                || box.Items[match] is ComboBoxItem { IsEnabled: false }
            )
                throw new ElementNotEnabledException();
            box.SetCurrentValue(SelectedIndexProperty, match);
            box.SetCurrentValue(IsDropDownOpenProperty, false);
        }
    }

    sealed class OptionPeer(object item, ChoicePeer peer, ChoiceBox box)
        : ListBoxItemAutomationPeer(item, peer)
    {
        protected override string GetNameCore() => box.Label(Item);
    }
}
