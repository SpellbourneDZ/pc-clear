using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace PCClear;

public partial class MainWindow
{
    private (long Temp, long Thumbnails, long? Recycle, long? Updates,
        long Browser, long Application, long Shader, long? Delivery)? cleanupPreview;
    private CancellationTokenSource? fileSearch;
    private readonly Dictionary<string, (string Media, DateTime? LastRun)> diskInfo = new(DiskTools.Paths);

    private async void PreviewCleanup_Click(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        EstimateReady.Visibility = Visibility.Collapsed;
        PreviewCleanup.Content = "Подсчёт…";
        await RunJobAsync("Подсчёт освобождаемого места…", async () =>
        {
            CleanupEstimate.Text = "Подсчёт…";
            cleanupPreview = await Task.Run(() =>
            {
                var cutoff = DateTime.UtcNow.AddDays(-2);
                long temp = DiskTools.CleanTemporary(DiskTools.LocalData, cutoff, remove: false).Bytes;
                long thumbnails = CleanupTools.Thumbnails(remove: false).Bytes;
                long browser = ScanCache(CacheCategory.Browser, [], cutoff, remove: false).Bytes;
                long application = ScanCache(CacheCategory.Application, [], cutoff, remove: false).Bytes;
                long shader = ScanCache(CacheCategory.Shader, SteamSizes.Libraries(), cutoff, remove: false).Bytes;
                return (temp, thumbnails, CleanupTools.RecycleBinBytes(), CleanupTools.UpdatesEstimate(),
                    browser, application, shader, CleanupTools.DeliveryCache(remove: false));
            });
            ShowCleanupPreview();
            EstimateReady.Visibility = Visibility.Visible;
            if (WorkspaceMotion.Enabled)
                EstimateReady.BeginAnimation(OpacityProperty, WorkspaceMotion.Between(0, 1, 200));
            return "Оценка очистки готова.";
        });
        PreviewCleanup.Content = cleanupPreview is null ? "Оценить очистку" : "Обновить оценку";
        if (CleanupEstimate.Text == "Подсчёт…") CleanupEstimate.Text = Status.Text;
        LoadAppsIfNeeded();
    }

    private void CleanupChoice_Changed(object sender, RoutedEventArgs e)
    {
        if (cleanupPreview is not null) ShowCleanupPreview();
    }

    private async void PreviewUpdates_Click(object sender, RoutedEventArgs e)
    {
        if (cleanupPreview is not { } preview) return;
        await RunJobAsync("Оценка устаревших компонентов Windows…", async () =>
        {
            long? estimate = null;
            int code = await DiskCheck.RunAsync(DiskTools.SystemDrive, DiskCheckMode.EstimateUpdates,
                new Progress<string>(value =>
                {
                    if (long.TryParse(value, out long size) && size >= 0) estimate = size;
                }));
            if (code != 0 || estimate is null) return "Windows не предоставила оценку размера обновлений.";
            cleanupPreview = preview with { Updates = estimate };
            ShowCleanupPreview();
            return "Оценка размера обновлений готова.";
        });
        LoadAppsIfNeeded();
    }

    private void ShowCleanupPreview()
    {
        if (cleanupPreview is not { } value) return;
        TempEstimate.Text = $"К очистке — {DiskTools.Bytes(value.Temp)}";
        ThumbnailEstimate.Text = $"К очистке — {DiskTools.Bytes(value.Thumbnails)}";
        RecycleEstimate.Text = value.Recycle is long recycle ? $"В корзине — {DiskTools.Bytes(recycle)}" : "Размер корзины недоступен";
        UpdateEstimate.Text = value.Updates is long updates
            ? $"По оценке Windows — {DiskTools.Bytes(updates)}. Нужны права администратора"
            : "Для оценки нужны права администратора";
        PreviewUpdates.Visibility = value.Updates is null ? Visibility.Visible : Visibility.Collapsed;
        BrowserEstimate.Text = $"К очистке — {DiskTools.Bytes(value.Browser)} · файлы старше 48 часов";
        ApplicationEstimate.Text = $"К очистке — {DiskTools.Bytes(value.Application)} · файлы старше 48 часов";
        ShaderEstimate.Text = $"К очистке — {DiskTools.Bytes(value.Shader)}. Первый запуск игры может занять больше времени";
        DeliveryEstimate.Text = value.Delivery is long delivery
            ? $"По оценке Windows — {DiskTools.Bytes(delivery)}. Нужны права администратора"
            : "Размер недоступен. Для очистки нужны права администратора";
        long extra = value.Browser + value.Application + value.Shader + value.Delivery.GetValueOrDefault();
        AdditionalCacheTitle.Text = $"Дополнительные кэши · {DiskTools.Bytes(extra)}";

        long selected = (CleanTemp.IsChecked == true ? value.Temp : 0) + (CleanThumbnails.IsChecked == true ? value.Thumbnails : 0)
            + (CleanRecycle.IsChecked == true ? value.Recycle.GetValueOrDefault() : 0)
            + (CleanUpdates.IsChecked == true ? value.Updates.GetValueOrDefault() : 0)
            + (CleanBrowserCaches.IsChecked == true ? value.Browser : 0)
            + (CleanApplicationCaches.IsChecked == true ? value.Application : 0)
            + (CleanShaderCaches.IsChecked == true ? value.Shader : 0)
            + (CleanDeliveryCache.IsChecked == true ? value.Delivery.GetValueOrDefault() : 0);
        long total = value.Temp + value.Thumbnails + value.Recycle.GetValueOrDefault() + value.Updates.GetValueOrDefault() + extra;
        CleanupEstimate.Text = total > 0
            ? $"Можно освободить около {DiskTools.Bytes(total)}" + (selected < total ? $" · Выбрано {DiskTools.Bytes(selected)}" : "")
            : value.Recycle is null || value.Updates is null || value.Delivery is null ? "Для части категорий нужна оценка Windows"
            : "Файлов для очистки не найдено";
    }

    private CacheCategory[] SelectedCaches()
    {
        List<CacheCategory> selected = [];
        if (CleanBrowserCaches.IsChecked == true) selected.Add(CacheCategory.Browser);
        if (CleanApplicationCaches.IsChecked == true) selected.Add(CacheCategory.Application);
        if (CleanShaderCaches.IsChecked == true) selected.Add(CacheCategory.Shader);
        return selected.ToArray();
    }

    private static CleanResult ScanCache(CacheCategory category, string[] steamLibraries, DateTime cutoff, bool remove) =>
        CacheCatalog.Scan(category, DiskTools.LocalData, Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            steamLibraries, cutoff, remove);

    private async Task<string[]> RunCleanupAsync(bool clean, bool thumbnails, bool recycle, bool updates,
        CacheCategory[] caches, bool delivery)
    {
        long? before = CleanupTools.SystemFree();
        List<string> results = [];
        if (clean)
        {
            var temp = await Task.Run(() => DiskTools.CleanTemporary(DiskTools.LocalData, DateTime.UtcNow.AddDays(-2)));
            results.Add(CleanupLine("Временные файлы", temp));
        }
        if (thumbnails)
        {
            var cache = await Task.Run(() => CleanupTools.Thumbnails(remove: true));
            results.Add(CleanupLine("Кэш эскизов", cache));
        }
        if (caches.Length > 0)
        {
            var cleanedCaches = await Task.Run(() =>
            {
                var cutoff = DateTime.UtcNow.AddDays(-2);
                string[] libraries = caches.Contains(CacheCategory.Shader) ? SteamSizes.Libraries() : [];
                return caches.Select(category => CleanupLine(category switch
                {
                    CacheCategory.Browser => "Кэши браузеров",
                    CacheCategory.Application => "Кэши программ",
                    _ => "Кэш игр и видеокарты"
                }, ScanCache(category, libraries, cutoff, remove: true))).ToArray();
            });
            results.AddRange(cleanedCaches);
        }
        if (recycle)
        {
            var owner = new WindowInteropHelper(this).Handle;
            bool emptied = await Task.Run(() =>
                CleanupTools.RecycleBinBytes() == 0 || CleanupTools.EmptyRecycleBin(owner));
            results.Add(emptied ? "Корзина системного диска пуста." : "Не удалось очистить корзину системного диска.");
        }
        if (delivery)
        {
            Status.Text = "Очистка кэша оптимизации доставки…";
            try
            {
                int exit = await DiskCheck.RunAsync(DiskTools.SystemDrive, DiskCheckMode.CleanDelivery, new Progress<string>());
                results.Add(exit == 0 ? "Обслуживание кэша оптимизации доставки завершено."
                    : "Windows не удалось очистить кэш оптимизации доставки.");
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { results.Add("Очистка кэша доставки отменена в окне Windows."); }
            catch (Exception ex) when (DiskTools.FileError(ex) || ex is Win32Exception)
            {
                results.Add($"Не удалось очистить кэш доставки. {ex.Message}");
            }
        }
        if (updates)
        {
            Status.Text = "Очистка устаревших компонентов Windows…";
            string lastLine = "";
            try
            {
                int exit = await DiskCheck.RunAsync(DiskTools.SystemDrive, DiskCheckMode.CleanUpdates,
                    new Progress<string>(line => { if (!string.IsNullOrWhiteSpace(line)) lastLine = line.Trim(); }));
                results.Add(exit switch
                {
                    0 => "Очистка компонентов Windows завершена.",
                    3010 => "Очистка компонентов завершена. Требуется перезагрузка.",
                    _ => $"Очистка компонентов завершилась с кодом {exit}. {lastLine}".TrimEnd()
                });
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { results.Add("Очистка компонентов отменена в окне Windows."); }
            catch (Exception ex) when (DiskTools.FileError(ex) || ex is Win32Exception)
            {
                results.Add($"Не удалось очистить компоненты Windows. {ex.Message}");
            }
        }
        long? delta = CleanupTools.SystemFree() - before;
        if (delta is long change) results.Add(FreeSpaceLine(change));
        LocalRecords.Add(JournalKind.Cleanup, "Очистка при обслуживании", string.Join('\n', results), delta);
        InvalidateCleanupPreview();
        RefreshDrive();
        return results.ToArray();
    }

    private void InvalidateCleanupPreview()
    {
        cleanupPreview = null;
        TempEstimate.Text = "Временные данные Windows, игр и отчёты о сбоях старше двух дней";
        ThumbnailEstimate.Text = "Временные миниатюры Проводника";
        RecycleEstimate.Text = "Окончательное удаление файлов из корзины";
        UpdateEstimate.Text = "Очистка хранилища компонентов. Нужны права администратора";
        AdditionalCacheTitle.Text = "Дополнительные кэши";
        BrowserEstimate.Text = "Chrome, Edge, Brave, Vivaldi, Chromium, Firefox и Opera";
        ApplicationEstimate.Text = "Discord, Spotify, Steam, VS Code и инструменты разработки";
        ShaderEstimate.Text = "NVIDIA, AMD, Intel и Steam. Первый запуск игры может занять больше времени";
        DeliveryEstimate.Text = "Временные файлы доставки обновлений. Нужны права администратора";
        CleanupEstimate.Text = "Оцените, сколько места можно освободить.";
        PreviewCleanup.Content = "Оценить очистку";
        EstimateReady.Visibility = Visibility.Collapsed;
        PreviewUpdates.Visibility = Visibility.Collapsed;
    }

    private static string FreeSpaceLine(long delta) => delta > 0
        ? $"На системном диске освободилось {DiskTools.Bytes(delta)}."
        : "Замер свободного места на системном диске не показал прироста.";

    private static string CleanupLine(string name, CleanResult result) =>
        $"{name} · удалено {DiskTools.Number(result.Files)} файлов ({DiskTools.Bytes(result.Bytes)})." +
        (result.Skipped > 0 ? $" Пропущено — {DiskTools.Number(result.Skipped)}." : "");

    private void OpenStartup_Click(object sender, RoutedEventArgs e)
    {
        if (!busy) Navigate(StartupSection);
    }

    private async void FindDuplicates_Click(object sender, RoutedEventArgs e)
    {
        if (diskFolder is not { } folder) return;
        await ReviewDuplicatesAsync(folder);
    }

    private async Task ReviewDuplicatesAsync(DiskFolder folder)
    {
        if (busy) return;
        using var source = new CancellationTokenSource();
        fileSearch = source;
        CancelScan.Content = "Отменить поиск";
        const string title = "Дубликаты файлов";
        FileCandidate[]? found = null;
        var report = new Progress<long>(count =>
        {
            if (fileSearch == source && !source.IsCancellationRequested)
                Status.Text = $"Сравнение файлов… Кандидатов просмотрено — {DiskTools.Number(count)}.";
        });
        await RunJobAsync("Поиск дубликатов…", async () =>
        {
            var results = await Task.Run(() => FileCandidates.Duplicates(folder, report, source.Token));
            source.Token.ThrowIfCancellationRequested();
            found = results;
            return found.Length == 0
                ? "Дубликаты не найдены."
                : $"В списке файлов — {DiskTools.Number(found.Length)}.";
        });
        fileSearch = null;
        CancelScan.Content = "Отменить анализ";
        CancelScan.IsEnabled = false;
        CancelScan.Visibility = Visibility.Collapsed;
        if (found is null) { LoadAppsIfNeeded(); return; }
        if (found.Length == 0) { ShowInfo(Status.Text); LoadAppsIfNeeded(); return; }

        var groups = found.GroupBy(file => file.Group).ToDictionary(group => group.Key, group => group.Count());
        long potential = found.GroupBy(file => file.Group).Sum(group => group.First().Bytes * (group.Count() - 1));
        string heading = $"Лишние копии занимают до {DiskTools.Bytes(potential)}. Оставьте хотя бы один файл в каждой группе.";
        var entries = found.Select(file => new ReviewItem(
            $"Группа {file.Group} · {Path.GetFileName(file.Path)}",
            $"{DiskTools.Bytes(file.Bytes)} · {file.Path}", file)).ToArray();
        var dialog = new ReviewWindow(this, title, heading, "Переместить в корзину", entries, selected =>
            selected.Select(item => (FileCandidate)item.Value).GroupBy(file => file.Group)
                .Any(group => group.Count() >= groups[group.Key]) ? "Оставьте копию в каждой группе." : null);
        if (dialog.ShowDialog() != true) { LoadAppsIfNeeded(); return; }
        var chosen = dialog.Selected<FileCandidate>().ToArray();
        await RunJobAsync("Перемещение файлов в корзину…", async () =>
        {
            var outcome = await Task.Run(() => FileCandidates.Recycle(found, chosen));
            string result = $"Перемещено в корзину — {outcome.Count} файлов ({DiskTools.Bytes(outcome.Bytes)}).";
            if (outcome.Count < chosen.Length) result += $" Пропущено — {chosen.Length - outcome.Count}.";
            LocalRecords.Add(JournalKind.Cleanup, title, result);
            ShowInfo(result);
            return result;
        });
        LoadAppsIfNeeded();
    }

    private async void RepairDrive_Changed(object sender, SelectionChangedEventArgs e) => await RefreshOptimizationInfoAsync();

    private void UpdateOptimizeButton()
    {
        if (OptimizeDrive is null) return;
        OptimizeDrive.IsEnabled = !busy && RepairDrives.SelectedItem is DriveChoice choice &&
            new DriveInfo(choice.Root).DriveType == DriveType.Fixed;
    }

    private async Task RefreshOptimizationInfoAsync()
    {
        if (DriveOptimizationInfo is null) return;
        UpdateOptimizeButton();
        if (RepairDrives.SelectedItem is not DriveChoice choice)
        {
            DriveOptimizationInfo.Text = "Выберите диск";
            return;
        }
        if (!diskInfo.TryGetValue(choice.Root, out var details))
        {
            DriveOptimizationInfo.Text = "Чтение сведений о накопителе…";
            details = await Task.Run(() => DriveOptimizer.Inspect(choice.Root));
            diskInfo[choice.Root] = details;
        }
        if (RepairDrives.SelectedItem is DriveChoice current && DiskTools.Paths.Equals(current.Root, choice.Root))
            DriveOptimizationInfo.Text = $"{details.Media} · Последняя оптимизация — " +
                (details.LastRun is DateTime when ? when.ToString("g", DiskTools.Russian) : "нет данных в журнале");
    }

    private async void OptimizeDrive_Click(object sender, RoutedEventArgs e)
    {
        if (RepairDrives.SelectedItem is not DriveChoice choice) return;
        if (!Confirm("Оптимизировать диск?", $"Windows выберет подходящую операцию для диска {choice.ShortLabel}. Могут потребоваться права администратора."))
            return;
        await RunJobAsync("Запуск оптимизации…", () => ReportDiskOperationAsync(choice.Root, DiskCheckMode.Optimize));
        diskInfo.Remove(choice.Root);
        await RefreshOptimizationInfoAsync();
        LoadAppsIfNeeded();
    }
}
