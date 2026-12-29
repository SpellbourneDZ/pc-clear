using PCClear;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var app = new App();
        app.InitializeComponent();
        app.MainWindow = new MainWindow(rememberInterface: false)
        {
            ShowInTaskbar = false, ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -16000
        };
        app.DispatcherUnhandledException += (_, e) =>
        {
            Console.Error.WriteLine(e.Exception);
            e.Handled = true;
            app.Shutdown(1);
        };
        app.Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                await Run((MainWindow)app.MainWindow, args);
                app.Shutdown(0);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                app.Shutdown(1);
            }
        }, DispatcherPriority.ApplicationIdle);
        return app.Run();
    }

    private static void Assert(bool check, string test)
    {
        if (!check) throw new InvalidOperationException(test);
        Console.WriteLine("OK  " + test);
    }

    private static T? Child<T>(DependencyObject source) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(source); i++)
        {
            var next = VisualTreeHelper.GetChild(source, i);
            if (next is T direct) return direct;
            if (Child<T>(next) is T nested) return nested;
        }
        return null;
    }

    private static async Task Run(MainWindow window, string[] args)
    {
        T Find<T>(string name, FrameworkElement? root = null) where T : FrameworkElement =>
            (T)((root ?? window).FindName(name) ?? throw new InvalidOperationException("Missing " + name));
        void Click(string name, FrameworkElement? root = null)
        {
            var button = Find<ButtonBase>(name, root);
            Assert(button.IsEnabled && button.IsVisible, name);
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            window.UpdateLayout();
        }
        async Task Idle()
        {
            for (int i = 0; i < 1200 && Find<ProgressBar>("BusyProgress").IsVisible; i++) await Task.Delay(100);
            await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
            Assert(!Find<ProgressBar>("BusyProgress").IsVisible, "Operation finished");
        }
        async Task Render(string name)
        {
            await Task.Delay(310);
            window.UpdateLayout();
            if (!args.Contains("--screens")) return;
            var grid = (FrameworkElement)window.Content;
            var bitmap = new RenderTargetBitmap((int)grid.ActualWidth, (int)grid.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(grid);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            Directory.CreateDirectory("release/ui");
            using var stream = File.Create($"release/ui/{name}.png");
            encoder.Save(stream);
        }
        var home = Find<UserControl>("SimpleHome");
        var review = Find<UserControl>("CleanupPage");
        var diagnosis = Find<UserControl>("DiagnosisPage");
        Assert(home.IsVisible, "Simple home");
        await Render("home");
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        await Render("compact");
        Assert(Find<Button>("JournalAction", home).TranslatePoint(new Point(0, Find<Button>("JournalAction", home).ActualHeight), home).Y <= home.ActualHeight, "All home cards fit");
        Click("HealthAction", home);
        await Render("help");
        Click("OpenStorage");
        Click("Storage", diagnosis);
        await Idle();
        await Render("storage");
        Assert(Find<DataGrid>("Disks", diagnosis).Items.Count > 0, "Windows storage service");
        Click("BackToTools");
        Click("OpenLoad");
        Click("StartMeasure", diagnosis);
        await Task.Delay(260);
        Click("StopMeasure", diagnosis);
        await Idle();
        Assert(Find<TextBlock>("LoadSummary", diagnosis).Text.Contains("отмен"), "Cancel load");
        if (args.Contains("--minute"))
        {
            Click("StartMeasure", diagnosis);
            await Idle();
            Assert(Find<DataGrid>("Processes", diagnosis).Items.Count > 0, "One-minute load measurement");
            await Render("measured");
        }
        Click("BackToTools");
        Click("OpenNetwork");
        await Render("network");
        if (args.Contains("--online"))
        {
            Click("Network", diagnosis);
            await Idle();
            Assert(Find<Button>("FlushDns", diagnosis).IsVisible, "Network diagnosis finished");
            await Render("online");
        }
        Click("BackToTools");
        Click("OpenSymptom");
        Click("CheckSymptom", diagnosis);
        await Idle();
        Assert(Find<TextBlock>("SymptomTitle", diagnosis).Text.Length > 0 && Find<Button>("SymptomAction", diagnosis).IsVisible, "Explorer results");
        await Render("symptoms");
        Click("BackToTools");
        Click("BackToTools");
        Click("DiskAction", home);
        await Render("disk");
        var drives = Find<ItemsControl>("DriveCards");
        Assert(drives.Items.Count > 0, "Drive cards");
        var firstDrive = Child<Button>(drives)!;
        firstDrive.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        window.UpdateLayout();
        Click("CancelScan");
        await Idle();
        Assert(drives.IsVisible, "Cancel drive scan");
        Click("BackToTools");
        Click("CleanAction", home);
        Click("Stop", review);
        await Idle();
        Assert(!Find<Button>("Apply", review).IsEnabled, "Cancel before deletion");
        Click("BackToTools");
        Click("CheckAction", home);
        await Render("scan");
        await Idle();
        Assert(Find<ScrollViewer>("Tips", review).IsVisible, "Check suggestions");
        await Render("results-small");
        window.Width = 1120;
        window.Height = 735;
        await Render("results");
        var select = Find<Button>("SelectAll", review);
        if (select.IsVisible)
        {
            Click("SelectAll", review);
            Assert(Find<Button>("Apply", review).IsEnabled, "Select all");
            bool dismissed = false;
            _ = window.Dispatcher.InvokeAsync(() =>
            {
                var confirm = Application.Current.Windows.OfType<PromptWindow>().Single();
                dismissed = Find<Button>("Cancel", confirm).IsDefault;
                confirm.Close();
            }, DispatcherPriority.Loaded);
            Click("Apply", review);
            Assert(dismissed && Find<Button>("Apply", review).IsEnabled, "Cancel is default and keeps selection");
            Click("SelectAll", review);
            Assert(!Find<Button>("Apply", review).IsEnabled, "Clear selection");
            if (Find<Button>("Recommend", review).IsVisible) Click("Recommend", review);
        }
        var selection = Find<TextBlock>("SelectionSummary", review).Text;
        Click("Startup", review);
        await Task.Delay(500);
        Click("BackToTools");
        Assert(review.IsVisible && selection == Find<TextBlock>("SelectionSummary", review).Text, "Return with selection");
        Click("BackToTools");
        Click("SimpleSearch");
        Find<TextBox>("CommandQuery").Text = "компьютер тормозит";
        Assert(Find<ListBox>("CommandResults").Items.Count > 0, "Plain language search");
        Click("CloseSearch");
        Click("AppsAction", home);
        await Idle();
        Find<TextBox>("AppSearch").Text = Guid.NewGuid().ToString();
        Assert(Find<TextBlock>("AppsEmpty").IsVisible, "Empty results");
        Click("BackToTools");
        Click("JournalAction", home);
        Click("BackToTools");
        Click("DownloadsAction", home);
        await Idle();
        Click("BackToTools");
        Click("MaintenanceAction", home);
        await Render("maintenance");
        Click("BackToTools");
        Assert(home.IsVisible, "Back to home");
        var mode = Find<ListBox>("InterfaceModes");
        mode.SelectedIndex = 1;
        await Render("advanced");
        Click("DiskNav");
        Assert(Find<Grid>("DiskDetails").IsVisible, "Advanced disk");
        Click("RepairNav");
        Click("DiagnosticsButton");
        await Render("advanced-check");
        Assert(Find<TabControl>("Panes", diagnosis).Items.Count == 4 && Find<Button>("BackToTools").IsVisible,
            "Advanced diagnostics");
        Click("BackToTools");
        Click("HomeNav");
        mode.SelectedIndex = 0;
        window.UpdateLayout();
        Assert(home.IsVisible, "Return to simple mode");
    }
}
