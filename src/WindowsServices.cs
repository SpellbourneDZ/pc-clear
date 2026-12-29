using System.IO;
using System.Runtime.InteropServices;
using Microsoft.CSharp.RuntimeBinder;

namespace PCClear;

// Unlike Progress<T>, completion of Report here guarantees the result is available before the worker exits.
internal sealed class InlineReport(Action<string> receive) : IProgress<string>
{
    public void Report(string value) => receive(value);
}

internal static class WindowsServices
{
    private static T Connect<T>(string scope, Func<dynamic, T> action)
    {
        object? locator = null, service = null;
        try
        {
            locator = Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator", true)!)!;
            service = ((dynamic)locator).ConnectServer(".", scope);
            return action(service!);
        }
        catch (Exception ex) when (ex is COMException or RuntimeBinderException or UnauthorizedAccessException or InvalidCastException)
        {
            throw new IOException("Windows не предоставила доступ к этим сведениям. Попробуйте проверку с правами администратора", ex);
        }
        finally
        {
            if (service != null) Marshal.ReleaseComObject(service);
            if (locator != null) Marshal.ReleaseComObject(locator);
        }
    }

    private static List<Dictionary<string, string>> Query(object service, string table, string columns, bool optional = false)
    {
        var rows = new List<Dictionary<string, string>>();
        try
        {
            dynamic result = ((dynamic)service).ExecQuery($"SELECT {columns} FROM {table}");
            try
            {
                int count = result.Count;
                for (int i = 0; i < count; i++)
                {
                    dynamic row = result.ItemIndex(i);
                    try
                    {
                        Dictionary<string, string> values = new();
                        foreach (var name in columns.Split(','))
                            values[name] = Convert.ToString((object?)row.Properties_.Item(name).Value) ?? "";
                        rows.Add(values);
                    }
                    finally { Marshal.ReleaseComObject((object)row); }
                }
            }
            finally { Marshal.ReleaseComObject(result); }
        }
        catch (Exception ex) when (optional && ex is COMException or UnauthorizedAccessException or RuntimeBinderException) { }
        return rows;
    }

    internal static StorageReading[] Storage() => Connect<StorageReading[]>(@"root\Microsoft\Windows\Storage", service =>
    {
        object provider = service;
        var disks = Query(provider, "MSFT_Disk", "Number,FriendlyName,HealthStatus,BusType,UniqueId");
        var parts = Query(provider, "MSFT_Partition", "DiskNumber,DriveLetter", optional: true);
        var media = Query(provider, "MSFT_PhysicalDisk", "UniqueId,MediaType", optional: true);
        var counters = Query(provider, "MSFT_StorageReliabilityCounter",
            "DeviceId,Temperature,Wear,PowerOnHours,ReadErrorsUncorrected,WriteErrorsUncorrected", optional: true);

        return disks.Where(d => int.TryParse(d["Number"], out _)).Select(d =>
        {
            string id = d["Number"];
            var letters = parts.Where(p => p["DiskNumber"] == id)
                .Select(p => DriveLetter(p["DriveLetter"])).OfType<string>().Distinct().Order();
            var matches = media.Where(m => m["UniqueId"].Length > 0 && DiskTools.Paths.Equals(m["UniqueId"], d["UniqueId"])).ToArray();
            string type = matches.Length == 1 ? matches[0]["MediaType"] switch
            {
                "3" => "HDD", "4" => "SSD", "5" => "SCM", _ => ""
            } : "";
            string health = d["HealthStatus"] switch { "0" => "Healthy", "1" => "Warning", "2" => "Unhealthy", _ => "" };
            var counter = counters.FirstOrDefault(c => c["DeviceId"] == id);
            int? Small(string key) => int.TryParse(counter?[key], out int n) ? n : null;
            ulong? Large(string key) => ulong.TryParse(counter?[key], out ulong n) ? n : null;
            return new StorageReading(int.Parse(id), d["FriendlyName"], type, d["BusType"] == "17" ? "NVMe" : "",
                string.Join(", ", letters), health, Small("Temperature"), Small("Wear"), Large("PowerOnHours"),
                Large("ReadErrorsUncorrected"), Large("WriteErrorsUncorrected"));
        }).OrderBy(d => d.Number).ToArray();
    });

    internal static string? DriveLetter(string value)
    {
        if (int.TryParse(value, out int n) && n is >= 'A' and <= 'Z') return (char)n + ":";
        return value.Length == 1 && char.IsAsciiLetter(value[0]) ? value + ":" : null;
    }

    internal static bool CreateRestorePoint() => Connect<bool>(@"root\default", service =>
    {
        HashSet<string> Existing() => Query((object)service, "SystemRestore", "SequenceNumber,Description")
            .Where(item => item["Description"] == "PC Clear").Select(item => item["SequenceNumber"]).ToHashSet();
        var before = Existing();
        dynamic restore = service.Get("SystemRestore");
        try
        {
            dynamic input = RestoreParameters(restore);
            dynamic result = service.ExecMethod("SystemRestore", "CreateRestorePoint", input);
            if (Convert.ToUInt32((object)result.Properties_.Item("ReturnValue").Value) != 0)
                throw new IOException("Windows не создала точку восстановления. Проверьте, включена ли защита системы");
            // Windows can return success without adding a point if one was created recently.
            return Existing().Except(before).Any();
        }
        finally { Marshal.ReleaseComObject((object)restore); }
    });

    private static dynamic RestoreParameters(dynamic restore)
    {
        dynamic input = restore.Methods_.Item("CreateRestorePoint").InParameters.SpawnInstance_();
        input.Properties_.Item("Description").Value = "PC Clear";
        input.Properties_.Item("RestorePointType").Value = 12; // MODIFY_SETTINGS
        input.Properties_.Item("EventType").Value = 100; // BEGIN_SYSTEM_CHANGE
        return input;
    }
}
