using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace Happy.Desktop;

// A distinct window type keeps the editor's modal surfaces under one policy.
internal sealed partial class EditorDialog : Window
{
    internal bool Writing { get; set; }

    internal EditorDialog()
    {
        ShowInTaskbar = false;
        Width = 535;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        MaxHeight = SystemParameters.WorkArea.Height - 35;
    }
}

public partial class Shell
{
    static Grid WithEmptyState(ListBox list, string message)
    {
        var frame = new Grid { Margin = list.Margin };
        list.Margin = default;
        var empty = new TextBlock { Text = message, DataContext = list };
        empty.SetResourceReference(StyleProperty, "EmptyList");
        frame.Children.Add(list);
        frame.Children.Add(empty);
        return frame;
    }

    StackPanel Info(string name, string line) =>
        Info(
            name,
            new TextBlock
            {
                Text = line,
                Style = (Style)FindResource("Fine"),
                Margin = new Thickness(0, 4, 0, 0),
            }
        );

    StackPanel Info(string name, FrameworkElement detail)
    {
        var box = new StackPanel
        {
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        box.Children.Add(
            new TextBlock
            {
                Text = name,
                FontSize = 16,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap,
            }
        );
        box.Children.Add(detail);
        return box;
    }

    static DockPanel Row(UIElement body, UIElement right)
    {
        var row = new DockPanel();
        DockPanel.SetDock(right, Dock.Right);
        row.Children.Add(right);
        row.Children.Add(body);
        return row;
    }

    SmoothBorder Card(UIElement body) =>
        new() { Style = (Style)FindResource("Card"), Child = body };

    Button NavigationButton(string label, Action action, bool main = false)
    {
        var button = Btn(label, action);
        button.Style = Theme(main ? "NavigationPrimary" : "NavigationButton");
        return button;
    }

    Button Btn(string label, Action action, bool main = false)
    {
        var b = new Button
        {
            Content = label,
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (main)
            b.Style = (Style)FindResource("Primary");
        b.Click += (_, _) =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                Say(Problem(ex.Message), true);
            }
        };
        return b;
    }

    (EditorDialog, StackPanel) Dialog(
        string title,
        string? customTitle = null,
        Window? owner = null
    )
    {
        var box = new StackPanel();
        var heading = new TextBlock { Text = title, Style = Theme("Title") };
        if (customTitle != null)
            AppFonts.SetText(heading, (customTitle, AppFonts.UserText), (title, AppFonts.Body));
        box.Children.Add(heading);
        return (Dialog(box, customTitle + title, owner, scroll: true), box);
    }

    EditorDialog Dialog(Panel box, string title, Window? owner = null, bool scroll = false)
    {
        EditorDialog w = new()
        {
            Owner = owner ?? this,
            Title = title,
            Style = Theme("Typography"),
            FontSize = 14,
            Background = Background,
            Foreground = Foreground,
        };
        DarkCaption(w);
        EnableWebLinks(w);
        w.Resources.MergedDictionaries.Add(Resources);
        box.Margin = new Thickness(24);
        Motion.Dialog(w, box);
        w.Content = scroll
            ? new ScrollViewer
            {
                Content = box,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            }
            : new Border { Child = box };
        return w;
    }

    static void LabelField(UIElement control, string id, TextBlock label)
    {
        AutomationProperties.SetAutomationId(control, id);
        AutomationProperties.SetLabeledBy(control, label);
        BindingOperations.SetBinding(
            control,
            AutomationProperties.NameProperty,
            new Binding(nameof(TextBlock.Text)) { Source = label }
        );
    }

    void Field(StackPanel box, string id, string label, Control control, UIElement? row = null)
    {
        var caption = new TextBlock
        {
            Text = label,
            Margin = new Thickness(0, 14, 0, 6),
            TextWrapping = TextWrapping.Wrap,
        };
        LabelField(control, id, caption);
        box.Children.Add(caption);
        box.Children.Add(row ?? control);
    }

    void Finish(
        EditorDialog w,
        StackPanel box,
        Func<Task> save,
        string label = "Save",
        Action<Button>? configure = null
    )
    {
        var warning = new TextBlock
        {
            Visibility = Visibility.Collapsed,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 10, 0, 0),
            Foreground = Paint("DangerText"),
        };
        box.Children.Add(warning);
        var actions = new WrapPanel
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 17, 0, 0),
        };
        var cancel = Btn(Tr("Cancel"), w.Close);
        cancel.IsCancel = true;
        actions.Children.Add(cancel);
        var opened = policy;
        var submit = Btn(
            Tr(label),
            async () =>
            {
                if (w.Writing)
                    return;
                w.Writing = true;
                box.IsEnabled = false;
                try
                {
                    if (opened != policy)
                        throw new IOException(PolicyStore.ChangedMessage);
                    await save();
                    w.Writing = false;
                    w.Close();
                }
                catch (Exception ex)
                {
                    w.Writing = false;
                    box.IsEnabled = true;
                    warning.Text = Problem(ex.Message);
                    warning.Visibility = Visibility.Visible;
                }
            },
            true
        );
        configure?.Invoke(submit);
        actions.Children.Add(submit);
        box.Children.Add(actions);
        w.ShowDialog();
    }
}
