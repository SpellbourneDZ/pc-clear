using System.Windows;

namespace PCClear;

public partial class PromptWindow : Window
{
    private PromptWindow(Window owner, string title, string message, string? action)
    {
        InitializeComponent();
        Owner = owner;
        Title = Heading.Text = title;
        Message.Text = message;
        Cancel.Visibility = action is null ? Visibility.Collapsed : Visibility.Visible;
        Cancel.IsDefault = action is not null;
        Accept.IsDefault = action is null;
        Accept.IsCancel = action is null;
        Accept.Content = action ?? "Закрыть";
        Loaded += (_, _) => (action is null ? Accept : Cancel).Focus();
    }

    internal static void Inform(Window owner, string message) => new PromptWindow(owner, "PC Clear", message, null).ShowDialog();

    internal static bool Confirm(Window owner, string title, string message, string action = "Продолжить") =>
        new PromptWindow(owner, title, message, action).ShowDialog() == true;

    private void Accept_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
