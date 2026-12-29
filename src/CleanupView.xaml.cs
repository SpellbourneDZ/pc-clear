using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;

namespace PCClear;

public partial class CleanupView : UserControl
{
    private CleanupFolderChoice[] folders = [];
    private bool updating;
    internal event Action? RefreshRequested, StopRequested, ApplyRequested, DownloadsRequested, StartupRequested, ProfileRequested;

    public CleanupView() => InitializeComponent();

    internal void ShowNotice(string title, string description, string text, bool running = false, bool cancel = false)
    {
        Heading.Text = title;
        Estimate.Text = description;
        NoticeText.Text = text;
        Notice.Visibility = Visibility.Visible;
        Progress.IsIndeterminate = true;
        ProgressNote.Text = "";
        Progress.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        Refresh.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
        Stop.Visibility = cancel ? Visibility.Visible : Visibility.Collapsed;
        Options.Visibility = Footer.Visibility = Tips.Visibility = Visibility.Collapsed;
        Groups.ItemsSource = null;
        folders = [];
        UpdateSelection();
    }

    internal void ShowProgress(int current, int total, long bytes, bool more)
    {
        Progress.IsIndeterminate = false;
        Progress.Maximum = total + (more ? 1 : 0);
        Progress.Value = current;
        ProgressNote.Text = $"Проверено папок — {current} из {total}   ·   Найдено {DiskTools.Bytes(bytes)}";
    }

    internal void ShowResults(CleanupCandidate[] candidates, string? preferred, CheckSuggestions? suggestions)
    {
        var cards = candidates.GroupBy(entry => entry.Target.Group)
            .Select(group => new CleanupCard(group.Key, group.ToArray(), preferred)).ToArray();
        folders = cards.SelectMany(card => card.Folders).ToArray();
        foreach (var folder in folders) folder.PropertyChanged += (_, _) => UpdateSelection();
        Groups.ItemsSource = cards;
        CategoryScroll.ScrollToHome();
        Tips.ScrollToHome();
        Refresh.Visibility = Visibility.Visible;
        Heading.Text = folders.Length > 0 ? $"Можно освободить до {DiskTools.Bytes(candidates.Sum(entry => entry.Estimate.Bytes))}" : "Проверка завершена";
        Estimate.Text = $"Проверено в {DateTime.Now:HH:mm}   ·   Ничего не удалено" +
            (folders.Length > 0 ? ". Выберите, что хотите убрать" : "");
        Recommend.Visibility = folders.Any(f => f.Candidate.Target.Group == CleanupGroup.Temporary) ? Visibility.Visible : Visibility.Collapsed;
        Options.Visibility = Footer.Visibility = folders.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        Notice.Visibility = folders.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ProgressNote.Text = "";
        NoticeText.Text = "В проверенных папках нет файлов для очистки";
        Progress.Visibility = Stop.Visibility = Visibility.Collapsed;
        Tips.Visibility = suggestions == null ? Visibility.Collapsed : Visibility.Visible;
        if (suggestions != null)
        {
            DownloadsText.Text = suggestions.Downloads;
            StartupText.Text = suggestions.Startup;
            ProfileText.Text = suggestions.Profile;
        }
        UpdateSelection();
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => RefreshRequested?.Invoke();
    private void Stop_Click(object sender, RoutedEventArgs e) => StopRequested?.Invoke();
    private void Downloads_Click(object sender, RoutedEventArgs e) => DownloadsRequested?.Invoke();
    private void Startup_Click(object sender, RoutedEventArgs e) => StartupRequested?.Invoke();
    private void Profile_Click(object sender, RoutedEventArgs e) => ProfileRequested?.Invoke();
    private void Recommend_Click(object sender, RoutedEventArgs e)
    {
        updating = true;
        foreach (var folder in folders) folder.Chosen = folder.Candidate.Target.Group == CleanupGroup.Temporary;
        updating = false;
        UpdateSelection();
    }

    internal CleanupCandidate[] Selected => folders.Where(folder => folder.Chosen).Select(folder => folder.Candidate).ToArray();

    private void Group_Click(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { DataContext: CleanupCard card })
            SetSelection(card.Folders, card.State != true);
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e) => SetSelection(folders, folders.Any(folder => !folder.Chosen));

    private void SetSelection(CleanupFolderChoice[] choices, bool select)
    {
        updating = true;
        foreach (var folder in choices) folder.Chosen = select;
        updating = false;
        UpdateSelection();
    }

    private void UpdateSelection()
    {
        if (updating) return;
        var chosen = Selected;
        Apply.IsEnabled = chosen.Length > 0;
        SelectAll.Content = chosen.Length == folders.Length ? "Снять выбор" : "Выбрать всё";
        SelectionSummary.Text = chosen.Length == 0 ? "Ничего не выбрано" :
            $"Выбрано {DiskTools.Bytes(chosen.Sum(entry => entry.Estimate.Bytes))}   ·   Файлов — {DiskTools.Number(chosen.Sum(entry => entry.Estimate.Files))}";
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (Selected.Length > 0) ApplyRequested?.Invoke();
    }
}

internal sealed class CleanupCard : INotifyPropertyChanged
{
    public string Title { get; }
    public string Description { get; }
    public string Total { get; }
    public string FolderCount => $"Посмотреть папки ({Folders.Length})";
    public CleanupFolderChoice[] Folders { get; }
    public bool OpenOnStart { get; }
    public bool? State => Folders.All(folder => folder.Chosen) ? true : Folders.Any(folder => folder.Chosen) ? null : false;
    public event PropertyChangedEventHandler? PropertyChanged;

    internal static (string Title, string Description) Describe(CleanupGroup group) => group switch
        {
            CleanupGroup.Temporary => ("Временные файлы", "Остались после работы Windows и программ. Не менялись больше двух дней"),
            CleanupGroup.CrashReports => ("Отчёты о сбоях", "Записи об ошибках старше двух дней. Сохраните их, если выясняете причину сбоя"),
            CleanupGroup.Graphics => ("Кэш игр и видеокарты", "Игры создадут эти файлы заново. При первом запуске возможны задержки"),
            CleanupGroup.Browser => ("Кэш браузеров", "Копии страниц и картинок. Пароли и закладки останутся, сайты могут открываться медленнее"),
            _ => ("Кэш приложений", "Копии загруженных данных. Программам может понадобиться интернет, чтобы получить их снова")
        };

    internal CleanupCard(CleanupGroup group, CleanupCandidate[] candidates, string? preferred)
    {
        (Title, Description) = Describe(group);
        Total = DiskTools.Bytes(candidates.Sum(item => item.Estimate.Bytes));
        OpenOnStart = candidates.Any(item => DiskTools.Paths.Equals(item.Target.Path, preferred));
        Folders = candidates.Select(item => new CleanupFolderChoice(item)).ToArray();
        foreach (var folder in Folders) folder.PropertyChanged += (_, _) => PropertyChanged?.Invoke(this, new(nameof(State)));
    }
}

internal sealed class CleanupFolderChoice(CleanupCandidate candidate) : INotifyPropertyChanged
{
    private bool chosen;
    internal CleanupCandidate Candidate { get; } = candidate;
    public string Path => Candidate.Target.Path;
    public string Size => DiskTools.Bytes(Candidate.Estimate.Bytes);
    public string Name => Source() + (System.IO.Path.GetFileName(Path) switch
    {
        "DXCache" or "DxCache" => "Кэш DirectX",
        "GLCache" => "Кэш OpenGL",
        "D3DSCache" => "Кэш Windows DirectX",
        "_cacache" => "Кэш npm",
        "Temp" when Candidate.Target.Group == CleanupGroup.Temporary => "Временные файлы Windows и программ",
        "Cache" => "Копии загруженных данных",
        "Code Cache" => "Данные для ускорения запуска",
        "GPUCache" => "Графические данные",
        "shadercache" => "Графические данные игр Steam",
        "CrashDumps" => "Отчёты об ошибках приложений",
        var name => name
    });

    private string Source()
    {
        foreach (var name in new[] { "NVIDIA", "AMD", "Intel", "Chrome", "Edge", "Firefox", "Discord", "Steam", "Spotify", "Brave-Browser", "Vivaldi", "Slack", "Code" })
            if (Path.Contains($@"\{name}\", StringComparison.OrdinalIgnoreCase))
                return (name == "Code" ? "VS Code" : name) + " · ";
        return "";
    }
    public bool Chosen
    {
        get => chosen;
        set
        {
            if (chosen == value) return;
            chosen = value;
            PropertyChanged?.Invoke(this, new(nameof(Chosen)));
        }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}
