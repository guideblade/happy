using System.Windows.Controls;

namespace Happy.Desktop;

public partial class TrayMenu : ContextMenu
{
    public TrayMenu() => InitializeComponent();

    internal void Update(string status, string clock, string statistic, bool canExit)
    {
        Status.Text = status;
        Elapsed.Text = clock;
        Total.Text = Ru
            ? statistic.Replace("Happy уже ", "Happy уже\n")
            : statistic.Replace("Happy for ", "Happy for\n");
        ExitEditor.IsEnabled = canExit;
    }
}
