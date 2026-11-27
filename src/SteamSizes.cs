using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace PCClear;

internal readonly record struct SteamInstallation(long Bytes, DateTimeOffset? LastPlayed);

internal static partial class SteamSizes
{
    private const string KeyPrefix = "Steam App ";

    internal static uint AppId(string key) =>
        key.StartsWith(KeyPrefix, StringComparison.OrdinalIgnoreCase) &&
        uint.TryParse(key.AsSpan(KeyPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out uint id) ? id : 0;

    internal static string[] Libraries()
    {
        using var user = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32);
        using var install = machine.OpenSubKey(@"Software\Valve\Steam");
        var seen = new HashSet<string>(DiskTools.Paths);
        foreach (string? path in new[] { user?.GetValue("SteamPath") as string, install?.GetValue("InstallPath") as string })
        {
            if (DiskTools.NormalizeLocalPath(path) is not { } local) continue;
            string steamapps = Path.Combine(local, "steamapps");
            seen.Add(steamapps);
            foreach (var (key, value) in Fields(Path.Combine(steamapps, "libraryfolders.vdf"), libraryFile: true))
            {
                if ((key.StartsWith("path:", StringComparison.OrdinalIgnoreCase) || uint.TryParse(key, out _))
                    && DiskTools.NormalizeLocalPath(value) is { } location)
                    seen.Add(Path.Combine(location, "steamapps"));
            }
        }
        return seen.ToArray();
    }

    internal static SteamInstallation ReadInstallation(uint id, string[] libraries, string registeredLocation)
    {
        SteamInstallation first = default;
        bool ambiguous = false;
        string? registered = DiskTools.NormalizeLocalPath(registeredLocation);
        foreach (string library in libraries)
        {
            string path = Path.Combine(library, $"appmanifest_{id}.acf");
            if (!File.Exists(path)) continue;
            var fields = Fields(path);
            if (!fields.TryGetValue("appid", out var appId) || !uint.TryParse(appId, out var manifestId) || manifestId != id
                || !fields.TryGetValue("SizeOnDisk", out var size) || !long.TryParse(size, NumberStyles.None, CultureInfo.InvariantCulture, out long bytes)
                || bytes <= 0)
                continue;
            if (!fields.TryGetValue("installdir", out string? folder) || folder is "." or ".."
                || string.IsNullOrWhiteSpace(folder) || folder.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                continue;
            var game = Path.Combine(library, "common", folder);
            if (!Directory.Exists(game)) continue;
            DateTimeOffset? lastPlayed = null;
            if (fields.TryGetValue("LastPlayed", out var last) &&
                long.TryParse(last, NumberStyles.None, CultureInfo.InvariantCulture, out long unix) &&
                unix > 0 && unix <= DateTimeOffset.MaxValue.ToUnixTimeSeconds())
                lastPlayed = DateTimeOffset.FromUnixTimeSeconds(unix);
            var gameInfo = new SteamInstallation(bytes, lastPlayed);
            if (DiskTools.Paths.Equals(game, registered)) return gameInfo;
            if (first.Bytes == 0) first = gameInfo;
            else ambiguous = true;
        }
        return ambiguous ? default : first;
    }

    private static Dictionary<string, string> Fields(string path, bool libraryFile = false)
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            int depth = 0;
            string? key = null;
            foreach (Match token in VdfToken().Matches(File.ReadAllText(path)))
            {
                var value = token.Groups["value"];
                if (!value.Success)
                {
                    if (token.Value == "{") depth++;
                    else if (token.Value == "}") depth--;
                    key = null;
                    continue;
                }
                if (key is null) { key = value.Value; continue; }
                if (depth == 1 || libraryFile && depth == 2 && key.Equals("path", StringComparison.OrdinalIgnoreCase))
                {
                    string field = libraryFile && depth == 2 ? $"path:{value.Value}" : key;
                    fields.TryAdd(field, VdfEscape().Replace(value.Value, "$1"));
                }
                key = null;
            }
        }
        catch (Exception ex) when (DiskTools.FileError(ex)) { }
        return fields;
    }

    [GeneratedRegex("""//[^\r\n]*|"(?<value>(?:[^"\\]|\\.)*)"|[{}]""")]
    private static partial Regex VdfToken();

    [GeneratedRegex("""\\(["\\])""")]
    private static partial Regex VdfEscape();
}
