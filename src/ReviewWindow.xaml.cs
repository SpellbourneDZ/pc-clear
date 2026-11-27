using System.Windows;
using System.Windows.Controls;

namespace PCClear;

public partial class ReviewWindow : Window
{
    private readonly ReviewItem[] entries;
    private readonly Func<ReviewItem[], string?>? validate;

    internal ReviewWindow(Window owner, string title, string description, string action, ReviewItem[] entries,
        Func<ReviewItem[], string?>? validate = null)
    {
        this.entries = entries;
        this.validate = validate;
        InitializeComponent();
        Owner = owner;
        Title = Heading.Text = title;
        Explanation.Text = description;
        Apply.Content = action;
        Items.ItemsSource = entries;
    }

    internal IEnumerable<T> Selected<T>() => entries.Where(item => item.IsSelected).Select(item => (T)item.Value);

    private void Selection_Changed(object sender, RoutedEventArgs e)
    {
        if (Apply is null) return;
        if (e.OriginalSource is CheckBox { DataContext: ReviewItem item } checkBox)
            item.IsSelected = checkBox.IsChecked == true;
        var selected = entries.Where(entry => entry.IsSelected).ToArray();
        string? issue = validate?.Invoke(selected);
        SelectedCount.Text = issue ?? $"Выбрано {selected.Length}";
        Apply.IsEnabled = selected.Length > 0 && issue is null;
    }

    private void Apply_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}

internal sealed record ReviewItem(string Label, string Detail, object Value)
{
    public bool IsSelected { get; set; }
}
