using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ApexConnect.Models;
using Microsoft.Win32;

namespace ApexConnect.Services
{
    public class TlsFragmentProxy : IDisposable
    {
        [DllImport("wininet.dll", SetLastError = true)]
        private static extern bool InternetSetOption(IntPtr hInternet, int dwOption, IntPtr lpBuffer, int dwBufferLength);

        private const int INTERNET_OPTION_SETTINGS_CHANGED = 39;
        private const int INTERNET_OPTION_REFRESH = 37;
        private const string InternetSettingsKey = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";

        private class StickyRoute
        {
            public bool UseUpstream { get; set; }
            public UpstreamProxyEntry Upstream { get; set; }
            public DpiStrategy Strategy { get; set; }
            public IPAddress Ip { get; set; }
            public DateTime CachedAt { get; set; }
        }

        private class DirectAttemptResult
        {
            public TcpClient Client { get; set; }
            public int ReadBytes { get; set; }
            public bool TcpConnectFailed { get; set; }
        }

        private readonly ConcurrentDictionary<string, StickyRoute> _stickyRoutes =
            new ConcurrentDictionary<string, StickyRoute>(StringComparer.OrdinalIgnoreCase);

        private readonly ConcurrentDictionary<IPAddress, DateTime> _unreachableIps =
            new ConcurrentDictionary<IPAddress, DateTime>();

        private static readonly IPAddress[] SeedCloudflareAnycastIps =
        {
            IPAddress.Parse("104.17.147.22"),
            IPAddress.Parse("104.19.222.79"),
            IPAddress.Parse("188.114.97.3"),
            IPAddress.Parse("172.67.195.218"),
            IPAddress.Parse("188.114.96.7"),
            IPAddress.Parse("162.159.137.42"),
            IPAddress.Parse("172.66.40.148"),
            IPAddress.Parse("172.64.155.100")
        };

        private static readonly IPAddress[] SeedTwimgFastlyAnycastIps =
        {
            IPAddress.Parse("199.232.40.159"),
            IPAddress.Parse("151.101.128.159"),
            IPAddress.Parse("151.101.64.159"),
            IPAddress.Parse("199.232.192.159"),
            IPAddress.Parse("151.101.192.159"),
            IPAddress.Parse("151.101.0.159")
        };

        private static readonly IPAddress[] SeedRobloxAnycastIps =
        {
            IPAddress.Parse("128.116.21.3"),
            IPAddress.Parse("128.116.31.3"),
            IPAddress.Parse("128.116.44.3"),
            IPAddress.Parse("128.116.5.3"),
            IPAddress.Parse("128.116.102.3")
        };

        private static readonly IPAddress[] SeedSoundCloudBackupIps =
        {
            IPAddress.Parse("52.84.150.10"),
            IPAddress.Parse("52.84.150.99"),
            IPAddress.Parse("52.84.150.57"),
            IPAddress.Parse("52.84.150.52"),
            IPAddress.Parse("52.84.150.39"),
            IPAddress.Parse("52.84.150.35")
        };

        private static readonly IPAddress[] Seed4PdaBackupIps =
        {
            IPAddress.Parse("8.6.112.7"),
            IPAddress.Parse("8.47.69.5"),
            IPAddress.Parse("8.6.112.8"),
            IPAddress.Parse("8.6.112.6"),
            IPAddress.Parse("8.47.69.6"),
            IPAddress.Parse("8.47.69.8"),
            IPAddress.Parse("8.6.112.5"),
            IPAddress.Parse("8.47.69.7")
        };

        private static volatile IPAddress[] _cloudflareIps = SeedCloudflareAnycastIps;
        private static volatile IPAddress[] _twimgFastlyIps = SeedTwimgFastlyAnycastIps;
        private static volatile IPAddress[] _robloxIps = SeedRobloxAnycastIps;
        private static volatile IPAddress[] _soundCloudIps = SeedSoundCloudBackupIps;
        private static volatile IPAddress[] _fourPdaIps = Seed4PdaBackupIps;

        private static readonly SemaphoreSlim _altRefreshLock = new SemaphoreSlim(1, 1);
        public static volatile string LastAlternativesSummary = "первичная проверка через 10 с...";
        public static DateTime LastAlternativesCheckLocal { get; private set; }

        private TcpListener _listener;
        private CancellationTokenSource _cts;
        private bool _pacApplied;
        private string _prevAutoConfigUrl;
        private string _appliedPacUrl;
        private bool _hasPrevAutoConfig;
        private long _fragmentedHandshakes;
        private long _failoverSwitches;
        private string _lastActiveRoute = "User-Mode DPI (локально)";
        private int _hasPreferredStrategy;
        private DpiStrategy _preferredStrategy = DpiStrategy.ZapretMultiSplit;

        public bool IsRunning { get; private set; }
        public int ListenPort { get; private set; }
        public long FragmentedHandshakes { get { return Interlocked.Read(ref _fragmentedHandshakes); } }
        public long FailoverSwitches { get { return Interlocked.Read(ref _failoverSwitches); } }
        public string LastActiveRoute { get { return _lastActiveRoute; } }

        private AppConfig _config = new AppConfig();

        private static readonly string[] ApexDomains =
        {
            "stryder.respawn.com",
            "respawn.com",
            "ea.com",
            "split.io",
            "vivox.com",
            "akamaihd.net"
        };

        private static readonly string[] YouTubeDomains =
        {
            "youtube.com",
            "youtu.be",
            "googlevideo.com",
            "ytimg.com",
            "ggpht.com",
            "youtubei.googleapis.com",
            "youtube.googleapis.com",
            "jnn-pa.googleapis.com",
            "youtube-nocookie.com",
            "googleusercontent.com",
            "gstatic.com"
        };

        private static readonly string[] DiscordDomains =
        {
            "discord.com",
            "discordapp.com",
            "discordapp.net",
            "discord.gg",
            "discord.media",
            "discordcdn.com",
            "discordstatus.com",
            "discord-attachments-uploads-prd.storage.googleapis.com"
        };

        private static readonly string[] TelegramDomains =
        {
            "telegram.org",
            "t.me",
            "telegram.me",
            "telegra.ph",
            "telesco.pe",
            "tdesktop.com",
            "tg.dev"
        };

        private static readonly string[] PopularSitesDomains =
        {
            // Roblox
            "roblox.com",
            "rbxcdn.com",
            "robloxlabs.com",
            "rbx.com",
            "rbxinfra.net",
            // Twitch
            "twitch.tv",
            "ttvnw.net",
            "jtvnw.net",
            "twitchcdn.net",
            "ext-twitch.tv",
            "twitchsvc.net",
            "live-video.net",
            // SoundCloud
            "soundcloud.com",
            "sndcdn.com",
            // Rutracker & NNM-Club & 4PDA
            "rutracker.org",
            "rutracker.net",
            "rutracker.nl",
            "rutracker.cc",
            "t-ru.org",
            "nnmclub.to",
            "nnm-club.me",
            "nnm-club.name",
            "nnmstatic.win",
            "4pda.to",
            "4pda.ru",
            "4pda.ws",
            // Twitter / X
            "twitter.com",
            "twimg.com",
            "t.co",
            "x.com",
            "tweetdeck.com"
        };

        public void Start(AppConfig config)
        {
            if (IsRunning)
                Stop();

            _config = config ?? new AppConfig();
            _stickyRoutes.Clear();
            _cts = new CancellationTokenSource();

            int port = _config.ProxyPort > 1024 && _config.ProxyPort < 65535 ? _config.ProxyPort : 18080;
            TcpListener listener = null;
            // Retry the configured port briefly on rapid restarts so PAC URL stays stable on port 18080
            for (int retry = 0; retry < 3 && listener == null; retry++)
            {
                try
                {
                    listener = new TcpListener(IPAddress.Loopback, port);
                    listener.Start();
                    ListenPort = port;
                    break;
                }
                catch
                {
                    try { if (listener != null) listener.Stop(); } catch { }
                    listener = null;
                    if (retry < 2) Thread.Sleep(150);
                }
            }
            for (int attempt = 1; attempt < 10 && listener == null; attempt++)
            {
                try
                {
                    listener = new TcpListener(IPAddress.Loopback, port + attempt);
                    listener.Start();
                    ListenPort = port + attempt;
                    break;
                }
                catch
                {
                    try { if (listener != null) listener.Stop(); } catch { }
                    listener = null;
                }
            }

            if (listener == null)
            {
                try { _cts.Dispose(); } catch { }
                _cts = null;
                throw new InvalidOperationException("Не удалось открыть локальный порт прокси.");
            }

            _listener = listener;
            CancellationToken runToken = _cts.Token;
            IsRunning = true;
            _lastActiveRoute = _config.UseUpstreamProxy ? "Внешний прокси (приоритет)" : "Авто (DPI + Failover)";
            LoggerService.Success(string.Format("User-Mode прокси (HTTP+SOCKS5+PAC) запущен на 127.0.0.1:{0} (без WinDivert).", ListenPort));

            if (_config.UseSystemPac)
                ApplySystemPac(true);
            else
                CleanupOrphanedOurPac();

            Task.Run(() => AcceptLoopAsync(listener, runToken));
            Task.Run(() => PeriodicAlternativesRefreshLoopAsync(runToken));
        }

        private async Task PeriodicAlternativesRefreshLoopAsync(CancellationToken ct)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
                if (!ct.IsCancellationRequested && (_config == null || _config.AutoRefreshAlternativesHourly))
                {
                    if (LastAlternativesCheckLocal == DateTime.MinValue || (DateTime.Now - LastAlternativesCheckLocal).TotalMinutes >= 55)
                        await RefreshAllAlternativePoolsAsync(_config, ct).ConfigureAwait(false);
                }

                while (!ct.IsCancellationRequested)
                {
                    await Task.Delay(TimeSpan.FromHours(1), ct).ConfigureAwait(false);
                    if (ct.IsCancellationRequested) break;
                    if (_config == null || _config.AutoRefreshAlternativesHourly)
                        await RefreshAllAlternativePoolsAsync(_config, ct).ConfigureAwait(false);
                }
            }
            catch { }
        }

        private class PoolBenchmarkResult
        {
            public string Name { get; set; }
            public IPAddress[] RankedIps { get; set; }
            public int AliveCount { get; set; }
            public int TotalCount { get; set; }
            public int BestMs { get; set; }
        }

        public async Task<string> RefreshAllAlternativePoolsAsync(AppConfig config, CancellationToken ct)
        {
            if (!await _altRefreshLock.WaitAsync(200, ct).ConfigureAwait(false))
                return LastAlternativesSummary;

            try
            {
                AppConfig cfg = config ?? _config ?? new AppConfig();
                Task<string> dohTask = DohResolver.RefreshEndpointOrderAsync(ct);

                Task<PoolBenchmarkResult> cfTask = BenchmarkPoolAsync("CF", SeedCloudflareAnycastIps, _cloudflareIps, "discord.com", "cloudflare.com", false, ct);
                Task<PoolBenchmarkResult> fastlyTask = BenchmarkPoolAsync("Fastly", SeedTwimgFastlyAnycastIps, _twimgFastlyIps, "pbs.twimg.com", "www.fastly.com", false, ct);
                Task<PoolBenchmarkResult> robloxTask = BenchmarkPoolAsync("Roblox", SeedRobloxAnycastIps, _robloxIps, "www.roblox.com", "www.roblox.com", false, ct);
                Task<PoolBenchmarkResult> scTask = BenchmarkPoolAsync("SoundCloud", SeedSoundCloudBackupIps, _soundCloudIps, "soundcloud.com", "d1.cloudfront.net", true, ct);
                Task<PoolBenchmarkResult> pdaTask = BenchmarkPoolAsync("4PDA", Seed4PdaBackupIps, _fourPdaIps, "4pda.to", "4pda.to", false, ct);

                string dohBest = await dohTask.ConfigureAwait(false);
                await Task.WhenAll(cfTask, fastlyTask, robloxTask, scTask, pdaTask).ConfigureAwait(false);

                _cloudflareIps = ApplyPoolResult(_cloudflareIps, cfTask.Result);
                _twimgFastlyIps = ApplyPoolResult(_twimgFastlyIps, fastlyTask.Result);
                _robloxIps = ApplyPoolResult(_robloxIps, robloxTask.Result);
                _soundCloudIps = ApplyPoolResult(_soundCloudIps, scTask.Result);
                _fourPdaIps = ApplyPoolResult(_fourPdaIps, pdaTask.Result);

                // Clear sticky & stale unreachable cooldowns so freshly ranked #1 nodes take effect immediately
                _stickyRoutes.Clear();
                DateTime cutoff = DateTime.UtcNow.AddMinutes(-10);
                foreach (var kv in _unreachableIps)
                {
                    if (kv.Value < cutoff)
                    {
                        DateTime removed;
                        _unreachableIps.TryRemove(kv.Key, out removed);
                    }
                }

                var proxyPool = GetFilteredProxyPool(cfg, ListenPort);
                int aliveProxies = 0;
                if (proxyPool.Count > 0)
                {
                    var pTasks = new List<Task<bool>>(proxyPool.Count);
                    foreach (var p in proxyPool)
                        pTasks.Add(CheckTcpAliveAsync(p.Host, p.Port, 1200, ct));
                    bool[] pRes = await Task.WhenAll(pTasks).ConfigureAwait(false);
                    foreach (bool ok in pRes)
                        if (ok) aliveProxies++;
                }

                LastAlternativesCheckLocal = DateTime.Now;
                string summary = string.Format(
                    "Обновлено {0:HH:mm} • DoH: {1} | {2} | {3} | {4} | {5} | {6} | Резерв: {7}/{8}",
                    LastAlternativesCheckLocal,
                    dohBest,
                    FormatPoolStat(cfTask.Result),
                    FormatPoolStat(fastlyTask.Result),
                    FormatPoolStat(robloxTask.Result),
                    FormatPoolStat(scTask.Result),
                    FormatPoolStat(pdaTask.Result),
                    aliveProxies,
                    proxyPool.Count);

                LastAlternativesSummary = summary;
                LoggerService.Success("Автообновление альтернатив (1ч): " + summary);
                return summary;
            }
            catch (Exception ex)
            {
                LoggerService.Warn("Ошибка обновления альтернатив: " + ex.Message);
                return LastAlternativesSummary;
            }
            finally
            {
                _altRefreshLock.Release();
            }
        }

        private IPAddress[] ApplyPoolResult(IPAddress[] currentField, PoolBenchmarkResult res)
        {
            if (res == null || res.RankedIps == null || res.RankedIps.Length == 0)
                return currentField;
            foreach (IPAddress okIp in res.RankedIps)
            {
                DateTime dummy;
                _unreachableIps.TryRemove(okIp, out dummy);
            }
            return res.RankedIps;
        }

        private static string FormatPoolStat(PoolBenchmarkResult r)
        {
            if (r == null) return "—";
            return r.AliveCount > 0
                ? string.Format("{0} {1}/{2} ({3} мс)", r.Name, r.AliveCount, r.TotalCount, r.BestMs)
                : string.Format("{0} 0/{1}", r.Name, r.TotalCount);
        }

        private static async Task<PoolBenchmarkResult> BenchmarkPoolAsync(
            string name,
            IPAddress[] seedIps,
            IPAddress[] currentIps,
            string dohDiscoveryHost,
            string tlsSniHost,
            bool acceptTlsAlertResponse,
            CancellationToken ct)
        {
            var candidates = new List<IPAddress>();
            if (seedIps != null) AppendUniqueIps(candidates, seedIps);
            if (currentIps != null) AppendUniqueIps(candidates, currentIps);

            try
            {
                var discovered = await DohResolver.ResolveAsync(dohDiscoveryHost, ct).ConfigureAwait(false);
                foreach (IPAddress dip in discovered)
                {
                    if (candidates.Count >= 12) break;
                    if (!candidates.Contains(dip))
                        candidates.Add(dip);
                }
            }
            catch { }

            var probeTasks = new List<Task<KeyValuePair<IPAddress, int>>>(candidates.Count);
            foreach (IPAddress ip in candidates)
                probeTasks.Add(ProbeSingleCandidateAsync(ip, tlsSniHost, acceptTlsAlertResponse, 2800, ct));

            KeyValuePair<IPAddress, int>[] results = await Task.WhenAll(probeTasks).ConfigureAwait(false);
            var working = new List<KeyValuePair<IPAddress, int>>();
            foreach (var r in results)
            {
                if (r.Value > 0)
                    working.Add(r);
            }

            working.Sort((a, b) => a.Value.CompareTo(b.Value));
            var rankedList = new List<IPAddress>(8);
            foreach (var w in working)
            {
                if (rankedList.Count >= 8) break;
                if (!rankedList.Contains(w.Key))
                    rankedList.Add(w.Key);
            }
            // Preserve remaining seed IPs after ranked working IPs so transient blips never shrink the backup pool to 1 IP
            if (seedIps != null && rankedList.Count > 0 && rankedList.Count < 6)
            {
                foreach (IPAddress seedIp in seedIps)
                {
                    if (rankedList.Count >= 8) break;
                    if (!rankedList.Contains(seedIp))
                        rankedList.Add(seedIp);
                }
            }
            var ranked = rankedList.ToArray();

            return new PoolBenchmarkResult
            {
                Name = name,
                RankedIps = ranked,
                AliveCount = working.Count,
                TotalCount = candidates.Count,
                BestMs = working.Count > 0 ? working[0].Value : 0
            };
        }

        private static async Task<KeyValuePair<IPAddress, int>> ProbeSingleCandidateAsync(
            IPAddress ip, string tlsSniHost, bool acceptTlsAlertResponse, int timeoutMs, CancellationToken ct)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    timeoutCts.CancelAfter(timeoutMs);
                    using (var tcp = new TcpClient(AddressFamily.InterNetwork))
                    using (timeoutCts.Token.Register(() => { try { tcp.Close(); } catch { } }))
                    {
                        await tcp.ConnectAsync(ip, 443).ConfigureAwait(false);
                        using (var dpiStream = new FragmentingStream(tcp.Client, tcp.GetStream(), DpiStrategy.ZapretMultiSplit, 3))
                        using (var ssl = new SslStream(dpiStream, false, (s, cert, chain, err) => true))
                        {
                            try
                            {
                                await ssl.AuthenticateAsClientAsync(tlsSniHost).ConfigureAwait(false);
                                sw.Stop();
                                if (ssl.RemoteCertificate != null)
                                    return new KeyValuePair<IPAddress, int>(ip, Math.Max(1, (int)sw.ElapsedMilliseconds));
                            }
                            catch (Exception tlsEx)
                            {
                                sw.Stop();
                                if (acceptTlsAlertResponse &&
                                    sw.ElapsedMilliseconds < 1500 &&
                                    !(tlsEx is SocketException) &&
                                    !(tlsEx is IOException) &&
                                    (tlsEx is System.Security.Authentication.AuthenticationException || tlsEx is System.ComponentModel.Win32Exception))
                                {
                                    return new KeyValuePair<IPAddress, int>(ip, Math.Max(1, (int)sw.ElapsedMilliseconds));
                                }
                            }
                        }
                    }
                }
            }
            catch { }
            return new KeyValuePair<IPAddress, int>(ip, -1);
        }

        private static async Task<bool> CheckTcpAliveAsync(string host, int port, int timeoutMs, CancellationToken ct)
        {
            try
            {
                using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    timeoutCts.CancelAfter(timeoutMs);
                    using (var tcp = new TcpClient())
                    using (timeoutCts.Token.Register(() => { try { tcp.Close(); } catch { } }))
                    {
                        await tcp.ConnectAsync(host, port).ConfigureAwait(false);
                        return tcp.Connected;
                    }
                }
            }
            catch
            {
                return false;
            }
        }

        public void Stop()
        {
            if (!IsRunning && !_pacApplied)
                return;

            var cts = Interlocked.Exchange(ref _cts, null);
            try { if (cts != null) cts.Cancel(); } catch { }
            var listener = Interlocked.Exchange(ref _listener, null);
            try { if (listener != null) listener.Stop(); } catch { }
            // Do not dispose cts synchronously while detached connection tasks may still call CreateLinkedTokenSource(ct)

            if (_pacApplied)
                ApplySystemPac(false);

            IsRunning = false;
            _stickyRoutes.Clear();
            LoggerService.Info("User-Mode прокси остановлен, настройки PAC восстановлены.");
        }

        public void RefreshPacIfRunning(AppConfig config)
        {
            _config = config ?? new AppConfig();
            _stickyRoutes.Clear();
            if (IsRunning)
            {
                if (_config.UseSystemPac)
                {
                    ApplySystemPac(true);
                }
                else if (_pacApplied)
                {
                    ApplySystemPac(false);
                }
            }
        }

        private static bool HasActiveFakeIpTun()
        {
            try
            {
                foreach (var nic in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up)
                        continue;
                    foreach (var ua in nic.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address != null && ua.Address.AddressFamily == AddressFamily.InterNetwork)
                        {
                            byte[] b = ua.Address.GetAddressBytes();
                            if (b[0] == 198 && (b[1] == 18 || b[1] == 19))
                                return true;
                        }
                    }
                }
            }
            catch { }
            return false;
        }

        private static bool IsHostRoutedToFakeIpTun(string sampleHost)
        {
            if (!HasActiveFakeIpTun())
                return false;
            try
            {
                IPAddress[] addrs = Dns.GetHostAddresses(sampleHost);
                if (addrs == null || addrs.Length == 0)
                    return false;
                bool hasFakeIp = false;
                bool hasRealPublicIp = false;
                foreach (IPAddress ip in addrs)
                {
                    if (ip.AddressFamily != AddressFamily.InterNetwork)
                        continue;
                    byte[] b = ip.GetAddressBytes();
                    if (b[0] == 198 && (b[1] == 18 || b[1] == 19))
                        hasFakeIp = true;
                    else if (DohResolver.IsValidPublicIpv4(ip))
                        hasRealPublicIp = true;
                }
                return hasFakeIp && !hasRealPublicIp;
            }
            catch
            {
                return false;
            }
        }

        private List<string> GetPacDomains()
        {
            var domains = new List<string>();
            // Also treat a winws2 restart window as offloaded, so Chrome never caches a PAC that sends googlevideo.com into the slow user-mode proxy
            bool offloadedToWinws = (EmbeddedZapretEngine.IsRunning() || EmbeddedZapretEngine.IsRestarting) && !_config.UseUpstreamProxy;
            // Only bypass ApexDomains in PAC when a Fake-IP TUN (198.18.0.0/15) actually resolves the Apex/EA host into Fake-IP
            // (preserves PAC protection for split-VPN setups where TUN is up but Apex/EA goes direct)
            bool skipApexPacForTun = !_config.UseUpstreamProxy &&
                (IsHostRoutedToFakeIpTun("r5-crossplay.r5prod.stryder.respawn.com") || IsHostRoutedToFakeIpTun("accounts.ea.com"));
            if (_config.EnableApex && !skipApexPacForTun) domains.AddRange(ApexDomains);
            if (!offloadedToWinws)
            {
                if (_config.EnableYouTube) domains.AddRange(YouTubeDomains);
                if (_config.EnableDiscord) domains.AddRange(DiscordDomains);
                if (_config.EnablePopularSites) domains.AddRange(PopularSitesDomains);
            }
            if (_config.EnableTelegram) domains.AddRange(TelegramDomains);
            return domains;
        }

        private static bool IsOurPacUrl(string url)
        {
            Uri pac;
            return Uri.TryCreate(url, UriKind.Absolute, out pac) && pac.Scheme == "http" &&
                   (pac.Host == "127.0.0.1" || pac.Host == "localhost") &&
                   pac.UserInfo.Length == 0 && pac.PathAndQuery == "/apex.pac" && pac.Fragment.Length == 0;
        }

        private static void CleanupOrphanedOurPac()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(InternetSettingsKey, true))
                {
                    if (key == null) return;
                    string existing = key.GetValue("AutoConfigURL") as string;
                    if (IsOurPacUrl(existing))
                    {
                        key.DeleteValue("AutoConfigURL", false);
                        InternetSetOption(IntPtr.Zero, INTERNET_OPTION_SETTINGS_CHANGED, IntPtr.Zero, 0);
                        InternetSetOption(IntPtr.Zero, INTERNET_OPTION_REFRESH, IntPtr.Zero, 0);
                        LoggerService.Info("Удалён устаревший PAC-маршрут ApexConnect от прошлой сессии.");
                    }
                }
            }
            catch { }
        }

        private void ApplySystemPac(bool enable)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(InternetSettingsKey, true))
                {
                    if (key == null) return;

                    if (enable)
                    {
                        if (_pacApplied && !string.Equals(key.GetValue("AutoConfigURL") as string, _appliedPacUrl, StringComparison.OrdinalIgnoreCase))
                            return;
                        if (!_pacApplied)
                        {
                            string existing = key.GetValue("AutoConfigURL") as string;
                            if (!string.IsNullOrEmpty(existing) && !IsOurPacUrl(existing))
                            {
                                _hasPrevAutoConfig = true;
                                _prevAutoConfigUrl = existing;
                            }
                            else
                            {
                                _hasPrevAutoConfig = false;
                                _prevAutoConfigUrl = null;
                            }
                        }

                        string pacUrl = string.Format("http://127.0.0.1:{0}/apex.pac", ListenPort);
                        key.SetValue("AutoConfigURL", pacUrl, RegistryValueKind.String);
                        _appliedPacUrl = pacUrl;
                        _pacApplied = true;
                        LoggerService.Info(string.Format("Применен локальный PAC-маршрут: {0} ({1} доменов).", pacUrl, GetPacDomains().Count));
                    }
                    else
                    {
                        string currentUrl = key.GetValue("AutoConfigURL") as string;
                        if (!_pacApplied || string.IsNullOrEmpty(_appliedPacUrl) ||
                            !string.Equals(currentUrl, _appliedPacUrl, StringComparison.OrdinalIgnoreCase))
                        {
                            _pacApplied = false;
                            _appliedPacUrl = null;
                            return;
                        }
                        if (_hasPrevAutoConfig && !string.IsNullOrEmpty(_prevAutoConfigUrl))
                            key.SetValue("AutoConfigURL", _prevAutoConfigUrl, RegistryValueKind.String);
                        else
                            key.DeleteValue("AutoConfigURL", false);

                        _pacApplied = false;
                        _appliedPacUrl = null;
                    }
                }

                InternetSetOption(IntPtr.Zero, INTERNET_OPTION_SETTINGS_CHANGED, IntPtr.Zero, 0);
                InternetSetOption(IntPtr.Zero, INTERNET_OPTION_REFRESH, IntPtr.Zero, 0);
            }
            catch (Exception ex)
            {
                LoggerService.Warn("Не удалось обновить системный PAC: " + ex.Message);
            }
        }

        private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                bool backoff = false;
                try
                {
                    TcpClient client = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                    var unused = Task.Run(() => HandleClientAsync(client, ct));
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (InvalidOperationException)
                {
                    break;
                }
                catch
                {
                    if (ct.IsCancellationRequested) break;
                    backoff = true;
                }
                if (backoff)
                {
                    try { await Task.Delay(50, ct).ConfigureAwait(false); } catch { break; }
                }
            }
        }

        private class PreparedTunnelRequest
        {
            public bool HandledDirectly { get; set; }
            public bool IsSocks5TelegramBridge { get; set; }
            public string Host { get; set; }
            public int Port { get; set; }
            public List<IPAddress> CandidateIps { get; set; }
            public List<UpstreamProxyEntry> ProxyPool { get; set; }
            public byte[] PreReadInitial { get; set; }
            public bool HasUnreadRequestBody { get; set; }
            public bool IsPlainHttp { get; set; }
            public bool IsNonIdempotent { get; set; }
            public TcpClient PreConnectedRemote { get; set; }
        }

        private static bool IsClientFirstTlsPort(int port)
        {
            return port == 443 || port == 8443 || port == 2053 || port == 2083 || port == 2087 || port == 2096;
        }

        private async Task<TcpClient> ConnectDirectOrUpstreamRawAsync(
            string host, int port, List<IPAddress> candidateIps, List<UpstreamProxyEntry> proxyPool, CancellationToken ct)
        {
            if (_config.UseUpstreamProxy && proxyPool != null && proxyPool.Count > 0)
            {
                foreach (UpstreamProxyEntry entry in proxyPool)
                {
                    if (ct.IsCancellationRequested) break;
                    try { return await ConnectViaUpstreamEntryAsync(entry, host, port, ct).ConfigureAwait(false); }
                    catch { }
                }
            }
            if (candidateIps != null)
            {
                foreach (IPAddress ip in candidateIps)
                {
                    if (ct.IsCancellationRequested) break;
                    var tcp = new TcpClient(ip.AddressFamily) { NoDelay = true };
                    try
                    {
                        using (var connCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                        {
                            connCts.CancelAfter(3000);
                            await ConnectWithCancelAsync(tcp, ip, port, connCts.Token).ConfigureAwait(false);
                        }
                        if (tcp.Connected)
                            return tcp;
                    }
                    catch { }
                    try { tcp.Close(); } catch { }
                }
            }
            if (!_config.UseUpstreamProxy && _config.AutoFailover && proxyPool != null)
            {
                foreach (UpstreamProxyEntry entry in proxyPool)
                {
                    if (ct.IsCancellationRequested) break;
                    try { return await ConnectViaUpstreamEntryAsync(entry, host, port, ct).ConfigureAwait(false); }
                    catch { }
                }
            }
            return null;
        }

        private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
        {
            try
            {
                client.NoDelay = true;
                client.ReceiveBufferSize = 524288;
                client.SendBufferSize = 524288;
                NetworkStream clientStream = client.GetStream();

                // Guard local speculative preconnect/header reads with a 15s idle timeout without bounding long-lived tunnel pumps
                PreparedTunnelRequest prep = null;

                using (var handshakeCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    handshakeCts.CancelAfter(15000);
                    using (handshakeCts.Token.Register(() => { try { client.Close(); } catch { } }))
                    {
                        CancellationToken hCt = handshakeCts.Token;
                        byte[] firstByte = new byte[1];
                        int n = await clientStream.ReadAsync(firstByte, 0, 1, hCt).ConfigureAwait(false);
                        if (n <= 0)
                            return;

                        if (firstByte[0] == 0x05)
                        {
                            prep = await PrepareSocks5RequestAsync(clientStream, hCt).ConfigureAwait(false);
                        }
                        else
                        {
                            string requestHeader = await ReadHttpHeaderAsync(clientStream, firstByte[0], hCt).ConfigureAwait(false);
                            if (string.IsNullOrEmpty(requestHeader))
                                return;

                            string[] lines = requestHeader.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
                            if (lines.Length == 0)
                                return;

                            string[] parts = lines[0].Split(' ');
                            if (parts.Length < 2)
                                return;

                            string method = parts[0].ToUpperInvariant();
                            string target = parts[1];

                            if (method == "GET" && target.IndexOf("apex.pac", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                await SendPacResponseAsync(clientStream, hCt).ConfigureAwait(false);
                                return;
                            }

                            if (method != "CONNECT")
                            {
                                Uri plainUri;
                                if (!Uri.TryCreate(target, UriKind.Absolute, out plainUri) ||
                                    !string.Equals(plainUri.Scheme, "http", StringComparison.OrdinalIgnoreCase))
                                {
                                    byte[] badReq = Encoding.ASCII.GetBytes("HTTP/1.1 405 Method Not Allowed\r\nConnection: close\r\n\r\n");
                                    await clientStream.WriteAsync(badReq, 0, badReq.Length, hCt).ConfigureAwait(false);
                                    return;
                                }

                                prep = await PreparePlainHttpRequestAsync(clientStream, lines, method, plainUri, hCt).ConfigureAwait(false);
                            }
                            else
                            {
                                string host;
                                int port;
                                ParseHostPort(target, 443, out host, out port);
                                var candidateIps = await ResolveCandidatesAsync(host, hCt).ConfigureAwait(false);
                                var proxyPool = GetFilteredProxyPool();

                                if (candidateIps.Count == 0 && proxyPool.Count == 0)
                                {
                                    byte[] badGw = Encoding.ASCII.GetBytes("HTTP/1.1 502 Bad Gateway\r\nConnection: close\r\n\r\n");
                                    await clientStream.WriteAsync(badGw, 0, badGw.Length, hCt).ConfigureAwait(false);
                                    return;
                                }

                                TcpClient preConnected = null;
                                if (!IsClientFirstTlsPort(port))
                                {
                                    preConnected = await ConnectDirectOrUpstreamRawAsync(host, port, candidateIps, proxyPool, hCt).ConfigureAwait(false);
                                    if (preConnected == null)
                                    {
                                        byte[] badGw = Encoding.ASCII.GetBytes("HTTP/1.1 502 Bad Gateway\r\nConnection: close\r\n\r\n");
                                        await clientStream.WriteAsync(badGw, 0, badGw.Length, hCt).ConfigureAwait(false);
                                        return;
                                    }
                                }

                                byte[] okResp = Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection Established\r\n\r\n");
                                await clientStream.WriteAsync(okResp, 0, okResp.Length, hCt).ConfigureAwait(false);

                                prep = new PreparedTunnelRequest
                                {
                                    Host = host,
                                    Port = port,
                                    CandidateIps = candidateIps,
                                    ProxyPool = proxyPool,
                                    PreConnectedRemote = preConnected
                                };
                            }
                        }

                        if (prep == null || prep.HandledDirectly)
                            return;

                        if (prep.PreConnectedRemote == null && !prep.IsSocks5TelegramBridge && prep.PreReadInitial == null)
                        {
                            byte[] initBuf = new byte[16389];
                            int initRead = await clientStream.ReadAsync(initBuf, 0, initBuf.Length, hCt).ConfigureAwait(false);
                            if (initRead <= 0)
                                return;

                            // If the first chunk looks like the start of a TLS record but arrived with <5 bytes, finish the 5-byte record header
                            if (initRead < 5 && initBuf[0] == 0x16)
                            {
                                using (var hdrCts = CancellationTokenSource.CreateLinkedTokenSource(hCt))
                                {
                                    hdrCts.CancelAfter(1500);
                                    while (initRead < 5)
                                    {
                                        int moreHdr = await clientStream.ReadAsync(initBuf, initRead, 5 - initRead, hdrCts.Token).ConfigureAwait(false);
                                        if (moreHdr <= 0) break;
                                        initRead += moreHdr;
                                    }
                                }
                            }

                            // Ensure full TLS ClientHello record (up to max TLSPlaintext 16384B + 5B header) is buffered before probing
                            if (initRead >= 5 && initBuf[0] == 0x16 && initBuf[1] == 0x03)
                            {
                                int recLen = (initBuf[3] << 8) | initBuf[4];
                                if (recLen > 0 && recLen <= 16384)
                                {
                                    int expected = Math.Min(5 + recLen, initBuf.Length);
                                    while (initRead < expected)
                                    {
                                        int more = await clientStream.ReadAsync(initBuf, initRead, expected - initRead, hCt).ConfigureAwait(false);
                                        if (more <= 0) break;
                                        initRead += more;
                                    }
                                }
                            }

                            prep.PreReadInitial = new byte[initRead];
                            Buffer.BlockCopy(initBuf, 0, prep.PreReadInitial, 0, initRead);
                        }
                    }
                }

                if (prep.PreConnectedRemote != null)
                {
                    await PumpBidirectionalHalfCloseAsync(client, clientStream, prep.PreConnectedRemote, ct).ConfigureAwait(false);
                    return;
                }

                byte[] initialOverride = prep.PreReadInitial;
                if (prep.IsSocks5TelegramBridge)
                {
                    byte[] unbridgedInit = await TelegramWsProxy.BridgeSocks5ToWsAsync(clientStream, prep.Host, _config, ct).ConfigureAwait(false);
                    if (unbridgedInit == null || unbridgedInit.Length == 0)
                        return;
                    initialOverride = unbridgedInit;
                }

                await RelayWithFailoverAsync(client, clientStream, prep.Host, prep.Port, prep.CandidateIps, prep.ProxyPool, ct, initialOverride, prep.HasUnreadRequestBody, prep.IsPlainHttp, prep.IsNonIdempotent).ConfigureAwait(false);
            }
            catch
            {
            }
            finally
            {
                try { if (client != null) client.Close(); } catch { }
            }
        }

        private async Task<PreparedTunnelRequest> PrepareSocks5RequestAsync(NetworkStream clientStream, CancellationToken ct)
        {
            byte[] nMethodsBuf = new byte[1];
            await TlsBypassEngine.ReadExactAsync(clientStream, nMethodsBuf, 0, 1, ct).ConfigureAwait(false);
            int nMethods = nMethodsBuf[0];
            bool offersNoAuth = false;
            if (nMethods > 0)
            {
                byte[] methods = new byte[nMethods];
                await TlsBypassEngine.ReadExactAsync(clientStream, methods, 0, nMethods, ct).ConfigureAwait(false);
                for (int i = 0; i < nMethods; i++)
                {
                    if (methods[i] == 0x00) { offersNoAuth = true; break; }
                }
            }
            if (!offersNoAuth)
            {
                await clientStream.WriteAsync(new byte[] { 0x05, 0xFF }, 0, 2, ct).ConfigureAwait(false);
                return new PreparedTunnelRequest { HandledDirectly = true };
            }

            await clientStream.WriteAsync(new byte[] { 0x05, 0x00 }, 0, 2, ct).ConfigureAwait(false);

            byte[] reqHead = new byte[4];
            await TlsBypassEngine.ReadExactAsync(clientStream, reqHead, 0, 4, ct).ConfigureAwait(false);
            if (reqHead[0] != 0x05 || reqHead[1] != 0x01)
            {
                await clientStream.WriteAsync(new byte[] { 0x05, 0x07, 0x00, 0x01, 0, 0, 0, 0, 0, 0 }, 0, 10, ct).ConfigureAwait(false);
                return new PreparedTunnelRequest { HandledDirectly = true };
            }

            string targetHost;
            byte atyp = reqHead[3];
            if (atyp == 0x01)
            {
                byte[] ipBytes = new byte[4];
                await TlsBypassEngine.ReadExactAsync(clientStream, ipBytes, 0, 4, ct).ConfigureAwait(false);
                targetHost = new IPAddress(ipBytes).ToString();
            }
            else if (atyp == 0x03)
            {
                byte[] lenBuf = new byte[1];
                await TlsBypassEngine.ReadExactAsync(clientStream, lenBuf, 0, 1, ct).ConfigureAwait(false);
                if (lenBuf[0] == 0)
                {
                    await clientStream.WriteAsync(new byte[] { 0x05, 0x04, 0x00, 0x01, 0, 0, 0, 0, 0, 0 }, 0, 10, ct).ConfigureAwait(false);
                    return new PreparedTunnelRequest { HandledDirectly = true };
                }
                byte[] domBytes = new byte[lenBuf[0]];
                await TlsBypassEngine.ReadExactAsync(clientStream, domBytes, 0, domBytes.Length, ct).ConfigureAwait(false);
                targetHost = Encoding.ASCII.GetString(domBytes);
            }
            else if (atyp == 0x04)
            {
                byte[] ip6Bytes = new byte[16];
                await TlsBypassEngine.ReadExactAsync(clientStream, ip6Bytes, 0, 16, ct).ConfigureAwait(false);
                targetHost = new IPAddress(ip6Bytes).ToString();
            }
            else
            {
                await clientStream.WriteAsync(new byte[] { 0x05, 0x08, 0x00, 0x01, 0, 0, 0, 0, 0, 0 }, 0, 10, ct).ConfigureAwait(false);
                return new PreparedTunnelRequest { HandledDirectly = true };
            }

            byte[] portBytes = new byte[2];
            await TlsBypassEngine.ReadExactAsync(clientStream, portBytes, 0, 2, ct).ConfigureAwait(false);
            int targetPort = (portBytes[0] << 8) | portBytes[1];

            var candidateIps = await ResolveCandidatesAsync(targetHost, ct).ConfigureAwait(false);
            var proxyPool = GetFilteredProxyPool();

            if (candidateIps.Count == 0 && proxyPool.Count == 0)
            {
                await clientStream.WriteAsync(new byte[] { 0x05, 0x04, 0x00, 0x01, 0, 0, 0, 0, 0, 0 }, 0, 10, ct).ConfigureAwait(false);
                return new PreparedTunnelRequest { HandledDirectly = true };
            }

            bool isTgBridge = _config.EnableTelegram && TelegramWsProxy.IsTelegramDcIp(targetHost);
            TcpClient preConnected = null;
            if (!isTgBridge && !IsClientFirstTlsPort(targetPort))
            {
                preConnected = await ConnectDirectOrUpstreamRawAsync(targetHost, targetPort, candidateIps, proxyPool, ct).ConfigureAwait(false);
                if (preConnected == null)
                {
                    await clientStream.WriteAsync(new byte[] { 0x05, 0x04, 0x00, 0x01, 0, 0, 0, 0, 0, 0 }, 0, 10, ct).ConfigureAwait(false);
                    return new PreparedTunnelRequest { HandledDirectly = true };
                }
            }

            await clientStream.WriteAsync(new byte[] { 0x05, 0x00, 0x00, 0x01, 0, 0, 0, 0, 0, 0 }, 0, 10, ct).ConfigureAwait(false);

            return new PreparedTunnelRequest
            {
                IsSocks5TelegramBridge = isTgBridge,
                Host = targetHost,
                Port = targetPort,
                CandidateIps = candidateIps,
                ProxyPool = proxyPool,
                PreConnectedRemote = preConnected
            };
        }

        private async Task<PreparedTunnelRequest> PreparePlainHttpRequestAsync(
            NetworkStream clientStream,
            string[] headerLines,
            string method,
            Uri uri,
            CancellationToken ct)
        {
            string host = uri.Host;
            int port = uri.Port > 0 ? uri.Port : 80;
            var candidateIps = await ResolveCandidatesAsync(host, ct).ConfigureAwait(false);
            var proxyPool = GetFilteredProxyPool();

            if (candidateIps.Count == 0 && proxyPool.Count == 0)
            {
                byte[] badGw = Encoding.ASCII.GetBytes("HTTP/1.1 502 Bad Gateway\r\nConnection: close\r\n\r\n");
                await clientStream.WriteAsync(badGw, 0, badGw.Length, ct).ConfigureAwait(false);
                return new PreparedTunnelRequest { HandledDirectly = true };
            }

            var sb = new StringBuilder();
            string pathAndQuery = string.IsNullOrEmpty(uri.PathAndQuery) ? "/" : uri.PathAndQuery;
            sb.AppendFormat("{0} {1} HTTP/1.1\r\n", method, pathAndQuery);
            string canonicalHost = host.Contains(":") && !host.StartsWith("[", StringComparison.Ordinal)
                ? "[" + host + "]"
                : host;
            sb.AppendFormat("Host: {0}\r\n", port == 80 ? canonicalHost : string.Format("{0}:{1}", canonicalHost, port));
            int contentLen = 0;
            bool isChunked = false;
            bool hasExpectContinue = false;
            for (int i = 1; i < headerLines.Length; i++)
            {
                string line = headerLines[i];
                if (line.StartsWith("Proxy-Connection:", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (line.StartsWith("Proxy-Authorization:", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (line.StartsWith("Connection:", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (line.StartsWith("Host:", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (line.StartsWith("Expect:", StringComparison.OrdinalIgnoreCase) &&
                    line.IndexOf("100-continue", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    hasExpectContinue = true;
                }
                if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                {
                    int parsedLen;
                    if (int.TryParse(line.Substring(15).Trim(), out parsedLen) && parsedLen > 0)
                        contentLen = parsedLen;
                }
                if (line.StartsWith("Transfer-Encoding:", StringComparison.OrdinalIgnoreCase) &&
                    line.IndexOf("chunked", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    isChunked = true;
                }
                sb.Append(line).Append("\r\n");
            }
            sb.Append("Connection: close\r\n\r\n");

            byte[] hdrBytes = Encoding.ASCII.GetBytes(sb.ToString());
            byte[] reqBytes = hdrBytes;
            bool isNonIdempotent = method == "POST" || method == "PUT" || method == "PATCH" || method == "DELETE";
            bool hasUnreadBody = isChunked || hasExpectContinue || contentLen > 65536 || isNonIdempotent;
            if (!hasUnreadBody && contentLen > 0 && contentLen <= 65536)
            {
                byte[] bodyBytes = new byte[contentLen];
                using (var bodyCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    bodyCts.CancelAfter(5000);
                    await TlsBypassEngine.ReadExactAsync(clientStream, bodyBytes, 0, contentLen, bodyCts.Token).ConfigureAwait(false);
                }
                reqBytes = new byte[hdrBytes.Length + contentLen];
                Buffer.BlockCopy(hdrBytes, 0, reqBytes, 0, hdrBytes.Length);
                Buffer.BlockCopy(bodyBytes, 0, reqBytes, hdrBytes.Length, contentLen);
            }

            return new PreparedTunnelRequest
            {
                Host = host,
                Port = port,
                CandidateIps = candidateIps,
                ProxyPool = proxyPool,
                PreReadInitial = reqBytes,
                HasUnreadRequestBody = hasUnreadBody,
                IsPlainHttp = true,
                IsNonIdempotent = isNonIdempotent
            };
        }

        private async Task RelayWithFailoverAsync(
            TcpClient client,
            NetworkStream clientStream,
            string host,
            int port,
            List<IPAddress> candidateIps,
            List<UpstreamProxyEntry> proxyPool,
            CancellationToken ct,
            byte[] preReadInitial = null,
            bool hasUnreadRequestBody = false,
            bool isPlainHttp = false,
            bool isNonIdempotent = false)
        {
            byte[] firstBuf;
            int firstRead;
            if (preReadInitial != null && preReadInitial.Length > 0)
            {
                firstBuf = preReadInitial;
                firstRead = preReadInitial.Length;
            }
            else
            {
                firstBuf = new byte[16389];
                firstRead = await clientStream.ReadAsync(firstBuf, 0, firstBuf.Length, ct).ConfigureAwait(false);
                if (firstRead <= 0)
                    return;
            }

            bool isTls = TlsBypassEngine.IsTlsClientHello(firstBuf, firstRead);
            string stickyKey = string.Format("{0}:{1}:{2}", host, port, isTls ? 1 : 0);
            byte[] respBuf = new byte[16384];
            TcpClient workingRemote = null;
            int workingRespBytes = 0;

            // For plain HTTP uploads (>64KB, chunked, Expect: 100-continue, or non-idempotent POST/PUT/PATCH/DELETE), connect once and start bidirectional pumping immediately
            if (hasUnreadRequestBody && !isTls)
            {
                bool transmissionStarted = false;
                if (_config.UseUpstreamProxy && proxyPool.Count > 0)
                {
                    foreach (UpstreamProxyEntry entry in proxyPool)
                    {
                        if (ct.IsCancellationRequested || transmissionStarted) break;
                        TcpClient tcp = null;
                        try
                        {
                            tcp = await ConnectViaUpstreamEntryAsync(entry, host, port, ct).ConfigureAwait(false);
                            NetworkStream ns = tcp.GetStream();
                            if (isNonIdempotent) transmissionStarted = true;
                            await ns.WriteAsync(firstBuf, 0, firstRead, ct).ConfigureAwait(false);
                            await ns.FlushAsync(ct).ConfigureAwait(false);
                            workingRemote = tcp;
                            _lastActiveRoute = "Резерв: " + entry.DisplayName;
                            break;
                        }
                        catch { }
                        try { if (tcp != null) tcp.Close(); } catch { }
                    }
                }
                else
                {
                    foreach (IPAddress ip in candidateIps)
                    {
                        if (ct.IsCancellationRequested || transmissionStarted) break;
                        var tcp = new TcpClient(ip.AddressFamily) { NoDelay = true };
                        try
                        {
                            using (var connCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                            {
                                connCts.CancelAfter(2500);
                                await ConnectWithCancelAsync(tcp, ip, port, connCts.Token).ConfigureAwait(false);
                            }
                            if (tcp.Connected)
                            {
                                NetworkStream ns = tcp.GetStream();
                                if (isNonIdempotent) transmissionStarted = true;
                                await ns.WriteAsync(firstBuf, 0, firstRead, ct).ConfigureAwait(false);
                                await ns.FlushAsync(ct).ConfigureAwait(false);
                                workingRemote = tcp;
                                break;
                            }
                        }
                        catch { }
                        try { tcp.Close(); } catch { }
                    }
                }

                if (workingRemote == null)
                {
                    if (isPlainHttp)
                    {
                        try
                        {
                            byte[] badGw = Encoding.ASCII.GetBytes("HTTP/1.1 502 Bad Gateway\r\nConnection: close\r\n\r\n");
                            await clientStream.WriteAsync(badGw, 0, badGw.Length, ct).ConfigureAwait(false);
                        }
                        catch { }
                    }
                    return;
                }
            }

            // 1. Try cached working route for this host:port:tls first
            IPAddress failedStickyIp = null;
            DpiStrategy? failedStickyStrategy = null;
            bool failedStickyTcp = false;
            StickyRoute sticky;
            if (workingRemote == null && _stickyRoutes.TryGetValue(stickyKey, out sticky) && sticky.CachedAt > DateTime.UtcNow.AddMinutes(-10))
            {
                if (sticky.UseUpstream && sticky.Upstream != null)
                {
                    var upSticky = await TryUpstreamAttemptAsync(sticky.Upstream, host, port, firstBuf, firstRead, respBuf, ct).ConfigureAwait(false);
                    if (upSticky.Client != null)
                    {
                        workingRemote = upSticky.Client;
                        workingRespBytes = upSticky.ReadBytes;
                        _lastActiveRoute = "Резерв: " + sticky.Upstream.DisplayName;
                    }
                }
                else if (sticky.Ip != null)
                {
                    var stickyAttempt = await TryDirectAttemptAsync(sticky.Ip, port, firstBuf, firstRead, sticky.Strategy, IsDirectFirstHost(host), respBuf, ct).ConfigureAwait(false);
                    if (stickyAttempt.Client != null)
                    {
                        workingRemote = stickyAttempt.Client;
                        workingRespBytes = stickyAttempt.ReadBytes;
                        _lastActiveRoute = "DPI: " + sticky.Strategy;
                    }
                    else
                    {
                        failedStickyIp = sticky.Ip;
                        failedStickyStrategy = sticky.Strategy;
                        failedStickyTcp = stickyAttempt.TcpConnectFailed;
                        if (stickyAttempt.TcpConnectFailed)
                        {
                            _unreachableIps[sticky.Ip] = DateTime.UtcNow;
                            PruneExpiredCachesIfNeeded();
                        }
                    }
                }

                if (workingRemote == null)
                {
                    StickyRoute removed;
                    _stickyRoutes.TryRemove(stickyKey, out removed);
                }
            }

            // 2. If UseUpstreamProxy is forced, try proxy pool before local DPI
            if (workingRemote == null && _config.UseUpstreamProxy && proxyPool.Count > 0)
            {
                var forcedUp = await TryPoolFailoverAsync(host, port, stickyKey, proxyPool, firstBuf, firstRead, respBuf, ct).ConfigureAwait(false);
                if (forcedUp.Client != null)
                {
                    workingRemote = forcedUp.Client;
                    workingRespBytes = forcedUp.ReadBytes;
                }
            }

            // 3. Try local DPI strategies across resolved IP addresses (try globally winning strategy first!)
            bool isDirectFirst = IsDirectFirstHost(host);
            if (workingRemote == null && candidateIps.Count > 0)
            {
                var strategyList = new List<DpiStrategy>();
                if (isTls)
                {
                    bool zapretUp = EmbeddedZapretEngine.IsRunning();
                    if (isDirectFirst || zapretUp)
                        strategyList.Add(DpiStrategy.Direct);

                    if (!isDirectFirst)
                    {
                        if (Volatile.Read(ref _hasPreferredStrategy) == 1 && !strategyList.Contains(_preferredStrategy))
                            strategyList.Add(_preferredStrategy);
                        if (!strategyList.Contains(DpiStrategy.OobSniSplit))
                            strategyList.Add(DpiStrategy.OobSniSplit);
                    }

                    DpiStrategy[] allStrats = isDirectFirst
                        ? new[]
                        {
                            DpiStrategy.Direct,
                            DpiStrategy.ZapretMultiSplit,
                            DpiStrategy.TcpSniSplit,
                            DpiStrategy.TlsRecordHeaderSplit
                        }
                        : new[]
                        {
                            DpiStrategy.OobSniSplit,
                            DpiStrategy.ZapretMultiSplit,
                            DpiStrategy.TlsRecordHeaderSplit,
                            DpiStrategy.TcpSniSplit,
                            DpiStrategy.TlsRecordSniSplit,
                            DpiStrategy.Direct
                        };
                    foreach (var s in allStrats)
                    {
                        if (!strategyList.Contains(s))
                            strategyList.Add(s);
                    }
                }
                else
                {
                    strategyList.Add(DpiStrategy.Direct);
                }

                int maxIps = Math.Min(candidateIps.Count, 5);
                for (int ipIdx = 0; ipIdx < maxIps && workingRemote == null && !ct.IsCancellationRequested; ipIdx++)
                {
                    IPAddress ip = candidateIps[ipIdx];
                    if (failedStickyTcp && ip.Equals(failedStickyIp))
                        continue;

                    foreach (DpiStrategy strat in strategyList)
                    {
                        if (ct.IsCancellationRequested) break;
                        if (failedStickyIp != null && failedStickyStrategy.HasValue &&
                            ip.Equals(failedStickyIp) && strat == failedStickyStrategy.Value)
                        {
                            continue;
                        }
                        var attempt = await TryDirectAttemptAsync(ip, port, firstBuf, firstRead, strat, isDirectFirst, respBuf, ct).ConfigureAwait(false);
                        if (attempt.TcpConnectFailed)
                        {
                            // TCP SYN itself is blackholed/refused on this IP — retrying TLS splits on the same IP only wastes latency
                            _unreachableIps[ip] = DateTime.UtcNow;
                            PruneExpiredCachesIfNeeded();
                            break;
                        }
                        if (attempt.Client != null)
                        {
                            workingRemote = attempt.Client;
                            workingRespBytes = attempt.ReadBytes;
                            bool isTlsAlert = isTls && workingRespBytes >= 2 && respBuf[0] == 0x15;
                            if (!isTlsAlert)
                            {
                                if (strat != DpiStrategy.Direct)
                                {
                                    Interlocked.Increment(ref _fragmentedHandshakes);
                                    _preferredStrategy = strat;
                                    Volatile.Write(ref _hasPreferredStrategy, 1);
                                }

                                _lastActiveRoute = string.Format("{0} ({1})", strat, ip);
                                _stickyRoutes[stickyKey] = new StickyRoute
                                {
                                    UseUpstream = false,
                                    Strategy = strat,
                                    Ip = ip,
                                    CachedAt = DateTime.UtcNow
                                };
                                PruneExpiredCachesIfNeeded();
                            }
                            break;
                        }
                    }
                }
            }

            // 4. Auto-failover to backup proxy pool if local DPI couldn't penetrate ISP filter
            if (workingRemote == null && _config.AutoFailover && !_config.UseUpstreamProxy && proxyPool.Count > 0)
            {
                var failoverUp = await TryPoolFailoverAsync(host, port, stickyKey, proxyPool, firstBuf, firstRead, respBuf, ct).ConfigureAwait(false);
                if (failoverUp.Client != null)
                {
                    workingRemote = failoverUp.Client;
                    workingRespBytes = failoverUp.ReadBytes;
                }
            }

            if (workingRemote == null)
                return;

            try
            {
                workingRemote.ReceiveBufferSize = 524288;
                workingRemote.SendBufferSize = 524288;
                if (workingRespBytes > 0)
                    await clientStream.WriteAsync(respBuf, 0, workingRespBytes, ct).ConfigureAwait(false);

                await PumpBidirectionalHalfCloseAsync(client, clientStream, workingRemote, ct).ConfigureAwait(false);
            }
            finally
            {
                try { workingRemote.Close(); } catch { }
            }
        }

        private static async Task PumpBidirectionalHalfCloseAsync(TcpClient client, NetworkStream clientStream, TcpClient remote, CancellationToken ct)
        {
            try
            {
                remote.ReceiveBufferSize = 524288;
                remote.SendBufferSize = 524288;
                NetworkStream remoteStream = remote.GetStream();
                using (var pumpCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                using (pumpCts.Token.Register(() =>
                {
                    try { remote.Close(); } catch { }
                    try { client.Close(); } catch { }
                }))
                {
                    int halfClosed = 0;
                    Task up = PumpDirectionAsync(clientStream, remoteStream, remote, () => Interlocked.Exchange(ref halfClosed, 1), () => Volatile.Read(ref halfClosed) != 0, pumpCts);
                    Task down = PumpDirectionAsync(remoteStream, clientStream, client, () => Interlocked.Exchange(ref halfClosed, 1), () => Volatile.Read(ref halfClosed) != 0, pumpCts);
                    await Task.WhenAll(up, down).ConfigureAwait(false);
                }
            }
            finally
            {
                try { remote.Close(); } catch { }
            }
        }

        private static async Task PumpDirectionAsync(Stream src, Stream dst, TcpClient dstOwner, Func<int> markHalfClosed, Func<bool> isHalfClosed, CancellationTokenSource pumpCts)
        {
            byte[] buffer = new byte[131072];
            CancellationToken ct = pumpCts.Token;
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    int read = await src.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false);
                    if (read <= 0)
                    {
                        // Clean EOF: propagate FIN to peer so opposite direction can finish draining
                        try { if (dstOwner != null && dstOwner.Client != null) dstOwner.Client.Shutdown(SocketShutdown.Send); } catch { }
                        int prev = markHalfClosed();
                        if (prev == 0)
                        {
                            // Start inactivity guard only if opposite direction stops flowing
                            try { pumpCts.CancelAfter(30000); } catch { }
                        }
                        return;
                    }
                    // Reset inactivity guard while opposite direction is actively transferring data after half-close
                    if (isHalfClosed())
                    {
                        try { pumpCts.CancelAfter(30000); } catch { }
                    }
                    await dst.WriteAsync(buffer, 0, read, ct).ConfigureAwait(false);
                }
            }
            catch
            {
                try { pumpCts.Cancel(); } catch { }
            }
        }

        private void PruneExpiredCachesIfNeeded()
        {
            DateTime now = DateTime.UtcNow;
            int stickyRemaining = _stickyRoutes.Count;
            if (stickyRemaining > 256)
            {
                DateTime cutoff = now.AddMinutes(-10);
                foreach (var kv in _stickyRoutes)
                {
                    if (kv.Value.CachedAt <= cutoff || stickyRemaining > 512)
                    {
                        StickyRoute removed;
                        if (_stickyRoutes.TryRemove(kv.Key, out removed))
                            stickyRemaining--;
                    }
                }
            }

            int unreachRemaining = _unreachableIps.Count;
            if (unreachRemaining > 256)
            {
                DateTime cutoff = now.AddSeconds(-60);
                foreach (var kv in _unreachableIps)
                {
                    if (kv.Value <= cutoff || unreachRemaining > 512)
                    {
                        DateTime removed;
                        if (_unreachableIps.TryRemove(kv.Key, out removed))
                            unreachRemaining--;
                    }
                }
            }
        }

        private async Task<DirectAttemptResult> TryPoolFailoverAsync(
            string host,
            int port,
            string stickyKey,
            List<UpstreamProxyEntry> pool,
            byte[] firstBuf,
            int firstRead,
            byte[] respBuf,
            CancellationToken ct)
        {
            foreach (UpstreamProxyEntry entry in pool)
            {
                if (ct.IsCancellationRequested) break;
                var attempt = await TryUpstreamAttemptAsync(entry, host, port, firstBuf, firstRead, respBuf, ct).ConfigureAwait(false);
                if (attempt.Client != null)
                {
                    Interlocked.Increment(ref _failoverSwitches);
                    _lastActiveRoute = "Failover: " + entry.DisplayName;
                    _stickyRoutes[stickyKey] = new StickyRoute
                    {
                        UseUpstream = true,
                        Upstream = entry,
                        CachedAt = DateTime.UtcNow
                    };
                    PruneExpiredCachesIfNeeded();
                    LoggerService.Info(string.Format("Маршрут {0} -> переключено на {1}", host, entry.DisplayName));
                    return attempt;
                }
            }
            return new DirectAttemptResult();
        }

        private async Task<DirectAttemptResult> TryDirectAttemptAsync(
            IPAddress ip,
            int port,
            byte[] firstBuf,
            int firstRead,
            DpiStrategy strategy,
            bool isDirectFirstHost,
            byte[] respBuf,
            CancellationToken ct)
        {
            var result = new DirectAttemptResult();
            TcpClient tcp = new TcpClient(ip.AddressFamily) { NoDelay = true, ReceiveBufferSize = 524288, SendBufferSize = 524288 };
            bool connected = false;
            try
            {
                int connectTimeoutMs = isDirectFirstHost ? 2200 : 1500;
                using (var connCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    connCts.CancelAfter(TimeSpan.FromMilliseconds(connectTimeoutMs));
                    await ConnectWithCancelAsync(tcp, ip, port, connCts.Token).ConfigureAwait(false);
                    connected = tcp.Connected;
                }

                if (!connected)
                {
                    result.TcpConnectFailed = true;
                    try { tcp.Close(); } catch { }
                    return result;
                }

                NetworkStream ns = tcp.GetStream();
                await TlsBypassEngine.SendWithStrategyAsync(tcp.Client, ns, firstBuf, firstRead, strategy, _config.TlsFragmentSize, ct).ConfigureAwait(false);

                // Generous timeout for Direct game/EA servers across regions (3.0s) and OobSniSplit (1.8s); fast switch (1.5s) on fallback splits
                int readTimeoutMs = (strategy == DpiStrategy.Direct)
                    ? (isDirectFirstHost ? 3000 : 1600)
                    : (strategy == DpiStrategy.OobSniSplit ? 1800 : 1500);
                using (var readDelayCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    byte[] localBuf = new byte[respBuf.Length];
                    Task<int> readTask = ns.ReadAsync(localBuf, 0, localBuf.Length, ct);
                    if (await Task.WhenAny(readTask, Task.Delay(readTimeoutMs, readDelayCts.Token)).ConfigureAwait(false) != readTask)
                    {
                        readDelayCts.Cancel();
                        var unused = readTask.ContinueWith(
                            t => { var ignored = t.Exception; },
                            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
                        tcp.Close();
                        return result;
                    }
                    readDelayCts.Cancel();

                    int read = await readTask.ConfigureAwait(false);
                    if (read <= 0)
                    {
                        tcp.Close();
                        return result;
                    }

                    Buffer.BlockCopy(localBuf, 0, respBuf, 0, read);
                    result.Client = tcp;
                    result.ReadBytes = read;
                    return result;
                }
            }
            catch
            {
                if (!connected)
                    result.TcpConnectFailed = true;
                try { tcp.Close(); } catch { }
                return result;
            }
        }

        private async Task<DirectAttemptResult> TryUpstreamAttemptAsync(
            UpstreamProxyEntry entry,
            string host,
            int port,
            byte[] firstBuf,
            int firstRead,
            byte[] respBuf,
            CancellationToken ct)
        {
            var result = new DirectAttemptResult();
            TcpClient tcp = null;
            try
            {
                tcp = await ConnectViaUpstreamEntryAsync(entry, host, port, ct).ConfigureAwait(false);
                NetworkStream ns = tcp.GetStream();
                await ns.WriteAsync(firstBuf, 0, firstRead, ct).ConfigureAwait(false);
                await ns.FlushAsync(ct).ConfigureAwait(false);

                using (var upDelayCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    byte[] localBuf = new byte[respBuf.Length];
                    Task<int> readTask = ns.ReadAsync(localBuf, 0, localBuf.Length, ct);
                    if (await Task.WhenAny(readTask, Task.Delay(3500, upDelayCts.Token)).ConfigureAwait(false) != readTask)
                    {
                        upDelayCts.Cancel();
                        var unused = readTask.ContinueWith(
                            t => { var ignored = t.Exception; },
                            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
                        tcp.Close();
                        return result;
                    }
                    upDelayCts.Cancel();

                    int read = await readTask.ConfigureAwait(false);
                    if (read <= 0)
                    {
                        tcp.Close();
                        return result;
                    }

                    Buffer.BlockCopy(localBuf, 0, respBuf, 0, read);
                    result.Client = tcp;
                    result.ReadBytes = read;
                    return result;
                }
            }
            catch
            {
                try { if (tcp != null) tcp.Close(); } catch { }
                return result;
            }
        }

        private static async Task AppendSystemIpv4Async(List<IPAddress> ips, string host)
        {
            try
            {
                var sysIps = await Dns.GetHostAddressesAsync(host).ConfigureAwait(false);
                foreach (var ip in sysIps)
                {
                    if (DohResolver.IsValidPublicIpv4(ip) && !ips.Contains(ip))
                    {
                        ips.Add(ip);
                    }
                }
            }
            catch { }
        }

        private static void AppendUniqueIps(List<IPAddress> target, IPAddress[] extras)
        {
            foreach (var ip in extras)
            {
                if (!target.Contains(ip))
                    target.Add(ip);
            }
        }

        private static bool IsHostOrSubdomain(string host, string domain)
        {
            if (string.IsNullOrEmpty(host) || string.IsNullOrEmpty(domain)) return false;
            return host.Equals(domain, StringComparison.OrdinalIgnoreCase) ||
                   host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsDirectFirstHost(string host)
        {
            return IsHostOrSubdomain(host, "ea.com") ||
                   IsHostOrSubdomain(host, "respawn.com") ||
                   IsHostOrSubdomain(host, "split.io") ||
                   IsHostOrSubdomain(host, "vivox.com") ||
                   IsHostOrSubdomain(host, "akamaihd.net") ||
                   IsHostOrSubdomain(host, "steampowered.com") ||
                   IsHostOrSubdomain(host, "steamcommunity.com") ||
                   IsHostOrSubdomain(host, "easyanticheat.net");
        }

        private async Task<List<IPAddress>> ResolveCandidatesAsync(string host, CancellationToken ct)
        {
            var ips = new List<IPAddress>();
            IPAddress directIp;
            if (IPAddress.TryParse(host, out directIp))
            {
                ips.Add(directIp);
                return ips;
            }

            // ISP TCP-blackholes primary Twitter/X and twimg IPs; prioritize top-5 verified fastest Anycast CDN edges first
            if (IsHostOrSubdomain(host, "twitter.com") ||
                IsHostOrSubdomain(host, "x.com") ||
                IsHostOrSubdomain(host, "t.co") ||
                IsHostOrSubdomain(host, "tweetdeck.com"))
            {
                AppendUniqueIps(ips, _cloudflareIps);
            }
            else if (IsHostOrSubdomain(host, "twimg.com"))
            {
                AppendUniqueIps(ips, _twimgFastlyIps);
            }

            if (ips.Count == 0)
            {
                if (IsDirectFirstHost(host) || IsHostOrSubdomain(host, "googlevideo.com") || IsHostOrSubdomain(host, "ytimg.com"))
                {
                    // Prefer System GeoDNS first for game/EA/GGC video & ytimg endpoints so local high-speed ISP caches are used without DoH latency
                    await AppendSystemIpv4Async(ips, host).ConfigureAwait(false);
                    if (ips.Count == 0 && _config.UseDohInProxy)
                    {
                        var dohIps = await DohResolver.ResolveAsync(host, ct).ConfigureAwait(false);
                        foreach (var ip in dohIps)
                        {
                            if (!ips.Contains(ip))
                                ips.Add(ip);
                        }
                    }
                }
                else if (_config.UseDohInProxy)
                {
                    var resolved = await DohResolver.ResolveWithSystemFallbackAsync(host, ct).ConfigureAwait(false);
                    foreach (var ip in resolved)
                    {
                        if (!ips.Contains(ip))
                            ips.Add(ip);
                    }
                }
                else
                {
                    await AppendSystemIpv4Async(ips, host).ConfigureAwait(false);
                }

                // Guarantee >= 5 verified low-ping backup routes for services whose DNS returns fewer IPs
                if (IsHostOrSubdomain(host, "discord.com") ||
                    IsHostOrSubdomain(host, "discord.gg") ||
                    IsHostOrSubdomain(host, "discordapp.com") ||
                    IsHostOrSubdomain(host, "discordapp.net") ||
                    IsHostOrSubdomain(host, "rutracker.org") ||
                    IsHostOrSubdomain(host, "rutracker.net") ||
                    IsHostOrSubdomain(host, "t-ru.org") ||
                    IsHostOrSubdomain(host, "nnmclub.to") ||
                    IsHostOrSubdomain(host, "nnm-club.me") ||
                    IsHostOrSubdomain(host, "nnm-club.name") ||
                    IsHostOrSubdomain(host, "nnmstatic.win"))
                {
                    AppendUniqueIps(ips, _cloudflareIps);
                }
                else if (host.Equals("www.roblox.com", StringComparison.OrdinalIgnoreCase) ||
                         host.Equals("roblox.com", StringComparison.OrdinalIgnoreCase))
                {
                    AppendUniqueIps(ips, _robloxIps);
                }
                else if (host.Equals("soundcloud.com", StringComparison.OrdinalIgnoreCase) ||
                         host.Equals("www.soundcloud.com", StringComparison.OrdinalIgnoreCase))
                {
                    AppendUniqueIps(ips, _soundCloudIps);
                }
                else if (IsHostOrSubdomain(host, "4pda.to") ||
                         IsHostOrSubdomain(host, "4pda.ru") ||
                         IsHostOrSubdomain(host, "4pda.ws"))
                {
                    AppendUniqueIps(ips, _fourPdaIps);
                }
            }

            if (ips.Count > 1)
            {
                DateTime now = DateTime.UtcNow;
                var healthy = new List<IPAddress>();
                var cooledDown = new List<IPAddress>();
                foreach (var ip in ips)
                {
                    DateTime failAt;
                    if (_unreachableIps.TryGetValue(ip, out failAt) && failAt > now.AddSeconds(-60))
                        cooledDown.Add(ip);
                    else
                        healthy.Add(ip);
                }
                if (healthy.Count > 0)
                {
                    healthy.AddRange(cooledDown);
                    return healthy;
                }
            }

            return ips;
        }

        private List<UpstreamProxyEntry> GetFilteredProxyPool()
        {
            return GetFilteredProxyPool(_config, ListenPort);
        }

        internal static List<UpstreamProxyEntry> GetFilteredProxyPool(AppConfig config, int excludePort)
        {
            var raw = TlsBypassEngine.ParseProxyPool(config);
            var filtered = new List<UpstreamProxyEntry>();
            if (raw.Count == 0)
                return filtered;

            HashSet<int> openLocalPorts = null;
            try
            {
                var listeners = System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners();
                openLocalPorts = new HashSet<int>();
                foreach (var ep in listeners)
                    openLocalPorts.Add(ep.Port);
            }
            catch { }

            foreach (var p in raw)
            {
                bool isLocal = p.Host == "127.0.0.1" || p.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase);
                if (isLocal && excludePort > 0 && p.Port == excludePort)
                    continue;
                // Skip dead localhost ports in 0ms instead of waiting for TCP SYN timeout
                if (isLocal && openLocalPorts != null && !openLocalPorts.Contains(p.Port))
                    continue;
                filtered.Add(p);
            }
            return filtered;
        }

        private async Task SendPacResponseAsync(NetworkStream stream, CancellationToken ct)
        {
            var sb = new StringBuilder();
            sb.AppendLine("function FindProxyForURL(url, host) {");
            sb.AppendLine("  host = host.toLowerCase();");
            foreach (string domain in GetPacDomains())
            {
                sb.AppendFormat("  if (dnsDomainIs(host, \".{0}\") || host == \"{0}\") return \"PROXY 127.0.0.1:{1}; DIRECT\";\n",
                    domain, ListenPort);
            }
            sb.AppendLine("  return \"DIRECT\";");
            sb.AppendLine("}");

            byte[] body = Encoding.UTF8.GetBytes(sb.ToString());
            string headers = "HTTP/1.1 200 OK\r\n" +
                             "Content-Type: application/x-ns-proxy-autoconfig\r\n" +
                             string.Format("Content-Length: {0}\r\n", body.Length) +
                             "Cache-Control: no-cache\r\n" +
                             "Connection: close\r\n\r\n";
            byte[] headerBytes = Encoding.ASCII.GetBytes(headers);

            await stream.WriteAsync(headerBytes, 0, headerBytes.Length, ct).ConfigureAwait(false);
            await stream.WriteAsync(body, 0, body.Length, ct).ConfigureAwait(false);
        }

        internal static async Task<TcpClient> ConnectViaUpstreamEntryAsync(UpstreamProxyEntry entry, string targetHost, int targetPort, CancellationToken ct)
        {
            var tcp = new TcpClient { NoDelay = true };
            try
            {
                int connectTimeout = (entry.Host == "127.0.0.1" || entry.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) ? 500 : 2500;
                using (var connCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    connCts.CancelAfter(TimeSpan.FromMilliseconds(connectTimeout));
                    await ConnectHostWithCancelAsync(tcp, entry.Host, entry.Port, connCts.Token).ConfigureAwait(false);
                }

                NetworkStream stream = tcp.GetStream();

                using (var hsCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    hsCts.CancelAfter(TimeSpan.FromMilliseconds(4000));
                    using (hsCts.Token.Register(() => { try { tcp.Close(); } catch { } }))
                    {
                        CancellationToken hsCt = hsCts.Token;
                        if (string.Equals(entry.Protocol, "HTTP", StringComparison.OrdinalIgnoreCase))
                        {
                            var req = new StringBuilder();
                            req.AppendFormat("CONNECT {0}:{1} HTTP/1.1\r\nHost: {0}:{1}\r\n", targetHost, targetPort);
                            if (!string.IsNullOrEmpty(entry.Username))
                            {
                                string creds = Convert.ToBase64String(Encoding.UTF8.GetBytes(entry.Username + ":" + entry.Password));
                                req.AppendFormat("Proxy-Authorization: Basic {0}\r\n", creds);
                            }
                            req.Append("\r\n");
                            byte[] reqBytes = Encoding.ASCII.GetBytes(req.ToString());
                            await stream.WriteAsync(reqBytes, 0, reqBytes.Length, hsCt).ConfigureAwait(false);

                            string resp = await ReadHttpHeaderAsync(stream, null, hsCt).ConfigureAwait(false);
                            int eol = !string.IsNullOrEmpty(resp) ? resp.IndexOf('\r') : -1;
                            string statusLine = eol > 0 ? resp.Substring(0, eol) : (resp ?? "");
                            string[] statusParts = statusLine.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                            int statusCode;
                            if (!statusLine.StartsWith("HTTP/1.", StringComparison.OrdinalIgnoreCase) ||
                                statusParts.Length < 2 || statusParts[1].Length != 3 ||
                                !int.TryParse(statusParts[1], out statusCode) || statusCode < 200 || statusCode > 299)
                                throw new IOException("Upstream HTTP proxy rejected CONNECT.");
                            return tcp;
                        }

                        bool hasAuth = !string.IsNullOrEmpty(entry.Username);
                        byte[] greeting = hasAuth ? new byte[] { 0x05, 0x02, 0x00, 0x02 } : new byte[] { 0x05, 0x01, 0x00 };
                        await stream.WriteAsync(greeting, 0, greeting.Length, hsCt).ConfigureAwait(false);

                        byte[] methodResp = new byte[2];
                        await TlsBypassEngine.ReadExactAsync(stream, methodResp, 0, 2, hsCt).ConfigureAwait(false);
                        if (methodResp[0] != 0x05 || (methodResp[1] != 0x00 && (!hasAuth || methodResp[1] != 0x02)))
                            throw new IOException("SOCKS5 handshake rejected.");

                        if (methodResp[1] == 0x02)
                        {
                            byte[] userBytes = Encoding.UTF8.GetBytes(entry.Username ?? "");
                            byte[] passBytes = Encoding.UTF8.GetBytes(entry.Password ?? "");
                            if (userBytes.Length < 1 || userBytes.Length > 255 || passBytes.Length < 1 || passBytes.Length > 255)
                                throw new IOException("SOCKS5 credentials must be 1..255 UTF-8 bytes.");
                            byte[] authPacket = new byte[3 + userBytes.Length + passBytes.Length];
                            authPacket[0] = 0x01;
                            authPacket[1] = (byte)userBytes.Length;
                            Buffer.BlockCopy(userBytes, 0, authPacket, 2, userBytes.Length);
                            authPacket[2 + userBytes.Length] = (byte)passBytes.Length;
                            Buffer.BlockCopy(passBytes, 0, authPacket, 3 + userBytes.Length, passBytes.Length);

                            await stream.WriteAsync(authPacket, 0, authPacket.Length, hsCt).ConfigureAwait(false);
                            byte[] authResp = new byte[2];
                            await TlsBypassEngine.ReadExactAsync(stream, authResp, 0, 2, hsCt).ConfigureAwait(false);
                            if (authResp[0] != 0x01 || authResp[1] != 0x00)
                                throw new IOException("SOCKS5 auth failed.");
                        }

                        byte[] hostBytes = Encoding.ASCII.GetBytes(targetHost);
                        if (hostBytes.Length > 255)
                            throw new IOException("SOCKS5 hostname exceeds 255 bytes.");
                        byte[] connectReq = new byte[7 + hostBytes.Length];
                        connectReq[0] = 0x05;
                        connectReq[1] = 0x01;
                        connectReq[2] = 0x00;
                        connectReq[3] = 0x03;
                        connectReq[4] = (byte)hostBytes.Length;
                        Buffer.BlockCopy(hostBytes, 0, connectReq, 5, hostBytes.Length);
                        connectReq[5 + hostBytes.Length] = (byte)(targetPort >> 8);
                        connectReq[6 + hostBytes.Length] = (byte)(targetPort & 0xFF);

                        await stream.WriteAsync(connectReq, 0, connectReq.Length, hsCt).ConfigureAwait(false);

                        byte[] replyHead = new byte[4];
                        await TlsBypassEngine.ReadExactAsync(stream, replyHead, 0, 4, hsCt).ConfigureAwait(false);
                        if (replyHead[1] != 0x00)
                            throw new IOException(string.Format("SOCKS5 error: 0x{0:X2}", replyHead[1]));

                        int addrLen;
                        if (replyHead[3] == 0x01) addrLen = 4;
                        else if (replyHead[3] == 0x04) addrLen = 16;
                        else if (replyHead[3] == 0x03)
                        {
                            byte[] lenBuf = new byte[1];
                            await TlsBypassEngine.ReadExactAsync(stream, lenBuf, 0, 1, hsCt).ConfigureAwait(false);
                            addrLen = lenBuf[0];
                        }
                        else
                        {
                            throw new IOException(string.Format("SOCKS5 unsupported ATYP: 0x{0:X2}", replyHead[3]));
                        }

                        if (addrLen + 2 > 0)
                        {
                            byte[] discard = new byte[addrLen + 2];
                            await TlsBypassEngine.ReadExactAsync(stream, discard, 0, discard.Length, hsCt).ConfigureAwait(false);
                        }

                        return tcp;
                    }
                }
            }
            catch
            {
                try { tcp.Close(); } catch { }
                throw;
            }
        }

        private static async Task<string> ReadHttpHeaderAsync(NetworkStream stream, byte? firstByte, CancellationToken ct)
        {
            byte[] buffer = new byte[8192];
            int total = 0;
            bool foundEnd = false;
            if (firstByte.HasValue)
            {
                buffer[0] = firstByte.Value;
                total = 1;
            }

            while (total < buffer.Length)
            {
                int read = await stream.ReadAsync(buffer, total, 1, ct).ConfigureAwait(false);
                if (read <= 0) break;
                total += read;
                if (total >= 4 &&
                    buffer[total - 4] == '\r' && buffer[total - 3] == '\n' &&
                    buffer[total - 2] == '\r' && buffer[total - 1] == '\n')
                {
                    foundEnd = true;
                    break;
                }
            }
            return foundEnd ? Encoding.ASCII.GetString(buffer, 0, total) : string.Empty;
        }

        private static void ParseHostPort(string target, int defaultPort, out string host, out int port)
        {
            if (string.IsNullOrEmpty(target))
            {
                host = "";
                port = defaultPort;
                return;
            }

            if (target.StartsWith("[", StringComparison.Ordinal))
            {
                int closeBracket = target.IndexOf(']');
                if (closeBracket > 1)
                {
                    host = target.Substring(1, closeBracket - 1);
                    int parsedV6Port;
                    if (closeBracket + 2 < target.Length && target[closeBracket + 1] == ':' &&
                        int.TryParse(target.Substring(closeBracket + 2), out parsedV6Port))
                    {
                        port = parsedV6Port;
                    }
                    else
                    {
                        port = defaultPort;
                    }
                    return;
                }
            }

            int idx = target.LastIndexOf(':');
            int firstColon = target.IndexOf(':');
            int parsedPort;
            if (idx > 0 && idx == firstColon && int.TryParse(target.Substring(idx + 1), out parsedPort))
            {
                host = target.Substring(0, idx).Trim('[', ']');
                port = parsedPort;
            }
            else
            {
                host = target.Trim('[', ']');
                port = defaultPort;
            }
        }

        private static async Task ConnectWithCancelAsync(TcpClient client, IPAddress ip, int port, CancellationToken ct)
        {
            await ConnectWithCancelCoreAsync(client, () => client.ConnectAsync(ip, port), ct).ConfigureAwait(false);
        }

        private static async Task ConnectHostWithCancelAsync(TcpClient client, string host, int port, CancellationToken ct)
        {
            await ConnectWithCancelCoreAsync(client, () => client.ConnectAsync(host, port), ct).ConfigureAwait(false);
        }

        private static async Task ConnectWithCancelCoreAsync(TcpClient client, Func<Task> connectAction, CancellationToken ct)
        {
            using (ct.Register(() => { try { client.Close(); } catch { } }))
            {
                await connectAction().ConfigureAwait(false);
            }
        }

        public void Dispose()
        {
            Stop();
        }
    }
}
