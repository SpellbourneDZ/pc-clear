using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;

namespace PCClear;

public partial class CleanupReviewWindow : Window
{
    private readonly CleanupCard[] cards;
    private readonly CleanupFolderChoice[] folders;
    private bool updating;

    internal CleanupReviewWindow(Window owner, CleanupCandidate[] candidates, string? preferred)
    {
        InitializeComponent();
        Owner = owner;
        cards = candidates.GroupBy(entry => entry.Target.Group)
            .Select(group => new CleanupCard(group.Key, group.ToArray(), preferred)).ToArray();
        folders = cards.SelectMany(card => card.Folders).ToArray();
        foreach (var folder in folders) folder.PropertyChanged += (_, _) => UpdateSelection();
        Groups.ItemsSource = cards;
        Estimate.Text = $"Можно освободить до {DiskTools.Bytes(candidates.Sum(entry => entry.Estimate.Bytes))}. Отметьте категории или отдельные папки.";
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
        SelectionSummary.Text = $"Выбрано папок — {chosen.Length} · {DiskTools.Bytes(chosen.Sum(entry => entry.Estimate.Bytes))}";
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (Selected.Length > 0) DialogResult = true;
    }
}

internal sealed class CleanupCard : INotifyPropertyChanged
{
    public string Title { get; }
    public string Description { get; }
    public string Total { get; }
    public string FolderCount => $"Папки · {Folders.Length}";
    public CleanupFolderChoice[] Folders { get; }
    public bool OpenOnStart { get; }
    public bool? State => Folders.All(folder => folder.Chosen) ? true : Folders.Any(folder => folder.Chosen) ? null : false;
    public event PropertyChangedEventHandler? PropertyChanged;

    internal CleanupCard(CleanupGroup group, CleanupCandidate[] candidates, string? preferred)
    {
        (Title, Description) = group switch
        {
            CleanupGroup.Temporary => ("Временные файлы", "Файлы из папки Temp, оставшиеся от работы Windows и программ. Старше 48 часов."),
            CleanupGroup.CrashReports => ("Отчёты о сбоях", "Журналы и снимки ошибок Windows и программ старше 48 часов."),
            CleanupGroup.Graphics => ("Кэш игр и видеокарты", "Графические данные, которые игры создают заново. Первый запуск может занять больше времени."),
            CleanupGroup.Browser => ("Кэш браузеров", "Копии страниц, изображений и других данных для быстрой загрузки сайтов."),
            _ => ("Кэш приложений", "Данные, которые программы скачали для быстрой работы. При необходимости они загрузятся снова.")
        };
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
    public string Name => System.IO.Path.GetFileName(Path) switch
    {
        "DXCache" or "DxCache" => "Кэш DirectX",
        "GLCache" => "Кэш OpenGL",
        "D3DSCache" => "Кэш Windows DirectX",
        "_cacache" => "Кэш npm",
        "Temp" when Candidate.Target.Group == CleanupGroup.Temporary => "Временные файлы Windows и программ",
        var name => name
    };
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
