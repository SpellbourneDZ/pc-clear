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
        if (!busy) OpenDiagnostics(null);
    }

    private string? preferredFolder;
    private bool quickCheck;
    private CancellationTokenSource? checking;

    private void KnownCleanup_Click(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        preferredFolder = ReferenceEquals(sender, DiskCleanupButton)
            ? (DiskTable.SelectedItem as DiskRow)?.Folder?.Path ?? diskFolder?.Path : null;
        quickCheck = false;
        _ = CheckAsync();
    }

    private void QuickCheck()
    {
        if (busy) return;
        preferredFolder = null;
        quickCheck = true;
        _ = CheckAsync();
    }

    private async Task CheckAsync()
    {
        if (busy) return;
        if (page != CleanupSection) Navigate(CleanupSection);
        using var source = new CancellationTokenSource();
        checking = source;
        const string searching = "Ищем временные файлы и кэш…";
        CleanupPage.ShowNotice(quickCheck ? "Быстрая проверка" : "Освободить место",
            "Можно остановить в любой момент. Файлы и настройки останутся на месте", searching, true, true);
        bool done = false;
        try
        {
            await RunJobAsync(searching, async () =>
            {
                var progress = new Progress<(int Checked, int Total, long Bytes)>(p =>
                {
                    if (checking == source && !source.IsCancellationRequested)
                        CleanupPage.ShowProgress(p.Checked, p.Total, p.Bytes, quickCheck);
                });
                var found = await Task.Run(() => KnownCleanup.Preview(preferredFolder, source.Token, progress));
                source.Token.ThrowIfCancellationRequested();
                CheckSuggestions? suggestions = null;
                if (quickCheck)
                {
                    CleanupPage.Progress.IsIndeterminate = true;
                    CleanupPage.NoticeText.Text = Status.Text = "Проверяем загрузки, автозагрузку и папки Windows…";
                    suggestions = await Task.Run(() => CheckSuggestions.Read(source.Token));
                }
                source.Token.ThrowIfCancellationRequested();
                CleanupPage.ShowResults(found, preferredFolder, suggestions);
                done = true;
                return "Проверка завершена. Файлы и настройки не изменены";
            });
        }
        finally
        {
            checking = null;
            if (!done)
                CleanupPage.ShowNotice(source.IsCancellationRequested ? "Проверка отменена" : "Не удалось завершить проверку",
                    "Файлы и настройки не изменены", "Чтобы начать заново, нажмите «Проверить снова»");
            UpdateGlobalCancel();
        }
        LoadAppsIfNeeded();
    }

    private async Task CleanReviewedAsync()
    {
        if (busy) return;
        var chosen = CleanupPage.Selected;
        if (chosen.Length == 0) return;
        string size = DiskTools.Bytes(chosen.Sum(item => item.Estimate.Bytes));
        string groups = string.Join("\n", chosen.GroupBy(item => item.Target.Group).Select(group =>
            $"• {CleanupCard.Describe(group.Key).Title} — {DiskTools.Bytes(group.Sum(c => c.Estimate.Bytes))}"));
        if (!Confirm("Удалить выбранные файлы?", $"{groups}\n\nФайлы удалятся без корзины. Открытые или изменившиеся файлы останутся на месте.", $"Удалить до {size}")) return;
        CleanupPage.ShowNotice("Очистка", "Удаляем только выбранные файлы", "Дождитесь завершения очистки…", true);
        bool done = false;
        await RunJobAsync("Очистка выбранных папок…", async () =>
        {
            long? before = CleanupTools.SystemFree();
            var result = await Task.Run(() => KnownCleanup.Apply(chosen));
            long? delta = CleanupTools.SystemFree() - before;
            string summary = $"Удалено файлов — {DiskTools.Number(result.Files)} · {DiskTools.Bytes(result.Bytes)}";
            string details = (delta is long change ? FreeSpaceLine(change) : "") +
                (result.Skipped > 0 ? $" Пропущено — {DiskTools.Number(result.Skipped)}. Некоторые файлы заняты, изменились или недоступны." : "");
            LocalRecords.Add(JournalKind.Cleanup, "Подробная очистка",
                $"{summary}\n{details}\n\n{string.Join('\n', chosen.Select(item => item.Target.Path))}", delta);
            InvalidateCleanupPreview();
            RefreshDrive();
            CleanupPage.ShowNotice("Очистка завершена", details, summary);
            done = true;
            return summary;
        });
        if (!done) CleanupPage.ShowNotice("Очистка прервана", Status.Text, "Проверьте папки ещё раз");
        LoadAppsIfNeeded();
    }
}

internal sealed record CheckSuggestions(string Downloads, string Startup, string Profile)
{
    internal static CheckSuggestions Read(CancellationToken token)
    {
        string ReadOne(Func<string> read)
        {
            token.ThrowIfCancellationRequested();
            try { return read(); }
            catch (Exception ex) when (DiskTools.FileError(ex) || ex is System.ComponentModel.Win32Exception)
            { return "Проверка недоступна. Попробуйте открыть раздел отдельно"; }
        }
        return new(ReadOne(() =>
        {
            if (DiskTools.NormalizeLocalPath(FileCandidates.DownloadsFolder()) is not { } path || !DiskTools.PlainPath(path))
                return "Нет доступа к локальной папке загрузок";
            var files = FileCandidates.OldDownloads(path, DateTime.UtcNow.AddDays(-30), token);
            return files.Length == 0 ? "Нет архивов и установщиков от 50 MB старше 30 дней" :
                $"{DiskTools.Bytes(files.Sum(f => f.Bytes))} · Крупные файлы старше 30 дней. Решите, какие оставить";
        }), ReadOne(() =>
        {
            int active = StartupTools.Read().Count(e => !e.Stored && !e.WindowsDisabled);
            return active == 0 ? "Включённых программ не найдено" :
                $"Включено программ — {active}. Выберите, какие запускать вместе с Windows";
        }), ReadOne(() => ProfileHealth.Read().Summary));
    }
}
