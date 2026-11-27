using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Xml.Linq;
using Microsoft.Win32;

namespace PCClear;

internal sealed record StartupSource(string Label, RegistryHive Hive, RegistryView View, string? Folder, string Approval);

internal sealed record StartupEntry(StartupSource Source, string Name, string Command, RegistryValueKind Kind,
    bool Stored, bool WindowsDisabled, bool CanEdit, string Impact)
{
    public string Location => Source.Label;
    public string State => Stored ? "Отключено в PC Clear" : WindowsDisabled ? "Отключено в Windows" : "Включено";
}

internal static class StartupTools
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovalKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved";

    internal static StartupEntry[] Read()
    {
        StartupSource[] sources =
        [
            new("Текущий пользователь", RegistryHive.CurrentUser, RegistryView.Registry64, null, "Run"),
            new("Все пользователи", RegistryHive.LocalMachine, RegistryView.Registry64, null, "Run"),
            new("Все пользователи (32 бит)", RegistryHive.LocalMachine, RegistryView.Registry32, null, "Run32"),
            new("Личная папка автозагрузки", RegistryHive.CurrentUser, RegistryView.Registry64,
                Environment.GetFolderPath(Environment.SpecialFolder.Startup, Environment.SpecialFolderOption.DoNotVerify), "StartupFolder"),
            new("Общая папка автозагрузки", RegistryHive.LocalMachine, RegistryView.Registry64,
                Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup, Environment.SpecialFolderOption.DoNotVerify), "StartupFolder")
        ];
        var impacts = ReadImpacts();
        List<StartupEntry> entries = [];
        foreach (var source in sources)
        {
            try
            {
                using var hive = RegistryKey.OpenBaseKey(source.Hive, source.View);
                using var approvalHive = RegistryKey.OpenBaseKey(source.Hive, RegistryView.Registry64);
                using var approval = approvalHive.OpenSubKey($@"{ApprovalKey}\{source.Approval}");
                using var personal = Registry.CurrentUser.OpenSubKey($@"{ApprovalKey}\{source.Approval}");
                bool Disabled(string name) => new[] { approval, personal }.Any(key =>
                    key?.GetValue(name) is byte[] { Length: > 0 } state && state[0] is 3 or 7);
                if (source.Folder is null)
                {
                    using var active = hive.OpenSubKey(RunKey);
                    using var saved = hive.OpenSubKey(BackupKey(source));
                    bool canWrite = CanWrite(hive, source, active is not null);
                    string[] activeNames = active?.GetValueNames() ?? [];
                    AddRegistry(active, activeNames, false);
                    AddRegistry(saved, (saved?.GetValueNames() ?? []).Except(activeNames, DiskTools.Paths), true);

                    void AddRegistry(RegistryKey? key, IEnumerable<string> names, bool stored)
                    {
                        foreach (string name in names)
                        {
                            if (key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string command) continue;
                            var kind = key.GetValueKind(name);
                            string executable = command.TrimStart();
                            int extension = executable.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                            if (executable.StartsWith('"')) executable = executable.Split('"', 3)[1];
                            else if (extension >= 0) executable = executable[..(extension + 4)];
                            executable = Environment.ExpandEnvironmentVariables(executable);
                            string impact = impacts.TryGetValue(executable, out int delay) ? $"{delay} мс" : "—";
                            entries.Add(new StartupEntry(source, name, command, kind, stored, Disabled(name), canWrite, impact));
                        }
                    }
                }
                else if (!string.IsNullOrEmpty(source.Folder))
                {
                    var names = StartupFiles(source.Folder).ToArray();
                    bool canWrite = source.Hive == RegistryHive.CurrentUser || IsAdmin();
                    foreach (string file in names)
                        entries.Add(new StartupEntry(source, file, Path.Combine(source.Folder, file), RegistryValueKind.None,
                            false, Disabled(file), canWrite, "—"));
                    foreach (string file in StartupFiles(BackupFolder(source)).Except(names, DiskTools.Paths))
                        entries.Add(new StartupEntry(source, file, Path.Combine(source.Folder, file), RegistryValueKind.None,
                            true, Disabled(file), canWrite, "—"));
                }
            }
            catch (Exception ex) when (DiskTools.FileError(ex)) { }
        }
        return entries.OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private static IEnumerable<string> StartupFiles(string folder)
    {
        if (!Directory.Exists(folder) || !DiskTools.PlainPath(folder)) yield break;
        foreach (var item in DiskTools.Entries(new DirectoryInfo(folder), () => { }))
            if (item is FileInfo file && (file.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0)
                yield return file.Name;
    }

    private static bool CanWrite(RegistryKey hive, StartupSource source, bool exists)
    {
        if (!exists) return source.Hive == RegistryHive.CurrentUser || IsAdmin();
        try { using var key = hive.OpenSubKey(RunKey, writable: true); return key is not null; }
        catch (Exception ex) when (DiskTools.FileError(ex)) { return false; }
    }

    private static bool IsAdmin()
    {
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        return new System.Security.Principal.WindowsPrincipal(identity).IsInRole(
            System.Security.Principal.WindowsBuiltInRole.Administrator);
    }

    private static string BackupKey(StartupSource source) => $@"Software\PC Clear\Startup\{source.View}";

    private static string BackupFolder(StartupSource source) => Path.Combine(
        Environment.GetFolderPath(source.Hive == RegistryHive.CurrentUser ? Environment.SpecialFolder.LocalApplicationData
            : Environment.SpecialFolder.CommonApplicationData), "PC Clear", "StartupShortcuts");

    internal static void Toggle(StartupEntry entry)
    {
        if (!entry.CanEdit || entry.WindowsDisabled && !entry.Stored) throw new IOException("Измените состояние в параметрах Windows.");
        var source = entry.Source;
        if (source.Folder is null)
        {
            using var hive = RegistryKey.OpenBaseKey(source.Hive, source.View);
            using var active = hive.CreateSubKey(RunKey, writable: true);
            using var saved = hive.CreateSubKey(BackupKey(source), writable: true);
            MoveValue(entry.Stored ? saved : active, entry.Stored ? active : saved, entry);
            return;
        }

        string backup = BackupFolder(source);
        if (!DiskTools.PlainPath(source.Folder) || Path.GetFileName(entry.Name) != entry.Name)
            throw new IOException("Папка автозагрузки недоступна.");
        string ownerFolder = Path.GetDirectoryName(Path.GetDirectoryName(backup))!;
        if (!Path.IsPathFullyQualified(ownerFolder) || !DiskTools.PlainPath(ownerFolder))
            throw new IOException("Папка резервных копий недоступна.");
        string appData = Path.GetDirectoryName(backup)!;
        Directory.CreateDirectory(appData);
        if (!DiskTools.PlainPath(appData)) throw new IOException("Папка резервных копий недоступна.");
        Directory.CreateDirectory(backup);
        if (!DiskTools.PlainPath(backup)) throw new IOException("Папка резервных копий недоступна.");
        string savedFile = Path.Combine(backup, entry.Name);
        string original = Path.Combine(source.Folder, entry.Name);
        string fromPath = entry.Stored ? savedFile : original;
        if (!DiskTools.PlainPath(fromPath)) throw new IOException("Файл автозагрузки недоступен.");
        File.Move(fromPath, entry.Stored ? original : savedFile);
    }

    internal static void MoveValue(RegistryKey from, RegistryKey to, StartupEntry entry)
    {
        const RegistryValueOptions raw = RegistryValueOptions.DoNotExpandEnvironmentNames;
        if (!Equals(from.GetValue(entry.Name, null, raw), entry.Command) || from.GetValueKind(entry.Name) != entry.Kind)
            throw new IOException("Запись изменилась. Обновите список автозагрузки.");
        if (to.GetValue(entry.Name, null, raw) is { } previous &&
            (!Equals(previous, entry.Command) || to.GetValueKind(entry.Name) != entry.Kind))
            throw new IOException("Запись с таким именем уже существует.");
        to.SetValue(entry.Name, entry.Command, entry.Kind);
        to.Flush();
        from.DeleteValue(entry.Name, throwOnMissingValue: true);
    }

    private static Dictionary<string, int> ReadImpacts()
    {
        var delays = new Dictionary<string, int>(DiskTools.Paths);
        try
        {
            var query = new EventLogQuery("Microsoft-Windows-Diagnostics-Performance/Operational", PathType.LogName,
                "*[System[EventID=101]]") { ReverseDirection = true };
            using var reader = new EventLogReader(query);
            for (int i = 0; i < 150; i++)
            {
                using var record = reader.ReadEvent();
                if (record is null) break;
                var fields = XDocument.Parse(record.ToXml()).Descendants().Where(node => node.Name.LocalName == "Data").ToArray();
                var path = fields.FirstOrDefault(field => (string?)field.Attribute("Name") == "Path")?.Value;
                var time = fields.FirstOrDefault(field => (string?)field.Attribute("Name") == "DegradationTime")?.Value;
                if (!string.IsNullOrWhiteSpace(path) && int.TryParse(time, out int delay) && delay > 0) delays.TryAdd(path, delay);
            }
        }
        catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException or System.Xml.XmlException) { }
        return delays;
    }
}
