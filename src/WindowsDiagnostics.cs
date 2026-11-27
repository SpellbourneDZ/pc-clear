using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace PCClear;

internal enum DiagnosticSymptom { Explorer, Startup, Update }

internal sealed record StorageReading(int Number, string Name, string Media, string Bus, string Letters, string Health, int? Temperature, int? Wear,
    ulong? Hours, ulong? ReadErrors, ulong? WriteErrors)
{
    public string NameLabel => $"Диск {Number} · {Name}";
    public string MediaLabel => Media is "HDD" or "SSD" or "SCM" ? Media : Bus == "NVMe" ? Bus : "—";
    public string HealthLabel => Health switch { "Healthy" => "Исправен", "Warning" => "Внимание", "Unhealthy" => "Неисправен", _ => "Нет данных" };
    public string TemperatureLabel => Temperature is > 0 ? $"{Temperature} °C" : "—";
    public string WearLabel => Wear is not null ? $"{Wear}%" : "—";
    public string HoursLabel => Hours?.ToString("N0", DiskTools.Russian) ?? "—";
    public string ErrorsLabel => $"{ReadErrors?.ToString() ?? "—"} / {WriteErrors?.ToString() ?? "—"}";
}

internal static partial class WindowsDiagnostics
{
    private const string ProbeHost = "www.microsoft.com";
    private static readonly HttpClient Network = new(new HttpClientHandler { AllowAutoRedirect = false });

    internal static string Read(DiagnosticSymptom symptom)
    {
        if (symptom == DiagnosticSymptom.Explorer)
        {
            var profile = ProfileHealth.Read();
            var problems = profile.Findings.Where(f => f.State != ProfilePathState.Present)
                .Select(f => $"{f.Name} · {f.Status} · {f.Path ?? "—"}");
            return profile.Summary + "\n" + string.Join("\n", problems) + "\n\n" +
                profile.Events + "\n\nДействие: откройте проверку профиля и проверьте найденные пути после исправления.";
        }

        if (symptom == DiagnosticSymptom.Startup)
        {
            var current = StartupTools.Read();
            string events = Events("Microsoft-Windows-Diagnostics-Performance/Operational",
                "(EventID=100 or EventID=101 or EventID=102 or EventID=103)");
            return $"Активных записей автозагрузки — {current.Count(item => !item.Stored && !item.WindowsDisabled)}.\n\n{events}\n\n" +
                "Действие: проверьте автозагрузку. После следующего входа сравните новые события с предыдущими.";
        }

        long? free = CleanupTools.SystemFree();
        using var update = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired");
        using var servicing = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending");
        bool restart = update is not null || servicing is not null;
        return $"Свободно на системном диске — {(free is long bytes ? DiskTools.Bytes(bytes) : "нет данных")}.\n" +
            (restart ? "Windows сообщает о незавершённой перезагрузке.\n" : "Признаков ожидаемой перезагрузки по журналу обслуживания нет.\n") +
            "\n" + Events("System", "Provider[@Name='Microsoft-Windows-WindowsUpdateClient'] and (Level=2 or Level=3)") +
            "\n\n" + (restart ? "Действие: сохраните работу, перезагрузите ПК и проверьте обновления снова."
                : free is < 10737418240 ? "Действие: проверьте свободное место и повторите поиск обновлений."
                : "Действие: откройте историю обновлений и сверьте код ошибки с последним событием.");
    }

    private static string Events(string channel, string filter)
    {
        var latest = new List<(int Id, string Date, string Text)>();
        try
        {
            string query = $"*[System[TimeCreated[timediff(@SystemTime) <= 1209600000] and ({filter})]]";
            using var reader = new EventLogReader(new EventLogQuery(channel, PathType.LogName, query) { ReverseDirection = true });
            for (int i = 0; i < 35; i++)
            {
                using var entry = reader.ReadEvent();
                if (entry is null) break;
                string? detail = null;
                try { detail = entry.FormatDescription(); }
                catch (EventLogException) { }
                latest.Add((entry.Id, entry.TimeCreated?.ToString("g", DiskTools.Russian) ?? "—", detail?.Trim()
                    ?? string.Join(" · ", entry.Properties.Take(8).Select(item => item.Value))));
            }
        }
        catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return "Журнал Windows недоступен.";
        }
        if (latest.Count == 0) return "Подходящих событий за 14 дней не найдено.";
        string counts = string.Join(" · ", latest.GroupBy(item => item.Id).Select(group => $"{group.Key} × {group.Count()}"));
        return $"Коды в последних записях · {counts}\n\n" +
            string.Join("\n\n", latest.Take(7).Select(item => $"{item.Date} · событие {item.Id}\n{item.Text}"));
    }

    internal static string Redact(string report)
    {
        report = PrivatePath().Replace(report, "<путь>");
        foreach (string value in new[] { Environment.UserName, Environment.MachineName }.Distinct(DiskTools.Paths))
        {
            if (string.IsNullOrWhiteSpace(value)) continue;
            report = Regex.Replace(report, $@"(?<![\p{{L}}\p{{N}}_-]){Regex.Escape(value)}(?![\p{{L}}\p{{N}}_-])",
                "<скрыто>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }
        return report;
    }

    [GeneratedRegex("""(?i)(?:[A-Z]:[\\/]|\\\\[^\s\\]+\\|%(?:USERPROFILE|LOCALAPPDATA|APPDATA|TEMP)%\\)[^\r\n"<>|]*""")]
    private static partial Regex PrivatePath();

    internal static ProcessStartInfo StorageCommand() => DiskCheck.HiddenPowerShell("""
        $WarningPreference = 'SilentlyContinue'
        $ErrorActionPreference = 'Stop'
        $devices = @(Get-PhysicalDisk -ErrorAction SilentlyContinue)
        $result = @(
            foreach ($d in Get-Disk) {
                $partitions = @(Get-Partition -DiskNumber $d.Number -ErrorAction SilentlyContinue |
                    Where-Object { $_.DriveLetter -match '^[A-Z]$' } | ForEach-Object { "$($_.DriveLetter):" })
                $counter = $null
                try { $counter = $d | Get-StorageReliabilityCounter -ErrorAction Stop } catch {}
                $matched = @($devices | Where-Object { $_.UniqueId -and $_.UniqueId -eq $d.UniqueId })
                $media = ''
                if ($matched.Count -eq 1) {
                    $media = [string]$matched[0].MediaType
                    if ($null -eq $counter) { try { $counter = $matched[0] | Get-StorageReliabilityCounter -ErrorAction Stop } catch {} }
                }
                [pscustomobject]@{
                    Number = [int]$d.Number; Name = [string]$d.FriendlyName; Media = $media; Bus = [string]$d.BusType
                    Letters = [string]($partitions -join ', ')
                    Health = [string]$d.HealthStatus; Temperature = $counter.Temperature; Wear = $counter.Wear
                    Hours = $counter.PowerOnHours; ReadErrors = $counter.ReadErrorsUncorrected
                    WriteErrors = $counter.WriteErrorsUncorrected
                }
            }
        )
        ConvertTo-Json -InputObject $result -Compress
        """);

    internal static async Task<StorageReading[]> StorageAsync(bool elevated)
    {
        ConcurrentQueue<string> lines = new();
        int exit = elevated
            ? await DiskCheck.RunAsync(DiskTools.SystemDrive, DiskCheckMode.ReadStorage, new Progress<string>(lines.Enqueue))
            : await DiskCheck.RunToolAsync(StorageCommand(), lines.Enqueue);
        string? json = lines.LastOrDefault(line => line.TrimStart().StartsWith('['));
        if (exit != 0 || json is null) throw new IOException("Windows не предоставила сведения о накопителях.");
        try { return JsonSerializer.Deserialize<StorageReading[]>(json) ?? []; }
        catch (JsonException ex) { throw new IOException("Не удалось прочитать данные накопителей.", ex); }
    }

    internal static async Task<string> NetworkAsync(CancellationToken token)
    {
        var active = NetworkInterface.GetAllNetworkInterfaces()
            .Where(item => item.OperationalStatus == OperationalStatus.Up &&
                item.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
            .Select(item => (item.Name, Properties: item.GetIPProperties())).ToArray();
        if (active.Length == 0) return "Адаптеры · подключение отсутствует. Проверьте кабель или подключитесь к Wi-Fi.";
        List<string> report = [$"Адаптеры · {string.Join(", ", active.Select(item => item.Name))}"];
        var gateways = active.SelectMany(item => item.Properties.GatewayAddresses.Select(ip => ip.Address))
            .Where(ip => !ip.Equals(IPAddress.Any) && !ip.Equals(IPAddress.IPv6Any)).Distinct().Take(5).ToArray();
        bool[] replies = await Task.WhenAll(gateways.Select(async ip =>
        {
            try
            {
                using var ping = new Ping();
                return (await ping.SendPingAsync(ip, 1200).WaitAsync(token)).Status == IPStatus.Success;
            }
            catch (Exception ex) when (ex is PingException or SocketException) { return false; }
        }));
        report.Add(gateways.Length == 0 ? "Шлюз · не указан" : replies.Any(reply => reply)
            ? "Шлюз · есть ответ" : "Шлюз · нет ответа на ping. Некоторые маршрутизаторы его блокируют.");
        var servers = active.SelectMany(item => item.Properties.DnsAddresses).Distinct().ToArray();
        report.Add($"DNS-серверы · {(servers.Length > 0 ? string.Join(", ", servers.Select(ip => ip.ToString())) : "не найдены")}");
        bool resolved;
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(4));
            try { resolved = (await Dns.GetHostAddressesAsync(ProbeHost, timeout.Token)).Length > 0; }
            catch (SocketException) { resolved = false; }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { resolved = false; }
        }
        report.Add($"DNS · {(resolved ? "имя Microsoft разрешается" : "имя Microsoft не разрешается")}");
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(6));
            try
            {
                using var response = await Network.GetAsync($"https://{ProbeHost}/", HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                report.Add($"HTTPS · получен ответ HTTP {(int)response.StatusCode}");
            }
            catch (HttpRequestException) { report.Add("HTTPS · соединение не установлено."); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { report.Add("HTTPS · время ожидания истекло."); }
        }
        if (!resolved) report.Add("Действие: очистите кэш DNS и повторите проверку.");
        return string.Join("\n", report);
    }
}
