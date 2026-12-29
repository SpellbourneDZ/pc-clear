using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PCClear;

internal sealed record ProcessLoad(string Name, int Id, double Cpu, long Memory, ulong? Io)
{
    public string CpuLabel => $"{Cpu.ToString("0.#", DiskTools.Russian)}%";
    public string MemoryLabel => DiskTools.Bytes(Memory);
    public string IoLabel => Io is ulong bytes && bytes <= long.MaxValue ? DiskTools.Bytes((long)bytes) : "—";
}

internal sealed record LoadReport(double? Cpu, uint? PeakMemory, double? DiskRate, ProcessLoad[] Processes)
{
    internal string Advice => PeakMemory >= 90
        ? "Память почти заполнена. Сохраните работу и закройте ненужные программы или вкладки браузера"
        : Cpu >= 80 ? "Процессор сильно загружен. Сначала проверьте программы в начале списка"
        : Cpu is null || PeakMemory is null ? "Windows предоставила только часть данных. Повторите замер, когда компьютер начнёт тормозить"
        : "Во время замера у процессора и памяти оставался запас. Если компьютер снова начнёт тормозить, повторите замер";

    public string Summary =>
        $"Процессор в среднем · {(Cpu is double cpu ? $"{cpu.ToString("0.#", DiskTools.Russian)}%" : "нет данных")}  |  " +
        $"Пик памяти · {(PeakMemory is uint memory ? $"{memory}%" : "нет данных")}  |  " +
        $"Диски в среднем · {(DiskRate is double disk ? DiskTools.Bytes((long)disk) + "/с" : "нет данных")}";
}

internal static class PerformanceProbe
{
    private readonly record struct ProcessSample(string Name, int Id, long Started, long ProcessorTicks, long Memory, ulong? Io);
    private sealed class Totals(string name, int id)
    {
        internal readonly string Name = name;
        internal readonly int Id = id;
        internal long Ticks, Memory;
        internal ulong? Io;
    }

    internal static async Task<LoadReport> MeasureAsync(int seconds, IProgress<int>? progress, CancellationToken token)
    {
        using var disk = new PhysicalDiskCounter();
        var started = Stopwatch.StartNew();
        var first = SystemCpu();
        uint? peak = MemoryLoad();
        var previous = Processes();
        var totals = previous.ToDictionary(item => item.Key, item => new Totals(item.Value.Name, item.Value.Id) { Memory = item.Value.Memory });
        double rate = 0;
        int rateSamples = 0;
        progress?.Report(0);

        for (int i = 1; i <= seconds; i++)
        {
            var delay = TimeSpan.FromSeconds(i) - started.Elapsed;
            if (delay > TimeSpan.Zero) await Task.Delay(delay, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var current = Processes();
            foreach (var (key, sample) in current)
            {
                if (!totals.TryGetValue(key, out var data)) totals.Add(key, data = new Totals(sample.Name, sample.Id));
                data.Memory = Math.Max(data.Memory, sample.Memory);
                if (!previous.TryGetValue(key, out var before)) continue;
                data.Ticks += Math.Max(0, sample.ProcessorTicks - before.ProcessorTicks);
                if (sample.Io is ulong currentIo && before.Io is ulong previousIo && currentIo >= previousIo)
                    data.Io = data.Io.GetValueOrDefault() + currentIo - previousIo;
            }
            previous = current;
            if (MemoryLoad() is uint memory) peak = Math.Max(memory, peak.GetValueOrDefault());
            if (disk.Sample() is double diskBytes)
            {
                rate += diskBytes;
                rateSamples++;
            }
            progress?.Report(i);
        }

        double availableTicks = Math.Max(1, started.Elapsed.Ticks * (double)Environment.ProcessorCount);
        var processes = totals.Values.Select(item => new ProcessLoad(item.Name, item.Id,
            Math.Clamp(item.Ticks * 100d / availableTicks, 0, 100), item.Memory, item.Io)).ToArray();
        var relevant = processes.OrderByDescending(item => item.Cpu).Take(20)
            .Concat(processes.OrderByDescending(item => item.Memory).Take(20))
            .Concat(processes.OrderByDescending(item => item.Io).Take(20)).Distinct().OrderByDescending(item => item.Cpu).ToArray();
        return new LoadReport(first is { } a && SystemCpu() is { } b && b.Total > a.Total
                ? Math.Clamp((b.Active - (double)a.Active) * 100 / (b.Total - a.Total), 0, 100) : null,
            peak, rateSamples == 0 ? null : rate / rateSamples, relevant);
    }

    private static Dictionary<(int, long), ProcessSample> Processes()
    {
        var samples = new Dictionary<(int, long), ProcessSample>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    long started = process.StartTime.ToUniversalTime().ToFileTimeUtc();
                    using var handle = OpenProcess(0x1000, false, process.Id);
                    ulong? io = !handle.IsInvalid && GetProcessIoCounters(handle, out var value) ? value.ReadBytes + value.WriteBytes : null;
                    var sample = new ProcessSample(process.ProcessName, process.Id, started, process.TotalProcessorTime.Ticks,
                        process.WorkingSet64, io);
                    samples[(sample.Id, sample.Started)] = sample;
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException) { }
            }
        }
        return samples;
    }

    private static (ulong Active, ulong Total)? SystemCpu() =>
        GetSystemTimes(out ulong idle, out ulong kernel, out ulong user) ? (kernel + user - idle, kernel + user) : null;

    private static uint? MemoryLoad()
    {
        var memory = new MemoryStatus { Size = (uint)Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref memory) ? memory.Load : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        internal uint Size, Load;
        internal ulong TotalPhysical, AvailablePhysical, TotalPage, AvailablePage, TotalVirtual, AvailableVirtual, ExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        internal ulong Reads, Writes, Others, ReadBytes, WriteBytes, OtherBytes;
    }

    [DllImport("kernel32.dll")]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int id);
    [DllImport("kernel32.dll")]
    private static extern bool GetProcessIoCounters(SafeProcessHandle process, out IoCounters counters);
    [DllImport("kernel32.dll")]
    private static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);
    [DllImport("kernel32.dll")]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    private sealed class PhysicalDiskCounter : IDisposable
    {
        private readonly nint query;
        private readonly nint counter;

        internal PhysicalDiskCounter()
        {
            if (PdhOpenQuery(null, 0, out query) != 0) return;
            if (PdhAddEnglishCounter(query, @"\PhysicalDisk(_Total)\Disk Bytes/sec", 0, out counter) == 0)
                PdhCollectQueryData(query);
        }

        internal double? Sample() => counter != 0 && PdhCollectQueryData(query) == 0 &&
            PdhGetFormattedCounterValue(counter, 0x00000200, 0, out var value) == 0 &&
            value.Status <= 1 && value.Number >= 0 && double.IsFinite(value.Number) ? value.Number : null;

        public void Dispose() { if (query != 0) PdhCloseQuery(query); }

        [StructLayout(LayoutKind.Sequential)]
        private struct CounterValue { internal uint Status; internal double Number; }

        [DllImport("pdh.dll", EntryPoint = "PdhOpenQueryW", CharSet = CharSet.Unicode)]
        private static extern int PdhOpenQuery(string? source, nint userData, out nint query);
        [DllImport("pdh.dll", EntryPoint = "PdhAddEnglishCounterW", CharSet = CharSet.Unicode)]
        private static extern int PdhAddEnglishCounter(nint query, string path, nint userData, out nint counter);
        [DllImport("pdh.dll")]
        private static extern int PdhCollectQueryData(nint query);
        [DllImport("pdh.dll")]
        private static extern int PdhGetFormattedCounterValue(nint counter, uint format, nint type, out CounterValue value);
        [DllImport("pdh.dll")]
        private static extern int PdhCloseQuery(nint query);
    }
}
