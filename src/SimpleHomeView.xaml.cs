using System.Windows;
using System.Windows.Controls;

namespace PCClear;

internal enum SimpleTool { Cleanup, Maintenance, Disk, Apps, Diagnose, Startup, Downloads, Journal }

public partial class SimpleHomeView : UserControl
{
    public SimpleHomeView() => InitializeComponent();

    internal event Action<SimpleTool>? ToolSelected;

    internal void SetDrive(string name, string free, string description, double fraction)
    {
        DiskName.Text = name;
        FreeSpace.Text = free;
        DiskUsage.Text = description;
        Usage.SetUsage(fraction);
    }

    private void Tool_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: SimpleTool tool }) ToolSelected?.Invoke(tool);
    }
}
