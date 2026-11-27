using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;

namespace PCClear;

internal enum ProfilePathState { Present, Missing, WrongType, AccessDenied, External, Link, Unavailable }

internal sealed record ProfileFinding(string Name, string? Path, ProfilePathState State, bool CanCreate = false, bool Redirected = false)
{
    public string Status => State switch
    {
        ProfilePathState.Present => Redirected ? "Доступна · путь изменён" : "Доступно",
        ProfilePathState.Missing when CanCreate => "Можно создать",
        ProfilePathState.Missing when Redirected => "Изменённый путь отсутствует",
        ProfilePathState.Missing => "Отсутствует",
        ProfilePathState.WrongType => "Другой тип объекта",
        ProfilePathState.AccessDenied => "Нет доступа",
        ProfilePathState.External => "Внешний или сетевой путь",
        ProfilePathState.Link => "Путь через ссылку",
        _ => "Не удалось проверить"
    };
}

internal sealed record ProfileReport(ProfileFinding[] Findings, string Summary, string Events, int EventCount);
internal sealed record ProfileRepairResult(int Created, int Skipped);

internal static class ProfileHealth
{
    private const string ProfileListKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList";
    private const uint DontVerify = 0x4000;
    private const uint DefaultPath = 0x400;
    private const uint TemporaryProfile = 1;
    private const uint MandatoryProfile = 4;

    private static readonly Guid ProfileId = new("5E6C858F-0E22-4760-9AFE-EA3317B67173");
    private static readonly Guid LocalAppDataId = new("F1B32785-6FBA-4FCF-9D55-7B8E7F157091");
    private static readonly Guid RoamingAppDataId = new("3EB685DB-65F9-4CF6-A03A-E3EF65729F3D");
    private static readonly (Guid Id, string Name, string Leaf)[] StandardFolders =
    [
        (new("B4BFCC3A-DB2C-424C-B029-7FE99A87C641"), "Рабочий стол", "Desktop"),
        (new("FDD39AD0-238F-46AF-ADB4-6C85480369C7"), "Документы", "Documents"),
        (new("374DE290-123F-4565-9164-39C4925E467B"), "Загрузки", "Downloads"),
        (new("33E28130-4E1E-4676-835A-98395C3BC3BB"), "Изображения", "Pictures"),
        (new("4BD8D571-6D19-48D3-BE97-422220080E43"), "Музыка", "Music"),
        (new("18989B1D-99B5-455B-841C-AB7C74E4DDFC"), "Видео", "Videos")
    ];

    internal static ProfileReport Read()
    {
        var (findings, summary, _) = Inspect();
        var (events, count) = ReadEvents();
        return new ProfileReport(findings, summary, events, count);
    }

    private static (ProfileFinding[] Findings, string Summary, string? RepairRoot) Inspect()
    {
        using var identity = WindowsIdentity.GetCurrent();
        string sid = identity.User?.Value ?? "";
        string? activePath = SystemTools.KnownFolderPath(ProfileId, DontVerify) ??
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify);
        string? active = DiskTools.NormalizeLocalPath(activePath);
        bool flagsKnown = GetProfileType(out uint flags);
        var activeState = CheckPath(activePath);
        var hivePath = active is null ? null : Path.Combine(active, "NTUSER.DAT");
        var hiveState = CheckPath(hivePath, directory: false);
        string? localData = SystemTools.KnownFolderPath(LocalAppDataId, DontVerify);
        string? roamingData = SystemTools.KnownFolderPath(RoamingAppDataId, DontVerify);
        var localState = CheckPath(localData);
        var roamingState = CheckPath(roamingData);

        bool registrationsRead = false, hasBackup = false;
        string? registered = null, backup = null, profileDirectory = null;
        List<ProfileFinding> otherProfiles = [];
        try
        {
            using var registry = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var profiles = registry.OpenSubKey(ProfileListKey);
            if (profiles is not null)
            {
                profileDirectory = profiles.GetValue("ProfilesDirectory") as string;
                if (sid.Length > 0)
                {
                    using var profile = profiles.OpenSubKey(sid);
                    using var saved = profiles.OpenSubKey(sid + ".bak");
                    registered = profile?.GetValue("ProfileImagePath") as string;
                    hasBackup = saved is not null;
                    backup = saved?.GetValue("ProfileImagePath") as string;
                    registrationsRead = true;
                }

                foreach (var name in profiles.GetSubKeyNames())
                {
                    if (name.Equals(sid, StringComparison.OrdinalIgnoreCase) ||
                        name.Equals(sid + ".bak", StringComparison.OrdinalIgnoreCase) ||
                        !name.StartsWith("S-1-5-21-", StringComparison.OrdinalIgnoreCase) &&
                        !name.StartsWith("S-1-12-1-", StringComparison.OrdinalIgnoreCase))
                        continue;
                    using var entry = profiles.OpenSubKey(name);
                    string? path = entry?.GetValue("ProfileImagePath") as string;
                    var state = CheckPath(path);
                    if (state is ProfilePathState.Missing or ProfilePathState.WrongType)
                        otherProfiles.Add(new ProfileFinding("Другой профиль", path, state));
                }
            }
        }
        catch (Exception ex) when (DiskTools.FileError(ex)) { }

        string? registeredLocal = DiskTools.NormalizeLocalPath(registered);
        bool temporary = flagsKnown && (flags & TemporaryProfile) != 0;
        bool mounted = active is not null && registrationsRead && DiskTools.Paths.Equals(active, registeredLocal);
        bool profileHealthy = flagsKnown && (flags & (TemporaryProfile | MandatoryProfile)) == 0 &&
            mounted && !hasBackup && activeState == ProfilePathState.Present && hiveState == ProfilePathState.Present &&
            localState == ProfilePathState.Present && roamingState == ProfilePathState.Present && DiskTools.PlainPath(active!);
        string? repairRoot = profileHealthy ? active : null;

        List<ProfileFinding> findings =
        [
            new("Текущий профиль", activePath, activeState),
            new("Настройки профиля", hivePath, hiveState),
            new("Локальные данные программ", localData, localState),
            new("Перемещаемые данные программ", roamingData, roamingState)
        ];
        if (profileDirectory is not null)
            findings.Add(new ProfileFinding("Папка профилей Windows", profileDirectory, CheckPath(profileDirectory)));
        if (!mounted)
            findings.Add(new ProfileFinding("Профиль по данным Windows", registered, CheckPath(registered)));
        if (hasBackup)
            findings.Add(new ProfileFinding("Резервная запись профиля", backup, CheckPath(backup)));
        findings.AddRange(otherProfiles.DistinctBy(finding => finding.Path, DiskTools.Paths));

        foreach (var folder in StandardFolders)
        {
            string? path = SystemTools.KnownFolderPath(folder.Id, DontVerify);
            string? defaultLocation = SystemTools.KnownFolderPath(folder.Id, DontVerify | DefaultPath);
            string? expected = active is null ? null : Path.Combine(active, folder.Leaf);
            findings.Add(InspectStandardFolder(folder.Name, path, expected, defaultLocation, repairRoot));
        }
        var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        findings.Add(new ProfileFinding("Проводник Windows", explorer, CheckPath(explorer, directory: false)));

        string summary = temporary
            ? "Windows загрузила временный профиль. Сохраните открытые файлы вне него и проверьте исходный профиль."
            : activeState == ProfilePathState.Missing || mounted && hiveState == ProfilePathState.Missing
                ? "Не найдена папка профиля или файл его настроек. Проверьте корзину и резервные копии."
                : !profileHealthy
                    ? "Условия для создания папок не подтверждены. Проверьте путь профиля и события Windows."
                    : findings.Any(finding => finding.CanCreate)
                        ? "Найдены отсутствующие стандартные папки. Их можно создать заново."
                        : findings.All(finding => finding.State == ProfilePathState.Present)
                            ? "Проверенные папки и файлы доступны."
                            : "Некоторые расположения требуют проверки. Подробности есть в списке путей и в событиях Windows.";
        return (findings.ToArray(), summary, repairRoot);
    }

    internal static ProfileFinding InspectStandardFolder(string name, string? path, string? expected, string? defaultLocation, string? repairRoot)
    {
        var state = CheckPath(path);
        string? normalized = DiskTools.NormalizeLocalPath(path);
        bool standard = normalized is not null && DiskTools.Paths.Equals(normalized, expected) &&
            DiskTools.Paths.Equals(normalized, DiskTools.NormalizeLocalPath(defaultLocation));
        return new ProfileFinding(name, path, state, state == ProfilePathState.Missing && standard &&
            repairRoot is not null && DiskTools.Paths.Equals(Path.GetDirectoryName(normalized!), repairRoot),
            Redirected: !standard && !string.IsNullOrWhiteSpace(path));
    }

    internal static ProfileRepairResult Repair(ProfileFinding[] requested)
    {
        var (findings, _, root) = Inspect();
        int created = 0;
        if (root is not null)
        {
            foreach (var item in requested)
            {
                var current = findings.FirstOrDefault(finding => finding.CanCreate &&
                    finding.Name == item.Name && DiskTools.Paths.Equals(finding.Path, item.Path));
                if (current is not null && CreateVerifiedFolder(root, current)) created++;
            }
        }
        return new ProfileRepairResult(created, requested.Length - created);
    }

    internal static bool CreateVerifiedFolder(string root, ProfileFinding finding)
    {
        string? path = DiskTools.NormalizeLocalPath(finding.Path);
        if (!finding.CanCreate || path is null || !DiskTools.Paths.Equals(Path.GetDirectoryName(path), root) ||
            !StandardFolders.Any(folder => DiskTools.Paths.Equals(folder.Leaf, Path.GetFileName(path))) ||
            !DiskTools.PlainPath(root) || CheckPath(path) != ProfilePathState.Missing)
            return false;
        try
        {
            Directory.CreateDirectory(path);
            return DiskTools.PlainPath(path);
        }
        catch (Exception ex) when (DiskTools.FileError(ex)) { return false; }
    }

    internal static ProfilePathState CheckPath(string? path, bool directory = true)
    {
        if (string.IsNullOrWhiteSpace(path)) return ProfilePathState.Unavailable;
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) return ProfilePathState.External;
        string? local = DiskTools.NormalizeLocalPath(path);
        if (local is null) return ProfilePathState.Unavailable;
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(local)!);
            if (drive.DriveType is DriveType.Network or DriveType.Removable or DriveType.CDRom)
                return ProfilePathState.External;
            if (!drive.IsReady) return ProfilePathState.Unavailable;
            var attributes = File.GetAttributes(local);
            if ((attributes & FileAttributes.ReparsePoint) != 0) return ProfilePathState.Link;
            bool isDirectory = (attributes & FileAttributes.Directory) != 0;
            return isDirectory == directory ? ProfilePathState.Present : ProfilePathState.WrongType;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return ProfilePathState.Missing; }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException) { return ProfilePathState.AccessDenied; }
        catch (Exception ex) when (DiskTools.FileError(ex) || ex is ArgumentException) { return ProfilePathState.Unavailable; }
    }

    private static (string Text, int Count) ReadEvents()
    {
        const string query = """
            *[System[TimeCreated[timediff(@SystemTime) <= 1209600000] and
                ((Provider[@Name='Application Error'] and EventID=1000) or
                 (Provider[@Name='Application Hang'] and EventID=1002) or
                 (Provider[@Name='Microsoft-Windows-User Profiles Service'] and (Level=2 or Level=3) and EventID!=1530))]]
            """;
        List<string> entries = [];
        try
        {
            using var reader = new EventLogReader(new EventLogQuery("Application", PathType.LogName, query) { ReverseDirection = true });
            for (int i = 0; i < 750 && entries.Count < 20; i++)
            {
                using var entry = reader.ReadEvent();
                if (entry is null) break;
                bool profile = entry.ProviderName == "Microsoft-Windows-User Profiles Service";
                if (!profile && !IsExplorerEvent(entry.Properties.FirstOrDefault()?.Value as string))
                    continue;
                string time = entry.TimeCreated?.ToString("g", DiskTools.Russian) ?? "Время неизвестно";
                string source = profile ? "Служба профилей" : "Проводник Windows";
                string? description = null;
                try { description = entry.FormatDescription(); }
                catch (EventLogException) { }
                if (string.IsNullOrWhiteSpace(description))
                    description = string.Join(" · ", entry.Properties.Select(property => Convert.ToString(property.Value, CultureInfo.InvariantCulture))
                        .Where(value => !string.IsNullOrWhiteSpace(value)).Take(6));
                entries.Add($"{time} · {source} · событие {entry.Id}\n{description?.Trim()}".TrimEnd());
            }
        }
        catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            entries.Add("Журнал «Приложение» прочитан не полностью. Проверьте доступ к журналу Windows.");
            return (string.Join("\n\n", entries), entries.Count - 1);
        }
        return (entries.Count == 0 ? "В проверенных записях за 14 дней события Проводника и ошибки службы профилей не найдены."
            : string.Join("\n\n", entries), entries.Count);
    }

    internal static bool IsExplorerEvent(string? application) =>
        application is not null && Path.GetFileName(application).Equals("explorer.exe", StringComparison.OrdinalIgnoreCase);

    [DllImport("userenv.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProfileType(out uint flags);
}
