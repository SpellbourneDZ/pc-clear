using System.Windows;
using System.Windows.Controls;

namespace PCClear;

internal enum SimpleTool { Check, Cleanup, Maintenance, Disk, Apps, Diagnose, Startup, Downloads, Journal }

public partial class SimpleHomeView : UserControl
{
    public SimpleHomeView() => InitializeComponent();

    internal event Action<SimpleTool>? ToolSelected;

    internal void SetDrive(string name, string free, string total, double fraction)
    {
        DiskName.Text = name;
        FreeSpace.Text = free;
        DiskUsage.Text = "свободно из " + total;
        Percent.Text = $"{fraction * 100:0}%";
        Usage.SetUsage(fraction);
    }

    private void ResizeHome(object sender, SizeChangedEventArgs e)
    {
        bool compact = e.NewSize.Height < 568;
        Tag = compact ? "Compact" : null;
        bool narrow = e.NewSize.Width < 980 || compact;
        Dial.Width = Dial.Height = narrow ? 108 : 140;
        Dial.Margin = new Thickness(0, 0, narrow ? 15 : 23, 0);
        Percent.FontSize = narrow ? 22 : 26;
        PageContent.Margin = compact ? new Thickness(22, 12, 22, 0) : new Thickness(30, 20, 30, 12);
        Hero.Padding = compact ? new Thickness(19, 13, 19, 12) : new Thickness(26, 24, 26, 24);
        Hero.Margin = compact ? new Thickness(0, 0, 0, 10) : new Thickness(0, 4, 0, 20);
        Summary.Margin = compact ? new Thickness(0, 3, 0, 10) : new Thickness(0, 6, 0, 17);
    }

    private void Tool_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: SimpleTool tool }) ToolSelected?.Invoke(tool);
    }
}
