using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Happy.Desktop;

// Keep Click consistent for all checkbox input methods. Assigning IsChecked from
// a binding, refresh or cancelled confirmation must never commit another one.
public class ActionCheckBox : CheckBox
{
    bool clicking;

    protected override void OnClick()
    {
        clicking = true;
        try
        {
            // Pointer and Space already call OnToggle and then raise Click.
            base.OnClick();
        }
        finally
        {
            clicking = false;
        }
    }

    protected override void OnToggle()
    {
        base.OnToggle();
        // The standard TogglePattern peer calls OnToggle directly.
        if (!clicking)
            RaiseEvent(new RoutedEventArgs(ClickEvent, this));
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        var previous = IsChecked;
        base.OnKeyDown(e);
        // WPF's explicit check/uncheck keys set the value without OnToggle.
        if (
            e.Key is Key.Add or Key.Subtract or Key.OemPlus or Key.OemMinus
            && IsChecked != previous
        )
            RaiseEvent(new RoutedEventArgs(ClickEvent, this));
    }
}
