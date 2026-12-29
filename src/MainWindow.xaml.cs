using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace PCClear;

public partial class MainWindow : Window
{
    private bool busy;
    private bool loaded;
    private int page;
    private CancellationTokenSource? scan;
    private DiskFolder? diskFolder;
    private InstalledApp[]? installed;
    private InstalledApp? removedApp;
    private ShortcutIssue[] shortcuts = [];
    private string? pendingBootCheck;

    [GeneratedRegex(@"(?:Total|Всего)\s*:\s*(\d{1,3})\s*%", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OverallCheckProgress();

    private readonly bool rememberInterface;
    public MainWindow() : this(true) { }

    public MainWindow(bool rememberInterface)
    {
        this.rememberInterface = rememberInterface;
        InitializeComponent();
        SimpleHome.ToolSelected += SimpleToolSelected;
        CleanupPage.RefreshRequested += async () => await CheckAsync();
        CleanupPage.StopRequested += () => checking?.Cancel();
        CleanupPage.ApplyRequested += async () => await CleanReviewedAsync();
        CleanupPage.StartupRequested += () => Navigate(StartupSection);
        CleanupPage.DownloadsRequested += () => Navigate(DownloadsSection);
        CleanupPage.ProfileRequested += () => OpenProfileCheck_Click(OpenProfileCheck, new RoutedEventArgs());
        DiagnosisPage.StartupRequested += () => Navigate(StartupSection);
        DiagnosisPage.RunChangeAsync = RunJobAsync;
        StartupPage.RunChangeAsync = JournalPage.RunChangeAsync = RunJobAsync;
        DownloadsPage.RefreshRequested += async () => await SearchDownloadsAsync();
        DownloadsPage.RecycleRequested += async () => await RecycleDownloadsAsync();
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        if (loaded) return;
        simpleInterface = !rememberInterface || !LocalRecords.ReadAdvancedInterface();
        InterfaceModes.SelectedIndex = simpleInterface ? 0 : 1;
        loaded = true;
        ApplyInterface();
        RefreshDrive();
        LoadDrives();
        HomeNav.IsChecked = true;
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!busy) return;
        e.Cancel = true;
        if (DiagnosisPage.Measuring) DiagnosisPage.Stop();
        else if (checking is not null || scan is not null || fileSearch is not null) CancelScan_Click(sender!, new RoutedEventArgs());
        else ShowInfo("Дождитесь завершения текущей операции.");
    }

    private void RefreshDrive()
    {
        try
        {
            var drive = new DriveInfo(DiskTools.SystemDrive);
            long total = drive.TotalSize;
            long free = drive.TotalFreeSpace;
            if (total <= 0) return;
            double usage = Math.Clamp(1d - (double)free / total, 0, 1);
            DriveTitle.Text = $"Системный диск ({drive.Name[..2]})";
            DriveFree.Text = $"{DiskTools.Bytes(free)} свободно";
            DriveDetail.Text = $"Занято {DiskTools.Bytes(total - free)} из {DiskTools.Bytes(total)}";
            DrivePercent.Text = $"Занято {usage * 100:0}%";
            DriveMeter.SetUsage(usage);
            SimpleHome.SetDrive(DriveTitle.Text, DiskTools.Bytes(free), DiskTools.Bytes(total), usage);
        }
        catch (Exception ex) when (DiskTools.FileError(ex)) { }
    }

    private void LoadDrives()
    {
        string disk = (Drives.SelectedItem as DriveChoice)?.Root ?? DiskTools.SystemDrive;
        string repair = (RepairDrives.SelectedItem as DriveChoice)?.Root ?? DiskTools.SystemDrive;
        var choices = DiskTools.Drives();
        Drives.ItemsSource = choices;
        RepairDrives.ItemsSource = choices;
        DriveCards.ItemsSource = choices.Select(DriveCard.From).ToArray();
        DriveHint.Text = choices.Length == 0 ? "Не нашли доступных дисков. Выберите папку или подключите диск и откройте этот раздел снова" :
            "Вложенные папки можно открывать сразу после анализа. Повторная проверка не понадобится";
        Drives.SelectedItem = choices.FirstOrDefault(choice => DiskTools.Paths.Equals(choice.Root, disk)) ?? choices.FirstOrDefault();
        RepairDrives.SelectedItem = choices.FirstOrDefault(choice => DiskTools.Paths.Equals(choice.Root, repair)) ?? choices.FirstOrDefault();
    }

    private void Navigate_Click(object sender, RoutedEventArgs e) =>
        Navigate(int.Parse((string)((RadioButton)sender).Tag), InputManager.Current.MostRecentInputDevice is MouseDevice);

    private void Navigate(int destination, bool pointer = false)
    {
        if (!busy && page != destination) Status.Text = "Готово";
        if (page != destination)
            returnPage = (page, destination) switch
            {
                (1, CleanupSection or DownloadsSection) => 1,
                (CleanupSection, StartupSection or DownloadsSection) => CleanupSection,
                (3, DiagnosisSection) => 3,
                (DiagnosisSection, StartupSection) => DiagnosisSection,
                _ => 0
            };
        page = destination;
        ShowActivePage();
        RadioButton[] links = [HomeNav, DiskNav, AppsNav, RepairNav];
        int railSection = destination switch { MaintenancePage or StartupSection => 0, DownloadsSection => 1, JournalSection => -1, CleanupSection => 0, DiagnosisSection => 3, _ => destination };
        if (railSection >= 0)
        {
            links[railSection].IsChecked = true;
            MoveNavigationMarker(railSection, pointer);
        }
        else
        {
            foreach (var link in links) link.IsChecked = false;
        }
        NavigationMarker.Visibility = VisibleWhen(railSection >= 0);
        if (destination is 1 or 3) LoadDrives();
        if (destination == 0) RefreshDrive();
        if (destination == 2 && installed is null && !busy) _ = LoadAppsAsync();
        if (destination == StartupSection) _ = StartupPage.RefreshAsync();
        if (destination == DownloadsSection) _ = SearchDownloadsAsync();
        if (destination == JournalSection) _ = JournalPage.RefreshAsync();
        if (!simpleInterface && destination >= StartupSection) BackToTools.Focus();
    }

    private async Task RunJobAsync(string working, Func<Task<string>> work)
    {
        if (busy) return;
        busy = true;
        StatusMark.Text = "\uE895";
        Status.Text = working;
        BusyProgress.IsIndeterminate = scan is null;
        BusyProgress.Visibility = Visibility.Visible;
        SetControls();
        try { Status.Text = await work(); }
        catch (OperationCanceledException) { Status.Text = "Операция остановлена."; }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { Status.Text = "Запуск отменён в окне Windows."; }
        catch (Exception ex)
        {
            Status.Text = $"Операция прервана. {ex.Message}";
            ShowInfo(Status.Text);
        }
        finally
        {
            busy = false;
            StatusMark.Text = "\uE946";
            BusyProgress.Visibility = Visibility.Collapsed;
            SetControls();
        }
    }

    private void SetControls()
    {
        MaintenanceChoices.IsEnabled = RunMaintenance.IsEnabled = ReviewLinks.IsEnabled = !busy;
        PreviewCleanup.IsEnabled = PreviewUpdates.IsEnabled = OpenStartup.IsEnabled = !busy;
        SimpleHome.IsEnabled = SimplePreviewCleanup.IsEnabled = SimpleDiagnosticsOverview.IsEnabled = !busy;
        KnownCleanupButton.IsEnabled = JournalButton.IsEnabled = DiagnosticsButton.IsEnabled = !busy;
        DriveOverview.IsEnabled = Drives.IsEnabled = StartScan.IsEnabled = PickFolder.IsEnabled = !busy;
        CancelScan.IsEnabled = (fileSearch ?? scan) is { IsCancellationRequested: false };
        CancelScan.Visibility = fileSearch is not null || scan is not null ? Visibility.Visible : Visibility.Collapsed;
        AppsPage.IsEnabled = !busy;
        StartupPage.IsEnabled = JournalPage.IsEnabled = DownloadsPage.IsEnabled = !busy;
        RepairDiskActions.IsEnabled = RepairWindowsAction.IsEnabled = RepairLinkActions.IsEnabled = ScheduleDisk.IsEnabled = !busy;
        OpenProfileCheck.IsEnabled = !busy;
        CleanupPage.IsEnabled = !busy || checking != null;
        bool keepPage = busy && page is DiagnosisSection or CleanupSection;
        BackToTools.IsEnabled = AdvancedRail.IsEnabled = SimpleSearch.IsEnabled = !keepPage;
        InterfaceModes.IsEnabled = !busy;
        UpdateGlobalCancel();
        UpdateOptimizeButton();
        UpdateDiskButtons();
    }

    private void ShowInfo(string text) => PromptWindow.Inform(this, text);

    private void OpenProfileCheck_Click(object sender, RoutedEventArgs e)
    {
        if (!busy) new ProfileWindow(this).ShowDialog();
    }

    private bool Confirm(string title, string text, string action = "Продолжить") => PromptWindow.Confirm(this, title, text, action);

    private async void RunMaintenance_Click(object sender, RoutedEventArgs e)
    {
        bool clean = CleanTemp.IsChecked == true;
        bool thumbnails = CleanThumbnails.IsChecked == true;
        bool recycle = CleanRecycle.IsChecked == true;
        bool updates = CleanUpdates.IsChecked == true;
        var caches = SelectedCaches();
        bool delivery = CleanDeliveryCache.IsChecked == true;
        bool links = CheckLinks.IsChecked == true;
        bool disk = CheckDisk.IsChecked == true;
        if (!clean && !thumbnails && !recycle && !updates && caches.Length == 0 && !delivery && !links && !disk)
        {
            ShowInfo("Выберите хотя бы одну задачу обслуживания.");
            return;
        }
        if (clean || thumbnails || recycle || updates || caches.Length > 0 || delivery)
        {
            var tasks = new List<string>();
            if (clean) tasks.Add("Временные файлы Windows, кэш графики и отчёты о сбоях старше двух дней");
            if (thumbnails) tasks.Add("Миниатюры изображений и видео");
            if (caches.Contains(CacheCategory.Browser)) tasks.Add("Копии страниц и картинок из браузеров");
            if (caches.Contains(CacheCategory.Application)) tasks.Add("Временные данные приложений");
            if (caches.Contains(CacheCategory.Shader)) tasks.Add("Кэш игр и видеокарты. Игры могут дольше запускаться");
            if (updates) tasks.Add("Старые версии компонентов Windows");
            if (delivery) tasks.Add("Временные файлы доставки обновлений");
            if (recycle) tasks.Add("Всё содержимое корзины системного диска");
            string message = "Безвозвратно удалятся следующие данные\n\n• " + string.Join("\n• ", tasks);
            if (links || disk) message += "\n\nДля остальных задач запустится только проверка.";
            if (!Confirm("Запустить очистку?", message, recycle ? "Очистить вместе с корзиной" : "Очистить")) return;
        }
        await RunJobAsync("Выполняется обслуживание…", async () =>
        {
            var results = new List<string>();
            string Result()
            {
                MaintenanceResult.Text = string.Join(Environment.NewLine, results);
                return string.Join("  ·  ", results);
            }

            MaintenanceResult.Text = "Выполняется обслуживание…";
            if (clean || thumbnails || recycle || updates || caches.Length > 0 || delivery)
            {
                results.AddRange(await RunCleanupAsync(clean, thumbnails, recycle, updates, caches, delivery));
                Result();
            }
            if (links)
            {
                SetShortcuts(await Task.Run(SystemTools.FindShortcuts));
                results.Add(ShortcutStatus.Text);
                Result();
            }
            if (disk)
            {
                if (page is 0 or MaintenancePage) Navigate(3);
                results.Add(await ReportDiskOperationAsync(DiskTools.SystemDrive, DiskCheckMode.Scan));
            }
            return Result();
        });
        if (MaintenanceResult.Text == "Выполняется обслуживание…") MaintenanceResult.Text = Status.Text;
        LoadAppsIfNeeded();
    }

    private async void OpenSystemDisk_Click(object sender, RoutedEventArgs e)
    {
        Navigate(1);
        if (!busy) await ScanAsync(DiskTools.SystemDrive);
    }

    private async void ScanDisk_Click(object sender, RoutedEventArgs e)
    {
        if (Drives.SelectedItem is DriveChoice drive) await ScanAsync(drive.Root);
        else ShowInfo("Выберите доступный диск или папку.");
    }

    private async void ScanFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Папка для анализа" };
        if (dialog.ShowDialog(this) == true) await ScanAsync(dialog.FolderName);
    }

    private async Task ScanAsync(string path)
    {
        if (busy) return;
        using var tokenSource = new CancellationTokenSource();
        scan = tokenSource;
        UpdateDriveOverview();
        var progress = new Progress<DiskScanProgress>(current =>
        {
            if (scan != tokenSource || tokenSource.IsCancellationRequested) return;
            SetAnalysisProgress(current.Percent);
            DiskSummary.Text = $"Сканирование… Просмотрено файлов — {DiskTools.Number(current.Files)}.";
            Status.Text = $"Сканирование диска… {current.Percent}%";
        });
        DiskPath.Text = path;
        DiskSummary.Text = "Сканирование…";
        AnalysisProgress.Visibility = Visibility.Visible;
        SetAnalysisProgress(0);
        PrepareDiskViewsForScan();
        bool completed = false;
        await RunJobAsync("Сканирование диска…", async () =>
        {
            var result = await Task.Run(() => DiskAnalysis.Scan(path, progress, tokenSource.Token));
            tokenSource.Token.ThrowIfCancellationRequested();
            diskFolder = result;
            diskTypeFilter = null;
            typeBreakdown = null;
            completed = true;
            SetAnalysisProgress(100);
            return $"Сканирование завершено. Просмотрено файлов — {DiskTools.Number(result.FileCount)}.";
        });
        scan = null;
        UpdateDriveOverview();
        CancelScan.IsEnabled = false;
        CancelScan.Visibility = Visibility.Collapsed;
        if (!completed) AnalysisProgress.Visibility = Visibility.Collapsed;
        if (tokenSource.IsCancellationRequested) Status.Text = "Анализ отменён.";
        if (diskFolder is null)
        {
            DiskPath.Text = path;
            DiskSummary.Text = Status.Text;
        }
        RenderDisk();
        if (!completed && diskFolder is not null)
            DiskSummary.Text = $"{Status.Text} Ниже предыдущие результаты.";
        LoadAppsIfNeeded();
    }

    private void SetAnalysisProgress(int percent)
    {
        AnalysisBar.Value = BusyProgress.Value = percent;
        AnalysisPercent.Text = $"{percent}%";
    }

    private void CancelScan_Click(object sender, RoutedEventArgs e)
    {
        if (checking is not null)
        {
            checking.Cancel();
            UpdateGlobalCancel();
            return;
        }
        if (fileSearch is not null)
        {
            fileSearch.Cancel();
            CancelScan.IsEnabled = false;
            UpdateGlobalCancel();
            Status.Text = "Отмена поиска…";
            return;
        }
        if (scan is null) return;
        scan.Cancel();
        CancelScan.IsEnabled = false;
        UpdateGlobalCancel();
        DiskSummary.Text = "Отмена анализа…";
    }

    private void DiskMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (DiskMapView is null || DiskTypeView is null) return;
        if (CurrentDiskView != DiskView.Largest) diskTypeFilter = null;
        if (scan is null) RenderDisk();
        else SetDiskViewVisibility();
    }

    private void RenderDisk()
    {
        CancelDiskViewWork();
        SetDiskViewVisibility();
        if (diskFolder is not { } data) return;
        string skipped = data.Skipped > 0 ? $"  ·  Пропущено объектов и ссылок — {DiskTools.Number(data.Skipped)}" : "";
        string limit = CurrentDiskView == DiskView.Largest && (diskTypeFilter?.Files ?? data.FileCount) > DiskFolder.LargestLimit
            ? $"  ·  Показаны {DiskFolder.LargestLimit} крупнейших файлов" : "";
        DiskPath.Text = data.Path;
        string metrics = diskTypeFilter is { } type ? $"{type.Name}  ·  {type.SizeLabel}  ·  Файлов — {type.FileCountLabel}"
            : $"{DiskTools.Bytes(data.Bytes)}  ·  Файлов — {DiskTools.Number(data.FileCount)}{skipped}";
        DiskSummary.Text = metrics + limit;
        RenderDiskView(data);
        UpdateDiskButtons();
    }

    private void DiskTable_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateDiskButtons();

    private void UpdateDiskButtons()
    {
        if (EnterFolder is null) return;
        bool selected = DiskTable.SelectedItem is DiskRow;
        EnterFolder.IsEnabled = !busy && DiskTable.SelectedItem is DiskRow { IsFolder: true };
        ShowFile.IsEnabled = !busy && selected;
        ParentFolder.IsEnabled = !busy && diskFolder?.Parent is not null;
        FindDuplicates.IsEnabled = !busy && diskFolder is { FileCount: > 1 };
        FindDownloads.IsEnabled = !busy;
        if (SnapshotButton is not null) SnapshotButton.IsEnabled = !busy && diskFolder is not null;
        if (DiskCleanupButton is not null) DiskCleanupButton.IsEnabled = !busy;
        UpdateDiskViewActions();
    }

    private void ParentFolder_Click(object sender, RoutedEventArgs e)
    {
        if (diskFolder?.Parent is { } parent) OpenScannedFolder(parent);
    }

    private void EnterFolder_Click(object sender, RoutedEventArgs e)
    {
        if (DiskTable.SelectedItem is DiskRow { Folder: { } folder }) OpenScannedFolder(folder);
    }

    private void DiskTable_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(DiskTable, e.OriginalSource as DependencyObject) is DataGridRow { Item: DiskRow row })
        {
            if (row.Folder is { } folder) OpenScannedFolder(folder);
            else OpenExplorer(row.Path);
        }
    }

    private void OpenScannedFolder(DiskFolder folder)
    {
        if (busy) return;
        diskFolder = folder;
        diskTypeFilter = null;
        RenderDisk();
    }

    private void ShowFile_Click(object sender, RoutedEventArgs e)
    {
        if (DiskTable.SelectedItem is DiskRow row) OpenExplorer(row.Path);
    }

    private void OpenExplorer(string path)
    {
        try { SystemTools.Explorer(path); }
        catch (Exception ex) when (DiskTools.FileError(ex) || ex is Win32Exception) { ShowInfo(ex.Message); }
    }

    private void LoadAppsIfNeeded()
    {
        if (page == 2 && installed is null && !busy) _ = LoadAppsAsync();
    }

    private async Task LoadAppsAsync() =>
        await RunJobAsync("Чтение списка приложений…", async () =>
        {
            installed = await Task.Run(AppTools.Installed);
            RenderApps();
            return $"Приложений в списке — {DiskTools.Number(installed.Length)}.";
        });

    private async void RefreshApps_Click(object sender, RoutedEventArgs e) => await LoadAppsAsync();

    private void AppSearch_Changed(object sender, TextChangedEventArgs e) => RenderApps();
    private void SteamFilter_Changed(object sender, RoutedEventArgs e)
    {
        RenderApps();
        if (installed is not null && !busy) Status.Text = AppCount.Text;
    }

    private void RenderApps()
    {
        if (installed is null) return;
        string query = AppSearch.Text.Trim();
        bool idleOnly = SteamIdleFilter.IsChecked == true;
        SteamPlayedColumn.Visibility = idleOnly ? Visibility.Visible : Visibility.Collapsed;
        AppVersionColumn.Visibility = idleOnly ? Visibility.Collapsed : Visibility.Visible;
        var cutoff = DateTimeOffset.UtcNow.AddDays(-60);
        var matching = installed.Where(app => app.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
            app.Publisher.Contains(query, StringComparison.CurrentCultureIgnoreCase));
        var filtered = (idleOnly ? matching.Where(app => app.LastPlayed is DateTimeOffset played && played <= cutoff)
            .OrderByDescending(app => app.Size) : matching).ToArray();
        AppTable.ItemsSource = filtered;
        AppsEmpty.Visibility = filtered.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        AppsEmpty.Text = idleOnly ? "Попробуйте поиск без фильтра Steam." : "Измените запрос, чтобы найти приложение.";
        AppCount.Text = idleOnly
            ? filtered.Length == 0 ? "Игры с такой датой запуска не найдены." : $"Найдено игр — {DiskTools.Number(filtered.Length)}"
            : filtered.Length == 0 ? "Приложения не найдены. Проверьте название или издателя."
            : $"Показано приложений — {DiskTools.Number(filtered.Length)} из {DiskTools.Number(installed.Length)}";
    }

    private void AppTable_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Uninstall is not null)
            Uninstall.IsEnabled = AppTable.SelectedItem is InstalledApp { Command.Length: > 0 };
    }

    private async void Uninstall_Click(object sender, RoutedEventArgs e)
    {
        if (AppTable.SelectedItem is not InstalledApp app) return;
        var start = AppTools.UninstallCommand(app);
        if (start is null)
        {
            ShowInfo("Команда удаления недоступна. Попробуйте удалить приложение в параметрах Windows.");
            return;
        }
        if (!Confirm("Удалить приложение?", $"Откроется программа удаления «{app.Name}». После её завершения PC Clear предложит проверить оставшиеся папки и ключи реестра."))
            return;
        if (removedApp is not null && !DiskTools.Paths.Equals(removedApp.Name, app.Name)
            && !Confirm("Начать новое удаление?", $"Можно сначала проверить остатки приложения «{removedApp.Name}». Начать удаление «{app.Name}»?"))
            return;

        bool inspect = false;
        await RunJobAsync($"Удаление «{app.Name}»…", async () =>
        {
            if (!AppTools.RegistrationMatches(app)) return "Запись приложения изменилась. Обновите список.";
            int exit = await SystemTools.RunProcess(start);
            if (exit is 3010 or 1641)
            {
                installed = await Task.Run(AppTools.Installed);
                RenderApps();
                return "Для завершения удаления перезагрузите Windows.";
            }
            if (exit == 0)
            {
                for (int i = 0; i < 10 && AppTools.StillInstalled(app); i++) await Task.Delay(500);
            }
            installed = await Task.Run(AppTools.Installed);
            RenderApps();
            if (exit != 0) return $"Программа удаления завершилась с кодом {exit}.";
            if (AppTools.StillInstalled(app)) return "Приложение ещё в списке. Завершите удаление в окне деинсталлятора или параметрах Windows.";
            removedApp = app;
            ReviewLeftovers.Visibility = Visibility.Visible;
            inspect = true;
            return $"Приложение «{app.Name}» удалено.";
        });
        if (inspect && page == 2) await ReviewLeftoversAsync();
    }

    private async void ReviewLeftovers_Click(object sender, RoutedEventArgs e) => await ReviewLeftoversAsync();

    private async Task ReviewLeftoversAsync()
    {
        if (removedApp is not { } app || busy) return;
        Leftover[]? found = null;
        await RunJobAsync("Поиск остатков приложения…", async () =>
        {
            found = await Task.Run(() => AppTools.FindLeftovers(app));
            return found.Length == 0 ? $"Остатки «{app.Name}» не найдены." : $"Найдено объектов — {DiskTools.Number(found.Length)}.";
        });
        if (found is null) return;
        if (found.Length == 0)
        {
            ClearReview();
            if (page == 2) ShowInfo(Status.Text);
            return;
        }
        if (page != 2) return;

        var dialog = new ReviewWindow(this, $"Остатки «{app.Name}»",
            "В папках могут остаться настройки и данные. Папки переместятся в корзину. Перед удалением ключей реестра PC Clear сохранит копии .reg.",
            "Убрать выбранное", found.Select(item => new ReviewItem(item.Label, item.Kind, item)).ToArray());
        if (dialog.ShowDialog() != true) return;
        await RunJobAsync("Удаление выбранных остатков…", async () =>
        {
            var result = await Task.Run(() => AppTools.RemoveLeftovers(app, dialog.Selected<Leftover>().ToArray()));
            if (result.Deleted == found.Length) ClearReview();
            var message = $"Удалено — {result.Deleted}. Пропущено — {result.Skipped}.";
            LocalRecords.Add(result.Backups > 0 ? JournalKind.RegistryBackup : JournalKind.Cleanup,
                $"Очистка остатков {app.Name}", $"{message} Копий реестра — {result.Backups}.");
            if (result.Backups > 0 && Confirm("Очистка завершена", $"{message}\n\nКопий реестра сохранено — {result.Backups}. Открыть папку с копиями?"))
                OpenExplorer(AppTools.BackupFolder);
            return message;
        });
        LoadAppsIfNeeded();
    }

    private void ClearReview()
    {
        removedApp = null;
        ReviewLeftovers.Visibility = Visibility.Collapsed;
    }

    private void WindowsApps_Click(object sender, RoutedEventArgs e)
    {
        try { using var process = Process.Start(new ProcessStartInfo("ms-settings:appsfeatures") { UseShellExecute = true }); }
        catch (Win32Exception ex) { ShowInfo($"Не удалось открыть параметры Windows. {ex.Message}"); }
    }

    private async void CheckDisk_Click(object sender, RoutedEventArgs e) => await DiagnoseDiskAsync(false);
    private async void RepairDisk_Click(object sender, RoutedEventArgs e) => await DiagnoseDiskAsync(true);

    private async Task DiagnoseDiskAsync(bool repair)
    {
        if (RepairDrives.SelectedItem is not DriveChoice choice) { ShowInfo("Выберите доступный диск."); return; }
        if (repair && !Confirm("Исправить ошибки диска?",
            $"Windows попробует исправить найденные ошибки на диске {choice.ShortLabel}. Сохраните открытые документы. Для занятого диска может потребоваться проверка при перезагрузке."))
            return;
        await RunJobAsync("Запуск проверки диска…", () =>
            ReportDiskOperationAsync(choice.Root, repair ? DiskCheckMode.Repair : DiskCheckMode.Scan));
        LoadAppsIfNeeded();
    }

    private async void ScheduleDisk_Click(object sender, RoutedEventArgs e)
    {
        if (pendingBootCheck is not { } root || !Confirm("Запланировать проверку диска?",
            $"Windows проверит диск {root[..2]} при следующем запуске. Перезагрузить компьютер можно позже.")) return;
        await RunJobAsync("Назначение проверки диска…", () => ReportDiskOperationAsync(root, DiskCheckMode.Schedule));
        LoadAppsIfNeeded();
    }

    private void DiskReportLink_Click(object sender, RoutedEventArgs e)
    {
        Navigate(3);
        RepairTools.IsExpanded = true;
        Dispatcher.InvokeAsync(() => DiskReportPanel.BringIntoView(), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private async Task<string> ReportDiskOperationAsync(string root, DiskCheckMode mode)
    {
        string drive = root[..2];
        string working = mode switch
        {
            DiskCheckMode.Repair => $"Исправление ошибок диска {drive}…",
            DiskCheckMode.Schedule => $"Назначение проверки диска {drive} при перезагрузке…",
            DiskCheckMode.Optimize => $"Оптимизация диска {drive}…",
            _ => $"Проверка диска {drive}…"
        };
        if (mode != DiskCheckMode.Schedule) pendingBootCheck = null;

        DiskReportLink.Visibility = DiskReportPanel.Visibility = DiskCheckProgress.Visibility = Visibility.Visible;
        if (page == 3)
        {
            RepairTools.IsExpanded = true;
            _ = Dispatcher.InvokeAsync(() => DiskReportPanel.BringIntoView(), System.Windows.Threading.DispatcherPriority.Loaded);
        }
        ScheduleDisk.Visibility = Visibility.Collapsed;
        DiskCheckProgress.Value = 0;
        DiskCheckProgress.IsIndeterminate = true;
        DiskCheckStatus.Text = Status.Text = working;
        DiskCheckLog.Clear();
        var lines = new Queue<string>();
        bool running = true;

        var progress = new Progress<string>(line =>
        {
            if (!running) return;
            line = line.TrimEnd();
            if (line.Length == 0) return;
            var match = OverallCheckProgress().Match(line);
            if (match.Success && int.TryParse(match.Groups[1].Value, out int percent) && percent is >= 0 and <= 100)
            {
                DiskCheckProgress.IsIndeterminate = false;
                DiskCheckProgress.Value = percent;
                DiskCheckStatus.Text = Status.Text = $"{working} {percent}%";
                return;
            }
            lines.Enqueue(line);
            if (lines.Count > 400) lines.Dequeue();
            DiskCheckLog.Text = string.Join(Environment.NewLine, lines);
            DiskCheckLog.ScrollToEnd();
        });

        string result;
        try
        {
            int exit = await DiskCheck.RunAsync(root, mode, progress);
            if (mode == DiskCheckMode.Optimize)
            {
                result = exit == 0 ? $"Оптимизация диска {drive} завершена."
                    : $"Не удалось завершить оптимизацию диска {drive}. Код Windows — {exit}.";
            }
            else if (mode == DiskCheckMode.Schedule)
            {
                if (exit == 0) pendingBootCheck = null;
                result = exit == 0 ? $"Проверка диска {drive} запланирована при следующем запуске Windows."
                    : $"Не удалось запланировать проверку диска {drive}. Код Windows — {exit}.";
            }
            else
            {
                if (mode == DiskCheckMode.Repair && exit is 2 or 3 && DiskCheck.CanSchedule(new DriveInfo(root)))
                    pendingBootCheck = root;
                result = exit switch
                {
                    0 => $"Диск {drive} — ошибок не найдено.",
                    1 => $"Диск {drive} — ошибки найдены и исправлены.",
                    DiskCheck.WorkerError => $"Не удалось запустить проверку диска {drive}.",
                    _ => $"Проверка диска {drive} завершилась с кодом {exit}. Подробности в отчёте."
                };
            }
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { result = $"Операция с диском {drive} отменена в окне Windows."; }
        catch (Exception ex) when (DiskTools.FileError(ex) || ex is Win32Exception or ArgumentException)
        {
            result = $"Не удалось запустить операцию с диском {drive}. {ex.Message}";
        }
        finally
        {
            running = false;
            DiskCheckProgress.Visibility = Visibility.Collapsed;
            ScheduleDisk.Visibility = pendingBootCheck is null ? Visibility.Collapsed : Visibility.Visible;
        }
        if (mode is DiskCheckMode.Repair or DiskCheckMode.Schedule or DiskCheckMode.Optimize)
            LocalRecords.Add(JournalKind.Diagnosis, working.TrimEnd('…'), result);
        return DiskCheckStatus.Text = result;
    }

    private async void RepairWindows_Click(object sender, RoutedEventArgs e)
    {
        if (busy || !Confirm("Восстановить системные файлы?",
            "Windows запросит разрешение, проверит компоненты и попробует заменить повреждённые файлы. Может понадобиться интернет. Сохраните работу и не выключайте компьютер до завершения.", "Начать восстановление"))
            return;

        const string starting = "Ждём разрешения Windows…";
        RepairResult.Text = starting;
        RepairProgress.Visibility = Visibility.Visible;
        RepairProgress.IsIndeterminate = true;
        RepairResult.BringIntoView();
        bool running = true;
        var details = new List<string>();
        var report = new Progress<string>(line =>
        {
            if (!running) return;
            var parts = line.Split(' ');
            if (parts[0] is not ("components" or "files")) return;
            if (parts.Length == 3 && parts[1] == "exit")
            {
                details.Add((parts[0] == "files" ? "SFC" : "DISM") + " · " + parts[2]);
                return;
            }
            string message = parts[0] == "components" ? "1 из 2 · Восстанавливаем компоненты Windows" : "2 из 2 · Проверяем системные файлы";
            RepairProgress.IsIndeterminate = true;
            if (parts.Length == 2 && int.TryParse(parts[1], out int percent) && percent is >= 0 and <= 100)
            {
                RepairProgress.Value = percent;
                RepairProgress.IsIndeterminate = false;
                message += $" · {percent}%";
            }
            RepairResult.Text = Status.Text = message;
        });
        try
        {
            await RunJobAsync(starting, async () =>
            {
                int code = await DiskCheck.RunAsync(DiskTools.SystemDrive, DiskCheckMode.RestoreWindows, report);
                var result = WindowsRepair.Summary(code);
                LocalRecords.Add(JournalKind.Diagnosis, "Восстановление Windows", string.Join("\n", new[] { result }.Concat(details)));
                return result;
            });
        }
        finally
        {
            running = false;
            RepairProgress.Visibility = Visibility.Collapsed;
            RepairResult.Text = Status.Text;
        }
        LoadAppsIfNeeded();
    }

    private void ShortcutIssue_Click(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        RepairTools.IsExpanded = true;
        Dispatcher.InvokeAsync(() => RepairLinkActions.BringIntoView(), System.Windows.Threading.DispatcherPriority.Loaded);
        ScanLinks_Click(sender, e);
    }

    private async void ScanLinks_Click(object sender, RoutedEventArgs e)
    {
        await RunJobAsync("Проверка ярлыков рабочего стола и меню «Пуск»…", async () =>
        {
            SetShortcuts(await Task.Run(SystemTools.FindShortcuts));
            return ShortcutStatus.Text;
        });
        LoadAppsIfNeeded();
    }

    private void SetShortcuts(ShortcutIssue[] items)
    {
        shortcuts = items;
        ShortcutStatus.Text = items.Length == 0 ? "Нерабочие ярлыки не найдены." : $"Нерабочих ярлыков найдено — {DiskTools.Number(items.Length)}.";
        OpenShortcuts.IsEnabled = items.Length != 0;
        ReviewLinks.Visibility = items.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void ReviewLinks_Click(object sender, RoutedEventArgs e) => await ReviewShortcutsAsync();
    private async void OpenShortcuts_Click(object sender, RoutedEventArgs e) => await ReviewShortcutsAsync();

    private async Task ReviewShortcutsAsync()
    {
        if (busy || shortcuts.Length == 0) return;
        var dialog = new ReviewWindow(this, "Нерабочие ярлыки",
            "Указанные цели не найдены на локальных дисках. Выберите ярлыки, которые хотите переместить в корзину.",
            "Переместить в корзину",
            shortcuts.Select(item => new ReviewItem(item.Link, $"Цель — {item.Target}", item)).ToArray());
        if (dialog.ShowDialog() != true) return;

        var selected = dialog.Selected<ShortcutIssue>().ToArray();
        await RunJobAsync("Перемещение ярлыков в корзину…", async () =>
        {
            int count = await Task.Run(() => SystemTools.RecycleShortcuts(selected));
            SetShortcuts(await Task.Run(SystemTools.FindShortcuts));
            return $"Перемещено в корзину — {count}. Пропущено — {selected.Length - count}.";
        });
        LoadAppsIfNeeded();
    }
}
