using System.Diagnostics.Eventing.Reader;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PCClear;

internal static class DriveOptimizer
{
    internal static (string Media, DateTime? LastRun) Inspect(string root)
    {
        string media = "Тип не определён";
        string drive = root[..2];
        using var handle = CreateFile($@"\\.\{drive}", 0, 7, 0, 3, 0, 0);
        if (!handle.IsInvalid && QueryFlag(handle, 7) is { } seeks)
        {
            if (seeks) media = "HDD";
            else if (QueryFlag(handle, 8) == true) media = "SSD";
        }

        DateTime? latest = null;
        try
        {
            var query = new EventLogQuery("Application", PathType.LogName,
                "*[System[Provider[@Name='Microsoft-Windows-Defrag'] and EventID=258]]") { ReverseDirection = true };
            using var reader = new EventLogReader(query);
            for (int i = 0; i < 1000; i++)
            {
                using var record = reader.ReadEvent();
                if (record is null) break;
                if (record.Properties.Count < 2 || record.Properties[1].Value is not string label) continue;
                if (label.EndsWith($"({drive})", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(label, drive, StringComparison.OrdinalIgnoreCase))
                {
                    latest = record.TimeCreated;
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or EventLogException) { }
        return (media, latest);
    }

    private static bool? QueryFlag(SafeFileHandle drive, int property)
    {
        byte[] output = new byte[16];
        int[] query = [property, 0, 0];
        const uint storageQueryProperty = 0x002D1400;
        return DeviceIoControl(drive, storageQueryProperty, query, 12, output, output.Length, out uint size, 0)
            && size >= 9 ? output[8] != 0 : null;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint disposition,
        uint flags, nint template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, [In] int[] input, int inputSize,
        [Out] byte[] output, int outputSize, out uint bytes, nint overlapped);
}
