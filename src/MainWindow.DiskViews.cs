using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;

namespace PCClear;

public partial class MainWindow
{
    private void UpdateDriveOverview()
    {
        bool choose = simpleInterface && diskFolder == null && scan == null;
        DriveOverview.Visibility = VisibleWhen(choose);
        DiskDetails.Visibility = VisibleWhen(!choose);
    }

    private async void DriveCard_Click(object sender, RoutedEventArgs e)
    {
        if (busy || sender is not Button { DataContext: DriveCard card }) return;
        Drives.SelectedItem = card.Choice;
        await ScanAsync(card.Choice.Root);
    }

    private enum DiskView { Files, Largest, Map, Types }
    private DiskView CurrentDiskView => (DiskView)Math.Max(0, DiskMode.SelectedIndex);
    private DiskTypeRow? diskTypeFilter;
    private CancellationTokenSource? diskViewWork;
    private (DiskFolder Folder, DiskTypeRow[] Rows)? typeBreakdown;

    private void CancelDiskViewWork()
    {
        diskViewWork?.Cancel();
        diskViewWork = null;
        FilteredFilesMessage.Visibility = Visibility.Collapsed;
    }

    private void PrepareDiskViewsForScan()
    {
        CancelDiskViewWork();
        DiskTable.ItemsSource = null;
        MapTiles.ItemsSource = null;
        DiskTypeTable.ItemsSource = null;
        MapEmpty.Text = TypeMessage.Text = "Сканирование…";
        MapEmpty.Visibility = TypeMessage.Visibility = Visibility.Visible;
    }

    private void SetDiskViewVisibility()
    {
        var view = CurrentDiskView;
        DiskMapView.Visibility = view == DiskView.Map ? Visibility.Visible : Visibility.Collapsed;
        DiskTypeView.Visibility = view == DiskView.Types ? Visibility.Visible : Visibility.Collapsed;
        DiskTable.Visibility = view is DiskView.Files or DiskView.Largest ? Visibility.Visible : Visibility.Collapsed;
        DiskEmpty.Visibility = diskFolder is null && scan is null ? DiskTable.Visibility : Visibility.Collapsed;
        EnterFolder.Visibility = ShowFile.Visibility = DiskTable.Visibility;
        if (diskFolder is null && scan is null)
        {
            MapEmpty.Text = "Карта появится после сканирования.";
            TypeMessage.Text = "Статистика появится после сканирования.";
        }
        UpdateDiskViewActions();
    }

    private void RenderDiskView(DiskFolder folder)
    {
        switch (CurrentDiskView)
        {
            case DiskView.Map:
                DiskTable.ItemsSource = null;
                var tiles = DiskViews.Map(folder);
                MapTiles.ItemsSource = tiles;
                MapEmpty.Text = "В этой папке нет объектов с ненулевым размером.";
                MapEmpty.Visibility = tiles.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                break;
            case DiskView.Types:
                DiskTable.ItemsSource = null;
                if (typeBreakdown is { } cached && ReferenceEquals(cached.Folder, folder))
                {
                    ShowFileTypes(cached.Rows);
                    break;
                }
                DiskTypeTable.ItemsSource = null;
                TypeMessage.Text = "Подсчёт типов файлов…";
                TypeMessage.Visibility = Visibility.Visible;
                _ = LoadDiskViewAsync(token => DiskViews.Types(folder, token), rows =>
                {
                    typeBreakdown = (folder, rows);
                    ShowFileTypes(rows);
                });
                break;
            case DiskView.Largest when diskTypeFilter is { } filter:
                DiskTable.ItemsSource = null;
                FilteredFilesMessage.Visibility = Visibility.Visible;
                _ = LoadDiskViewAsync(token => folder.Rows(largest: true, filter.Extension, token), rows =>
                {
                    DiskTable.ItemsSource = rows;
                    FilteredFilesMessage.Visibility = Visibility.Collapsed;
                });
                break;
            default:
                DiskTable.ItemsSource = folder.Rows(CurrentDiskView == DiskView.Largest);
                break;
        }
    }

    private async Task LoadDiskViewAsync<T>(Func<CancellationToken, T> compute, Action<T> show)
    {
        using var source = new CancellationTokenSource();
        diskViewWork = source;
        try
        {
            T result = await Task.Run(() => compute(source.Token));
            if (diskViewWork == source) show(result);
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { }
        finally
        {
            if (diskViewWork == source)
            {
                diskViewWork = null;
                UpdateDiskViewActions();
            }
        }
    }

    private void ShowFileTypes(DiskTypeRow[] rows)
    {
        DiskTypeTable.ItemsSource = rows;
        TypeMessage.Text = "В этой папке нет файлов.";
        TypeMessage.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateDiskViewActions()
    {
        if (OpenTypeFiles is null || ClearTypeFilter is null) return;
        OpenTypeFiles.Visibility = CurrentDiskView == DiskView.Types ? Visibility.Visible : Visibility.Collapsed;
        ClearTypeFilter.Visibility = CurrentDiskView == DiskView.Largest && diskTypeFilter is not null
            ? Visibility.Visible : Visibility.Collapsed;
        OpenTypeFiles.IsEnabled = !busy && DiskTypeTable.SelectedItem is DiskTypeRow;
        ClearTypeFilter.IsEnabled = !busy;
        MapTiles.IsEnabled = !busy;
        ExportDiskCsv.IsEnabled = !busy && diskViewWork is null && diskFolder is not null && (CurrentDiskView switch
        {
            DiskView.Map => true,
            DiskView.Types => DiskTypeTable.Items.Count > 0,
            _ => DiskTable.Items.Count > 0
        });
    }

    private void MapTile_Click(object sender, RoutedEventArgs e)
    {
        if (busy || sender is not Button { DataContext: DiskMapItem tile }) return;
        if (tile.Row?.Folder is { } folder) OpenScannedFolder(folder);
        else if (tile.Row is { } file) OpenExplorer(file.Path);
        else DiskMode.SelectedIndex = (int)DiskView.Files;
    }

    private void TypeTable_Changed(object sender, SelectionChangedEventArgs e) => UpdateDiskViewActions();

    private void TypeTable_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(DiskTypeTable, e.OriginalSource as DependencyObject)
            is DataGridRow { Item: DiskTypeRow type })
            OpenFilesOfType(type);
    }

    private void OpenTypeFiles_Click(object sender, RoutedEventArgs e)
    {
        if (DiskTypeTable.SelectedItem is DiskTypeRow type) OpenFilesOfType(type);
    }

    private void OpenFilesOfType(DiskTypeRow type)
    {
        if (busy) return;
        diskTypeFilter = type;
        DiskMode.SelectedIndex = (int)DiskView.Largest;
    }

    private void ClearTypeFilter_Click(object sender, RoutedEventArgs e)
    {
        diskTypeFilter = null;
        RenderDisk();
    }

    private async void ExportDiskCsv_Click(object sender, RoutedEventArgs e)
    {
        if (busy || diskViewWork is not null || diskFolder is not { } folder) return;
        var view = CurrentDiskView;
        var dialog = new SaveFileDialog
        {
            FileName = "PC Clear — анализ диска.csv", DefaultExt = ".csv", Filter = "Таблица CSV (*.csv)|*.csv"
        };
        if (dialog.ShowDialog(this) != true) return;

        var types = view == DiskView.Types ? DiskTypeTable.Items.OfType<DiskTypeRow>().ToArray() : null;
        var entries = view is DiskView.Files or DiskView.Largest ? DiskTable.Items.OfType<DiskRow>().ToArray() : null;
        await RunJobAsync("Сохранение отчёта…", async () =>
        {
            await Task.Run(() =>
            {
                if (types is not null)
                {
                    DiskViews.Export(dialog.FileName, ["Расширение", "Файлов", "Размер (байт)", "Доля (%)"],
                        types.Select(type => new[] { type.Name, DiskViews.RawNumber(type.Files), DiskViews.RawNumber(type.Bytes),
                            type.Share.ToString("0.###", DiskTools.Russian) }));
                }
                else
                {
                    DiskViews.Export(dialog.FileName, ["Имя", "Тип", "Путь", "Размер (байт)", "Доля (%)"],
                        (entries ?? folder.Rows(largest: false)).Select(row => new[] { row.Name, row.IsFolder ? "Папка" : "Файл",
                            row.Path, DiskViews.RawNumber(row.Size), row.Share.ToString("0.###", DiskTools.Russian) }));
                }
            });
            return $"Сохранён отчёт {Path.GetFileName(dialog.FileName)}.";
        });
        LoadAppsIfNeeded();
    }
}

internal sealed record DriveCard(DriveChoice Choice, string Title, double Fraction, string Capacity)
{
    internal static DriveCard From(DriveChoice choice)
    {
        string title = DiskTools.Paths.Equals(choice.Root, DiskTools.SystemDrive)
            ? $"Системный диск ({choice.ShortLabel})" : choice.Label;
        try
        {
            var drive = new DriveInfo(choice.Root);
            long total = drive.TotalSize, free = drive.TotalFreeSpace;
            if (total > 0) return new(choice, title, Math.Clamp(1d - (double)free / total, 0, 1),
                $"Свободно {DiskTools.Bytes(free)} из {DiskTools.Bytes(total)}");
        }
        catch (Exception ex) when (DiskTools.FileError(ex)) { }
        return new(choice, title, 0, "Размер диска недоступен");
    }
}
