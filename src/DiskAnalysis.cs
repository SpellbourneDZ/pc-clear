using System.Diagnostics;
using System.IO;

namespace PCClear;

internal static class DiskAnalysis
{
    private readonly record struct Work(DiskFolder Folder, DirectoryInfo? Directory, double Start, double End);

    internal static DiskFolder Scan(string path, IProgress<DiskScanProgress>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (!Directory.Exists(path) || !DiskTools.PlainPath(path))
            throw new IOException("Папка недоступна или является ссылкой.");

        var root = new DiskFolder(path, null);
        Stack<Work> pending = new();
        pending.Push(new Work(root, new DirectoryInfo(path), 0, 100));
        long files = 0;
        var interval = Stopwatch.StartNew();
        progress?.Report(new DiskScanProgress(0, 0));

        void Report(double position)
        {
            if (progress is null || interval.ElapsedMilliseconds < 150) return;
            progress.Report(new DiskScanProgress(Math.Clamp((int)position, 0, 99), files));
            interval.Restart();
        }

        while (pending.TryPop(out var work))
        {
            token.ThrowIfCancellationRequested();
            var folder = work.Folder;
            if (work.Directory is not { } directory)
            {
                folder.Parent?.IncludeTotals(folder);
                Report(work.End);
                continue;
            }

            // A branch gets part of its parent's range before the amount of work inside it is known.
            double childrenStart = work.Start + (work.End - work.Start) * .1;
            List<Work>? children = null;
            directory.Refresh();
            if (!directory.Exists || (directory.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                folder.Skipped++;
            }
            else
            {
                foreach (var entry in DiskTools.Entries(directory, () => folder.Skipped++, token))
                {
                    if (entry is DirectoryInfo child)
                    {
                        var snapshot = new DiskFolder(child.Name, folder);
                        folder.AddFolder(snapshot);
                        (children ??= []).Add(new Work(snapshot, child, 0, 0));
                    }
                    else if (entry is FileInfo file)
                    {
                        try
                        {
                            folder.AddFile(file.Name, file.Length);
                            files++;
                        }
                        catch (Exception ex) when (DiskTools.FileError(ex)) { folder.Skipped++; }
                    }
                    Report(work.Start);
                }
            }

            if (children is null)
            {
                folder.Parent?.IncludeTotals(folder);
                Report(work.End);
                continue;
            }

            pending.Push(work with { Directory = null });
            double step = (work.End - childrenStart) / children.Count;
            for (int i = children.Count - 1; i >= 0; i--)
            {
                token.ThrowIfCancellationRequested();
                pending.Push(children[i] with
                {
                    Start = childrenStart + step * i,
                    End = i == children.Count - 1 ? work.End : childrenStart + step * (i + 1)
                });
            }
            Report(childrenStart);
        }

        token.ThrowIfCancellationRequested();
        progress?.Report(new DiskScanProgress(100, files));
        return root;
    }
}

internal sealed class DiskFolder(string name, DiskFolder? parent)
{
    private readonly record struct FileEntry(string Name, long Size);
    internal const int LargestLimit = 100;
    private List<DiskFolder>? folders;
    private List<FileEntry>? files;
    private string? fullPath;

    internal string Name { get; } = name;
    internal DiskFolder? Parent { get; } = parent;
    internal string Path => fullPath ??= Parent is null ? Name : System.IO.Path.Combine(Parent.Path, Name);
    internal long Bytes { get; private set; }
    internal long FileCount { get; private set; }
    internal long Skipped { get; set; }
    internal IReadOnlyList<DiskFolder> Subfolders => folders ?? [];

    internal void AddFolder(DiskFolder folder) => (folders ??= []).Add(folder);

    internal void AddFile(string file, long size)
    {
        (files ??= []).Add(new FileEntry(file, size));
        Bytes += size;
        FileCount++;
    }

    internal void IncludeTotals(DiskFolder folder)
    {
        Bytes += folder.Bytes;
        FileCount += folder.FileCount;
        Skipped += folder.Skipped;
    }

    internal DiskRow[] Rows(bool largest, string? extension = null, CancellationToken token = default) =>
        largest ? LargestRows(extension, token) : Ordered(Children());

    internal IEnumerable<DiskRow> Children() => (folders ?? []).Select(child => Row(this, child.Name, child.Bytes, child))
        .Concat((files ?? []).Select(file => Row(this, file.Name, file.Size)));

    internal IEnumerable<(DiskFolder Directory, string Name, long Size)> EnumerateFiles(
        Func<DiskFolder, bool> include, CancellationToken token)
    {
        Stack<DiskFolder> pending = new();
        pending.Push(this);
        while (pending.TryPop(out var folder))
        {
            token.ThrowIfCancellationRequested();
            if (!include(folder)) continue;
            if (folder.folders is not null)
                foreach (var child in folder.folders) pending.Push(child);
            if (folder.files is null) continue;
            foreach (var file in folder.files)
            {
                token.ThrowIfCancellationRequested();
                yield return (folder, file.Name, file.Size);
            }
        }
    }

    private DiskRow[] LargestRows(string? extension, CancellationToken token)
    {
        PriorityQueue<DiskRow, long> largest = new();
        foreach (var file in EnumerateFiles(_ => true, token))
        {
            if (extension is not null && !DiskTools.Paths.Equals(extension, System.IO.Path.GetExtension(file.Name))) continue;
            if (largest.Count < LargestLimit)
                largest.Enqueue(Row(file.Directory, file.Name, file.Size), file.Size);
            else if (largest.TryPeek(out _, out long smallest) && file.Size > smallest)
                largest.EnqueueDequeue(Row(file.Directory, file.Name, file.Size), file.Size);
        }
        return Ordered(largest.UnorderedItems.Select(item => item.Element));
    }

    private DiskRow Row(DiskFolder directory, string item, long size, DiskFolder? child = null) =>
        new(directory, item, size, Bytes == 0 ? 0 : size * 100d / Bytes, child);

    private static DiskRow[] Ordered(IEnumerable<DiskRow> rows) => rows.OrderByDescending(row => row.Size)
        .ThenBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
}

internal sealed record DiskRow(DiskFolder Directory, string Name, long Size, double Share, DiskFolder? Folder)
{
    public string Path => System.IO.Path.Combine(Parent, Name);
    public string Parent => Directory.Path;
    public string SizeLabel => DiskTools.Bytes(Size);
    public bool IsFolder => Folder is not null;
}

internal readonly record struct DiskScanProgress(int Percent, long Files);
