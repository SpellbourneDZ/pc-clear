using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace PCClear;

public partial class DownloadsView : UserControl
{
    private DownloadCard[] cards = [];
    private bool selectingAll;
    internal FileCandidate[] Results { get; private set; } = [];
    internal FileCandidate[] Selected => cards.Where(card => card.Chosen).Select(card => card.File).ToArray();
    internal event Action? RefreshRequested;
    internal event Action? RecycleRequested;

    public DownloadsView()
    {
        InitializeComponent();
        UpdateSelection();
    }

    internal void ShowResults(string folder, FileCandidate[] results, string? status = null)
    {
        foreach (var card in cards) card.PropertyChanged -= CardChanged;
        Results = results;
        cards = results.Select(file => new DownloadCard(file, folder)).ToArray();
        foreach (var card in cards) card.PropertyChanged += CardChanged;
        Files.ItemsSource = cards;
        Summary.Text = results.Length == 0 ? "" :
            $"Найдено файлов — {DiskTools.Number(results.Length)} · {DiskTools.Bytes(results.Sum(file => file.Bytes))}";
        EmptyMessage.Text = status ?? "Подходящие файлы не найдены.";
        EmptyMessage.Visibility = results.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateSelection();
    }

    private void CardChanged(object? sender, PropertyChangedEventArgs e) => UpdateSelection();
    private void Refresh_Click(object sender, RoutedEventArgs e) => RefreshRequested?.Invoke();
    private void Recycle_Click(object sender, RoutedEventArgs e) => RecycleRequested?.Invoke();

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        if (!SelectAll.IsEnabled) return;
        bool select = cards.Any(card => !card.Chosen);
        selectingAll = true;
        foreach (var card in cards) card.Chosen = select;
        selectingAll = false;
        UpdateSelection();
    }

    private void UpdateSelection()
    {
        if (selectingAll) return;
        var chosen = Selected;
        SelectAll.IsEnabled = cards.Length > 0;
        SelectAll.Content = cards.Length > 0 && chosen.Length == cards.Length ? "Снять выбор" : "Выбрать всё";
        Recycle.IsEnabled = chosen.Length > 0;
        SelectionSummary.Text = $"Выбрано файлов — {DiskTools.Number(chosen.Length)} · {DiskTools.Bytes(chosen.Sum(file => file.Bytes))}";
    }
}

internal sealed class DownloadCard(FileCandidate file, string root) : INotifyPropertyChanged
{
    private bool chosen;
    internal FileCandidate File { get; } = file;
    public string Name => Path.GetFileName(File.Path);
    public string FullPath => File.Path;
    public string Size => DiskTools.Bytes(File.Bytes);
    public string Location
    {
        get
        {
            string kind = Path.GetExtension(File.Path).ToLowerInvariant() switch
            {
                ".iso" or ".img" => "Образ диска",
                ".exe" or ".msi" or ".msix" => "Установщик",
                _ => "Архив"
            };
            string parent = Path.GetRelativePath(root, Path.GetDirectoryName(File.Path)!);
            return parent == "." ? $"{kind} · Загрузки" : $"{kind} · Загрузки\\{parent}";
        }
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
