using System.Windows;
using System.Windows.Controls;

namespace PCClear;

public partial class MainWindow
{
    private const int MaintenancePage = 4;
    private const int StartupSection = 5;
    private const int DownloadsSection = 6;
    private const int JournalSection = 7;
    private bool simpleInterface = true;
    private bool showDiskExtras;

    private void InterfaceMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!loaded || InterfaceModes.SelectedIndex < 0) return;
        simpleInterface = InterfaceModes.SelectedIndex == 0;
        ApplyInterface();
        LocalRecords.SaveInterfaceMode(advanced: !simpleInterface);
    }

    private void ApplyInterface()
    {
        AdvancedRail.Visibility = VisibleWhen(!simpleInterface);
        RailColumn.Width = new GridLength(simpleInterface ? 0 : 214);
        SimpleBrandMark.Visibility = SimpleBrandText.Visibility = VisibleWhen(simpleInterface);
        AdvancedMaintenanceOverview.Visibility = VisibleWhen(!simpleInterface);
        SimpleMaintenancePreview.Visibility = VisibleWhen(simpleInterface);
        MaintenanceHeading.Text = simpleInterface ? "Настроить обслуживание" : "Обслуживание";
        SimpleDiskMode.Visibility = VisibleWhen(simpleInterface);
        DiskMode.Visibility = VisibleWhen(!simpleInterface);
        SimpleDiagnosticsOverview.Visibility = VisibleWhen(simpleInterface);
        AdvancedDiagnosticsOverview.Visibility = VisibleWhen(!simpleInterface);
        RepairHeading.Text = simpleInterface ? "Что не работает?" : "Диагностика";
        RepairTools.IsExpanded = !simpleInterface || (page == 3 && busy && DiskReportPanel.Visibility == Visibility.Visible);
        ShowActivePage();
    }

    private void ShowActivePage()
    {
        SimpleHome.Visibility = VisibleWhen(simpleInterface && page == 0);
        HomePage.Visibility = VisibleWhen(page == MaintenancePage || (!simpleInterface && page == 0));
        DiskPage.Visibility = VisibleWhen(page == 1);
        AppsPage.Visibility = VisibleWhen(page == 2);
        RepairPage.Visibility = VisibleWhen(page == 3);
        StartupPage.Visibility = VisibleWhen(page == StartupSection);
        DownloadsPage.Visibility = VisibleWhen(page == DownloadsSection);
        JournalPage.Visibility = VisibleWhen(page == JournalSection);
        BackToTools.Visibility = VisibleWhen(page != 0 && (simpleInterface || page >= StartupSection));
        UpdateDiskExtras();
        UpdateGlobalCancel();
    }

    private void BackToTools_Click(object sender, RoutedEventArgs e)
    {
        Navigate(0);
        if (!simpleInterface) HomeNav.Focus();
        else if (busy) InterfaceModes.Focus();
        else SimpleHome.CleanAction.Focus();
    }

    private void SimpleToolSelected(SimpleTool tool)
    {
        if (busy) return;
        var e = new RoutedEventArgs();
        switch (tool)
        {
            case SimpleTool.Cleanup: KnownCleanup_Click(KnownCleanupButton, e); break;
            case SimpleTool.Maintenance: Navigate(MaintenancePage); break;
            case SimpleTool.Disk: Navigate(1); break;
            case SimpleTool.Apps: Navigate(2); break;
            case SimpleTool.Diagnose: Navigate(3); break;
            case SimpleTool.Startup: OpenStartup_Click(OpenStartup, e); break;
            case SimpleTool.Downloads: FindDownloads_Click(FindDownloads, e); break;
            case SimpleTool.Journal: Journal_Click(JournalButton, e); break;
        }
        if (page != 0 && simpleInterface) BackToTools.Focus();
    }

    private void SingleDiagnosis_Click(object sender, RoutedEventArgs e)
    {
        if (busy || sender is not Button { Tag: DiagnosticPane pane }) return;
        var window = new DiagnosticsWindow(this);
        window.ShowOnly(pane);
        window.ShowDialog();
    }

    private void DiskExtras_Click(object sender, RoutedEventArgs e)
    {
        showDiskExtras = !showDiskExtras;
        UpdateDiskExtras();
    }

    private void UpdateDiskExtras()
    {
        DiskExtrasToggle.Visibility = VisibleWhen(simpleInterface);
        DiskExtrasToggle.Content = showDiskExtras ? "Свернуть инструменты" : "Ещё инструменты";
        FindDuplicates.Visibility = FindDownloads.Visibility = SnapshotButton.Visibility = DiskCleanupButton.Visibility =
            VisibleWhen(!simpleInterface || showDiskExtras);
    }

    private void UpdateGlobalCancel()
    {
        var work = fileSearch ?? scan;
        GlobalCancel.Visibility = VisibleWhen(busy && page != 1 && work is not null);
        GlobalCancel.IsEnabled = work is { IsCancellationRequested: false };
    }

    private static Visibility VisibleWhen(bool show) => show ? Visibility.Visible : Visibility.Collapsed;
}
