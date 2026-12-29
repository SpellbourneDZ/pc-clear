using System.Windows;

namespace PCClear;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is ["--disk-check-worker", .. var args])
        {
            int exit;
            try { exit = await DiskCheck.ExecuteWorkerAsync(args); }
            catch (Exception ex) when (DiskTools.FileError(ex) || ex is InvalidOperationException)
            {
                exit = DiskCheck.WorkerError;
            }
            Shutdown(exit);
            return;
        }
        if (e.Args is ["--self-test"])
        {
            try { SelfTest.Run(); Shutdown(0); }
            catch (Exception ex)
            {
                System.IO.File.WriteAllText("pc-clear-test-error.txt", ex.ToString());
                Shutdown(1);
            }
            return;
        }
        if (e.Args is ["--profile-check"])
        {
            new ProfileWindow().Show();
            return;
        }

        MainWindow ??= new MainWindow();
        MainWindow.Show();
    }
}
