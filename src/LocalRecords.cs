using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PCClear;

internal enum JournalKind { Cleanup, Startup, RegistryBackup, Diagnosis, RestorePoint }

internal sealed record StartupUndo(string Name, StartupSource Source, string Fingerprint)
{
    internal static StartupUndo For(StartupEntry entry) => new(entry.Name, entry.Source, Hash(entry));
    internal bool Matches(StartupEntry entry) => entry.Stored && entry.CanEdit && entry.Source == Source &&
        DiskTools.Paths.Equals(entry.Name, Name) && Hash(entry) == Fingerprint;

    private static string Hash(StartupEntry entry) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{entry.Kind}\n{entry.Command}")));
}

internal sealed record JournalItem(DateTimeOffset Date, JournalKind Kind, string Title, string Details, long? FreeDelta, StartupUndo? Undo)
{
    public string DateLabel => Date.ToLocalTime().ToString("g", DiskTools.Russian);
    public string FreeLabel => FreeDelta is null ? "—" : LocalRecords.SignedBytes(FreeDelta.Value);
}

internal sealed record SnapshotFolder(string RelativePath, long Bytes, long Files, long Skipped);
internal sealed record DiskSnapshot(string Root, DateTimeOffset Date, SnapshotFolder[] Folders);
internal sealed record SnapshotChoice(string Path, DateTimeOffset Date)
{
    public string Label => Date.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss", DiskTools.Russian);
}

internal sealed record SnapshotChange(string Folder, long Before, long After, long Delta, string State)
{
    public string FolderLabel => Folder == "." ? "Итого по расположению" : Folder;
    public string BeforeLabel => DiskTools.Bytes(Before);
    public string AfterLabel => DiskTools.Bytes(After);
    public string DeltaLabel => LocalRecords.SignedBytes(Delta);
}

internal static class LocalRecords
{
    private const string JournalFolder = "History";
    private const string Format = "yyyyMMddHHmmssfffffff";
    private const string InterfaceModeFile = "interface-mode.txt";

    internal static bool ReadAdvancedInterface()
    {
        try
        {
            string file = Path.Combine(Storage("Settings"), InterfaceModeFile);
            return File.Exists(file) && DiskTools.PlainPath(file) && File.ReadAllText(file) == "advanced";
        }
        catch (Exception ex) when (DiskTools.FileError(ex)) { return false; }
    }

    internal static void SaveInterfaceMode(bool advanced)
    {
        try
        {
            string directory = Storage("Settings");
            string temp = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp");
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                using (var writer = new StreamWriter(stream))
                    writer.Write(advanced ? "advanced" : "simple");
                File.Move(temp, Path.Combine(directory, InterfaceModeFile), overwrite: true);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        catch (Exception ex) when (DiskTools.FileError(ex)) { }
    }

    internal static string SignedBytes(long bytes) => (bytes > 0 ? "+" : bytes < 0 ? "−" : "") + DiskTools.Bytes(Math.Abs(bytes));

    internal static bool Add(JournalKind kind, string title, string details, long? delta = null, StartupUndo? undo = null)
    {
        try
        {
            var date = DateTimeOffset.UtcNow;
            Save(Storage(JournalFolder), date, new JournalItem(date, kind, title, details, delta, undo));
            return true;
        }
        catch (Exception ex) when (DiskTools.FileError(ex) || ex is JsonException) { return false; }
    }

    internal static JournalItem[] Journal() => Directory.GetFiles(Storage(JournalFolder), "*.json")
        .OrderDescending(StringComparer.Ordinal).Take(300)
        .Select(Load<JournalItem>).OfType<JournalItem>().OrderByDescending(item => item.Date).ToArray();

    internal static SnapshotChoice[] Snapshots(string root) => Directory.GetFiles(Storage(SnapshotDirectory(root)), "*.json")
        .Select(path => DateTimeOffset.TryParseExact(Path.GetFileNameWithoutExtension(path).Split('-')[0], Format,
            CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) ? new SnapshotChoice(path, date) : null)
        .OfType<SnapshotChoice>().OrderByDescending(item => item.Date).ToArray();

    internal static DiskSnapshot Capture(DiskFolder root)
    {
        List<SnapshotFolder> rows = [];
        Stack<(DiskFolder Folder, string Relative)> pending = new();
        pending.Push((root, "."));
        while (pending.TryPop(out var item))
        {
            var folder = item.Folder;
            rows.Add(new SnapshotFolder(item.Relative, folder.Bytes, folder.FileCount, folder.Skipped));
            foreach (var child in folder.Subfolders)
                pending.Push((child, item.Relative == "." ? child.Name : Path.Combine(item.Relative, child.Name)));
        }
        return new DiskSnapshot(root.Path, DateTimeOffset.UtcNow, rows.ToArray());
    }

    internal static void SaveSnapshot(DiskSnapshot snapshot) =>
        Save(Storage(SnapshotDirectory(snapshot.Root)), snapshot.Date, snapshot);

    internal static DiskSnapshot ReadSnapshot(SnapshotChoice choice) =>
        Load<DiskSnapshot>(choice.Path) is { Folders: [{ RelativePath: "." }, ..] } snapshot
            ? snapshot : throw new IOException("Снимок повреждён или недоступен.");

    internal static SnapshotChange[] Compare(DiskSnapshot before, DiskSnapshot after)
    {
        if (!DiskTools.Paths.Equals(before.Root, after.Root)) throw new IOException("Выберите снимки одной папки или диска.");
        var old = before.Folders.ToDictionary(row => row.RelativePath, DiskTools.Paths);
        var next = after.Folders.ToDictionary(row => row.RelativePath, DiskTools.Paths);
        return old.Keys.Union(next.Keys, DiskTools.Paths).Select(path =>
        {
            old.TryGetValue(path, out var a);
            next.TryGetValue(path, out var b);
            long original = a?.Bytes ?? 0, current = b?.Bytes ?? 0;
            if (a is not null && b is not null && original == current && a.Files == b.Files) return null;
            string state = a is null ? "Новая" : b is null ? "Отсутствует в снимке" :
                current > original ? "Выросла" : current < original ? "Уменьшилась" : "Изменилось число файлов";
            return new SnapshotChange(path, original, current, current - original, state);
        }).OfType<SnapshotChange>()
            .OrderByDescending(item => Math.Abs(item.Delta)).ThenBy(item => item.Folder, DiskTools.Paths).ToArray();
    }

    private static string SnapshotDirectory(string root) =>
        Path.Combine("Snapshots", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root.ToUpperInvariant()))));

    private static string Storage(string subfolder)
    {
        if (DiskTools.NormalizeLocalPath(DiskTools.LocalData) is not { } local || !DiskTools.PlainPath(local))
            throw new IOException("Локальные данные пользователя недоступны.");
        string current = local;
        foreach (string folder in new[] { "PC Clear" }.Concat(subfolder.Split(Path.DirectorySeparatorChar)))
        {
            current = Path.Combine(current, folder);
            Directory.CreateDirectory(current);
            if (!DiskTools.PlainPath(current)) throw new IOException("Папка данных PC Clear недоступна.");
        }
        return current;
    }

    private static void Save<T>(string directory, DateTimeOffset date, T value)
    {
        string name = date.UtcDateTime.ToString(Format, CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N");
        string temp = Path.Combine(directory, name + ".tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                JsonSerializer.Serialize(stream, value);
            File.Move(temp, Path.Combine(directory, name + ".json"));
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static T? Load<T>(string path) where T : class
    {
        try
        {
            if (!DiskTools.PlainPath(path)) return null;
            using var stream = File.OpenRead(path);
            return JsonSerializer.Deserialize<T>(stream);
        }
        catch (Exception ex) when (DiskTools.FileError(ex) || ex is JsonException) { return null; }
    }
}
