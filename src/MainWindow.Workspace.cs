using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PCClear;

public partial class MainWindow
{
    private sealed record WorkspaceCommand(string Label, string Search, Action Open);
    private WorkspaceCommand[] commands = [];
    private IInputElement? previousFocus;

    private void CommandPalette_Click(object sender, RoutedEventArgs e) => OpenCommands();

    private void OpenCommands()
    {
        if (CommandLayer.IsVisible || busy && page is DiagnosisSection or CleanupSection) return;
        previousFocus = Keyboard.FocusedElement;
        commands =
        [
            new("Обслуживание", "очистка временные файлы", () => Navigate(simpleInterface ? MaintenancePage : 0)),
            new("Анализ диска", "папки место размеры хранилище", () => Navigate(1)),
            new("Приложения", "игры steam удалить деинсталляция", () => Navigate(2)),
            new("Диагностика Windows", "диск chkdsk ярлыки sfc dism оптимизация", () => Navigate(3)),
            new("Быстрая проверка", "проверить компьютер с чего начать место", QuickCheck),
            new("Компьютер тормозит", "медленно работает зависает процессор память", () => OpenDiagnostics(DiagnosticPane.Load)),
            new("Проблемы с интернетом", "нет сети интернета не работает интернет не открываются сайты wifi wi-fi", () => OpenDiagnostics(DiagnosticPane.Network)),
            new("Состояние дисков", "здоровье износ температура ssd hdd", () => OpenDiagnostics(DiagnosticPane.Storage)),
            new("Очистить временные файлы", "мало места нет места кэш кеш nvidia dxcache мусор освободить диск", () => KnownCleanup_Click(KnownCleanupButton, new RoutedEventArgs())),
            new("Журнал действий", "история откат реестр восстановление", () => Journal_Click(JournalButton, new RoutedEventArgs())),
            new("Автозагрузка", "запуск при входе отключить автозапуск долго включается компьютер", () => OpenStartup_Click(OpenStartup, new RoutedEventArgs())),
            new("Центр диагностики", "сеть dns нагрузка ssd hdd температура обновления", () => Diagnostics_Click(DiagnosticsButton, new RoutedEventArgs())),
            new("Проводник и профиль", "папка пропали папки рабочий стол документы windows user", () => OpenProfileCheck_Click(OpenProfileCheck, new RoutedEventArgs())),
            new("Крупные файлы в «Загрузках»", "старые загрузки архивы образы установщики", () => Navigate(DownloadsSection))
        ];
        if (busy) commands = commands[..4];
        CommandQuery.Clear();
        UpdateCommands();
        CommandLayer.Visibility = Visibility.Visible;
        CommandQuery.Focus();
    }

    private void CloseCommands()
    {
        CommandLayer.Visibility = Visibility.Collapsed;
        if (previousFocus is UIElement { IsVisible: true, IsEnabled: true } element) element.Focus();
        previousFocus = null;
    }

    private void CloseCommand_Click(object sender, RoutedEventArgs e) => CloseCommands();

    private void CommandBackground_Click(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource == CommandLayer) CloseCommands();
    }

    private void CommandQuery_Changed(object sender, TextChangedEventArgs e)
    {
        if (CommandResults is not null) UpdateCommands();
    }

    private void UpdateCommands()
    {
        var words = CommandQuery.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var found = commands.Where(item => words.All(word =>
            item.Label.Contains(word, StringComparison.OrdinalIgnoreCase) || item.Search.Contains(word, StringComparison.OrdinalIgnoreCase))).ToArray();
        CommandResults.ItemsSource = found;
        CommandResults.SelectedIndex = found.Length == 0 ? -1 : 0;
        CommandHint.Text = found.Length == 0 ? "Инструменты не найдены." : "↑ ↓ выбрать  ·  Enter открыть";
    }

    private void CommandResults_Click(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(CommandResults, e.OriginalSource as DependencyObject) is not ListBoxItem row)
            return;
        CommandResults.SelectedItem = row.DataContext;
        e.Handled = true;
        RunCommand();
    }

    private void RunCommand()
    {
        if (CommandResults.SelectedItem is not WorkspaceCommand command) return;
        CloseCommands();
        command.Open();
    }

    private void Workspace_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            if (e.IsRepeat) return;
            if (CommandLayer.IsVisible) CloseCommands(); else OpenCommands();
            return;
        }
        if (!CommandLayer.IsVisible)
        {
            if (e.Key == Key.Escape && BackToTools.IsVisible && !busy)
            {
                BackToTools_Click(BackToTools, new());
                e.Handled = true;
            }
            return;
        }
        switch (e.Key)
        {
            case Key.Escape: CloseCommands(); break;
            case Key.Enter when !ReferenceEquals(e.OriginalSource, CloseSearch): RunCommand(); break;
            case Key.Up or Key.Down when CommandResults.Items.Count > 0:
                int next = CommandResults.SelectedIndex + (e.Key == Key.Down ? 1 : -1);
                CommandResults.SelectedIndex = Math.Clamp(next, 0, CommandResults.Items.Count - 1);
                CommandResults.ScrollIntoView(CommandResults.SelectedItem);
                break;
            default: return;
        }
        e.Handled = true;
    }

    private void MoveNavigationMarker(int destination, bool pointer)
    {
        const int rowHeight = 48;
        double next = destination * rowHeight;
        double from = NavigationOffset.Y;
        NavigationOffset.Y = next;
        NavigationOffset.BeginAnimation(TranslateTransform.YProperty, pointer && WorkspaceMotion.Enabled && from != next
            ? WorkspaceMotion.Between(from, next, 180, moving: true) : null);
    }
}
