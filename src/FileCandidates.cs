using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.VisualBasic.FileIO;
using Microsoft.Win32.SafeHandles;

namespace PCClear;

internal sealed record FileCandidate(string Path, long Bytes, DateTime Written, FileIdentity Identity, int Group = 0);
internal readonly record struct FileIdentity(uint Volume, ulong Index);

internal static class FileCandidates
{
    internal const long DuplicateMinimum = 1024 * 1024;
    private const long DownloadMinimum = 50L * 1024 * 1024;
    private const int ChunkSize = 65536;
    private static readonly HashSet<string> DownloadTypes = new(
        [".zip", ".rar", ".7z", ".tar", ".gz", ".iso", ".img", ".exe", ".msi", ".msix", ".cab"], DiskTools.Paths);

    private static readonly string[] Excluded = new[]
    {
        Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        DiskTools.LocalData
    }.Where(path => !string.IsNullOrWhiteSpace(path)).ToArray();

    internal static string? DownloadsFolder() => SystemTools.KnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"));

    private static bool UserArea(DiskFolder folder) =>
        !DiskTools.Paths.Equals(folder.Name, "$Recycle.Bin") &&
        !DiskTools.Paths.Equals(folder.Name, "System Volume Information") &&
        !DiskTools.Paths.Equals(folder.Name, "WindowsApps") &&
        !Excluded.Any(path => DiskTools.Paths.Equals(path, folder.Path) || DiskTools.Within(path, folder.Path));

    internal static FileCandidate[] Duplicates(DiskFolder root, IProgress<long>? progress, CancellationToken token)
    {
        var sizes = new Dictionary<long, List<(DiskFolder Directory, string Name, long Size)>>();
        foreach (var file in root.EnumerateFiles(UserArea, token))
        {
            if (file.Size < DuplicateMinimum) continue;
            if (!sizes.TryGetValue(file.Size, out var group)) sizes.Add(file.Size, group = []);
            group.Add(file);
        }

        List<FileCandidate[]> matches = [];
        var identities = new HashSet<FileIdentity>();
        long readCount = 0;
        var firstBlock = new byte[ChunkSize];
        var buffer = new byte[ChunkSize];
        foreach (var sameSize in sizes.Values)
        {
            token.ThrowIfCancellationRequested();
            if (sameSize.Count < 2) continue;
            var prefixes = new Dictionary<string, List<FileCandidate>>(StringComparer.Ordinal);
            foreach (var file in sameSize)
            {
                token.ThrowIfCancellationRequested();
                string path = Path.Combine(file.Directory.Path, file.Name);
                try
                {
                    using var stream = OpenFile(path, out var entry);
                    if (entry.Bytes != file.Size || !identities.Add(entry.Identity)) continue;
                    stream.ReadExactly(firstBlock);
                    string key = Convert.ToHexString(SHA256.HashData(firstBlock));
                    if (!prefixes.TryGetValue(key, out var group)) prefixes.Add(key, group = []);
                    group.Add(entry);
                    if (++readCount % 100 == 0) progress?.Report(readCount);
                }
                catch (Exception ex) when (DiskTools.FileError(ex)) { }
            }

            foreach (var candidates in prefixes.Values)
            {
                if (candidates.Count < 2) continue;
                var hashes = new Dictionary<string, List<FileCandidate>>(StringComparer.Ordinal);
                foreach (var candidate in candidates)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        using var stream = OpenFile(candidate.Path, out var current);
                        if (current != candidate) continue;
                        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                        int read;
                        while ((read = stream.Read(buffer)) != 0)
                        {
                            token.ThrowIfCancellationRequested();
                            hash.AppendData(buffer, 0, read);
                        }
                        string digest = Convert.ToHexString(hash.GetHashAndReset());
                        if (!hashes.TryGetValue(digest, out var equal)) hashes.Add(digest, equal = []);
                        equal.Add(candidate);
                    }
                    catch (Exception ex) when (DiskTools.FileError(ex)) { }
                }

                foreach (var equal in hashes.Values.Where(group => group.Count > 1))
                    matches.Add(equal.OrderBy(candidate => candidate.Path, DiskTools.Paths).ToArray());
            }
        }
        return matches.OrderByDescending(match => match[0].Bytes * (match.Length - 1))
            .SelectMany((match, index) => match.Select(file => file with { Group = index + 1 })).ToArray();
    }

    internal static FileCandidate[] OldDownloads(string root, DateTime cutoff, CancellationToken token)
    {
        if (!Directory.Exists(root) || !DiskTools.PlainPath(root)) return [];
        List<FileCandidate> found = [];
        foreach (var item in DiskTools.Walk(new DirectoryInfo(root), () => { }, token))
        {
            if (item is not FileInfo file || !DownloadTypes.Contains(file.Extension)) continue;
            try
            {
                if (file.LastWriteTimeUtc >= cutoff || file.Length < DownloadMinimum) continue;
                using var stream = OpenFile(file.FullName, out var entry);
                if (entry.Bytes >= DownloadMinimum && entry.Written < cutoff) found.Add(entry);
            }
            catch (Exception ex) when (DiskTools.FileError(ex)) { }
        }
        return found.OrderByDescending(item => item.Bytes).ToArray();
    }

    internal static (int Count, long Bytes) Recycle(FileCandidate[] all, FileCandidate[] selected)
    {
        int count = 0;
        long bytes = 0;
        var chosen = selected.Select(entry => entry.Path).ToHashSet(DiskTools.Paths);
        var survivors = all.Where(entry => entry.Group != 0 && !chosen.Contains(entry.Path)).ToLookup(entry => entry.Group);
        foreach (var target in selected)
        {
            try
            {
                using var guard = OpenFile(target.Path, out var current);
                if (current != (target with { Group = 0 })) continue;
                using var survivor = target.Group == 0 ? null : FindMatchingSurvivor(guard, survivors[target.Group]);
                if (target.Group != 0 && survivor is null) continue;
                guard.Close();
                if (!DiskTools.PlainPath(target.Path)) continue;
                FileSystem.DeleteFile(target.Path, UIOption.AllDialogs, RecycleOption.SendToRecycleBin);
                if (!File.Exists(target.Path))
                {
                    count++;
                    bytes += target.Bytes;
                }
            }
            catch (Exception ex) when (DiskTools.FileError(ex) || ex is OperationCanceledException) { }
        }
        return (count, bytes);
    }

    private static FileStream? FindMatchingSurvivor(FileStream target, IEnumerable<FileCandidate> survivors)
    {
        byte[] source = new byte[ChunkSize];
        byte[] other = new byte[ChunkSize];
        foreach (var expected in survivors)
        {
            FileStream? stream = null;
            bool keepOpen = false;
            try
            {
                stream = OpenFile(expected.Path, out var actual);
                if (actual != (expected with { Group = 0 })) continue;
                target.Position = 0;
                long remaining = expected.Bytes;
                while (remaining > 0)
                {
                    int next = (int)Math.Min(remaining, source.Length);
                    target.ReadExactly(source.AsSpan(0, next));
                    stream.ReadExactly(other.AsSpan(0, next));
                    if (!source.AsSpan(0, next).SequenceEqual(other.AsSpan(0, next))) break;
                    remaining -= next;
                }
                if (remaining != 0) continue;
                keepOpen = true;
                return stream;
            }
            catch (Exception ex) when (DiskTools.FileError(ex)) { }
            finally { if (!keepOpen) stream?.Dispose(); }
        }
        return null;
    }

    private static FileStream OpenFile(string path, out FileCandidate current)
    {
        var normalized = DiskTools.NormalizeLocalPath(path);
        if (normalized is null || new DriveInfo(Path.GetPathRoot(normalized)!).DriveType != DriveType.Fixed
            || !DiskTools.PlainPath(normalized)) throw new IOException("Файл недоступен.");
        var handle = File.OpenHandle(normalized, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.SequentialScan);
        try
        {
            if (!GetFileInformationByHandle(handle, out var info) || info.Links != 1
                || (info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.System | FileAttributes.Offline)) != 0)
                throw new IOException("Файл недоступен.");
            current = new FileCandidate(path, checked((long)((ulong)info.SizeHigh << 32 | info.SizeLow)),
                DateTime.FromFileTimeUtc((long)((ulong)info.WriteHigh << 32 | info.WriteLow)),
                new FileIdentity(info.Volume, (ulong)info.IndexHigh << 32 | info.IndexLow));
            return new FileStream(handle, FileAccess.Read, ChunkSize, isAsync: false);
        }
        catch { handle.Dispose(); throw; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        public FileAttributes Attributes;
        public uint CreationLow, CreationHigh, AccessLow, AccessHigh, WriteLow, WriteHigh;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation information);

}
