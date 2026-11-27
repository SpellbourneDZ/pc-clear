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
        Info.Text = "Загрузка автозагрузки…";
        try
        {
            var entries = await Task.Run(StartupTools.Read);
            Entries.ItemsSource = entries;
            if (previous is not null)
                Entries.SelectedItem = entries.FirstOrDefault(item => item.Source == previous.Source && item.Name == previous.Name);
            Info.Text = entries.Length == 0 ? "Записи автозагрузки не найдены." :
                "В столбце «Задержка» показаны измерения из журнала Windows, когда они доступны.";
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
            return;
        }
        Toggle.Content = entry.Stored ? "Включить" : "Отключить";
        Toggle.IsEnabled = !busy && entry.CanEdit && (entry.Stored || !entry.WindowsDisabled);
        if (!busy)
            Info.Text = entry.WindowsDisabled && !entry.Stored ? "Эту запись можно включить в параметрах Windows."
                : !entry.CanEdit ? "Для изменения этой записи нужны права администратора." : entry.Command;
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

internal sealed class StartupWindow : Window
{
    internal StartupWindow(Window owner)
    {
        var view = new StartupView();
        Owner = owner;
        Title = "Автозагрузка";
        Width = 900;
        Height = 525;
        MinWidth = 665;
        MinHeight = 390;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Content = view;
        Loaded += async (_, _) => await view.RefreshAsync();
        Closing += (_, e) => e.Cancel = view.Changing;
    }
}
