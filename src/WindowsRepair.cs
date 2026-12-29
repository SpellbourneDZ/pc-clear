using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace PCClear;

internal static partial class WindowsRepair
{
    internal const int ComponentFailure = 91;
    internal const int FileFailure = 92;

    internal static ProcessStartInfo Start(bool files)
    {
        var tool = DiskCheck.HiddenTool(files ? "sfc.exe" : "dism.exe");
        if (files)
        {
            tool.ArgumentList.Add("/scannow");
            tool.StandardOutputEncoding = tool.StandardErrorEncoding = Encoding.Unicode;
        }
        else
            foreach (var arg in new[] { "/Online", "/Cleanup-Image", "/RestoreHealth" })
                tool.ArgumentList.Add(arg);
        return tool;
    }

    // One elevation for both stages. Only forward progress and exit codes to the UI.
    internal static async Task<int> RunAsync(Action<string> report)
    {
        async Task<int> Stage(bool files)
        {
            string stage = files ? "files" : "components";
            report(stage);
            int last = -1;
            int code = await DiskCheck.RunToolAsync(Start(files), line =>
            {
                if (Percent(line) is int value && value > last)
                {
                    last = value;
                    report($"{stage} {value}");
                }
            });
            report($"{stage} exit {code}");
            return code;
        }

        int components = await Stage(false);
        if (components == 3010) return 3010;
        if (components != 0) return ComponentFailure;
        return await Stage(true) switch { 0 => 0, 3010 => 3010, _ => FileFailure };
    }

    [GeneratedRegex(@"(?<!\d)(\d{1,3})(?:[.,]\d+)?\s*%")]
    private static partial Regex ProgressPattern();

    internal static int? Percent(string line) =>
        int.TryParse(ProgressPattern().Match(line).Groups[1].Value, CultureInfo.InvariantCulture, out int n)
            && n <= 100 ? n : null;

    internal static string Summary(int code) => code switch
    {
        0 => "Windows завершила проверку и восстановление. Проверьте, осталась ли проблема",
        3010 => "Сохраните работу и перезагрузите компьютер. Затем повторите проверку",
        ComponentFailure => "Windows не смогла восстановить компоненты. Проверьте подключение к интернету и повторите попытку",
        FileFailure => "Windows не подтвердила восстановление всех файлов. Перезагрузите компьютер и повторите проверку",
        _ => "Не удалось завершить восстановление. Повторите попытку и разрешите Windows внести изменения"
    };
}
