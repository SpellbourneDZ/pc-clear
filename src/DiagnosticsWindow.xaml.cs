using System.ComponentModel;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Windows;
using System.Windows.Controls;

namespace PCClear;

internal enum DiagnosticPane { Symptoms, Load, Storage, Network }

public partial class DiagnosticsWindow : Window
{
    private bool busy;
    private string? checkedReport;
    private CancellationTokenSource? measurement;

    internal DiagnosticsWindow(Window owner)
    {
        InitializeComponent();
        Owner = owner;
    }

    internal void ShowOnly(DiagnosticPane pane)
    {
        for (int i = 0; i < Panes.Items.Count; i++)
            if (i != (int)pane && Panes.Items[i] is TabItem other)
            {
                other.IsEnabled = false;
                other.Visibility = Visibility.Collapsed;
            }
        Panes.SelectedIndex = (int)pane;
        Panes.Tag = "SinglePane";
        Title = Heading.Text = pane switch
        {
            DiagnosticPane.Load => "Что тормозит компьютер",
            DiagnosticPane.Storage => "Состояние дисков",
            DiagnosticPane.Network => "Подключение к интернету",
            _ => "Ошибки Windows"
        };
    }

    private DiagnosticSymptom SelectedSymptom => (DiagnosticSymptom)Math.Max(Symptom.SelectedIndex, 0);

    private void Symptom_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (CopySymptom is null) return;
        checkedReport = null;
        SymptomResult.Clear();
        UpdateButtons();
    }

    private async void Symptom_Click(object sender, RoutedEventArgs e) =>
        await RunAsync("Сбор событий Windows…", CheckSelectedAsync);

    private async Task CheckSelectedAsync()
    {
        var selected = SelectedSymptom;
        checkedReport = await Task.Run(() => WindowsDiagnostics.Read(selected));
        SymptomResult.Text = checkedReport;
        SymptomAction.Content = selected switch
        {
            DiagnosticSymptom.Explorer => "Проверка профиля", DiagnosticSymptom.Startup => "Автозагрузка", _ => "Обновления Windows"
        };
        Status.Text = "Отчёт готов.";
    }

    private async void SymptomAction_Click(object sender, RoutedEventArgs e)
    {
        await RunAsync("Проверка изменений…", async () =>
        {
            if (SelectedSymptom == DiagnosticSymptom.Explorer) new ProfileWindow(this).ShowDialog();
            else if (SelectedSymptom == DiagnosticSymptom.Startup) new StartupWindow(this).ShowDialog();
            else
            {
                using var process = Process.Start(new ProcessStartInfo("ms-settings:windowsupdate") { UseShellExecute = true });
                Status.Text = "После действия в параметрах нажмите «Проверить».";
                return;
            }
            await CheckSelectedAsync();
        });
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (checkedReport is null) return;
        try { Clipboard.SetText(WindowsDiagnostics.Redact(checkedReport)); Status.Text = "Отчёт с очищенными путями скопирован."; }
        catch (System.Runtime.InteropServices.ExternalException) { Status.Text = "Буфер обмена занят. Попробуйте ещё раз."; }
    }

    private async void Measure_Click(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        using var source = new CancellationTokenSource();
        measurement = source;
        LoadProgress.Value = 0;
        LoadProgress.Visibility = Visibility.Visible;
        var progress = new Progress<int>(seconds =>
        {
            if (measurement != source || source.IsCancellationRequested) return;
            LoadProgress.Value = seconds;
            LoadSummary.Text = $"Замер нагрузки · {seconds} из 60 секунд";
        });
        try
        {
            await RunAsync("Измерение нагрузки…", async () =>
            {
                var measured = await Task.Run(() => PerformanceProbe.MeasureAsync(60, progress, source.Token));
                LoadSummary.Text = measured.Summary;
                Processes.ItemsSource = measured.Processes;
                Status.Text = "Замер завершён.";
            });
        }
        finally
        {
            if (source.IsCancellationRequested) LoadSummary.Text = "Замер отменён.";
            LoadProgress.Visibility = Visibility.Collapsed;
            measurement = null;
            UpdateButtons();
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        measurement?.Cancel();
        StopMeasure.IsEnabled = false;
    }

    private async void Storage_Click(object sender, RoutedEventArgs e) => await ReadStorageAsync(false);
    private async void StorageAdmin_Click(object sender, RoutedEventArgs e) => await ReadStorageAsync(true);

    private async Task ReadStorageAsync(bool elevated) => await RunAsync("Чтение состояния накопителей…", async () =>
    {
        var disks = await WindowsDiagnostics.StorageAsync(elevated);
        Disks.ItemsSource = disks;
        Status.Text = disks.Length == 0 ? "Накопители не найдены." : $"Накопителей — {disks.Length}.";
    });

    private async void Network_Click(object sender, RoutedEventArgs e) =>
        await RunAsync("Проверка сети…", CheckNetworkAsync);

    private async Task CheckNetworkAsync()
    {
        NetworkResult.Text = await Task.Run(() => WindowsDiagnostics.NetworkAsync(CancellationToken.None));
        Status.Text = "Проверка сети завершена.";
    }

    private async void FlushDns_Click(object sender, RoutedEventArgs e)
    {
        if (!PromptWindow.Confirm(this, "Очистить кэш DNS?",
            "Windows сбросит временные записи, которые связывают имена сайтов с их адресами, и запросит права администратора.",
            "Очистить")) return;
        await RunAsync("Очистка кэша DNS…", async () =>
        {
            int exit = await DiskCheck.RunAsync(DiskTools.SystemDrive, DiskCheckMode.FlushDns, new Progress<string>());
            LocalRecords.Add(JournalKind.Diagnosis, "Очистка кэша DNS", $"Код завершения Windows — {exit}.");
            if (exit == 0) await CheckNetworkAsync();
            else Status.Text = $"Очистка DNS завершилась с кодом {exit}.";
        });
    }

    private async Task RunAsync(string text, Func<Task> work)
    {
        if (busy) return;
        busy = true;
        Status.Text = text;
        UpdateButtons();
        try { await work(); }
        catch (OperationCanceledException) { Status.Text = "Операция отменена."; }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { Status.Text = "Запрос Windows отменён."; }
        catch (Exception ex) when (DiskTools.FileError(ex) || ex is Win32Exception or NetworkInformationException)
        { Status.Text = $"Не удалось завершить операцию. {ex.Message}"; }
        finally { busy = false; UpdateButtons(); }
    }

    private void UpdateButtons()
    {
        if (CopySymptom is null) return;
        Symptom.IsEnabled = CheckSymptom.IsEnabled = StartMeasure.IsEnabled = Storage.IsEnabled =
            StorageAdmin.IsEnabled = Network.IsEnabled = FlushDns.IsEnabled = !busy;
        StopMeasure.IsEnabled = measurement is { IsCancellationRequested: false };
        CopySymptom.IsEnabled = SymptomAction.IsEnabled = !busy && checkedReport is not null;
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!busy) return;
        measurement?.Cancel();
        e.Cancel = true;
    }
}
