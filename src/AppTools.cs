using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Media;
using Microsoft.VisualBasic.FileIO;
using Microsoft.Win32;

namespace PCClear;

internal static partial class AppTools
{
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";
    private static readonly RegistryHive[] Hives = [RegistryHive.CurrentUser, RegistryHive.LocalMachine];
    private static readonly RegistryView[] Views = [RegistryView.Registry64, RegistryView.Registry32];

    internal static InstalledApp[] Installed() => ReadInstalled(includeDetails: true);

    private static InstalledApp[] ReadInstalled(bool includeDetails)
    {
        var apps = new List<InstalledApp>();
        string[]? steamLibraries = null;
        var icons = new Dictionary<string, ImageSource?>(DiskTools.Paths);
        foreach (var hive in Hives)
        foreach (var view in Views)
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var list = root.OpenSubKey(UninstallKey);
            if (list is null) continue;
            foreach (var keyName in list.GetSubKeyNames())
            {
                try
                {
                    using var entry = list.OpenSubKey(keyName);
                    if (entry is null || Read(entry, "DisplayName") is not { Length: > 0 } name
                        || entry.GetValue("SystemComponent") is 1 || entry.GetValue("ParentKeyName") is string)
                        continue;
                    var command = Read(entry, "UninstallString");
                    if (entry.GetValue("NoRemove") is 1) command = "";
                    long size = 0;
                    DateTimeOffset? lastPlayed = null;
                    ImageSource? icon = null;
                    string location = Read(entry, "InstallLocation");
                    if (includeDetails)
                    {
                        uint steamId = SteamSizes.AppId(keyName);
                        if (steamId == 0)
                            size = entry.GetValue("EstimatedSize") is int kb ? (long)(uint)kb * 1024 : 0;
                        else
                            (size, lastPlayed) = SteamSizes.ReadInstallation(steamId, steamLibraries ??= SteamSizes.Libraries(), location);
                        string iconPath = Read(entry, "DisplayIcon");
                        if (!icons.TryGetValue(iconPath, out icon))
                            icons[iconPath] = icon = AppIcons.FromRegistration(iconPath);
                    }
                    apps.Add(new InstalledApp(hive, view, keyName, name, Read(entry, "Publisher"),
                        Read(entry, "DisplayVersion"), location, command,
                        entry.GetValue("WindowsInstaller") is 1, size) { Icon = icon, LastPlayed = lastPlayed });
                }
                catch (Exception ex) when (DiskTools.FileError(ex)) { }
            }
        }

        return apps.DistinctBy(app => (app.Hive, app.Key.ToUpperInvariant(), app.Name.ToUpperInvariant(),
                app.Version, app.Command, app.InstallLocation))
            .OrderBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private static string Read(RegistryKey key, string name) => (key.GetValue(name) as string ?? "").Trim();

    internal static bool StillInstalled(InstalledApp app)
    {
        using var root = RegistryKey.OpenBaseKey(app.Hive, app.View);
        using var key = root.OpenSubKey($@"{UninstallKey}\{app.Key}");
        return key is not null;
    }

    internal static bool RegistrationMatches(InstalledApp app)
    {
        using var root = RegistryKey.OpenBaseKey(app.Hive, app.View);
        using var key = root.OpenSubKey($@"{UninstallKey}\{app.Key}");
        return key is not null && key.GetValue("NoRemove") is not 1 && app.Name == Read(key, "DisplayName")
            && app.Command == Read(key, "UninstallString") && app.IsMsi == (key.GetValue("WindowsInstaller") is 1);
    }

    [GeneratedRegex("""^"(?<exe>[^"]+\.exe)"(?:\s+(?<args>.*))?$|^(?<exe>[^"].*?\.exe)(?:\s+(?<args>.*))?$""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CommandPattern();

    [GeneratedRegex(@"\{[\da-f]{8}-(?:[\da-f]{4}-){3}[\da-f]{12}\}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ProductCodePattern();

    [GeneratedRegex(@"\s+\((?:x64|x86|arm64|32[- ]bit(?: x86)?|64[- ]bit(?: x64)?|user|all users)\)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ArchitectureSuffix();

    internal static ProcessStartInfo? UninstallCommand(InstalledApp app)
    {
        if (string.IsNullOrEmpty(app.Command)) return null;
        var match = CommandPattern().Match(Environment.ExpandEnvironmentVariables(app.Command));
        if (!match.Success) return null;
        string exe = match.Groups["exe"].Value;
        string args = match.Groups["args"].Value;

        if (app.IsMsi || DiskTools.Paths.Equals(Path.GetFileName(exe), "msiexec.exe"))
        {
            string productCode = Guid.TryParseExact(app.Key, "B", out var id)
                ? id.ToString("B")
                : ProductCodePattern().Match(args).Value;
            if (!Guid.TryParseExact(productCode, "B", out _)) return null;
            return new ProcessStartInfo(SystemTools.SystemFile("msiexec.exe"), $"/x {productCode} /norestart")
            {
                UseShellExecute = true,
                WorkingDirectory = Environment.SystemDirectory
            };
        }
        if (exe.StartsWith(@"\\", StringComparison.Ordinal) || !Path.IsPathFullyQualified(exe) || !File.Exists(exe))
            return null;

        // Never open a terminal to execute an application's registered uninstall script.
        if (Path.GetFileName(exe).ToLowerInvariant() is "cmd.exe" or "powershell.exe" or "pwsh.exe"
            or "wt.exe" or "conhost.exe" or "cscript.exe" or "windowsterminal.exe") return null;
        return new ProcessStartInfo(exe, args)
        {
            UseShellExecute = true,
            WorkingDirectory = Path.GetDirectoryName(exe)!
        };
    }

    internal static Leftover[] FindLeftovers(InstalledApp deleted)
    {
        if (StillInstalled(deleted) || !ValidLeaf(deleted.Name)) return [];

        var otherApps = ReadInstalled(includeDetails: false);
        var existingNames = otherApps.SelectMany(app => MatchingNames(app.Name)).ToHashSet(DiskTools.Paths);
        var names = MatchingNames(deleted.Name).Where(name => !existingNames.Contains(name)).ToArray();
        if (names.Length == 0) return [];
        var found = new List<Leftover>();
        bool publisherOk = ValidLeaf(deleted.Publisher) && !names.Contains(deleted.Publisher, DiskTools.Paths);
        var local = DiskTools.LocalData;
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string[] programs =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            string.IsNullOrEmpty(local) ? "" : Path.Combine(local, "Programs")
        ];
        var otherFolders = otherApps.Select(app => Normalize(app.InstallLocation)).Where(path => path is not null).ToArray();
        string? install = Normalize(deleted.InstallLocation);

        void Folder(string path)
        {
            if (!path.StartsWith(@"\\", StringComparison.Ordinal) && Directory.Exists(path) && DiskTools.PlainPath(path) && !otherFolders.Any(other =>
                DiskTools.Paths.Equals(path, other) || DiskTools.Within(path, other!) || DiskTools.Within(other!, path)))
                found.Add(new Leftover("Папка", path, path));
        }

        if (install is not null && names.Contains(Path.GetFileName(install), DiskTools.Paths)
            && programs.Any(root => !string.IsNullOrWhiteSpace(root) && DiskTools.Within(root, install)))
            Folder(install);

        foreach (var root in new[] { local, roaming, Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData) })
        {
            if (string.IsNullOrEmpty(root)) continue;
            foreach (string name in names)
            {
                Folder(Path.Combine(root, name));
                if (publisherOk) Folder(Path.Combine(root, deleted.Publisher, name));
            }
        }

        foreach (var hive in Hives)
        foreach (var view in hive == RegistryHive.CurrentUser ? [RegistryView.Registry64] : Views)
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            void Registry(string path)
            {
                try
                {
                    using var key = root.OpenSubKey(path);
                    if (key is null) return;
                    string name = hive == RegistryHive.CurrentUser ? "HKCU" : "HKLM";
                    string suffix = hive == RegistryHive.LocalMachine ? view == RegistryView.Registry32 ? " (32 бит)" : " (64 бит)" : "";
                    found.Add(new Leftover("Ключ реестра", $@"{name}\{path}{suffix}", $@"{name}\{path}", hive, view));
                }
                catch (Exception ex) when (DiskTools.FileError(ex)) { }
            }
            foreach (string name in names)
            {
                Registry($@"Software\{name}");
                if (publisherOk) Registry($@"Software\{deleted.Publisher}\{name}");
            }
        }
        return found.DistinctBy(x => x.Label, DiskTools.Paths).ToArray();
    }

    private static IEnumerable<string> MatchingNames(string name)
    {
        if (ValidLeaf(name)) yield return name;
        string shortened = ArchitectureSuffix().Replace(name, "");
        if (shortened != name && ValidLeaf(shortened)) yield return shortened;
    }

    private static bool ValidLeaf(string name) =>
        name.Length > 2 && name.IndexOfAny(Path.GetInvalidFileNameChars()) == -1 && name[^1] != '.'
        && !new[] { "Microsoft", "Windows", "Classes", "Policies", "Clients", "RegisteredApplications",
            "Packages", "Programs", "Temp", "Apps", "Application Data", "Package Cache", "WOW6432Node", "PC Clear" }.Contains(name, DiskTools.Paths);

    private static string? Normalize(string location)
    {
        location = Environment.ExpandEnvironmentVariables(location.Trim('"', ' '));
        if (!Path.IsPathFullyQualified(location) || location.StartsWith(@"\\", StringComparison.Ordinal)) return null;
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(location)); }
        catch (Exception ex) when (DiskTools.FileError(ex) || ex is ArgumentException or NotSupportedException) { return null; }
    }

    internal static string BackupFolder => Path.Combine(DiskTools.LocalData, "PC Clear", "RegistryBackups");

    internal static async Task<RemovalResult> RemoveLeftovers(InstalledApp app, Leftover[] selected)
    {
        var current = FindLeftovers(app).ToHashSet();
        int deleted = 0, backups = 0;
        foreach (var item in selected)
        {
            if (!current.Contains(item) || StillInstalled(app)) continue;
            try
            {
                if (item.Hive is null)
                {
                    bool skip = false;
                    foreach (var _ in DiskTools.Walk(new DirectoryInfo(item.Path), () => skip = true))
                    {
                        if (skip) break;
                    }
                    if (skip || !DiskTools.PlainPath(item.Path)) continue;
                    FileSystem.DeleteDirectory(item.Path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                }
                else
                {
                    if (string.IsNullOrEmpty(DiskTools.LocalData) || !DiskTools.PlainPath(DiskTools.LocalData)) continue;
                    string storage = Path.GetDirectoryName(BackupFolder)!;
                    Directory.CreateDirectory(storage);
                    if (!DiskTools.PlainPath(storage)) continue;
                    Directory.CreateDirectory(BackupFolder);
                    if (!DiskTools.PlainPath(BackupFolder)) continue;
                    string hive = item.Hive == RegistryHive.CurrentUser ? "HKCU" : "HKLM";
                    string bitness = item.View == RegistryView.Registry32 ? "32" : "64";
                    string backup = Path.Combine(BackupFolder, $"{DateTime.Now:yyyyMMdd-HHmmss}-{hive}-{bitness}-{Guid.NewGuid():N}.reg");
                    string view = item.View == RegistryView.Registry32 ? "/reg:32" : "/reg:64";
                    int exported = await SystemTools.RunProcess(Reg(["export", item.Path, backup, view], false));
                    if (exported != 0 || !File.Exists(backup) || new FileInfo(backup).Length == 0) continue;
                    backups++;
                    if (StillInstalled(app)) continue;
                    int removed = await SystemTools.RunProcess(Reg(["delete", item.Path, "/f", view], item.Hive == RegistryHive.LocalMachine));
                    if (removed != 0) continue;
                }
                deleted++;
            }
            catch (Exception ex) when (DiskTools.FileError(ex)
                || ex is OperationCanceledException or System.ComponentModel.Win32Exception) { }
        }
        return new RemovalResult(deleted, selected.Length - deleted, backups);
    }

    private static ProcessStartInfo Reg(string[] args, bool elevate)
    {
        var start = new ProcessStartInfo(SystemTools.SystemFile("reg.exe"))
        {
            UseShellExecute = elevate,
            CreateNoWindow = !elevate,
            WindowStyle = ProcessWindowStyle.Hidden,
            Verb = elevate ? "runas" : "",
            WorkingDirectory = Environment.SystemDirectory
        };
        foreach (string arg in args) start.ArgumentList.Add(arg);
        return start;
    }
}

internal sealed record InstalledApp(RegistryHive Hive, RegistryView View, string Key, string Name, string Publisher,
    string Version, string InstallLocation, string Command, bool IsMsi, long Size)
{
    public ImageSource? Icon { get; init; }
    public DateTimeOffset? LastPlayed { get; init; }
    public string LastPlayedLabel => LastPlayed?.ToLocalTime().ToString("d", DiskTools.Russian) ?? "—";
    public string SizeLabel => Size == 0 ? "—" : DiskTools.Bytes(Size, "0.##");
    public string SizeSource => (SteamSizes.AppId(Key) != 0, Size > 0) switch
    {
        (true, true) => "Размер установленных файлов по данным Steam",
        (true, false) => "Данные об установке игры в Steam недоступны",
        (false, true) => "Оценка размера из реестра Windows",
        _ => "Данные о размере недоступны"
    };
}

internal sealed record Leftover(string Kind, string Label, string Path, RegistryHive? Hive = null, RegistryView View = RegistryView.Default);
internal sealed record RemovalResult(int Deleted, int Skipped, int Backups);
