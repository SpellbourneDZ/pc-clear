using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PCClear;

internal static class AppIcons
{
    private static readonly HashSet<string> Extensions = new([".ico", ".exe", ".dll", ".icl", ".cpl"], DiskTools.Paths);

    internal static ImageSource? FromRegistration(string location)
    {
        if (string.IsNullOrWhiteSpace(location)) return null;
        string spec = Environment.ExpandEnvironmentVariables(location).Trim().TrimStart('@');
        if (spec.StartsWith('"') && spec.EndsWith('"')) spec = spec.Trim('"');
        int index = 0;
        int comma = spec.LastIndexOf(',');
        if (comma > 0 && int.TryParse(spec.AsSpan(comma + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            index = parsed;
            spec = spec[..comma];
        }
        string? path = DiskTools.NormalizeLocalPath(spec.Trim().Trim('"'));
        if (path is null || !File.Exists(path)) return null;
        var extension = Path.GetExtension(path);
        if (!Extensions.Contains(extension)) return null;
        nint icon = 0;
        try
        {
            ExtractIconEx(path, index, out icon, 0, 1);
            if (icon == 0) return null;
            var bitmap = Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or COMException) { return null; }
        finally { if (icon != 0) DestroyIcon(icon); }
    }

    [DllImport("shell32.dll", EntryPoint = "ExtractIconExW", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconEx(string file, int index, out nint large, nint small, uint count);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(nint icon);
}
