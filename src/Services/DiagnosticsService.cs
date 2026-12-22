using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.ServiceProcess;
using System.Text;
using System.Threading.Tasks;
using ApexConnect.Models;
using Microsoft.Win32;

namespace ApexConnect.Services
{
    public static class DiagnosticsService
    {
        public static List<EndpointCheckResult> CreateDefaultEndpoints()
        {
            return new List<EndpointCheckResult>
            {
                new EndpointCheckResult { Host = "r5-crossplay.r5prod.stryder.respawn.com", Role = "Apex: Лобби / Stryder", Port = 443 },
                new EndpointCheckResult { Host = "accounts.ea.com", Role = "EA: Авторизация", Port = 443 },
                new EndpointCheckResult { Host = "signin.ea.com", Role = "EA: SSO токен", Port = 443 },
                new EndpointCheckResult { Host = "gateway.ea.com", Role = "EA: Шлюз сервисов", Port = 443 },
                new EndpointCheckResult { Host = "sdk.split.io", Role = "Apex: Split SDK", Port = 443 },
                new EndpointCheckResult { Host = "api.steampowered.com", Role = "Steam: Auth Ticket", Port = 443 },
                new EndpointCheckResult { Host = "www.youtube.com", Role = "YouTube: Сайт и API", Port = 443 },
                new EndpointCheckResult { Host = "i.ytimg.com", Role = "YouTube: Медиа / Превью", Port = 443 },
                new EndpointCheckResult { Host = "discord.com", Role = "Discord: Приложение / Web", Port = 443 },
                new EndpointCheckResult { Host = "gateway.discord.gg", Role = "Discord: WebSocket Gateway", Port = 443 },
                new EndpointCheckResult { Host = "kws4.web.telegram.org", Role = "Telegram: WS шлюз (apiws)", Port = 443 },
                new EndpointCheckResult { Host = "web.telegram.org", Role = "Telegram: Web", Port = 443 }
            };
        }

        private sealed class TlsCertificateValidationException : Exception
        {
            public SslPolicyErrors PolicyErrors { get; private set; }
            public TlsCertificateValidationException(SslPolicyErrors errors)
                : base("Недействительный TLS-сертификат (" + errors + ")")
            {
                PolicyErrors = errors;
            }
        }

        private static async Task<IPAddress> ResolveSystemDnsWithTimeoutAsync(string host, int timeoutMs)
        {
            Task<IPAddress[]> dnsTask = Dns.GetHostAddressesAsync(host);
            await WaitWithTimeoutAsync(dnsTask, timeoutMs).ConfigureAwait(false);
            IPAddress[] sysAddrs = await dnsTask.ConfigureAwait(false);
            return sysAddrs.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? sysAddrs.FirstOrDefault();
        }

        public static async Task CheckEndpointAsync(EndpointCheckResult item, int? localProxyPort = null)
        {
            item.Status = CheckStatus.Pending;
            item.Details = "Проверка DNS и TLS...";

            Task<IPAddress> sysTask = ResolveSystemDnsWithTimeoutAsync(item.Host, 1500);
            Task<List<IPAddress>> dohTask = DohResolver.ResolveAsync(item.Host);

            IPAddress sysIp = null;
            try
            {
                sysIp = await sysTask.ConfigureAwait(false);
                item.SystemDns = sysIp != null ? sysIp.ToString() : "Не найден";
            }
            catch (System.TimeoutException)
            {
                item.SystemDns = "Таймаут DNS";
            }
            catch
            {
                item.SystemDns = "Ошибка DNS";
            }

            IPAddress dohIp = null;
            try
            {
                var dohAddrs = await dohTask.ConfigureAwait(false);
                dohIp = dohAddrs.FirstOrDefault();
                item.DohDns = dohIp != null ? dohIp.ToString() : "Не найден";
            }
            catch
            {
                item.DohDns = "Ошибка DoH";
            }

            bool dnsPoisoned = sysIp == null ||
                               IPAddress.IsLoopback(sysIp) ||
                               sysIp.Equals(IPAddress.Any) ||
                               (dohIp != null && (item.SystemDns == "Ошибка DNS" || item.SystemDns == "Таймаут DNS"));

            var sw = Stopwatch.StartNew();
            bool timedOut = false;
            Exception failureEx = null;
            IPAddress actualTargetIp = null;
            try
            {
                if (localProxyPort.HasValue)
                {
                    await ProbeViaLocalProxyAsync(item.Host, item.Port, localProxyPort.Value).ConfigureAwait(false);
                    sw.Stop();
                    item.Latency = string.Format("{0} мс (Proxy)", sw.ElapsedMilliseconds);
                    item.Status = CheckStatus.Ok;
                    item.Details = "TLS успешно через User-Mode DPI / Failover";
                    return;
                }
                else
                {
                    IPAddress target = dnsPoisoned ? dohIp : (sysIp ?? dohIp);
                    actualTargetIp = target;
                    if (target == null)
                    {
                        item.Latency = "—";
                        item.Status = CheckStatus.Blocked;
                        item.Details = "Не удалось разрешить домен (DNS заблокирован)";
                        return;
                    }

                    await ProbeDirectTlsAsync(target, item.Host, item.Port).ConfigureAwait(false);
                    sw.Stop();
                    item.Latency = string.Format("{0} мс", sw.ElapsedMilliseconds);

                    if (dnsPoisoned)
                    {
                        item.Status = CheckStatus.Warning;
                        item.Details = "Системный DNS сбоит, но через DoH узел доступен";
                    }
                    else
                    {
                        item.Status = CheckStatus.Ok;
                        item.Details = "Прямое TLS-соединение успешно";
                    }
                    return;
                }
            }
            catch (System.TimeoutException ex)
            {
                sw.Stop();
                timedOut = true;
                failureEx = ex;
            }
            catch (Exception ex)
            {
                sw.Stop();
                failureEx = ex;
            }

            if (failureEx != null)
            {
                if (failureEx is TlsCertificateValidationException)
                {
                    item.Latency = string.Format("{0} мс", sw.ElapsedMilliseconds);
                    item.Status = CheckStatus.Blocked;
                    item.Details = failureEx.Message + " (возможна подмена трафика/MITM)";
                    return;
                }

                if (await TryApplyTelegramCfFallbackAsync(item, actualTargetIp ?? dohIp ?? sysIp, sw.ElapsedMilliseconds).ConfigureAwait(false))
                    return;

                if (timedOut)
                {
                    item.Latency = string.Format("> {0} мс", Math.Max(1000, sw.ElapsedMilliseconds));
                    item.Status = CheckStatus.Blocked;
                    item.Details = "Таймаут (блокировка DPI/SNI или IP; добавьте резервный прокси в пул)";
                }
                else
                {
                    item.Latency = string.Format("{0} мс", sw.ElapsedMilliseconds);
                    item.Status = CheckStatus.Blocked;
                    item.Details = "Сброс DPI/сети: " + ShortenError(failureEx);
                }
            }
        }

        private static async Task<bool> TryApplyTelegramCfFallbackAsync(EndpointCheckResult item, IPAddress blockedIp, long directMs)
        {
            if (item == null || string.IsNullOrEmpty(item.Host))
                return false;

            bool isTgWs = item.Host.Equals("kws4.web.telegram.org", StringComparison.OrdinalIgnoreCase);
            bool isTgWeb = item.Host.Equals("web.telegram.org", StringComparison.OrdinalIgnoreCase);
            if (!isTgWs && !isTgWeb)
                return false;

            try
            {
                var cfRes = await TelegramWsProxy.ProbeCfWsRelayForDiagnosticsAsync(4, System.Threading.CancellationToken.None).ConfigureAwait(false);
                if (cfRes == null || !cfRes.Item1)
                    return false;

                string ipTag = blockedIp != null ? blockedIp.ToString() : "149.154.167.99";
                if (isTgWs)
                {
                    item.Status = CheckStatus.Ok;
                    item.Latency = string.Format("{0} мс (CF WS)", cfRes.Item3);
                    item.Details = string.Format("Доступен через CF WS шлюз {0} (прямой IP {1} заблокирован)", cfRes.Item2, ipTag);
                }
                else
                {
                    item.Status = CheckStatus.Warning;
                    item.Latency = string.Format("> {0} мс (блок IP)", Math.Max(1000, directMs));
                    item.Details = string.Format("IP {0} заблокирован: Telegram Desktop работает через TG WS (1443 -> {1}), Web — через внешний прокси", ipTag, cfRes.Item2);
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static async Task<string> ProbeProxyPoolAsync(AppConfig config, int selfPort)
        {
            var pool = TlsBypassEngine.ParseProxyPool(config);
            if (pool.Count == 0)
                return "Пул резервных прокси пуст.";

            var lines = new List<string>();
            int alive = 0;
            foreach (var entry in pool)
            {
                if ((entry.Host == "127.0.0.1" || entry.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) &&
                    entry.Port == selfPort)
                    continue;

                var sw = Stopwatch.StartNew();
                bool ok = false;
                try
                {
                    using (var tcp = new TcpClient())
                    {
                        await WaitWithTimeoutAsync(tcp.ConnectAsync(entry.Host, entry.Port), 2000).ConfigureAwait(false);
                        ok = tcp.Connected;
                    }
                }
                catch { }
                sw.Stop();

                if (ok)
                {
                    alive++;
                    lines.Add(string.Format("[OK] {0} ({1} мс)", entry.DisplayName, sw.ElapsedMilliseconds));
                }
                else
                {
                    lines.Add(string.Format("[НЕТ ОТВЕТА] {0}", entry.DisplayName));
                }
            }

            return string.Format("Доступно прокси в пуле: {0} из {1}\n{2}", alive, lines.Count, string.Join("\n", lines));
        }

        private static async Task WaitWithTimeoutAsync(Task task, int timeoutMs)
        {
            using (var delayCts = new System.Threading.CancellationTokenSource())
            {
                Task delayTask = Task.Delay(timeoutMs, delayCts.Token);
                if (await Task.WhenAny(task, delayTask).ConfigureAwait(false) != task)
                {
                    var unused = task.ContinueWith(
                        t => { var ignored = t.Exception; },
                        TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
                    throw new System.TimeoutException();
                }
                delayCts.Cancel();
            }
            await task.ConfigureAwait(false);
        }

        private static async Task<int> ReadWithTimeoutAsync(Stream stream, byte[] buf, int offset, int count, int timeoutMs)
        {
            Task<int> readTask = stream.ReadAsync(buf, offset, count);
            await WaitWithTimeoutAsync(readTask, timeoutMs).ConfigureAwait(false);
            return await readTask.ConfigureAwait(false);
        }

        private static async Task AuthenticateModernTlsAsync(SslStream ssl, string host, int timeoutMs, System.Security.Authentication.SslProtocols protocols = System.Security.Authentication.SslProtocols.None)
        {
            await WaitWithTimeoutAsync(
                ssl.AuthenticateAsClientAsync(host, null, protocols, false),
                timeoutMs).ConfigureAwait(false);
        }

        private static async Task ProbeDirectTlsAsync(IPAddress ip, string sniHost, int port)
        {
            Exception firstEx = null;
            SslPolicyErrors certErrors = SslPolicyErrors.None;
            try
            {
                using (var tcp = new TcpClient(ip.AddressFamily) { NoDelay = true })
                {
                    await WaitWithTimeoutAsync(tcp.ConnectAsync(ip, port), 2000).ConfigureAwait(false);
                    using (var ssl = new SslStream(tcp.GetStream(), false, (sender, cert, chain, errs) =>
                    {
                        certErrors = errs;
                        return errs == SslPolicyErrors.None;
                    }))
                    {
                        await AuthenticateModernTlsAsync(ssl, sniHost, 3200, System.Security.Authentication.SslProtocols.None).ConfigureAwait(false);
                        return;
                    }
                }
            }
            catch (System.TimeoutException)
            {
                throw;
            }
            catch (Exception ex)
            {
                if (certErrors != SslPolicyErrors.None)
                    throw new TlsCertificateValidationException(certErrors);
                firstEx = ex;
            }

            // Retry TLS 1.2 on a fresh socket/SslStream (reusing a failed SslStream always throws InvalidOperationException)
            certErrors = SslPolicyErrors.None;
            try
            {
                using (var tcp2 = new TcpClient(ip.AddressFamily) { NoDelay = true })
                {
                    await WaitWithTimeoutAsync(tcp2.ConnectAsync(ip, port), 2000).ConfigureAwait(false);
                    using (var ssl2 = new SslStream(tcp2.GetStream(), false, (sender, cert, chain, errs) =>
                    {
                        certErrors = errs;
                        return errs == SslPolicyErrors.None;
                    }))
                    {
                        await AuthenticateModernTlsAsync(ssl2, sniHost, 3200, System.Security.Authentication.SslProtocols.Tls12).ConfigureAwait(false);
                    }
                }
            }
            catch
            {
                if (certErrors != SslPolicyErrors.None)
                    throw new TlsCertificateValidationException(certErrors);
                throw firstEx;
            }
        }

        private static bool IsHttp2xxStatusLine(string statusLine)
        {
            if (string.IsNullOrWhiteSpace(statusLine) || !statusLine.StartsWith("HTTP/1.", StringComparison.OrdinalIgnoreCase))
                return false;
            string[] parts = statusLine.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            int code;
            return parts.Length >= 2 && parts[1].Length == 3 && int.TryParse(parts[1], out code) && code >= 200 && code <= 299;
        }

        private static async Task ProbeViaLocalProxyAsync(string host, int port, int proxyPort)
        {
            using (var tcp = new TcpClient { NoDelay = true })
            {
                await WaitWithTimeoutAsync(tcp.ConnectAsync(IPAddress.Loopback, proxyPort), 3000).ConfigureAwait(false);

                NetworkStream ns = tcp.GetStream();
                byte[] req = Encoding.ASCII.GetBytes(string.Format("CONNECT {0}:{1} HTTP/1.1\r\nHost: {0}:{1}\r\n\r\n", host, port));
                await ns.WriteAsync(req, 0, req.Length).ConfigureAwait(false);

                byte[] buf = new byte[2048];
                int total = 0;
                bool headerComplete = false;
                var headerSw = Stopwatch.StartNew();
                while (total < buf.Length)
                {
                    int remainingMs = 4500 - (int)headerSw.ElapsedMilliseconds;
                    if (remainingMs <= 0)
                        throw new System.TimeoutException("Таймаут чтения ответа CONNECT от прокси");
                    int n = await ReadWithTimeoutAsync(ns, buf, total, 1, remainingMs).ConfigureAwait(false);
                    if (n <= 0)
                        throw new Exception("Прокси закрыл соединение до ответа CONNECT");
                    total += n;
                    if (total >= 4 &&
                        buf[total - 4] == (byte)'\r' &&
                        buf[total - 3] == (byte)'\n' &&
                        buf[total - 2] == (byte)'\r' &&
                        buf[total - 1] == (byte)'\n')
                    {
                        headerComplete = true;
                        break;
                    }
                }
                if (!headerComplete)
                    throw new Exception("Некорректный ответ прокси (заголовок CONNECT не завершён)");
                string header = Encoding.ASCII.GetString(buf, 0, total);
                int eol = header.IndexOf('\r');
                string statusLine = eol > 0 ? header.Substring(0, eol) : header;
                if (!IsHttp2xxStatusLine(statusLine))
                    throw new Exception("Прокси вернул отказ (" + statusLine.Trim() + ")");

                SslPolicyErrors proxyCertErrors = SslPolicyErrors.None;
                try
                {
                    using (var ssl = new SslStream(ns, false, (sender, cert, chain, errs) =>
                    {
                        proxyCertErrors = errs;
                        return errs == SslPolicyErrors.None;
                    }))
                    {
                        await AuthenticateModernTlsAsync(ssl, host, 12000).ConfigureAwait(false);
                    }
                }
                catch
                {
                    if (proxyCertErrors != SslPolicyErrors.None)
                        throw new TlsCertificateValidationException(proxyCertErrors);
                    throw;
                }
            }
        }

        public static List<ConflictItem> ScanJavelinAndSystemConflicts()
        {
            var items = new List<ConflictItem>();

            string[] suspectServices = { "GoodbyeDPI" };
            ServiceController[] services = null;
            ServiceController[] drivers = null;
            try
            {
                services = ServiceController.GetServices();
                drivers = ServiceController.GetDevices();
                foreach (var svc in services.Concat(drivers))
                {
                    if (suspectServices.Any(s => svc.ServiceName.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        if (svc.Status == ServiceControllerStatus.Running || svc.Status == ServiceControllerStatus.StartPending)
                        {
                            items.Add(new ConflictItem
                            {
                                Name = string.Format("Активная сторонняя служба: {0}", svc.ServiceName),
                                Type = "Driver/Service",
                                Severity = "Warning",
                                Description = "Сторонний DPI-сервис может дублировать встроенный движок.",
                                TargetId = svc.ServiceName,
                                CanAutoFix = true
                            });
                        }
                    }
                }
            }
            catch { }
            finally
            {
                if (services != null) foreach (var s in services) { try { s.Dispose(); } catch { } }
                if (drivers != null) foreach (var d in drivers) { try { d.Dispose(); } catch { } }
            }

            var processChecks = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "goodbyedpi", "Сторонний процесс GoodbyeDPI может мешать встроенному DPI-движку." },
                { "vgtray", "Riot Vanguard активен в трее — известный конфликт с EA Javelin (зависание на запуске)." },
                { "Proxifier", "Proxifier перехватывает драйверные сокеты и может блокироваться Javelin." }
            };

            foreach (var kv in processChecks)
            {
                try
                {
                    if (NetworkFixerService.IsProcessRunning(kv.Key))
                    {
                        items.Add(new ConflictItem
                        {
                            Name = string.Format("Процесс: {0}.exe", kv.Key),
                            Type = "Process",
                            Severity = kv.Key == "vgtray" ? "Warning" : "Critical",
                            Description = kv.Value,
                            TargetId = kv.Key,
                            CanAutoFix = true
                        });
                    }
                }
                catch { }
            }

            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecurityProviders\SCHANNEL", false))
                {
                    object val = key != null ? key.GetValue("ManualCredValidation") : null;
                    if (val == null || Convert.ToInt32(val) != 0)
                    {
                        items.Add(new ConflictItem
                        {
                            Name = "SCHANNEL ManualCredValidation",
                            Type = "Registry",
                            Severity = "Info",
                            Description = "Параметр ManualCredValidation=0 помогает при зависании TLS-авторизации EA на Windows.",
                            TargetId = "SCHANNEL",
                            CanAutoFix = true
                        });
                    }
                }
            }
            catch { }

            try
            {
                string hostsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"drivers\etc\hosts");
                if (File.Exists(hostsPath))
                {
                    string[] lines = File.ReadAllLines(hostsPath);
                    bool inOurBlock = false;
                    bool hasExternalEa = false;
                    for (int i = 0; i < lines.Length; i++)
                    {
                        string trimmed = lines[i].Trim();
                        if (trimmed == "# BEGIN APEXCONNECT")
                        {
                            bool hasClosingEnd = false;
                            for (int j = i + 1; j < lines.Length; j++)
                            {
                                string nextTrim = lines[j].Trim();
                                if (nextTrim == "# END APEXCONNECT") { hasClosingEnd = true; break; }
                                if (nextTrim == "# BEGIN APEXCONNECT") break;
                            }
                            if (hasClosingEnd) inOurBlock = true;
                            continue;
                        }
                        if (trimmed == "# END APEXCONNECT") { inOurBlock = false; continue; }
                        if (!inOurBlock && NetworkFixerService.IsEaRespawnHostsLine(lines[i]))
                        {
                            hasExternalEa = true;
                            break;
                        }
                    }

                    if (hasExternalEa)
                    {
                        items.Add(new ConflictItem
                        {
                            Name = "Сторонние записи EA/Respawn в hosts",
                            Type = "Hosts",
                            Severity = "Warning",
                            Description = "В файле hosts найдены старые IP для EA/Respawn — устаревший IP вызывает бесконечную загрузку.",
                            TargetId = "HOSTS_CLEAN",
                            CanAutoFix = true
                        });
                    }
                }
            }
            catch { }

            return items;
        }

        private static string ShortenError(Exception ex)
        {
            string msg = (ex.InnerException != null && !string.IsNullOrWhiteSpace(ex.InnerException.Message))
                ? ex.InnerException.Message
                : ex.Message;

            if (string.IsNullOrWhiteSpace(msg)) return "Неизвестная ошибка";
            int dot = msg.IndexOf('.');
            string s = dot > 12 ? msg.Substring(0, dot) : msg;
            return s.Length > 75 ? s.Substring(0, 75) + "..." : s;
        }
    }
}
