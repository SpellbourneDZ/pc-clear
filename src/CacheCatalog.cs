using System.IO;

namespace PCClear;

internal enum CacheCategory { Browser, Application, Shader }

internal static class CacheCatalog
{
    private static readonly string[] ChromiumProfiles =
    [
        @"Google\Chrome\User Data",
        @"Microsoft\Edge\User Data",
        @"BraveSoftware\Brave-Browser\User Data",
        @"Vivaldi\User Data",
        @"Chromium\User Data"
    ];

    private static readonly string[] UserWebCaches = ["Cache", "Code Cache", "GPUCache"];

    internal static CleanResult Scan(CacheCategory category, string local, string roaming, string[] steamLibraries,
        DateTime cutoff, bool remove)
        => DiskTools.CleanFolders(Folders(category, local, roaming, steamLibraries), cutoff, remove);

    internal static IEnumerable<string> Folders(CacheCategory category, string local, string roaming, string[] steamLibraries)
    {
        if (DiskTools.NormalizeLocalPath(local) is not { } userLocal || !DiskTools.PlainPath(userLocal)) return [];
        string? userRoaming = DiskTools.NormalizeLocalPath(roaming);
        return category switch
        {
            CacheCategory.Browser => BrowserFolders(userLocal),
            CacheCategory.Application => ApplicationFolders(userLocal, userRoaming),
            CacheCategory.Shader => ShaderFolders(userLocal, steamLibraries),
            _ => throw new ArgumentOutOfRangeException(nameof(category))
        };
    }

    private static IEnumerable<string> BrowserFolders(string local)
    {
        foreach (string browser in ChromiumProfiles)
        {
            var root = Path.Combine(local, browser);
            foreach (string cache in new[] { "ShaderCache", "GrShaderCache", "GraphiteDawnCache",
                @"GPUPersistentCache\DawnGraphiteCache", @"GPUPersistentCache\GPUCache" })
                yield return Path.Combine(root, cache);
            foreach (string profile in Directories(root).Where(IsBrowserProfile))
                foreach (string cache in WebFolders(profile)) yield return cache;
        }

        foreach (string profile in Directories(Path.Combine(local, @"Mozilla\Firefox\Profiles")))
            yield return Path.Combine(profile, "cache2");

        foreach (string edition in new[] { "Opera Stable", "Opera GX Stable" })
        {
            foreach (string cache in WebFolders(Path.Combine(local, "Opera Software", edition)))
                yield return cache;
        }
    }

    private static IEnumerable<string> ApplicationFolders(string local, string? roaming)
    {
        if (roaming is not null)
        {
            string[] apps = ["discord", "discordptb", "discordcanary", "Slack", @"Microsoft\Teams", "Code", "Code - Insiders"];
            foreach (string name in apps)
                foreach (string cache in WebFolders(Path.Combine(roaming, name))) yield return cache;
        }

        string teams = Path.Combine(local, @"Packages\MSTeams_8wekyb3d8bbwe\LocalCache\Microsoft\MSTeams\EBWebView");
        foreach (var profile in Directories(teams).Where(path => DiskTools.Paths.Equals(Path.GetFileName(path), "Default")
            || Path.GetFileName(path).StartsWith("WV2Profile", StringComparison.OrdinalIgnoreCase)))
            foreach (string cache in WebFolders(profile)) yield return cache;

        foreach (string relative in new[] { @"Spotify\Browser", @"Steam\htmlcache" })
            foreach (string cache in WebFolders(Path.Combine(local, relative))) yield return cache;

        foreach (var web in Directories(Path.Combine(local, @"EpicGamesLauncher\Saved"))
            .Where(path => Path.GetFileName(path).StartsWith("webcache", StringComparison.OrdinalIgnoreCase)))
            foreach (string cache in WebFolders(web)) yield return cache;

        string[] packageCaches = [@"npm-cache\_cacache", @"pip\Cache\http-v2", @"pip\Cache\http", @"pip\Cache\wheels",
            @"Yarn\Cache", @"NuGet\v3-cache"];
        foreach (string relative in packageCaches) yield return Path.Combine(local, relative);
    }

    private static IEnumerable<string> ShaderFolders(string local, string[] steamLibraries)
    {
        string[] gpu = [@"NVIDIA\DXCache", @"NVIDIA\GLCache", @"NVIDIA Corporation\NV_Cache",
            @"NVIDIA\PerDriverVersion\DXCache", @"NVIDIA\PerDriverVersion\GLCache",
            @"AMD\DxCache", @"AMD\DxcCache", @"AMD\GLCache", @"AMD\VkCache", @"Intel\ShaderCache"];
        foreach (string relative in gpu) yield return Path.Combine(local, relative);
        foreach (string library in steamLibraries)
        {
            if (DiskTools.NormalizeLocalPath(library) is not { } path || !DiskTools.Paths.Equals(Path.GetFileName(path), "steamapps"))
                continue;
            yield return Path.Combine(path, "shadercache");
        }
    }

    private static IEnumerable<string> WebFolders(string root) => UserWebCaches.Select(name => Path.Combine(root, name));

    private static bool IsBrowserProfile(string path)
    {
        string name = Path.GetFileName(path);
        return DiskTools.Paths.Equals(name, "Default") || DiskTools.Paths.Equals(name, "Guest Profile")
            || (name.StartsWith("Profile ", StringComparison.OrdinalIgnoreCase) && int.TryParse(name.AsSpan(8), out _));
    }

    private static IEnumerable<string> Directories(string root) =>
        Directory.Exists(root) && DiskTools.PlainPath(root)
            ? DiskTools.Entries(new DirectoryInfo(root), () => { }).OfType<DirectoryInfo>().Select(dir => dir.FullName)
            : [];
}
