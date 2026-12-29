using System.Collections.Concurrent;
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

internal sealed record SymptomReport(string Summary, string Advice, string Details)
{
    internal string FullText => string.Join("\n\n", Summary, Advice, Details);
}

internal sealed record NetworkCheck(string Title, string Advice, string Details);

internal static partial class WindowsDiagnostics
{
    private const string ProbeHost = "www.microsoft.com";
    private static readonly HttpClient Network = new(new HttpClientHandler { AllowAutoRedirect = false });

    internal static SymptomReport Read(DiagnosticSymptom symptom)
    {
        if (symptom == DiagnosticSymptom.Explorer)
        {
            var profile = ProfileHealth.Read();
            var problems = profile.Findings.Where(f => f.State != ProfilePathState.Present)
                .Select(f => $"{f.Name} · {f.Status} · {f.Path ?? "—"}");
            string advice = profile.Findings.Any(item => item.CanCreate)
                ? "Откройте список папок и создайте недостающие. Удалённые файлы можно поискать в корзине или резервной копии"
                : profile.EventCount > 0 ? "В журнале Windows есть записи о сбоях. Сравните время событий с моментом, когда возникла проблема"
                : "Если папка не открывается, проверьте её расположение в списке папок";
            return new(profile.Summary, advice, (string.Join("\n", problems) + "\n\n" + profile.Events).Trim());
        }

        if (symptom == DiagnosticSymptom.Startup)
        {
            var current = StartupTools.Read();
            string events = Events("Microsoft-Windows-Diagnostics-Performance/Operational",
                "(EventID=100 or EventID=101 or EventID=102 or EventID=103)");
            int count = current.Count(item => !item.Stored && !item.WindowsDisabled);
            return new($"В автозагрузке включено программ — {count}",
                count > 0 ? "Отключите только знакомые программы, которые редко используете. При следующем входе посмотрите, стал ли компьютер запускаться быстрее"
                    : "Если компьютер работает медленно после запуска, откройте «Компьютер тормозит» и начните замер", events);
        }

        long? free = CleanupTools.SystemFree();
        using var update = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired");
        using var servicing = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending");
        bool restart = update is not null || servicing is not null;
        return new(restart ? "Windows ожидает перезагрузки" :
                $"Свободное место на системном диске — {(free is long bytes ? DiskTools.Bytes(bytes) : "нет данных")}",
            restart ? "Сохраните работу, перезагрузите компьютер и проверьте обновления снова"
                : free is < 10737418240 ? "На диске мало места. Попробуйте освободить его и повторить обновление"
                : "Посмотрите последние ошибки ниже. Если обновление прервалось, повторите его в параметрах Windows",
            Events("System", "Provider[@Name='Microsoft-Windows-WindowsUpdateClient'] and (Level=2 or Level=3)"));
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

    internal static async Task<StorageReading[]> StorageAsync(bool elevated)
    {
        if (!elevated) return await Task.Run(WindowsServices.Storage);
        ConcurrentQueue<string> lines = new();
        int exit = await DiskCheck.RunAsync(DiskTools.SystemDrive, DiskCheckMode.ReadStorage, new InlineReport(lines.Enqueue));
        string? json = lines.LastOrDefault(line => line.TrimStart().StartsWith('['));
        if (exit != 0 || json is null) throw new IOException("Windows не предоставила сведения о накопителях.");
        try { return JsonSerializer.Deserialize<StorageReading[]>(json) ?? []; }
        catch (JsonException ex) { throw new IOException("Не удалось прочитать данные накопителей.", ex); }
    }

    internal static async Task<NetworkCheck> NetworkAsync(CancellationToken token)
    {
        var active = NetworkInterface.GetAllNetworkInterfaces()
            .Where(item => item.OperationalStatus == OperationalStatus.Up &&
                item.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
            .Select(item => (item.Name, Properties: item.GetIPProperties())).ToArray();
        if (active.Length == 0) return new("Нет подключения к сети", "Проверьте кабель или подключитесь к Wi-Fi и повторите проверку", "");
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
        bool connected = false;
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(6));
            try
            {
                using var response = await Network.GetAsync($"https://{ProbeHost}/", HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                connected = true;
                report.Add($"HTTPS · получен ответ HTTP {(int)response.StatusCode}");
            }
            catch (HttpRequestException) { report.Add("HTTPS · соединение не установлено."); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { report.Add("HTTPS · время ожидания истекло."); }
        }
        string details = string.Join("\n", report);
        if (connected) return new("Сайт Microsoft ответил",
            "Если не открывается только один сайт, попробуйте зайти на него позже", details);
        return !resolved
            ? new("Не удалось узнать адрес сайта", "Проверьте подключение к Wi-Fi или кабель. Если с ними всё в порядке, нажмите «Обновить адреса сайтов»", details)
            : new("Не удалось открыть сайт Microsoft", "Попробуйте открыть другой сайт. Если сайты недоступны на всех устройствах, проверьте роутер", details);
    }
}
