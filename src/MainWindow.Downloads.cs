using System.IO;
using System.Windows;

namespace PCClear;

public partial class MainWindow
{
    private void FindDownloads_Click(object sender, RoutedEventArgs e)
    {
        if (!busy) Navigate(DownloadsSection);
    }

    private async Task SearchDownloadsAsync(string? previousResult = null)
    {
        if (busy) return;
        if (FileCandidates.DownloadsFolder() is not { } downloads || !Directory.Exists(downloads))
        {
            DownloadsPage.ShowResults("", [], "Папка «Загрузки» недоступна.");
            return;
        }

        const string searching = "Поиск крупных файлов в «Загрузках»…";
        DownloadsPage.ShowResults(downloads, [], searching);
        using var source = new CancellationTokenSource();
        fileSearch = source;
        CancelScan.Content = "Отменить поиск";
        bool completed = false;
        try
        {
            await RunJobAsync(searching, async () =>
            {
                var candidates = await Task.Run(() => FileCandidates.OldDownloads(downloads, DateTime.UtcNow.AddDays(-30), source.Token));
                source.Token.ThrowIfCancellationRequested();
                DownloadsPage.ShowResults(downloads, candidates, previousResult);
                completed = true;
                return previousResult ?? (candidates.Length == 0 ? "Подходящие файлы не найдены." :
                    $"Найдено файлов — {DiskTools.Number(candidates.Length)}.");
            });
            if (!completed) DownloadsPage.ShowResults(downloads, [], Status.Text);
        }
        finally
        {
            fileSearch = null;
            CancelScan.Content = "Отменить анализ";
            CancelScan.Visibility = Visibility.Collapsed;
        }
        LoadAppsIfNeeded();
    }

    private async Task RecycleDownloadsAsync()
    {
        if (busy) return;
        var selected = DownloadsPage.Selected;
        if (selected.Length == 0) return;
        var found = DownloadsPage.Results;
        string size = DiskTools.Bytes(selected.Sum(file => file.Bytes));
        if (!Confirm("Переместить файлы в корзину?", $"Выбрано файлов — {selected.Length} · {size}.", "Переместить")) return;

        string? result = null;
        await RunJobAsync("Перемещение файлов в корзину…", async () =>
        {
            var recycled = await Task.Run(() => FileCandidates.Recycle(found, selected));
            result = $"Отправлено в корзину — {DiskTools.Number(recycled.Count)} из {DiskTools.Number(selected.Length)} · {DiskTools.Bytes(recycled.Bytes)}.";
            LocalRecords.Add(JournalKind.Cleanup, "Крупные файлы в «Загрузках»", result);
            return result;
        });
        await SearchDownloadsAsync(result ?? Status.Text);
    }
}
