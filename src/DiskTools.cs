using System.Globalization;
using System.IO;
using System.Security;

namespace PCClear;

internal static class DiskTools
{
    internal static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");
    internal static readonly string SystemDrive = Path.GetPathRoot(Environment.SystemDirectory)!;
    internal static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;

    internal static string Bytes(long size, string precision = "0.#")
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = size;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return $"{value.ToString(unit > 0 ? precision : "0", Russian)}\u00A0{units[unit]}";
    }

    internal static string Number(long count) => count.ToString("N0", Russian);

    internal static bool FileError(Exception ex) => ex is IOException or UnauthorizedAccessException or SecurityException;

    internal static string? NormalizeLocalPath(string? path)
    {
        if (path is not { Length: >= 3 } || !char.IsAsciiLetter(path[0])
            || path[1] != ':' || path[2] is not ('\\' or '/'))
            return null;
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
        catch (Exception ex) when (FileError(ex) || ex is ArgumentException or NotSupportedException) { return null; }
    }

    internal static DriveChoice[] Drives() =>
        DriveInfo.GetDrives().Where(drive => drive.DriveType is DriveType.Fixed or DriveType.Removable && drive.IsReady)
            .Select(drive => new DriveChoice(drive.Name, ReadLabel(drive))).ToArray();

    private static string ReadLabel(DriveInfo drive)
    {
        try { return drive.VolumeLabel; }
        catch (Exception ex) when (FileError(ex)) { return ""; }
    }

    internal static bool Within(string parent, string path)
    {
        var relative = Path.GetRelativePath(parent, path);
        return relative != "." && relative != ".." && !relative.StartsWith(@"..\", StringComparison.Ordinal)
            && !Path.IsPathRooted(relative);
    }

    internal static bool PlainPath(string path)
    {
        try
        {
            var current = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            while (current is not null)
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    return false;
                current = Path.GetDirectoryName(current);
            }
            return true;
        }
        catch (Exception ex) when (FileError(ex)) { return false; }
    }

    internal static IEnumerable<FileSystemInfo> Entries(DirectoryInfo folder, Action skipped, CancellationToken token = default)
    {
        IEnumerator<FileSystemInfo>? entries = null;
        try { entries = folder.EnumerateFileSystemInfos().GetEnumerator(); }
        catch (Exception ex) when (FileError(ex)) { skipped(); }
        if (entries is null) yield break;
        using (entries)
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                FileSystemInfo entry;
                try
                {
                    if (!entries.MoveNext()) break;
                    entry = entries.Current;
                }
                catch (Exception ex) when (FileError(ex))
                {
                    skipped();
                    break;
                }
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) skipped();
                else yield return entry;
            }
        }
    }

    internal static IEnumerable<FileSystemInfo> Walk(DirectoryInfo root, Action skipped, CancellationToken token = default)
    {
        Stack<DirectoryInfo> folders = new();
        folders.Push(root);
        while (folders.TryPop(out var folder))
        {
            token.ThrowIfCancellationRequested();
            folder.Refresh();
            if (!folder.Exists || (folder.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                skipped();
                continue;
            }
            foreach (var entry in Entries(folder, skipped, token))
            {
                token.ThrowIfCancellationRequested();
                if (entry is DirectoryInfo directory) folders.Push(directory);
                yield return entry;
            }
        }
    }

    internal static string LocalData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    internal static CleanResult CleanTemporary(string localData, DateTime cutoff, bool remove = true)
    {
        if (string.IsNullOrWhiteSpace(localData) || !Path.IsPathFullyQualified(localData))
            throw new IOException("Папка данных пользователя недоступна.");

        string[] allowed = ["Temp", "D3DSCache", "CrashDumps", @"Microsoft\Windows\WER\ReportArchive", @"Microsoft\Windows\WER\ReportQueue"];
        return CleanFolders(allowed.Select(relative => Path.Combine(localData, relative)), cutoff, remove,
            Path.Combine(localData, "Temp"));
    }

    internal static CleanResult CleanFolders(IEnumerable<string> roots, DateTime cutoff, bool remove, string? tempRoot = null,
        CancellationToken token = default, Dictionary<string, FileStamp>? preview = null)
    {
        long bytes = 0, counted = 0, skipped = 0;
        foreach (string directory in roots.Distinct(Paths))
        {
            token.ThrowIfCancellationRequested();
            if (!Directory.Exists(directory)) continue;
            if (!PlainPath(directory))
            {
                skipped++;
                continue;
            }
            var root = new DirectoryInfo(directory);
            var entries = Entries(root, () => skipped++, token).Where(item =>
                !Paths.Equals(directory, tempRoot) || !Paths.Equals(item.Name, ".net"));
            foreach (var item in entries.SelectMany(item =>
                item is DirectoryInfo child ? Walk(child, () => skipped++, token) : [item]))
            {
                if (item is not FileInfo file) continue;
                try
                {
                    if (file.LastWriteTimeUtc >= cutoff || file.CreationTimeUtc >= cutoff) continue;
                    if (!Within(directory, file.FullName) || !PlainPath(file.FullName))
                    {
                        skipped++;
                        continue;
                    }
                    file.Refresh();
                    if (!file.Exists || file.LastWriteTimeUtc >= cutoff || file.CreationTimeUtc >= cutoff) continue;
                    if ((file.Attributes & (FileAttributes.ReparsePoint | FileAttributes.ReadOnly | FileAttributes.System)) != 0)
                    {
                        skipped++;
                        continue;
                    }
                    long length = file.Length;
                    if (remove)
                    {
                        using var unusedByApps = File.OpenHandle(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Delete);
                        file.Refresh();
                        if (!file.Exists || file.CreationTimeUtc >= cutoff || file.LastWriteTimeUtc >= cutoff ||
                            preview != null && (!preview.TryGetValue(file.FullName, out var stamp) || stamp != FileStamp.Of(file)))
                        {
                            skipped++;
                            continue;
                        }
                        length = file.Length;
                        file.Delete();
                    }
                    else if (preview != null) preview[file.FullName] = FileStamp.Of(file);
                    bytes += length;
                    counted++;
                }
                catch (Exception ex) when (FileError(ex)) { skipped++; }
            }
        }
        return new CleanResult(bytes, counted, skipped);
    }
}

internal sealed record DriveChoice(string Root, string Volume)
{
    public string ShortLabel => Root[..2];
    public string Label => $"{ShortLabel}  •  {(string.IsNullOrWhiteSpace(Volume) ? "Локальный диск" : Volume)}";
}

internal readonly record struct FileStamp(long Size, DateTime Written, DateTime Created)
{
    internal static FileStamp Of(FileInfo file) => new(file.Length, file.LastWriteTimeUtc, file.CreationTimeUtc);
}

internal sealed record CleanResult(long Bytes, long Files, long Skipped);
