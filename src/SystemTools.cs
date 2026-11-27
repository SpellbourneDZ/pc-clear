using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.VisualBasic.FileIO;

namespace PCClear;

internal static class SystemTools
{
    private static readonly string[] ShortcutRoots =
    [
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        Environment.GetFolderPath(Environment.SpecialFolder.Programs)
    ];

    private static readonly Guid ShellLinkId = new("00021401-0000-0000-C000-000000000046");

    internal static string SystemFile(string name) => Path.Combine(Environment.SystemDirectory, name);

    internal static string? KnownFolderPath(Guid folder, uint flags = 0)
    {
        int initialized = CoInitializeEx(0, 0);
        const int changedApartment = unchecked((int)0x80010106);
        if (initialized < 0 && initialized != changedApartment) return null;
        nint path = 0;
        try
        {
            return SHGetKnownFolderPath(ref folder, flags, 0, out path) >= 0 ? Marshal.PtrToStringUni(path) : null;
        }
        finally
        {
            Marshal.FreeCoTaskMem(path);
            if (initialized >= 0) CoUninitialize();
        }
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(ref Guid folder, uint flags, nint token, out nint path);

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(nint reserved, uint apartment);

    [DllImport("ole32.dll")]
    private static extern void CoUninitialize();

    internal static async Task<int> RunProcess(ProcessStartInfo start)
    {
        using var process = Process.Start(start) ?? throw new IOException("Не удалось запустить процесс.");
        await process.WaitForExitAsync();
        return process.ExitCode;
    }

    internal static Task<int> RepairWindows()
    {
        string script = $$"""
            $Host.UI.RawUI.WindowTitle = 'PC Clear — DISM и SFC'
            & {{Quote(SystemFile("dism.exe"))}} /Online /Cleanup-Image /RestoreHealth
            $dism = $LASTEXITCODE
            & {{Quote(SystemFile("sfc.exe"))}} /scannow
            $sfc = $LASTEXITCODE
            Write-Host "`nDISM: $dism | SFC: $sfc"
            [void](Read-Host 'Нажмите Enter, чтобы закрыть окно')
            if ($sfc -ne 0) { exit $sfc }
            exit $dism
            """;
        return ElevatedConsole(script);
    }

    private static string Quote(string value) => "'" + value.Replace("'", "''") + "'";

    private static Task<int> ElevatedConsole(string script)
    {
        var start = new ProcessStartInfo(SystemFile(@"WindowsPowerShell\v1.0\powershell.exe"))
        {
            UseShellExecute = true,
            Verb = "runas",
            WorkingDirectory = Environment.SystemDirectory
        };
        foreach (var arg in new[] { "-NoLogo", "-NoProfile", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(script)) })
            start.ArgumentList.Add(arg);
        return RunProcess(start);
    }

    internal static void Explorer(string path)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
        {
            UseShellExecute = true
        };
        start.ArgumentList.Add(Directory.Exists(path) ? path : "/select," + path);
        using var process = Process.Start(start);
    }

    internal static ShortcutIssue[] FindShortcuts()
    {
        var type = Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!;
        dynamic shell = Activator.CreateInstance(type)!;
        try
        {
            var found = new List<ShortcutIssue>();
            foreach (var root in ShortcutRoots.Distinct(DiskTools.Paths))
            {
                if (string.IsNullOrEmpty(root) || !DiskTools.PlainPath(root)) continue;
                var directory = new DirectoryInfo(root);
                var entries = DiskTools.Paths.Equals(root, ShortcutRoots[0])
                    ? DiskTools.Entries(directory, () => { })
                    : DiskTools.Walk(directory, () => { });
                foreach (var item in entries)
                {
                    if (item is FileInfo file && file.Extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase))
                    {
                        string? target = MissingTarget(shell, file.FullName);
                        if (target is not null) found.Add(new ShortcutIssue(file.FullName, target));
                    }
                }
            }
            return found.OrderBy(x => x.Link, DiskTools.Paths).ToArray();
        }
        finally { Marshal.FinalReleaseComObject(shell); }
    }

    private static string? MissingTarget(dynamic shell, string link)
    {
        try
        {
            if (!DiskTools.PlainPath(link)) return null;
            Span<byte> header = stackalloc byte[24];
            using (var stream = File.Open(link, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                stream.ReadExactly(header);
            uint flags = BinaryPrimitives.ReadUInt32LittleEndian(header[20..]);
            // Require local LinkInfo and skip advertised MSI or separately resolved links.
            if (BinaryPrimitives.ReadUInt32LittleEndian(header) != 0x4C || new Guid(header[4..20]) != ShellLinkId
                || (flags & 0x02) == 0 || (flags & 0x1300) != 0)
                return null;

            dynamic shortcut = shell.CreateShortcut(link);
            string target;
            try { target = Environment.ExpandEnvironmentVariables((string)shortcut.TargetPath); }
            finally { Marshal.FinalReleaseComObject(shortcut); }
            if (target.Length < 3 || !char.IsAsciiLetter(target[0]) || target[1..3] != @":\")
                return null;
            var drive = new DriveInfo(target[..3]);
            if (drive.DriveType != DriveType.Fixed || !drive.IsReady) return null;

            try { _ = File.GetAttributes(target); return null; }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return target; }
        }
        catch (Exception ex) when (DiskTools.FileError(ex) || ex is COMException or ArgumentException) { return null; }
    }

    internal static int RecycleShortcuts(IEnumerable<ShortcutIssue> selected)
    {
        var current = FindShortcuts().ToDictionary(issue => issue.Link, DiskTools.Paths);
        int deleted = 0;
        foreach (var item in selected)
        {
            if (!current.TryGetValue(item.Link, out var checkedItem) || !DiskTools.Paths.Equals(item.Target, checkedItem.Target)
                || !DiskTools.PlainPath(item.Link))
                continue;
            try
            {
                FileSystem.DeleteFile(item.Link, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                deleted++;
            }
            catch (Exception ex) when (DiskTools.FileError(ex) || ex is OperationCanceledException) { }
        }
        return deleted;
    }
}

internal sealed record ShortcutIssue(string Link, string Target);
