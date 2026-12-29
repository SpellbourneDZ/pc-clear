using System.ComponentModel;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Windows;
using System.Windows.Controls;

namespace PCClear;

internal enum DiagnosticPane { Symptoms, Load, Storage, Network }

public partial class DiagnosticsView : UserControl
{
    private bool busy;
    private string? checkedReport;
    private CancellationTokenSource? measurement;

    internal event Action? StartupRequested;
    internal Func<string, Func<Task<string>>, Task>? RunChangeAsync { get; set; }
    public DiagnosticsView() { InitializeComponent(); ShowSymptomHint(); }

    internal void ShowOnly(DiagnosticPane? pane)
    {
        if (busy) return;
        foreach (TabItem item in Panes.Items) item.IsEnabled = true;
        Panes.SelectedIndex = (int)(pane ?? DiagnosticPane.Symptoms);
        Panes.Tag = pane == null ? null : "SinglePane";
        for (int i = 0; i < Panes.Items.Count; i++)
            ((TabItem)Panes.Items[i]).IsEnabled = pane == null || i == Panes.SelectedIndex;
        PidColumn.Visibility = IoColumn.Visibility = HoursColumn.Visibility = ErrorsColumn.Visibility =
            pane == null ? Visibility.Visible : Visibility.Collapsed;
        (Heading.Text, Intro.Text) = pane switch
        {
            DiagnosticPane.Load => ("Что тормозит компьютер?", "Начните замер, когда компьютер работает медленно. Через минуту вы увидите, какие программы используют больше всего ресурсов"),
            DiagnosticPane.Storage => ("Состояние дисков", "Сначала проверьте диски без дополнительных прав. Если не хватает данных, повторите проверку с правами администратора"),
            DiagnosticPane.Network => ("Подключение к интернету", "Проверьте, может ли компьютер подключиться к сети и открыть сайт"),
            DiagnosticPane.Symptoms => ("Ошибки Windows", "Выберите проблему и нажмите «Проверить». PC Clear покажет недавние ошибки и предложит следующий шаг"),
            _ => ("Центр диагностики", "Выберите проверку. Для просмотра результатов не нужны дополнительные программы")
        };
        IoHint.Visibility = PidColumn.Visibility;
        StorageHint.Text = pane == null
            ? "Часы показывают время работы диска. В столбце «Ошибки» указаны ошибки чтения и записи"
            : "Прочерк означает, что Windows не передала эти данные";
        FlushDns.Visibility = pane == null || NetworkDetails.Visibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
        Status.Text = "Готово";
    }

    internal bool Measuring => measurement != null;
    internal void Stop() => measurement?.Cancel();

    private DiagnosticSymptom SelectedSymptom => (DiagnosticSymptom)Math.Max(Symptom.SelectedIndex, 0);

    private void Symptom_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (CopySymptom is null) return;
        ShowSymptomHint();
        checkedReport = null;
        SymptomResult.Clear();
        SymptomDetails.Visibility = SymptomAction.Visibility = CopySymptom.Visibility = Visibility.Collapsed;
        UpdateButtons();
    }

    private void ShowSymptomHint()
    {
        SymptomTitle.Text = SelectedSymptom switch
        {
            DiagnosticSymptom.Explorer => "Не открываются папки?",
            DiagnosticSymptom.Startup => "Долго появляется рабочий стол?",
            _ => "Не устанавливаются обновления?"
        };
        SymptomAdvice.Text = SelectedSymptom switch
        {
            DiagnosticSymptom.Explorer => "Проверим, на месте ли рабочий стол, документы и другие папки, и посмотрим, какие ошибки записала Windows",
            DiagnosticSymptom.Startup => "Посмотрим, какие программы открываются при входе и что замедляло загрузку Windows",
            _ => "Проверим свободное место, необходимость перезагрузки и сообщения об ошибках за последние две недели"
        };
    }

    private async void Symptom_Click(object sender, RoutedEventArgs e) =>
        await RunAsync("Сбор событий Windows…", CheckSelectedAsync);

    private async Task CheckSelectedAsync()
    {
        var selected = SelectedSymptom;
        var result = await Task.Run(() => WindowsDiagnostics.Read(selected));
        checkedReport = result.FullText;
        SymptomTitle.Text = result.Summary;
        SymptomAdvice.Text = result.Advice;
        SymptomResult.Text = result.Details;
        SymptomDetails.Visibility = Visibility.Visible;
        SymptomDetails.IsExpanded = Panes.Tag == null;
        SymptomResult.ScrollToHome();
        SymptomAction.Visibility = CopySymptom.Visibility = Visibility.Visible;
        SymptomAction.Content = selected switch
        {
            DiagnosticSymptom.Explorer => "Посмотреть папки", DiagnosticSymptom.Startup => "Автозагрузка", _ => "Обновления Windows"
        };
        Status.Text = "Отчёт готов.";
    }

    private async void SymptomAction_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedSymptom == DiagnosticSymptom.Startup)
        {
            StartupRequested?.Invoke();
            return;
        }
        await RunAsync("Проверка изменений…", async () =>
        {
            if (SelectedSymptom == DiagnosticSymptom.Explorer) new ProfileWindow(Window.GetWindow(this)).ShowDialog();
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
        Status.Visibility = Visibility.Visible;
        try { Clipboard.SetText(WindowsDiagnostics.Redact(checkedReport)); Status.Text = "Отчёт с очищенными путями скопирован."; }
        catch (System.Runtime.InteropServices.ExternalException) { Status.Text = "Буфер обмена занят. Попробуйте ещё раз."; }
    }

    private async void Measure_Click(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        using var source = new CancellationTokenSource();
        measurement = source;
        Processes.ItemsSource = null;
        LoadSummary.Text = "Собираем данные…";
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
                LoadSummary.Text = measured.Advice + "\n" + measured.Summary;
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
        StorageSummary.Text = "Получаем данные Windows…";
        Disks.ItemsSource = null;
        var disks = await WindowsDiagnostics.StorageAsync(elevated);
        Disks.ItemsSource = disks;
        StorageSummary.Text = disks.Length == 0 ? "Windows не нашла диски" :
            disks.Any(d => d.Health is "Warning" or "Unhealthy" || d.ReadErrors > 0 || d.WriteErrors > 0)
                ? "Windows сообщает о проблемах с диском. Сохраните важные файлы на другом носителе"
                : disks.All(d => d.Health == "Healthy") ? "Windows не сообщает о неполадках дисков"
                : "Состояние некоторых дисков неизвестно";
        Status.Text = disks.Length == 0 ? "Накопители не найдены." : $"Накопителей — {disks.Length}.";
    });

    private async void Network_Click(object sender, RoutedEventArgs e) =>
        await RunAsync("Проверка сети…", CheckNetworkAsync);

    private async Task CheckNetworkAsync()
    {
        NetworkAdvice.Text = "Проверяем подключение…";
        NetworkHint.Text = "";
        NetworkDetails.Visibility = Visibility.Collapsed;
        var result = await Task.Run(() => WindowsDiagnostics.NetworkAsync(CancellationToken.None));
        NetworkAdvice.Text = result.Title;
        FlushDns.Visibility = Visibility.Visible;
        NetworkHint.Text = result.Advice;
        NetworkResult.Text = result.Details;
        NetworkDetails.Visibility = string.IsNullOrEmpty(result.Details) ? Visibility.Collapsed : Visibility.Visible;
        NetworkDetails.IsExpanded = Panes.Tag == null;
        Status.Text = "Проверка сети завершена.";
    }

    private async void FlushDns_Click(object sender, RoutedEventArgs e)
    {
        if (!PromptWindow.Confirm(Window.GetWindow(this), "Обновить адреса сайтов?",
            "Windows забудет сохранённые адреса сайтов. Затем PC Clear снова проверит подключение. Потребуется разрешение администратора.",
            "Обновить")) return;
        await RunAsync("Очистка кэша DNS…", async () =>
        {
            int exit = await DiskCheck.RunAsync(DiskTools.SystemDrive, DiskCheckMode.FlushDns, new Progress<string>());
            LocalRecords.Add(JournalKind.Diagnosis, "Очистка кэша DNS", $"Код завершения Windows — {exit}.");
            if (exit == 0) await CheckNetworkAsync();
            else Status.Text = "Windows не удалось обновить адреса сайтов. Проверьте подключение ещё раз";
        });
    }

    private async Task RunAsync(string text, Func<Task> work)
    {
        if (busy) return;
        busy = true;
        Status.Visibility = Visibility.Collapsed;
        Status.Text = text;
        UpdateButtons();
        async Task<string> RunCheck()
        {
            try { await work(); }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { Status.Text = "Запрос Windows отменён"; }
            catch (OperationCanceledException) { Status.Text = "Проверка отменена"; }
            catch (Exception ex) when (DiskTools.FileError(ex) || ex is Win32Exception or NetworkInformationException)
            {
                Status.Text = $"Не удалось завершить проверку. {ex.Message}";
                if (Panes.SelectedIndex == (int)DiagnosticPane.Storage) StorageSummary.Text = Status.Text;
                if (Panes.SelectedIndex == (int)DiagnosticPane.Network) NetworkAdvice.Text = Status.Text;
            }
            return Status.Text;
        }
        try
        {
            if (RunChangeAsync is { } run) await run(text, RunCheck);
            else await RunCheck();
        }
        finally
        {
            busy = false;
            if (StorageSummary.Text == "Получаем данные Windows…") StorageSummary.Text = Status.Text;
            if (NetworkAdvice.Text == "Проверяем подключение…") NetworkAdvice.Text = Status.Text;
            UpdateButtons();
        }
    }

    private void UpdateButtons()
    {
        if (CopySymptom is null) return;
        Symptom.IsEnabled = CheckSymptom.IsEnabled = StartMeasure.IsEnabled = Storage.IsEnabled =
            StorageAdmin.IsEnabled = Network.IsEnabled = FlushDns.IsEnabled = !busy;
        StopMeasure.IsEnabled = measurement is { IsCancellationRequested: false };
        CopySymptom.IsEnabled = SymptomAction.IsEnabled = !busy && checkedReport is not null;
    }

}
