using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace PCClear;

public partial class JournalView : UserControl
{
    private bool busy;

    internal Func<string, Func<Task<string>>, Task>? RunChangeAsync { get; set; }
    public JournalView() => InitializeComponent();

    private async void Reload_Click(object sender, RoutedEventArgs e) => await RefreshAsync();
    internal Task RefreshAsync() => RunAsync("Чтение журнала…", ReloadAsync);

    private async Task ReloadAsync()
    {
        var entries = await Task.Run(LocalRecords.Journal);
        Entries.ItemsSource = entries;
        Info.Text = entries.Length == 0 ? "Здесь появятся новые действия PC Clear." : $"Последних действий — {entries.Length}.";
    }

    private void Entry_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (Details is null) return;
        Details.Text = (Entries.SelectedItem as JournalItem)?.Details ?? "";
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        if (Reload is null) return;
        var item = Entries.SelectedItem as JournalItem;
        Reload.IsEnabled = RestorePoint.IsEnabled = !busy;
        Undo.IsEnabled = !busy && item?.Undo is not null;
        Backups.IsEnabled = !busy && Directory.Exists(AppTools.BackupFolder);
    }

    private async void Undo_Click(object sender, RoutedEventArgs e)
    {
        if (!Undo.IsEnabled || Entries.SelectedItem is not JournalItem { Undo: { } undo }) return;
        if (!PromptWindow.Confirm(Window.GetWindow(this), "Вернуть в автозагрузку?",
            $"«{undo.Name}» снова сможет запускаться при входе в Windows.", "Вернуть")) return;
        await RunMutationAsync("Возврат записи…", async () =>
        {
            await Task.Run(() =>
            {
                var entry = StartupTools.Read().FirstOrDefault(undo.Matches)
                    ?? throw new IOException("Запись уже возвращена, изменилась или недоступна для записи.");
                StartupTools.Toggle(entry);
                LocalRecords.Add(JournalKind.Startup, "Возврат в автозагрузку", entry.Name);
            });
            await ReloadAsync();
            Info.Text = "Запись возвращена в автозагрузку.";
        });
    }

    private void Backups_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!Directory.Exists(AppTools.BackupFolder) || !DiskTools.PlainPath(AppTools.BackupFolder))
                throw new IOException("Папка копий реестра недоступна.");
            SystemTools.Explorer(AppTools.BackupFolder);
        }
        catch (Exception ex) when (DiskTools.FileError(ex) || ex is Win32Exception) { Info.Text = ex.Message; }
    }

    private async void Restore_Click(object sender, RoutedEventArgs e)
    {
        if (!RestorePoint.IsEnabled || !PromptWindow.Confirm(Window.GetWindow(this), "Создать точку восстановления?",
            "Windows запросит права администратора. Точка сохраняет системные настройки.", "Создать"))
            return;
        await RunMutationAsync("Создание точки восстановления…", async () =>
        {
            bool created = false;
            int exit = await DiskCheck.RunAsync(DiskTools.SystemDrive, DiskCheckMode.RestorePoint,
                new Progress<string>(line => { if (line == "PC_CLEAR_CREATED") created = true; }));
            string result = exit != 0 ? "Windows не смогла создать точку. Проверьте, включена ли защита системы."
                : created ? "Точка восстановления создана." : "Windows не добавила новую точку. Возможно, недавно уже была создана другая.";
            LocalRecords.Add(JournalKind.RestorePoint, "Точка восстановления", result);
            await ReloadAsync();
            Info.Text = result;
        });
    }

    private Task RunMutationAsync(string status, Func<Task> action) => RunChangeAsync is { } run
        ? run(status, async () => { await RunAsync(status, action); return Info.Text; })
        : RunAsync(status, action);

    private async Task RunAsync(string status, Func<Task> action)
    {
        if (busy) return;
        busy = true;
        Info.Text = status;
        UpdateButtons();
        try { await action(); }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { Info.Text = "Запрос Windows отменён."; }
        catch (Exception ex) when (DiskTools.FileError(ex) || ex is Win32Exception) { Info.Text = ex.Message; }
        finally { busy = false; UpdateButtons(); }
    }
}
