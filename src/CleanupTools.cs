using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace PCClear;

internal static class CleanupTools
{
    internal static CleanResult Thumbnails(bool remove)
    {
        if (string.IsNullOrEmpty(DiskTools.LocalData)) return new CleanResult(0, 0, 0);
        var root = new DirectoryInfo(Path.Combine(DiskTools.LocalData, "Microsoft", "Windows", "Explorer"));
        if (!root.Exists || !DiskTools.PlainPath(root.FullName)) return new CleanResult(0, 0, 0);
        long bytes = 0, files = 0, skipped = 0;
        foreach (var item in DiskTools.Entries(root, () => skipped++))
        {
            if (item is not FileInfo file || !file.Name.StartsWith("thumbcache_", StringComparison.OrdinalIgnoreCase)
                || !file.Extension.Equals(".db", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                if (!DiskTools.PlainPath(file.FullName) || (file.Attributes & (FileAttributes.ReadOnly | FileAttributes.System)) != 0)
                {
                    skipped++;
                    continue;
                }
                long length = file.Length;
                if (remove) file.Delete();
                bytes += length;
                files++;
            }
            catch (Exception ex) when (DiskTools.FileError(ex)) { skipped++; }
        }
        return new CleanResult(bytes, files, skipped);
    }

    internal static long? RecycleBinBytes()
    {
        var info = new RecycleInfo { Size = (uint)Marshal.SizeOf<RecycleInfo>() };
        return SHQueryRecycleBin(DiskTools.SystemDrive, ref info) >= 0 ? info.Bytes : null;
    }

    internal static bool EmptyRecycleBin(nint owner)
    {
        const uint noConfirmation = 1;
        const uint noProgress = 2;
        const uint noSound = 4;
        return SHEmptyRecycleBin(owner, DiskTools.SystemDrive, noConfirmation | noProgress | noSound) == 0;
    }

    internal static long? SystemFree()
    {
        try { return new DriveInfo(DiskTools.SystemDrive).TotalFreeSpace; }
        catch (Exception ex) when (DiskTools.FileError(ex)) { return null; }
    }

    internal static long? UpdatesEstimate() => WindowsCache("Update Cleanup",
        new Guid("606B3777-3051-401F-974A-E66ACA82A3A3"), remove: false);

    internal static long? DeliveryCache(bool remove) => WindowsCache("Delivery Optimization Files",
        new Guid("4057C1AD-A51F-40BB-B960-22888CEB9812"), remove);

    private static long? WindowsCache(string handler, Guid standardHandler, bool remove)
    {
        using var key = Registry.LocalMachine.OpenSubKey(
            $@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\VolumeCaches\{handler}");
        if (key is null || !Guid.TryParse(key.GetValue("") as string, out Guid handlerId) || handlerId != standardHandler)
            return null;

        object? instance = null;
        bool initialized = false;
        try
        {
            instance = Activator.CreateInstance(Type.GetTypeFromCLSID(handlerId)!);
            if (instance is not IEmptyVolumeCache cleanup) return null;
            const uint userConsent = 0x80;
            uint flags = remove ? userConsent : 0;
            int hr = cleanup.Initialize(key.Handle.DangerousGetHandle(), DiskTools.SystemDrive[..2],
                out nint name, out nint description, ref flags);
            Marshal.FreeCoTaskMem(name);
            Marshal.FreeCoTaskMem(description);
            if (hr < 0) return null;
            initialized = true;
            if (hr == 1) return 0;
            var callback = new CleanupCallback();
            if (cleanup.GetSpaceUsed(out long bytes, callback) < 0) return null;
            if (!remove) return bytes >= 0 ? bytes : null;
            return bytes == 0 || cleanup.Purge(-1, callback) == 0 ? Math.Max(0, bytes) : null;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or UnauthorizedAccessException) { return null; }
        finally
        {
            if (initialized && instance is IEmptyVolumeCache cleanup) cleanup.Deactivate(out _);
            if (instance is not null && Marshal.IsComObject(instance)) Marshal.FinalReleaseComObject(instance);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RecycleInfo
    {
        public uint Size;
        public long Bytes;
        public long Items;
    }

    [DllImport("shell32.dll", EntryPoint = "SHQueryRecycleBinW", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string root, ref RecycleInfo info);

    [DllImport("shell32.dll", EntryPoint = "SHEmptyRecycleBinW", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(nint owner, string root, uint flags);

    [ComImport, Guid("8FCE5227-04DA-11D1-A004-00805F8ABE06"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEmptyVolumeCache
    {
        [PreserveSig] int Initialize(nint registry, [MarshalAs(UnmanagedType.LPWStr)] string volume, out nint name, out nint description, ref uint flags);
        [PreserveSig] int GetSpaceUsed(out long bytes, [MarshalAs(UnmanagedType.Interface)] ICleanupCallback callback);
        [PreserveSig] int Purge(long bytes, [MarshalAs(UnmanagedType.Interface)] ICleanupCallback callback);
        [PreserveSig] int ShowProperties(nint owner);
        [PreserveSig] int Deactivate(out uint flags);
    }
}

[ComVisible(true), Guid("6E793361-73C6-11D0-8469-00AA00442901"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface ICleanupCallback
{
    [PreserveSig] int ScanProgress(long bytes, uint flags, [MarshalAs(UnmanagedType.LPWStr)] string status);
    [PreserveSig] int PurgeProgress(long freed, long remaining, uint flags, [MarshalAs(UnmanagedType.LPWStr)] string status);
}

[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
public sealed class CleanupCallback : ICleanupCallback
{
    public int ScanProgress(long bytes, uint flags, string status) => 0;
    public int PurgeProgress(long freed, long remaining, uint flags, string status) => 0;
}
