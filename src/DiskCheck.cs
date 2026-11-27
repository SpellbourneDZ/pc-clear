using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace PCClear;

internal enum DiskCheckMode { Scan, Repair, Schedule, Optimize, CleanUpdates, EstimateUpdates, CleanDelivery, ReadStorage, RestorePoint, FlushDns }

internal static class DiskCheck
{
    private const string PipePrefix = "PCClear.disk.";
    internal const int WorkerError = 90;

    internal static async Task<int> RunAsync(string root, DiskCheckMode mode, IProgress<string> report)
    {
        var tool = mode is DiskCheckMode.EstimateUpdates or DiskCheckMode.CleanDelivery ? null : ToolStart(root, mode);
        using var identity = WindowsIdentity.GetCurrent();
        if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            return await (tool is null ? RunWindowsCacheAsync(root, mode, report.Report) : RunToolAsync(tool, report.Report));

        var security = new PipeSecurity();
        security.SetAccessRuleProtection(true, false);
        security.AddAccessRule(new PipeAccessRule(identity.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.Write | PipeAccessRights.ReadPermissions, AccessControlType.Allow));
        string pipeName = PipePrefix + Guid.NewGuid().ToString("N");
        using var pipe = NamedPipeServerStreamAcl.Create(pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 4096, 0, security);

        var start = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = Environment.SystemDirectory
        };
        foreach (var arg in new[] { "--disk-check-worker", pipeName, Environment.ProcessId.ToString(), root, mode.ToString() })
            start.ArgumentList.Add(arg);

        using var worker = Process.Start(start) ?? throw new IOException("Не удалось запустить операцию с правами администратора.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try { await pipe.WaitForConnectionAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            throw new IOException("Не удалось подключиться к служебному процессу проверки диска.");
        }

        if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint client) || client != (uint)worker.Id)
            throw new IOException("Подключился неизвестный процесс. Проверка прервана.");

        using var reader = new StreamReader(pipe, Encoding.UTF8);
        while (await reader.ReadLineAsync() is { } line) report.Report(line);
        await worker.WaitForExitAsync();
        return worker.ExitCode;
    }

    internal static async Task<int> ExecuteWorkerAsync(string[] args)
    {
        if (args is not [string pipeName, string parent, string root, string modeName]
            || !pipeName.StartsWith(PipePrefix, StringComparison.Ordinal)
            || !Guid.TryParseExact(pipeName.AsSpan(PipePrefix.Length), "N", out _)
            || !uint.TryParse(parent, out uint parentProcess) || parentProcess == 0
            || !Enum.TryParse(modeName, out DiskCheckMode mode) || mode.ToString() != modeName)
            return WorkerError;

        // The receiving UI may run without administrator rights.
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.Asynchronous,
            TokenImpersonationLevel.Anonymous);
        try { await pipe.ConnectAsync(15000); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException) { return WorkerError; }
        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint server) || server != parentProcess) return WorkerError;

        using var writer = TextWriter.Synchronized(new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true });
        try
        {
            return await (mode is DiskCheckMode.EstimateUpdates or DiskCheckMode.CleanDelivery ? RunWindowsCacheAsync(root, mode, writer.WriteLine)
                : RunToolAsync(ToolStart(root, mode), writer.WriteLine));
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            try { writer.WriteLine(ex.Message); }
            catch (IOException) { }
            return WorkerError;
        }
    }

    private static async Task<int> RunWindowsCacheAsync(string root, DiskCheckMode mode, Action<string> report)
    {
        if (!DiskTools.Paths.Equals(root, DiskTools.SystemDrive)) throw new ArgumentException("Выберите системный диск.");
        long? result = await Task.Run(() => mode == DiskCheckMode.CleanDelivery ? CleanupTools.DeliveryCache(remove: true)
            : CleanupTools.UpdatesEstimate());
        if (result is not long bytes) return WorkerError;
        report(bytes.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return 0;
    }

    internal static ProcessStartInfo ToolStart(string root, DiskCheckMode mode)
    {
        if (root.Length != 3 || !char.IsAsciiLetter(root[0]) || root[1..] != @":\")
            throw new ArgumentException("Выберите локальный диск.");
        if (mode is DiskCheckMode.ReadStorage or DiskCheckMode.RestorePoint or DiskCheckMode.FlushDns)
        {
            if (!DiskTools.Paths.Equals(root, DiskTools.SystemDrive)) throw new ArgumentException("Выберите системный диск.");
            if (mode == DiskCheckMode.ReadStorage) return WindowsDiagnostics.StorageCommand();
            if (mode == DiskCheckMode.RestorePoint)
                return HiddenPowerShell("""
                    $ErrorActionPreference = 'Stop'
                    $before = @(Get-ComputerRestorePoint -ErrorAction SilentlyContinue | ForEach-Object SequenceNumber)
                    Checkpoint-Computer -Description 'PC Clear' -RestorePointType MODIFY_SETTINGS -ErrorAction Stop
                    $after = @(Get-ComputerRestorePoint -ErrorAction SilentlyContinue | Where-Object {
                        $_.Description -eq 'PC Clear' -and $_.SequenceNumber -notin $before
                    })
                    if ($after.Count -gt 0) { 'PC_CLEAR_CREATED' }
                    """);
            var dns = HiddenTool("ipconfig.exe");
            dns.ArgumentList.Add("/flushdns");
            return dns;
        }
        var drive = new DriveInfo(root);
        if (!drive.IsReady || drive.DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new IOException("Диск недоступен.");

        if (mode == DiskCheckMode.CleanUpdates)
        {
            if (!DiskTools.Paths.Equals(root, DiskTools.SystemDrive)) throw new ArgumentException("Выберите системный диск.");
            var cleanup = HiddenTool("dism.exe");
            foreach (var option in new[] { "/Online", "/Cleanup-Image", "/StartComponentCleanup" })
                cleanup.ArgumentList.Add(option);
            return cleanup;
        }
        if (mode == DiskCheckMode.Optimize)
        {
            if (drive.DriveType != DriveType.Fixed) throw new IOException("Выберите несъёмный диск.");
            var optimize = HiddenTool("defrag.exe");
            foreach (var option in new[] { root[..2], "/O", "/U" }) optimize.ArgumentList.Add(option);
            return optimize;
        }

        if (mode == DiskCheckMode.Schedule && !CanSchedule(drive))
            throw new IOException("Проверку при запуске Windows можно запланировать для несъёмного диска NTFS.");

        var start = HiddenTool(mode == DiskCheckMode.Schedule ? "chkntfs.exe" : "chkdsk.exe");
        if (mode == DiskCheckMode.Schedule) start.ArgumentList.Add("/c");
        start.ArgumentList.Add(root[..2]);
        if (mode == DiskCheckMode.Repair) start.ArgumentList.Add("/f");
        if (mode == DiskCheckMode.Scan && drive.DriveFormat == "NTFS") start.ArgumentList.Add("/scan");
        return start;
    }

    internal static bool CanSchedule(DriveInfo drive)
    {
        try { return drive.DriveType == DriveType.Fixed && drive.IsReady && drive.DriveFormat == "NTFS"; }
        catch (Exception ex) when (DiskTools.FileError(ex)) { return false; }
    }

    internal static ProcessStartInfo HiddenTool(string tool)
    {
        var encoding = CodePagesEncodingProvider.Instance.GetEncoding((int)GetACP()) ?? Encoding.UTF8;
        return new ProcessStartInfo(SystemTools.SystemFile(tool))
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = encoding,
            StandardErrorEncoding = encoding,
            WorkingDirectory = Environment.SystemDirectory
        };
    }

    internal static ProcessStartInfo HiddenPowerShell(string script)
    {
        var start = HiddenTool(@"WindowsPowerShell\v1.0\powershell.exe");
        start.StandardOutputEncoding = Encoding.UTF8;
        start.StandardErrorEncoding = Encoding.UTF8;
        foreach (string arg in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-EncodedCommand",
            Convert.ToBase64String(Encoding.Unicode.GetBytes("[Console]::OutputEncoding = [System.Text.Encoding]::UTF8\n" + script)) })
            start.ArgumentList.Add(arg);
        return start;
    }

    internal static async Task<int> RunToolAsync(ProcessStartInfo start, Action<string> report)
    {
        using var tool = Process.Start(start) ?? throw new IOException("Не удалось запустить средство проверки Windows.");
        // Never approve dismount or boot scheduling through CHKDSK's localized prompt.
        tool.StandardInput.Close();

        async Task CopyAsync(StreamReader source)
        {
            while (await source.ReadLineAsync().ConfigureAwait(false) is { } line) report(line);
        }

        await Task.WhenAll(CopyAsync(tool.StandardOutput), CopyAsync(tool.StandardError), tool.WaitForExitAsync()).ConfigureAwait(false);
        return tool.ExitCode;
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetACP();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint process);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint process);
}
