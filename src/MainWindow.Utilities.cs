using System.Windows;

namespace PCClear;

public partial class MainWindow
{
    private void Snapshot_Click(object sender, RoutedEventArgs e)
    {
        if (!busy && diskFolder is { } folder) new SnapshotWindow(this, folder).ShowDialog();
    }

    private void Journal_Click(object sender, RoutedEventArgs e)
    {
        if (!busy) Navigate(JournalSection);
    }

    private void Diagnostics_Click(object sender, RoutedEventArgs e)
    {
        if (!busy) new DiagnosticsWindow(this).ShowDialog();
    }

    private async void KnownCleanup_Click(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        string? preferred = ReferenceEquals(sender, DiskCleanupButton)
            ? (DiskTable.SelectedItem as DiskRow)?.Folder?.Path ?? diskFolder?.Path : null;
        CleanupCandidate[]? found = null;
        await RunJobAsync("Поиск файлов для очистки…", async () =>
        {
            found = await Task.Run(() => KnownCleanup.Preview(preferred));
            return found.Length == 0 ? "Файлов для очистки не найдено." : "Список файлов для очистки готов.";
        });
        LoadAppsIfNeeded();
        if (found is null) return;
        if (found.Length == 0) { ShowInfo(Status.Text); return; }

        var dialog = new CleanupReviewWindow(this, found, preferred);
        if (dialog.ShowDialog() != true) return;
        var chosen = dialog.Selected;
        string selectedBytes = DiskTools.Bytes(chosen.Sum(item => item.Estimate.Bytes));
        if (!Confirm("Очистить выбранное?", $"Выбрано папок — {chosen.Length}, объём по оценке — {selectedBytes}. " +
            "PC Clear удалит подходящие файлы без корзины. Файлы, открытые программами, будут пропущены.", "Очистить")) return;

        await RunJobAsync("Очистка выбранных папок…", async () =>
        {
            long? before = CleanupTools.SystemFree();
            var result = await Task.Run(() => KnownCleanup.Apply(chosen));
            long? delta = CleanupTools.SystemFree() - before;
            string summary = CleanupLine("Подробная очистка", result);
            string message = delta is long change ? $"{summary}\n{FreeSpaceLine(change)}" : summary;
            LocalRecords.Add(JournalKind.Cleanup, "Подробная очистка",
                $"{message}\n\n{string.Join('\n', chosen.Select(item => item.Target.Path))}", delta);
            InvalidateCleanupPreview();
            RefreshDrive();
            ShowInfo(message);
            return summary;
        });
        LoadAppsIfNeeded();
    }
}
