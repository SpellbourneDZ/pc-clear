using System.IO;
using Microsoft.Win32;

namespace PCClear;

internal static class SelfTest
{
    internal static void Run()
    {
        string root = Path.Combine(Path.GetTempPath(), $"PC-Clear-test-{Guid.NewGuid():N}");
        try
        {
            string temp = Directory.CreateDirectory(Path.Combine(root, "Temp")).FullName;
            string nested = Directory.CreateDirectory(Path.Combine(temp, "nested")).FullName;
            string outside = Directory.CreateDirectory(Path.Combine(root, "personal")).FullName;
            var junk = WriteOld(nested, "old.tmp", 256);
            var keep = WriteOld(outside, "personal.txt", 64);
            var recent = Path.Combine(temp, "fresh.tmp");
            File.WriteAllBytes(recent, new byte[32]);
            string bundle = Directory.CreateDirectory(Path.Combine(temp, ".net")).FullName;
            var runtime = WriteOld(bundle, "runtime.dll", 128);

            var updates = new List<DiskScanProgress>();
            var disk = DiskAnalysis.Scan(root, new ScanProgress(updates.Add), CancellationToken.None);
            var rows = disk.Rows(largest: false);
            Check(disk.Bytes == 480 && disk.FileCount == 4 && rows.Length == 2, "Disk totals");
            Check(disk.Rows(largest: true)[0].Size == 256 && rows[0].Name == "Temp", "Disk ordering");
            Check(updates[0] == new DiskScanProgress(0, 0) && updates[^1] == new DiskScanProgress(100, 4), "Progress endpoints");
            Check(updates.Zip(updates.Skip(1)).All(pair => pair.First.Percent <= pair.Second.Percent), "Progress order");
            var tempView = rows.Single(row => row.Name == "Temp").Folder!;
            var nestedView = tempView.Rows(largest: false).Single(row => row.Name == "nested").Folder!;
            Check(ReferenceEquals(nestedView.Parent, tempView) && ReferenceEquals(tempView.Parent, disk), "Folder navigation");
            Check(nestedView.FileCount == 1 && nestedView.Rows(largest: false).Single().Path == junk, "Nested files");
            Check(tempView.Rows(largest: true)[0].Path == junk && tempView.Bytes == 416, "Scoped largest files");
            Check(!DiskTools.Within(temp, keep), "Path containment");
            using var cancellation = new CancellationTokenSource();
            try
            {
                DiskAnalysis.Scan(root, new ScanProgress(_ => cancellation.Cancel()), cancellation.Token);
                throw new InvalidOperationException("Cancellation ignored");
            }
            catch (OperationCanceledException) { }

            var preview = DiskTools.CleanTemporary(root, DateTime.UtcNow.AddDays(-2), remove: false);
            Check(preview.Files == 1 && preview.Bytes == 256 && File.Exists(junk), "Cleanup preview leaves files intact");
            var clean = DiskTools.CleanTemporary(root, DateTime.UtcNow.AddDays(-2));
            Check(clean.Files == 1 && clean.Bytes == 256 && !File.Exists(junk), "Old temporary file not removed");
            Check(File.Exists(keep) && File.Exists(recent) && File.Exists(runtime), "Kept files removed");
            File.WriteAllBytes(Path.Combine(nested, "new.tmp"), new byte[512]);
            Check(nestedView.Rows(largest: false).Single().Path == junk, "Browsing uses scan snapshot");
            Check(DiskAnalysis.Scan(nested, null, CancellationToken.None).Bytes == 512, "Explicit rescan refreshes snapshot");

            var msi = new InstalledApp(RegistryHive.CurrentUser, RegistryView.Registry64,
                "{108C5F65-4B4C-476F-B560-21A63C51969B}", "Test", "", "", "",
                "MsiExec.exe /I{108C5F65-4B4C-476F-B560-21A63C51969B}", true, 0);
            Check(AppTools.UninstallCommand(msi)?.Arguments.StartsWith("/x ", StringComparison.Ordinal) == true, "MSI command");
            var exe = SystemTools.SystemFile("reg.exe");
            var launch = AppTools.UninstallCommand(msi with { IsMsi = false, Command = $"\"{exe}\" /test \"extra arg\"" });
            Check(launch?.FileName == exe && launch.Arguments == "/test \"extra arg\"", "EXE command");
            Check(AppTools.UninstallCommand(msi with { IsMsi = false, Command = "reg.exe /test" }) is null, "Relative command");
            Check(AppTools.UninstallCommand(msi with { IsMsi = false, Command = SystemTools.SystemFile("cmd.exe") + " /?" }) is null,
                "No command interpreter for uninstallation");
            Check(DiskCheck.ToolStart(DiskTools.SystemDrive, DiskCheckMode.Repair).ArgumentList.Last() == "/f", "Disk repair command");
            var help = DiskCheck.HiddenTool("chkdsk.exe");
            help.ArgumentList.Add("/?");
            var report = new List<string>();
            DiskCheck.RunToolAsync(help, line => { lock (report) report.Add(line); }).GetAwaiter().GetResult();
            Check(help.CreateNoWindow && report.Any(line => line.Contains("CHKDSK", StringComparison.OrdinalIgnoreCase)), "Hidden utility output");
            Check(DiskTools.Bytes(1024) == "1\u00A0KB" && DiskTools.Bytes(94038509143, "0.##") == "87,58\u00A0GB", "Display units");

            string library = Directory.CreateDirectory(Path.Combine(root, "steamapps")).FullName;
            Directory.CreateDirectory(Path.Combine(library, "common", "Fixture Game"));
            const string manifest = """
                "AppState"
                {
                    "appid" "1808500"
                    "installdir" "Fixture Game"
                    "InstalledDepots" { "1" { "SizeOnDisk" "3" } }
                    "SizeOnDisk" "70869992999"
                    "LastPlayed" "1789223296"
                }
                """;
            File.WriteAllText(Path.Combine(library, "appmanifest_1808500.acf"), manifest);
            File.WriteAllText(Path.Combine(library, "appmanifest_1938090.acf"), manifest);
            Check(SteamSizes.AppId("Steam App 1808500") == 1808500
                && SteamSizes.ReadInstallation(1808500, [library], "") ==
                    new SteamInstallation(70869992999, DateTimeOffset.FromUnixTimeSeconds(1789223296)), "Steam manifest");
            Check(SteamSizes.ReadInstallation(1938090, [library], "") == default, "Steam manifest ID mismatch");
            Check(AppIcons.FromRegistration($"\"{SystemTools.SystemFile("shell32.dll")}\",0") is { IsFrozen: true }, "Windows icon");
            Check(DiskCheck.ToolStart(DiskTools.SystemDrive, DiskCheckMode.Optimize).ArgumentList.SequenceEqual(
                [DiskTools.SystemDrive[..2], "/O", "/U"]), "Media-appropriate drive optimization");
            Check(DiskCheck.ToolStart(DiskTools.SystemDrive, DiskCheckMode.CleanUpdates).ArgumentList.SequenceEqual(
                ["/Online", "/Cleanup-Image", "/StartComponentCleanup"]), "Update cleanup command");
            TestStartupBackup();
            TestFileCandidates();
            TestCaches(root, library);
            TestProfileRecovery(root);
            TestDiskViews(root);
            TestNewTools(root);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private static string WriteOld(string directory, string file, int bytes)
    {
        var path = Path.Combine(directory, file);
        File.WriteAllBytes(path, new byte[bytes]);
        var old = DateTime.UtcNow.AddDays(-5);
        File.SetCreationTimeUtc(path, old);
        File.SetLastWriteTimeUtc(path, old);
        return path;
    }

    private static void TestStartupBackup()
    {
        string root = $@"Software\PC Clear Test {Guid.NewGuid():N}";
        try
        {
            using var active = Registry.CurrentUser.CreateSubKey(root + @"\Active");
            using var saved = Registry.CurrentUser.CreateSubKey(root + @"\Saved");
            const string original = @"%SystemRoot%\System32\example.exe";
            var source = new StartupSource("Test", RegistryHive.CurrentUser, RegistryView.Registry64, null, "Run");
            var startup = new StartupEntry(source, "test", original, RegistryValueKind.ExpandString, false, false, true, "—");
            var undo = StartupUndo.For(startup);
            Check(!undo.Matches(startup) && undo.Matches(startup with { Stored = true }) &&
                !undo.Matches(startup with { Stored = true, Command = "different" }), "Startup undo checks state and fingerprint");
            active.SetValue(startup.Name, original, startup.Kind);
            StartupTools.MoveValue(active, saved, startup);
            Check(active.GetValue(startup.Name) is null && saved.GetValueKind(startup.Name) == startup.Kind, "Startup disable");
            StartupTools.MoveValue(saved, active, startup);
            Check(Equals(active.GetValue(startup.Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames), original)
                && saved.GetValue(startup.Name) is null, "Startup restore");
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(root, throwOnMissingSubKey: false); }
    }

    private static void TestFileCandidates()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string test = Path.Combine(profile, $"PC-Clear-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(test);
        try
        {
            string a = Path.Combine(test, "first.bin");
            string b = Path.Combine(test, "second.bin");
            string c = Path.Combine(test, "same-size.bin");
            var content = new byte[FileCandidates.DuplicateMinimum];
            File.WriteAllBytes(a, content);
            File.WriteAllBytes(b, content);
            content[^1] = 1;
            File.WriteAllBytes(c, content);
            var folder = DiskAnalysis.Scan(test, null, CancellationToken.None);
            var found = FileCandidates.Duplicates(folder, null, CancellationToken.None);
            Check(found.Length == 2 && found[0].Group == found[1].Group &&
                found.All(candidate => candidate.Path != c), "Content-based duplicate selection");
            Check(FileCandidates.Recycle(found, found).Count == 0 && File.Exists(a) && File.Exists(b), "Keep one duplicate");
            File.WriteAllBytes(b, content);
            Check(FileCandidates.Recycle(found, [found.Single(candidate => candidate.Path == b)]).Count == 0 &&
                File.Exists(b), "Changed file is preserved");

            string old = Path.Combine(test, "archive.zip");
            string fresh = Path.Combine(test, "installer.exe");
            foreach (var path in new[] { old, fresh })
                using (var file = File.Create(path)) file.SetLength(52_428_800);
            File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-35));
            var downloads = FileCandidates.OldDownloads(test, DateTime.UtcNow.AddDays(-30), CancellationToken.None);
            Check(downloads.Length == 1 && downloads[0].Path == old, "Old large downloads");
        }
        finally { Directory.Delete(test, recursive: true); }
    }

    private static void TestCaches(string root, string steamLibrary)
    {
        var cutoff = DateTime.UtcNow.AddDays(-2);
        string local = Path.Combine(root, "Local");
        string roaming = Path.Combine(root, "Roaming");
        string chrome = Path.Combine(local, @"Google\Chrome\User Data\Profile 2");
        string chromeCache = Directory.CreateDirectory(Path.Combine(chrome, "Cache")).FullName;
        string oldBrowser = WriteOld(chromeCache, "old.cache", 100);
        string recentBrowser = Path.Combine(chromeCache, "new.cache");
        File.WriteAllBytes(recentBrowser, [1]);
        string login = WriteOld(chrome, "Login Data", 999);
        string browserCookies = WriteOld(Directory.CreateDirectory(Path.Combine(chrome, "Network")).FullName, "Cookies", 200);
        var browser = CacheCatalog.Scan(CacheCategory.Browser, local, roaming, [], cutoff, remove: false);
        Check(browser.Bytes == 100 && File.Exists(oldBrowser), "Browser cache preview");
        Check(CacheCatalog.Scan(CacheCategory.Browser, local, roaming, [], cutoff, remove: true).Files == 1
            && !File.Exists(oldBrowser) && File.Exists(login) && File.Exists(browserCookies) && File.Exists(recentBrowser),
            "Browser cache cleanup preserves profile data");

        string steamWeb = Directory.CreateDirectory(Path.Combine(local, @"Steam\htmlcache")).FullName;
        string webCache = WriteOld(Directory.CreateDirectory(Path.Combine(steamWeb, "Cache")).FullName, "old.cache", 64);
        string webCookies = WriteOld(Directory.CreateDirectory(Path.Combine(steamWeb, "Network")).FullName, "Cookies", 300);
        string discord = Directory.CreateDirectory(Path.Combine(roaming, "discord")).FullName;
        string discordCache = WriteOld(Directory.CreateDirectory(Path.Combine(discord, "GPUCache")).FullName, "old.cache", 128);
        string discordSettings = WriteOld(discord, "settings.json", 300);
        Check(CacheCatalog.Scan(CacheCategory.Application, local, roaming, [], cutoff, remove: true).Bytes == 192
            && !File.Exists(webCache) && !File.Exists(discordCache) && File.Exists(webCookies) && File.Exists(discordSettings),
            "Application cache cleanup preserves account and settings files");

        string shaderDirectory = Directory.CreateDirectory(Path.Combine(steamLibrary, @"shadercache\1808500")).FullName;
        string shader = WriteOld(shaderDirectory, "shader.bin", 80);
        string gameDirectory = Path.Combine(steamLibrary, @"common\Fixture Game");
        string keepGame = WriteOld(gameDirectory, "game.dat", 800);
        Check(CacheCatalog.Scan(CacheCategory.Shader, local, roaming, [steamLibrary], cutoff, remove: true).Bytes == 80
            && !File.Exists(shader) && File.Exists(keepGame), "Shader cache cleanup preserves game files");
    }

    private static void TestProfileRecovery(string root)
    {
        string profile = Directory.CreateDirectory(Path.Combine(root, "Fixture Profile")).FullName;
        string desktop = Path.Combine(profile, "Desktop");
        var missing = ProfileHealth.InspectStandardFolder("Рабочий стол", desktop, desktop, desktop, profile);
        Check(missing.State == ProfilePathState.Missing && missing.CanCreate && !Directory.Exists(desktop),
            "Missing desktop preview does not write");
        Check(ProfileHealth.CreateVerifiedFolder(profile, missing) && Directory.Exists(desktop) &&
            !Directory.EnumerateFileSystemEntries(desktop).Any(), "Create absent standard folder");
        Check(!ProfileHealth.CreateVerifiedFolder(profile, missing), "Existing directory is preserved");

        string downloads = Path.Combine(profile, "Downloads");
        string redirected = Path.Combine(profile, "Cloud", "Downloads");
        Check(!ProfileHealth.InspectStandardFolder("Загрузки", redirected, downloads, downloads, profile).CanCreate,
            "Redirected directory is preserved");
        Check(!ProfileHealth.InspectStandardFolder("Загрузки", downloads, downloads, downloads, null).CanCreate,
            "Unavailable or temporary profile is never repaired");
        File.WriteAllText(downloads, "keep");
        Check(ProfileHealth.CheckPath(downloads) == ProfilePathState.WrongType &&
            !ProfileHealth.CreateVerifiedFolder(profile, missing with { Path = downloads }) &&
            File.ReadAllText(downloads) == "keep", "A file at the folder path is preserved");
        Check(ProfileHealth.CheckPath(@"\\example.invalid\profiles") == ProfilePathState.External &&
            ProfileHealth.IsExplorerEvent(@"C:\Windows\Explorer.EXE") &&
            !ProfileHealth.IsExplorerEvent("other.exe"), "Path and event classification");
    }

    private static void TestDiskViews(string root)
    {
        var folder = new DiskFolder(root, null);
        var child = new DiskFolder("Видео", folder);
        child.AddFile("clip.MP4", 350);
        child.AddFile("metadata", 0);
        folder.AddFolder(child);
        folder.IncludeTotals(child);
        folder.AddFile("sample.mp4", 70);
        folder.AddFile("archive.zip", 180);
        for (int i = 0; i < 5; i++) folder.AddFile($"fragment{i}.tmp", 1);

        var types = DiskViews.Types(folder, CancellationToken.None);
        var video = types.Single(group => group.Extension == ".mp4");
        Check(video.Bytes == 420 && video.Files == 2 && video.Share > 69 &&
            types.Sum(group => group.Bytes) == folder.Bytes && types.Sum(group => group.Files) == folder.FileCount,
            "Recursive file extension totals");
        Check(folder.Rows(largest: true, video.Extension).Select(row => row.Name).SequenceEqual(["clip.MP4", "sample.mp4"]),
            "Largest list filtered by extension");
        Check(folder.Rows(largest: true, extension: "").Single().Name == "metadata", "Extensionless files");

        var tiles = DiskViews.Map(folder);
        Check(tiles[0].Row?.Folder == child && tiles[^1].IsAggregate && tiles[^1].Bytes == 5 &&
            tiles.Sum(tile => tile.Bytes) == folder.Bytes, "Treemap sizing and aggregate");
        foreach (var size in new[] { new System.Windows.Size(900, 400), new System.Windows.Size(400, 900) })
        {
            var rectangles = DiskViews.MapLayout(tiles.Select(tile => tile.Bytes).ToArray(), size);
            var bounds = new System.Windows.Rect(size);
            for (int i = 0; i < rectangles.Length; i++)
            {
                var rect = rectangles[i];
                Check(bounds.Contains(rect) && Math.Abs(rect.Width * rect.Height / (size.Width * size.Height) -
                    (double)tiles[i].Bytes / folder.Bytes) < .001, "Proportional treemap rectangles");
                for (int j = 0; j < i; j++)
                {
                    var overlap = System.Windows.Rect.Intersect(rect, rectangles[j]);
                    Check(overlap.IsEmpty || overlap.Width * overlap.Height < .001, "Treemap cells do not overlap");
                }
            }
        }

        string report = Path.Combine(root, "disk.csv");
        DiskViews.Export(report, ["Имя", "Размер"], [[" =1+1", "12"], ["A;\"B\"", "7"]]);
        Check(File.ReadAllBytes(report).AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }), "CSV encoding");
        var csv = File.ReadAllLines(report);
        Check(csv.SequenceEqual(["\"Имя\";\"Размер\"", "\"' =1+1\";\"12\"", "\"A;\"\"B\"\"\";\"7\""]), "CSV escaping");
    }

    private static void Check(bool success, string reason)
    {
        if (!success) throw new InvalidOperationException(reason);
    }

    private sealed class ScanProgress(Action<DiskScanProgress> report) : IProgress<DiskScanProgress>
    {
        public void Report(DiskScanProgress value) => report(value);
    }

    private static void TestNewTools(string root)
    {
        string local = Path.Combine(root, "CleanupFixture");
        string nvidia = Directory.CreateDirectory(Path.Combine(local, "NVIDIA", "DXCache")).FullName;
        var target = new CleanupTarget(nvidia, CleanupGroup.Graphics, false);
        string old = WriteOld(nvidia, "old.bin", 18);
        string locked = Path.Combine(nvidia, "busy.bin");
        File.WriteAllBytes(locked, new byte[28]);
        string recent = Path.Combine(nvidia, "new.bin");
        File.WriteAllBytes(recent, new byte[38]);
        string personal = WriteOld(local, "keep.txt", 5);
        Check(CacheCatalog.Folders(CacheCategory.Shader, local, local, []).Contains(nvidia, DiskTools.Paths), "NVIDIA DXCache listed");
        Check(target.Scan(false) is { Files: 3, Bytes: 84 } && File.Exists(old), "Folder preview includes new shader files");
        using (File.Open(locked, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            Check(target.Scan(true) is { Files: 2, Bytes: 56, Skipped: 1 }, "Cleanup skips files open by other applications");
        Check(File.Exists(locked) && File.Exists(personal) && Directory.Exists(nvidia), "Cleanup preserves open files and paths");
        Check(KnownCleanup.Apply([CleanupCandidate.Inspect(target)]) is { Files: 0, Skipped: 1 } && File.Exists(locked),
            "Cleanup rejects folders outside the known catalog");

        var inspected = CleanupCandidate.Inspect(target);
        string later = WriteOld(nvidia, "later.bin", 15);
        File.AppendAllText(locked, "changed");
        var repeated = target.Scan(remove: true, preview: inspected.Preview);
        Check(repeated is { Files: 0, Skipped: 2 } && File.Exists(locked) && File.Exists(later),
            "Detailed cleanup must not remove new or changed files");
        using (var stopped = new CancellationTokenSource())
        {
            stopped.Cancel();
            try
            {
                CleanupCandidate.Inspect(target, stopped.Token);
                throw new InvalidOperationException("Cleanup cancellation ignored");
            }
            catch (OperationCanceledException) { }
        }
        Check(WindowsRepair.Percent("Завершено 42,3%") == 42 && WindowsRepair.Percent("100 %") == 100
            && WindowsRepair.Percent("415%") == null && WindowsRepair.Percent("Windows") == null, "Windows repair progress");
        foreach (bool files in new[] { false, true })
        {
            var tool = WindowsRepair.Start(files);
            Check(tool.CreateNoWindow && !tool.UseShellExecute && tool.RedirectStandardOutput && tool.RedirectStandardError
                && Path.GetFileName(tool.FileName) == (files ? "sfc.exe" : "dism.exe")
                && tool.ArgumentList.Last() == (files ? "/scannow" : "/RestoreHealth"), "Native repair without a console");
        }
        Check(WindowsServices.DriveLetter("67") == "C:" && WindowsServices.DriveLetter("D") == "D:"
            && WindowsServices.DriveLetter("0") == null, "Disk letter mapping");

        string beforePath = Directory.CreateDirectory(Path.Combine(local, "Before")).FullName;
        WriteOld(beforePath, "sample.txt", 24);
        var before = LocalRecords.Capture(DiskAnalysis.Scan(local, null, CancellationToken.None));
        Directory.Move(beforePath, Path.Combine(local, "After"));
        File.WriteAllBytes(Path.Combine(local, "After", "sample.txt"), new byte[36]);
        var changes = LocalRecords.Compare(before, LocalRecords.Capture(DiskAnalysis.Scan(local, null, CancellationToken.None)));
        Check(changes.Any(row => row.Folder == "Before" && row.Delta == -24) && changes.Any(row => row.Folder == "After" && row.Delta == 36)
            && changes.Any(row => row.Folder == "." && row.Delta == 12), "Snapshot compares recursive sizes");

        string scrubbed = WindowsDiagnostics.Redact($"{Environment.UserName} · {Environment.MachineName}\n" +
            "C:\\Users\\Sample\\private.txt\n%USERPROFILE%\\секрет.txt\n\\\\host\\share\\private.txt\nСобытие 100");
        Check(!scrubbed.Contains("private.txt") && !scrubbed.Contains("секрет.txt") && scrubbed.Contains("Событие 100") &&
            scrubbed.StartsWith("<скрыто> · <скрыто>", StringComparison.Ordinal), "Report hides account, computer and paths");

        var progress = new List<int>();
        var load = Task.Run(() => PerformanceProbe.MeasureAsync(2, new SampleProgress(progress), CancellationToken.None)).GetAwaiter().GetResult();
        Check(load.Cpu is >= 0 and <= 100 && load.PeakMemory is > 0 && load.Processes.Length > 0 && progress.SequenceEqual([0, 1, 2]),
            "Load measurement reports Windows counters and progress");
    }

    private sealed class SampleProgress(List<int> values) : IProgress<int>
    {
        public void Report(int value) => values.Add(value);
    }
}
