using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;

namespace PCClear;

public partial class ProfileWindow : Window
{
    private ProfileReport? report;
    private bool busy;
    private bool repairing;

    internal ProfileWindow(Window? owner = null)
    {
        InitializeComponent();
        if (owner is not null)
        {
            Owner = owner;
            ShowInTaskbar = false;
        }
        else WindowStartupLocation = WindowStartupLocation.CenterScreen;
    }

    private async void Check_Click(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        ResultText.Visibility = Visibility.Collapsed;
        await RunAsync("Проверка папок профиля и журнала Windows…", async () =>
            ShowReport(await Task.Run(ProfileHealth.Read)));
    }

    private async void Repair_Click(object sender, RoutedEventArgs e)
    {
        if (busy || report is null) return;
        var requested = report.Findings.Where(finding => finding.CanCreate).ToArray();
        if (requested.Length == 0) return;
        string names = string.Join(Environment.NewLine, requested.Select(finding => finding.Path));
        if (!PromptWindow.Confirm(this, "Создать отсутствующие папки?",
            $"PC Clear создаст пустые папки. Для возврата прежних файлов понадобится корзина или резервная копия.\n\n{names}", "Создать")) return;
        repairing = true;
        try
        {
            await RunAsync("Создание стандартных папок…", async () =>
            {
                var result = await Task.Run(() => ProfileHealth.Repair(requested));
                string message = $"Создано пустых папок — {result.Created}. Пропущено — {result.Skipped}.";
                LocalRecords.Add(JournalKind.Diagnosis, "Восстановление папок профиля", message);
                ShowReport(await Task.Run(ProfileHealth.Read));
                ShowResult(message);
            });
        }
        finally { repairing = false; }
    }

    private async Task RunAsync(string working, Func<Task> action)
    {
        busy = true;
        Summary.Text = working;
        CheckProgress.Visibility = Visibility.Visible;
        UpdateButtons();
        try { await action(); }
        catch (Exception ex) when (DiskTools.FileError(ex) || ex is Win32Exception)
        {
            Summary.Text = $"Не удалось завершить проверку. {ex.Message}";
        }
        finally
        {
            busy = false;
            CheckProgress.Visibility = Visibility.Collapsed;
            UpdateButtons();
        }
    }

    private void ShowReport(ProfileReport result)
    {
        report = result;
        Summary.Text = result.Summary;
        Folders.ItemsSource = result.Findings;
        EventDetails.Text = result.Events;
        EventsTab.Header = result.EventCount > 0 ? $"События Windows · {result.EventCount}" : "События Windows";
    }

    private void UpdateButtons()
    {
        Recheck.IsEnabled = !busy;
        CopyReport.IsEnabled = !busy && report is not null;
        RepairFolders.IsEnabled = !busy && report is not null && report.Findings.Any(finding => finding.CanCreate);
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (report is not { } current) return;
        string paths = string.Join(Environment.NewLine,
            current.Findings.Select(finding => $"{finding.Name} · {finding.Path ?? "—"} · {finding.Status}"));
        try
        {
            Clipboard.SetText(WindowsDiagnostics.Redact($"PC Clear — Проводник и профиль{Environment.NewLine}{current.Summary}{Environment.NewLine}{Environment.NewLine}" +
                $"{paths}{Environment.NewLine}{Environment.NewLine}{current.Events}"));
            ShowResult("Отчёт с очищенными путями скопирован.");
        }
        catch (ExternalException) { ShowResult("Буфер обмена занят. Попробуйте ещё раз."); }
    }

    private void ShowResult(string message)
    {
        ResultText.Text = message;
        ResultText.Visibility = Visibility.Visible;
    }

    private void Help_Click(object sender, RoutedEventArgs e) => PromptWindow.Inform(this,
        "Кнопка «Создать папки» вернёт только пустые папки.\n\n" +
        "1. Откройте корзину на рабочем столе. Если видите нужную папку, нажмите на неё правой кнопкой и выберите «Восстановить».\n\n" +
        "2. Если документы хранились в облаке, проверьте его корзину и историю версий.\n\n" +
        "3. Если файлов нет, проверьте резервные копии. Пока ищете файлы, не запускайте очистку и не очищайте корзину.");

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (repairing) e.Cancel = true;
    }
}
