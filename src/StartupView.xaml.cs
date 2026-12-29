using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;

namespace PCClear;

public partial class StartupView : UserControl
{
    private bool busy;
    internal bool Changing { get; private set; }
    internal Func<string, Func<Task<string>>, Task>? RunChangeAsync { get; set; }
    public StartupView() => InitializeComponent();

    private async void Load_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    internal Task RefreshAsync() => busy ? Task.CompletedTask : ReloadAsync();

    private async Task ReloadAsync(StartupEntry? previous = null)
    {
        busy = true;
        Toggle.IsEnabled = Reload.IsEnabled = false;
        Info.Text = "Ищем программы, которые запускаются вместе с Windows…";
        try
        {
            var entries = await Task.Run(StartupTools.Read);
            Entries.ItemsSource = entries;
            if (previous is not null)
                Entries.SelectedItem = entries.FirstOrDefault(item => item.Source == previous.Source && item.Name == previous.Name);
            Info.Text = entries.Length == 0 ? "Записи автозагрузки не найдены." :
                "Выберите программу. Её можно отключить и позже вернуть. Прочерк в столбце «Задержка» означает, что Windows не измерила время запуска.";
        }
        catch (Exception ex) when (DiskTools.FileError(ex)) { Info.Text = ex.Message; }
        finally { busy = false; Reload.IsEnabled = true; UpdateSelection(); }
    }

    private void Entries_Changed(object sender, SelectionChangedEventArgs e) => UpdateSelection();

    private void UpdateSelection()
    {
        if (Toggle is null) return;
        if (Entries.SelectedItem is not StartupEntry entry)
        {
            Toggle.IsEnabled = false;
            Toggle.Content = "Отключить запуск";
            Entries.ToolTip = null;
            return;
        }
        Toggle.Content = entry.Stored ? "Вернуть в автозагрузку" : "Отключить запуск";
        Toggle.IsEnabled = !busy && entry.CanEdit && (entry.Stored || !entry.WindowsDisabled);
        if (!busy)
            Info.Text = entry.WindowsDisabled && !entry.Stored ? "Эту запись можно включить в параметрах Windows."
                : !entry.CanEdit ? "Для изменения этой записи нужны права администратора." : entry.Stored
                    ? $"«{entry.Name}» можно вернуть в автозагрузку. Программа откроется при следующем входе в Windows"
                    : $"«{entry.Name}» останется на компьютере. Если отключить автозапуск, её по-прежнему можно открыть вручную";
        Entries.ToolTip = entry.Source.Label;
    }

    private async void Change_Click(object sender, RoutedEventArgs e)
    {
        if (busy || !Toggle.IsEnabled || Entries.SelectedItem is not StartupEntry entry) return;
        if (RunChangeAsync is { } run)
            await run("Изменение автозагрузки…", () => ChangeAsync(entry));
        else await ChangeAsync(entry);
    }

    private async Task<string> ChangeAsync(StartupEntry entry)
    {
        Changing = true;
        busy = true;
        Toggle.IsEnabled = Reload.IsEnabled = false;
        try
        {
            await Task.Run(() => StartupTools.Toggle(entry));
            LocalRecords.Add(JournalKind.Startup, entry.Stored ? "Возврат в автозагрузку" : "Отключение автозагрузки",
                $"{entry.Name} · {entry.Source.Label}", undo: entry.Stored ? null : StartupUndo.For(entry));
            await ReloadAsync(entry);
            return entry.Stored ? "Программа включена в автозагрузку." : "Программа отключена от автозагрузки.";
        }
        catch (Exception ex) when (DiskTools.FileError(ex) || ex is ArgumentException)
        {
            Info.Text = ex.Message;
            Toggle.IsEnabled = true;
            return Info.Text;
        }
        finally { busy = Changing = false; Reload.IsEnabled = true; }
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        try { using var process = Process.Start(new ProcessStartInfo("ms-settings:startupapps") { UseShellExecute = true }); }
        catch (Win32Exception ex) { Info.Text = ex.Message; }
    }
}
