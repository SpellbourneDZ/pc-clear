using System.IO;

namespace PCClear;

internal enum CleanupGroup { Temporary, CrashReports, Graphics, Browser, Application }

internal sealed record CleanupTarget(string Path, CleanupGroup Group, bool OldOnly, bool TemporaryRoot = false)
{
    internal CleanResult Scan(bool remove, CancellationToken token = default, Dictionary<string, FileStamp>? preview = null) =>
        DiskTools.CleanFolders([Path], OldOnly ? DateTime.UtcNow.AddDays(-2) : DateTime.MaxValue, remove, TemporaryRoot ? Path : null, token, preview);
}

internal sealed record CleanupCandidate(CleanupTarget Target, CleanResult Estimate, Dictionary<string, FileStamp> Preview)
{
    internal static CleanupCandidate Inspect(CleanupTarget target, CancellationToken token = default)
    {
        Dictionary<string, FileStamp> files = new(StringComparer.Ordinal);
        return new(target, target.Scan(false, token, files), files);
    }
}

internal static class KnownCleanup
{
    internal static CleanupCandidate[] Preview(string? preferredPath, CancellationToken token = default,
        IProgress<(int Checked, int Total, long Bytes)>? progress = null)
    {
        token.ThrowIfCancellationRequested();
        var targets = Targets().ToArray();
        List<CleanupCandidate> found = [];
        long size = 0;
        for (int i = 0; i < targets.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var candidate = CleanupCandidate.Inspect(targets[i], token);
            if (candidate.Estimate.Files > 0) found.Add(candidate);
            size += candidate.Estimate.Bytes;
            progress?.Report((i + 1, targets.Length, size));
        }
        return found.OrderByDescending(c => DiskTools.Paths.Equals(c.Target.Path, preferredPath))
            .ThenByDescending(c => c.Estimate.Bytes).ToArray();
    }

    internal static CleanResult Apply(CleanupCandidate[] selected)
    {
        var allowed = Targets().ToDictionary(target => target.Path, DiskTools.Paths);
        long bytes = 0, files = 0, skipped = 0;
        foreach (var item in selected.DistinctBy(item => item.Target.Path, DiskTools.Paths))
        {
            if (!allowed.TryGetValue(item.Target.Path, out var current) || current != item.Target)
            {
                skipped++;
                continue;
            }
            var result = current.Scan(remove: true, preview: item.Preview);
            bytes += result.Bytes;
            files += result.Files;
            skipped += result.Skipped;
        }
        return new CleanResult(bytes, files, skipped);
    }

    private static IEnumerable<CleanupTarget> Targets()
    {
        var local = DiskTools.NormalizeLocalPath(DiskTools.LocalData);
        if (local is null || !DiskTools.PlainPath(local)) return [];
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var libraries = SteamSizes.Libraries();
        return AllTargets().Where(item => Directory.Exists(item.Path) && DiskTools.PlainPath(item.Path))
            .DistinctBy(item => item.Path, DiskTools.Paths);

        IEnumerable<CleanupTarget> AllTargets()
        {
            yield return new CleanupTarget(Path.Combine(local, "Temp"), CleanupGroup.Temporary, true, true);
            foreach (string path in new[] { "CrashDumps", @"Microsoft\Windows\WER\ReportArchive", @"Microsoft\Windows\WER\ReportQueue",
                @"Microsoft\Windows\WER\Temp" })
                yield return new CleanupTarget(Path.Combine(local, path), CleanupGroup.CrashReports, true);
            yield return new CleanupTarget(Path.Combine(local, "D3DSCache"), CleanupGroup.Graphics, false);
            foreach (var category in Enum.GetValues<CacheCategory>())
            {
                var group = category switch { CacheCategory.Browser => CleanupGroup.Browser, CacheCategory.Application => CleanupGroup.Application,
                    _ => CleanupGroup.Graphics };
                foreach (string path in CacheCatalog.Folders(category, local, roaming, libraries))
                    yield return new CleanupTarget(path, group, false);
            }
        }
    }
}
