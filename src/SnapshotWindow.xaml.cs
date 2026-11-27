using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace PCClear;

public partial class SnapshotWindow : Window
{
    private sealed record Selection(SnapshotChoice? Saved)
    {
        public string Label => Saved?.Label ?? "Текущий анализ";
    }

    private readonly DiskFolder folder;
    private bool busy;

    internal SnapshotWindow(Window owner, DiskFolder folder)
    {
        this.folder = folder;
        InitializeComponent();
        Owner = owner;
        Location.Text = folder.Path;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e) => await ProcessAsync("Чтение снимков…", RefreshAsync);

    private async Task RefreshAsync()
    {
        var saved = (await Task.Run(() => LocalRecords.Snapshots(folder.Path))).Select(item => new Selection(item)).ToArray();
        Earlier.ItemsSource = saved;
        Later.ItemsSource = new[] { new Selection(null) }.Concat(saved).ToArray();
        Earlier.SelectedIndex = saved.Length > 0 ? 0 : -1;
        Later.SelectedIndex = 0;
        Info.Text = saved.Length == 0 ? "Сохраните снимок. После следующего анализа эту папку можно будет сравнить с ним."
            : $"Снимков для этой папки — {saved.Length}.";
    }

    private async void Save_Click(object sender, RoutedEventArgs e) => await ProcessAsync("Сохранение снимка…", async () =>
    {
        await Task.Run(() => LocalRecords.SaveSnapshot(LocalRecords.Capture(folder)));
        await RefreshAsync();
        Info.Text = "Снимок сохранён.";
    });

    private async void Compare_Click(object sender, RoutedEventArgs e)
    {
        if (Earlier.SelectedItem is not Selection { Saved: { } earlier } || Later.SelectedItem is not Selection later) return;
        await ProcessAsync("Сравнение снимков…", async () =>
        {
            var result = await Task.Run(() =>
            {
                var a = LocalRecords.ReadSnapshot(earlier);
                var b = later.Saved is { } selected ? LocalRecords.ReadSnapshot(selected) : LocalRecords.Capture(folder);
                return (LocalRecords.Compare(a, b), a.Folders[0].Skipped, b.Folders[0].Skipped, b.Folders[0].Bytes - a.Folders[0].Bytes);
            });
            Changes.ItemsSource = result.Item1;
            Info.Text = result.Item1.Length == 0 ? "Размеры папок и число файлов совпадают."
                : $"Разница по выбранному расположению — {LocalRecords.SignedBytes(result.Item4)}. Вложенных папок с изменениями — {DiskTools.Number(result.Item1.Count(row => row.Folder != "."))}.";
            if (result.Item2 > 0 || result.Item3 > 0)
                Info.Text += $" Пропущенные объекты в снимках — {DiskTools.Number(result.Item2)} и {DiskTools.Number(result.Item3)}.";
        });
    }

    private async Task ProcessAsync(string status, Func<Task> work)
    {
        if (busy) return;
        busy = true;
        Info.Text = status;
        UpdateButtons();
        try { await work(); }
        catch (Exception ex) when (DiskTools.FileError(ex) || ex is InvalidOperationException or ArgumentException)
        { Info.Text = $"Не удалось обработать снимок. {ex.Message}"; }
        finally { busy = false; UpdateButtons(); }
    }

    private void Choice_Changed(object sender, SelectionChangedEventArgs e) => UpdateButtons();

    private void UpdateButtons()
    {
        if (SaveCurrent is null) return;
        Earlier.IsEnabled = Later.IsEnabled = SaveCurrent.IsEnabled = !busy;
        Compare.IsEnabled = !busy && Earlier.SelectedItem is Selection { Saved: { } first } &&
            Later.SelectedItem is Selection last && last.Saved != first;
    }
}
