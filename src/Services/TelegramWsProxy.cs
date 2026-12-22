using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ApexConnect.Models;

namespace ApexConnect.Services
{
    /// <summary>
    /// Built-in Telegram MTProto-to-WebSocket Bridge (TG WS Proxy compatible, 127.0.0.1:1443 + SOCKS5 bridge).
    /// Features parallel CF-proxy probing/caching, multi-secret support, DC203 routing, and direct WSS/TCP fallback.
    /// </summary>
    public class TelegramWsProxy : IDisposable
    {
        public class AesCtrCipher : IDisposable
        {
            private readonly Aes _aes;
            private readonly ICryptoTransform _enc;
            private readonly byte[] _counter = new byte[16];
            private readonly byte[] _keystream = new byte[16];
            private int _pos = 16;

            public AesCtrCipher(byte[] key32, byte[] iv16)
            {
                _aes = Aes.Create();
                _aes.Mode = CipherMode.ECB;
                _aes.Padding = PaddingMode.None;
                _aes.KeySize = 256;
                _aes.Key = key32;
                _enc = _aes.CreateEncryptor();
                Buffer.BlockCopy(iv16, 0, _counter, 0, 16);
            }

            public void Transform(byte[] data, int offset, int count)
            {
                for (int i = 0; i < count; i++)
                {
                    if (_pos >= 16)
                    {
                        _enc.TransformBlock(_counter, 0, 16, _keystream, 0);
                        IncrementCounter();
                        _pos = 0;
                    }
                    data[offset + i] ^= _keystream[_pos++];
                }
            }

            private void IncrementCounter()
            {
                for (int i = 15; i >= 0; i--)
                {
                    if (++_counter[i] != 0)
                        break;
                }
            }

            public void Dispose()
            {
                try { _enc.Dispose(); } catch { }
                try { _aes.Dispose(); } catch { }
            }
        }

        private class CfDomainStatus
        {
            public string Domain { get; set; }
            public int LatencyMs { get; set; }
            public bool Supports203 { get; set; }
            public IPAddress BestIp { get; set; }
            public bool UseTls { get; set; }
            public DpiStrategy Strategy { get; set; }
        }

        private class EdgeStabilityResult
        {
            public IPAddress Ip { get; set; }
            public int OkCount { get; set; }
            public int AvgMs { get; set; }
            public int JitterMs { get; set; }
            public double Score { get { return (3 - OkCount) * 10000.0 + AvgMs + (JitterMs * 0.5); } }
        }

        private class WsAttemptCandidate
        {
            public WsAttemptCandidate()
            {
                UseTls = true;
            }
            public IPAddress Ip { get; set; }
            public string Sni { get; set; }
            public string HttpHost { get; set; }
            public DpiStrategy Strategy { get; set; }
            public bool UseTls { get; set; }
            public string CfDomainTag { get; set; }
        }

        private class WsAttemptResult
        {
            public Stream Stream { get; set; }
            public string Label { get; set; }
            public string ErrorReason { get; set; }
            public WsAttemptCandidate Candidate { get; set; }
        }

        private sealed class TcpOwnedStream : Stream
        {
            private readonly Stream _inner;
            private readonly TcpClient _tcp;
            private int _disposed;

            public TcpOwnedStream(Stream inner, TcpClient tcp)
            {
                _inner = inner;
                _tcp = tcp;
            }

            public override bool CanRead { get { return _inner.CanRead; } }
            public override bool CanSeek { get { return false; } }
            public override bool CanWrite { get { return _inner.CanWrite; } }
            public override long Length { get { throw new NotSupportedException(); } }
            public override long Position { get { throw new NotSupportedException(); } set { throw new NotSupportedException(); } }
            public override void Flush() { _inner.Flush(); }
            public override Task FlushAsync(CancellationToken ct) { return _inner.FlushAsync(ct); }
            public override int Read(byte[] buffer, int offset, int count) { return _inner.Read(buffer, offset, count); }
            public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) { return _inner.ReadAsync(buffer, offset, count, ct); }
            public override void Write(byte[] buffer, int offset, int count) { _inner.Write(buffer, offset, count); }
            public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) { return _inner.WriteAsync(buffer, offset, count, ct); }
            public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
            public override void SetLength(long value) { throw new NotSupportedException(); }

            protected override void Dispose(bool disposing)
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 0 && disposing)
                {
                    try { _inner.Dispose(); } catch { }
                    try { _tcp.Close(); } catch { }
                }
                base.Dispose(disposing);
            }
        }

        private static readonly string[] SeedAltCloudflareAnycastIps =
        {
            "104.17.147.22",
            "104.19.222.79",
            "188.114.97.3",
            "172.67.195.218",
            "188.114.96.7",
            "162.159.137.42",
            "172.66.40.148",
            "104.24.16.92",
            "141.101.90.96",
            "172.67.152.37",
            "104.18.27.120",
            "162.159.135.42",
            "162.159.138.42",
            "172.64.155.100",
            "162.159.136.42",
            "188.114.97.2",
            "188.114.98.3",
            "190.93.244.50",
            "104.21.73.83",
            "188.114.96.3"
        };

        private static volatile string[] AltCloudflareAnycastIps = SeedAltCloudflareAnycastIps;

        private static readonly string[] DcWsSubdomains =
        {
            "kws1.web.telegram.org",
            "kws1.web.telegram.org",
            "kws2.web.telegram.org",
            "kws3.web.telegram.org",
            "kws4.web.telegram.org",
            "kws5.web.telegram.org"
        };

        private static readonly string[] BuiltinDecodedCfDomains =
        {
            "pclead.co.uk",
            "offshor.co.uk",
            "cakeisalie.co.uk",
            "noskomnadzor.co.uk",
            "lovetrue.co.uk",
            "sorokdva.co.uk",
            "pyatdesyatdva.co.uk",
            "kartoshka.co.uk",
            "sorokodin.co.uk",
            "pyatdesyatodin.co.uk",
            "notelega.co.uk",
            "ebally.co.uk",
            "nebally.co.uk",
            "havegreatday.co.uk",
            "pomogite.co.uk",
            "fixtelega.co.uk",
            "sadnews.co.uk",
            "onedaychamp.co.uk",
            "stopblocking.co.uk",
            "nothingthere.co.uk"
        };

        // Accepts known/previous secrets so pre-saved tg://proxy links continue working smoothly
        private static readonly string[] ExtraFallbackSecrets =
        {
            "e667e2a08249e263573165bad243eca0",
            "d37a1b49a624df9cb5ac8372bbbcf441",
            "d37a1b49a624df9cb5ac8372bbbc1441",
            "a622f11b698ae075119a411f73808f50",
            "00000000000000000000000000000000"
        };

        private static volatile List<string> _cachedCfDomains = new List<string>(BuiltinDecodedCfDomains);
        private static DateTime _cfCacheTime = DateTime.MinValue;
        private static volatile List<CfDomainStatus> _verifiedCfDomains = new List<CfDomainStatus>();
        private static volatile List<EdgeStabilityResult> _rankedEdges = new List<EdgeStabilityResult>();
        private static DateTime _verifiedCfTime = DateTime.MinValue;
        private static readonly SemaphoreSlim _cfProbeLock = new SemaphoreSlim(1, 1);
        private static readonly RandomNumberGenerator SharedRng = RandomNumberGenerator.Create();
        private static readonly object RngLock = new object();

        private static void FillRandomBytes(byte[] dst)
        {
            lock (RngLock)
                SharedRng.GetBytes(dst);
        }
        private const int MaxHealthyHandshakeMs = 1200;
        private static long _lastAutoReprobeTicks;

        private static readonly ConcurrentDictionary<int, WsAttemptCandidate> _lastWorkingRoutePerDc =
            new ConcurrentDictionary<int, WsAttemptCandidate>();
        private static readonly ConcurrentDictionary<int, DateTime> _dcWarnRateLimit =
            new ConcurrentDictionary<int, DateTime>();
        private static long _lastSecretWarnTicks;

        private TcpListener _listener;
        private CancellationTokenSource _cts;
        private AppConfig _config = new AppConfig();
        private long _wsTunnels;

        public bool IsRunning { get; private set; }
        public int ListenPort { get; private set; }
        public long ActiveWsTunnels { get { return Interlocked.Read(ref _wsTunnels); } }
        public int VerifiedCfCount { get { return _verifiedCfDomains.Count; } }
        public int BestCfLatencyMs
        {
            get
            {
                var list = _verifiedCfDomains;
                return (list != null && list.Count > 0) ? list[0].LatencyMs : 0;
            }
        }
        public string BestCfDomain
        {
            get
            {
                var list = _verifiedCfDomains;
                return (list != null && list.Count > 0) ? list[0].Domain : "";
            }
        }

        public void Start(AppConfig config)
        {
            if (IsRunning)
                Stop();

            _config = config ?? new AppConfig();
            _cts = new CancellationTokenSource();

            int port = _config.TgWsPort > 1024 && _config.TgWsPort < 65535 ? _config.TgWsPort : 1443;
            TcpListener listener = null;
            // Retry the configured port briefly on rapid restarts so Telegram Desktop doesn't lose its 127.0.0.1:1443 route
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
            for (int attempt = 1; attempt < 5 && listener == null; attempt++)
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
                throw new InvalidOperationException("Не удалось открыть порт TG WS Proxy.");
            }

            _listener = listener;
            CancellationToken runToken = _cts.Token;
            IsRunning = true;
            if (ListenPort != port)
                LoggerService.Warn(string.Format("TG WS Proxy: порт {0} был занят — выбран свободный 127.0.0.1:{1}", port, ListenPort));
            else
                LoggerService.Success(string.Format("TG WS Proxy (MTProto -> WebSocket) запущен на 127.0.0.1:{0}", ListenPort));
            Task.Run(() => AcceptLoopAsync(listener, runToken));
            Task.Run(() => BackgroundWarmupCfDomainsAsync(runToken));
            Task.Run(() => PeriodicHealthMonitorAsync(runToken));
        }

        public static void ClearCachedDcRoutes()
        {
            _lastWorkingRoutePerDc.Clear();
        }

        public void Stop()
        {
            if (!IsRunning) return;
            var cts = Interlocked.Exchange(ref _cts, null);
            try { if (cts != null) cts.Cancel(); } catch { }
            var listener = Interlocked.Exchange(ref _listener, null);
            try { if (listener != null) listener.Stop(); } catch { }
            // Do not dispose cts synchronously while detached connection tasks may still call CreateLinkedTokenSource(ct)
            IsRunning = false;
            LoggerService.Info("TG WS Proxy остановлен.");
        }

        private static void ObserveFaulted(Task task)
        {
            if (task == null) return;
            task.ContinueWith(
                t => { var ignored = t.Exception; },
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
        }

        private static async Task RunLinkedPumpsAsync(
            Action closeStreams,
            Func<CancellationToken, Task> upFactory,
            Func<CancellationToken, Task> downFactory,
            CancellationToken ct)
        {
            using (var pumpCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            using (pumpCts.Token.Register(() => { try { if (closeStreams != null) closeStreams(); } catch { } }))
            {
                Task up = upFactory(pumpCts.Token);
                Task down = downFactory(pumpCts.Token);
                await Task.WhenAny(up, down).ConfigureAwait(false);
                try { pumpCts.Cancel(); } catch { }
                try { if (closeStreams != null) closeStreams(); } catch { }
                try { await Task.WhenAll(up, down).ConfigureAwait(false); } catch { }
            }
        }

        private static async Task BackgroundWarmupCfDomainsAsync(CancellationToken ct)
        {
            try
            {
                await ProbeAllCfDomainsAsync(ct, false).ConfigureAwait(false);
                if (_verifiedCfDomains.Count == 0 && !ct.IsCancellationRequested)
                {
                    await Task.Delay(12000, ct).ConfigureAwait(false);
                    await ProbeAllCfDomainsAsync(ct, true).ConfigureAwait(false);
                }
            }
            catch { }
        }

        private async Task PeriodicHealthMonitorAsync(CancellationToken ct)
        {
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    await Task.Delay(TimeSpan.FromMinutes(5), ct).ConfigureAwait(false);
                    if (ct.IsCancellationRequested) break;

                    var current = _verifiedCfDomains;
                    // Only trigger early re-probe when all domains failed or best exceeds 1800ms (normal evening RTT is 600-1100ms)
                    bool noHealthy = current == null || current.Count == 0 || current[0].LatencyMs > 1800;
                    bool hourlyDue = (_config == null || _config.AutoRefreshAlternativesHourly) &&
                                     (DateTime.UtcNow - _verifiedCfTime).TotalMinutes >= 60;

                    if (noHealthy || hourlyDue)
                        await ProbeAllCfDomainsAsync(ct, true).ConfigureAwait(false);
                }
            }
            catch { }
        }

        public async Task<string> ForceReprobeBestRoutesAsync(AppConfig config, CancellationToken ct)
        {
            _lastWorkingRoutePerDc.Clear();
            await ProbeAllCfDomainsAsync(ct, true).ConfigureAwait(false);

            var list = _verifiedCfDomains;
            var edges = _rankedEdges;
            var sb = new StringBuilder();
            if (edges != null && edges.Count > 0)
            {
                var bestE = edges[0];
                sb.AppendFormat("Лучший сервер: {0} ({1} мс, джиттер {2} мс, {3}/3) | ", bestE.Ip, bestE.AvgMs, bestE.JitterMs, bestE.OkCount);
            }
            if (list != null && list.Count > 0)
            {
                sb.AppendFormat("CF-доменов: {0}. Топ: ", list.Count);
                int top = Math.Min(3, list.Count);
                for (int i = 0; i < top; i++)
                {
                    if (i > 0) sb.Append(" • ");
                    sb.AppendFormat("{0}) {1} ({2} мс, {3})", i + 1, list[i].Domain, list[i].LatencyMs, list[i].UseTls ? "WSS" : "WS");
                }
            }
            else
            {
                sb.Append("CF-узлы не ответили — использую прямой kws/резервный пул.");
            }

            var pool = TlsFragmentProxy.GetFilteredProxyPool(config ?? _config, (config ?? _config).ProxyPort);
            if (pool.Count > 0)
            {
                int aliveAlt = 0;
                foreach (var entry in pool)
                {
                    try
                    {
                        using (var tcp = new TcpClient())
                        using (var delayCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                        {
                            Task conn = tcp.ConnectAsync(entry.Host, entry.Port);
                            if (await Task.WhenAny(conn, Task.Delay(1200, delayCts.Token)).ConfigureAwait(false) == conn)
                            {
                                delayCts.Cancel();
                                await conn.ConfigureAwait(false);
                                if (tcp.Connected) aliveAlt++;
                            }
                            else
                            {
                                ObserveFaulted(conn);
                            }
                        }
                    }
                    catch { }
                }
                sb.AppendFormat(" | Резервных прокси: {0}/{1}", aliveAlt, pool.Count);
            }

            string summary = sb.ToString();
            LoggerService.Info("TG проверка скорости: " + summary);
            return summary;
        }

        internal static async Task<Tuple<bool, string, int>> ProbeCfWsRelayForDiagnosticsAsync(int dc, CancellationToken ct)
        {
            var verified = _verifiedCfDomains;
            if (verified != null && verified.Count > 0)
            {
                CfDomainStatus top = verified[0];
                string host = BuildCfHost(dc, top.Domain);
                var sw = Stopwatch.StartNew();
                WsAttemptResult res = await TryOpenSingleWsAsync(
                    top.BestIp, host, host, top.Strategy, top.UseTls, dc, ct).ConfigureAwait(false);
                sw.Stop();
                if (res.Stream != null)
                {
                    try { res.Stream.Dispose(); } catch { }
                    return Tuple.Create(true, top.Domain, Math.Max(1, (int)sw.ElapsedMilliseconds));
                }
            }

            var probeTasks = new List<Task<Tuple<bool, string, int>>>(4);
            int limit = Math.Min(4, BuiltinDecodedCfDomains.Length);
            using (var fastCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                for (int i = 0; i < limit; i++)
                {
                    string dom = BuiltinDecodedCfDomains[i];
                    probeTasks.Add(ProbeSingleDiagCfAsync(dom, dc, fastCts.Token));
                }

                while (probeTasks.Count > 0)
                {
                    Task<Tuple<bool, string, int>> finished = await Task.WhenAny(probeTasks).ConfigureAwait(false);
                    probeTasks.Remove(finished);
                    Tuple<bool, string, int> r = null;
                    try { r = await finished.ConfigureAwait(false); } catch { }
                    if (r != null && r.Item1)
                    {
                        fastCts.Cancel();
                        return r;
                    }
                }
            }

            return Tuple.Create(false, "", 0);
        }

        private static async Task<Tuple<bool, string, int>> ProbeSingleDiagCfAsync(string cfDom, int dc, CancellationToken ct)
        {
            try
            {
                WsAttemptCandidate cand = await ResolveCfCandidateAsync(cfDom, dc, false, ct).ConfigureAwait(false);
                if (cand == null || cand.Ip == null) return Tuple.Create(false, cfDom, 0);

                DpiStrategy[] strats = { DpiStrategy.Direct, DpiStrategy.ZapretMultiSplit };
                foreach (DpiStrategy strat in strats)
                {
                    if (ct.IsCancellationRequested) break;
                    var sw = Stopwatch.StartNew();
                    WsAttemptResult res = await TryOpenSingleWsAsync(cand.Ip, cand.Sni, cand.HttpHost, strat, true, dc, ct).ConfigureAwait(false);
                    sw.Stop();
                    if (res.Stream != null)
                    {
                        try { res.Stream.Dispose(); } catch { }
                        return Tuple.Create(true, cfDom, Math.Max(1, (int)sw.ElapsedMilliseconds));
                    }
                }
            }
            catch { }
            return Tuple.Create(false, cfDom, 0);
        }

        public static bool IsTelegramDcIp(string host)
        {
            IPAddress ip;
            if (!IPAddress.TryParse(host, out ip) || ip.AddressFamily != AddressFamily.InterNetwork)
                return false;

            byte[] b = ip.GetAddressBytes();
            if (b[0] == 149 && b[1] == 154 && b[2] >= 160 && b[2] <= 175) return true;
            if (b[0] == 91 && b[1] == 108 && (b[2] == 4 || b[2] == 8 || b[2] == 12 || b[2] == 16 || b[2] == 20 || b[2] == 56)) return true;
            if (b[0] == 91 && b[1] == 105 && b[2] == 192) return true;
            if (b[0] == 95 && b[1] == 161 && b[2] >= 64 && b[2] <= 79) return true;
            return false;
        }

        public static int GuessDcFromIp(string host)
        {
            IPAddress ip;
            if (!IPAddress.TryParse(host, out ip)) return 2;
            byte[] b = ip.GetAddressBytes();
            if (b[0] == 91 && b[1] == 105 && b[2] == 192) return 203;
            if (b[0] == 149 && b[1] == 154)
            {
                if (b[2] == 175 && b[3] < 80) return 1;
                if (b[2] == 175 && b[3] >= 80) return 3;
                if (b[2] == 167 && b[3] < 80) return 2;
                if (b[2] == 167 && b[3] >= 80) return 4;
            }
            if (b[0] == 91 && b[1] == 108 && b[2] == 56) return 5;
            return 2;
        }

        public static Dictionary<int, string> ParseDcMappings(string raw)
        {
            var map = new Dictionary<int, string>
            {
                { 1, "149.154.175.53" },
                { 2, "149.154.167.51" },
                { 3, "149.154.175.100" },
                { 4, "149.154.167.220" },
                { 5, "91.108.56.130" },
                { 203, "91.105.192.100" }
            };

            if (string.IsNullOrWhiteSpace(raw)) return map;
            string[] lines = raw.Split(new[] { '\r', '\n', ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string line in lines)
            {
                int colon = line.IndexOf(':');
                if (colon <= 0) continue;
                int dc;
                string ipStr = line.Substring(colon + 1).Trim();
                IPAddress parsed;
                if (int.TryParse(line.Substring(0, colon).Trim(), out dc) &&
                    ((dc >= 1 && dc <= 5) || dc == 203) &&
                    IPAddress.TryParse(ipStr, out parsed))
                {
                    map[dc] = parsed.ToString();
                }
            }
            return map;
        }

        public static byte[] ParseHexSecret16(string hex)
        {
            if (string.IsNullOrWhiteSpace(hex))
                return new byte[16];

            string clean = hex.Trim();
            int secretParamIdx = clean.IndexOf("secret=", StringComparison.OrdinalIgnoreCase);
            if (secretParamIdx >= 0)
            {
                clean = clean.Substring(secretParamIdx + 7);
                int ampIdx = clean.IndexOf('&');
                if (ampIdx >= 0)
                    clean = clean.Substring(0, ampIdx);
            }

            var hexOnly = new System.Text.StringBuilder(clean.Length);
            for (int i = 0; i < clean.Length; i++)
            {
                char ch = clean[i];
                if ((ch >= '0' && ch <= '9') ||
                    (ch >= 'a' && ch <= 'f') ||
                    (ch >= 'A' && ch <= 'F'))
                {
                    hexOnly.Append(char.ToLowerInvariant(ch));
                }
            }

            clean = hexOnly.ToString();
            if (clean.Length == 0)
                return new byte[16];

            if (clean.StartsWith("dd", StringComparison.Ordinal) && clean.Length == 34)
                clean = clean.Substring(2);
            else if (clean.StartsWith("ee", StringComparison.Ordinal) && clean.Length >= 34)
                clean = clean.Substring(2, 32);

            if (clean.Length < 32)
                clean = clean.PadRight(32, '0');

            byte[] bytes = new byte[16];
            for (int i = 0; i < 16; i++)
                bytes[i] = Convert.ToByte(clean.Substring(i * 2, 2), 16);
            return bytes;
        }

        public static bool TryExtractObfuscated2Dc(byte[] init64, byte[] secret16OrNull, out int signedDcId, out uint protoTag, out AesCtrCipher clientDec, out AesCtrCipher clientEnc)
        {
            signedDcId = 0;
            protoTag = 0;
            clientDec = null;
            clientEnc = null;

            if (init64 == null || init64.Length < 64)
                return false;

            byte[] encKeySeed = new byte[32];
            byte[] encIv = new byte[16];
            Buffer.BlockCopy(init64, 8, encKeySeed, 0, 32);
            Buffer.BlockCopy(init64, 40, encIv, 0, 16);

            byte[] rev64 = new byte[64];
            for (int i = 0; i < 64; i++)
                rev64[i] = init64[63 - i];

            byte[] decKeySeed = new byte[32];
            byte[] decIv = new byte[16];
            Buffer.BlockCopy(rev64, 8, decKeySeed, 0, 32);
            Buffer.BlockCopy(rev64, 40, decIv, 0, 16);

            byte[] c2sKey = encKeySeed;
            byte[] s2cKey = decKeySeed;

            if (secret16OrNull != null && secret16OrNull.Length == 16)
            {
                using (var sha = SHA256.Create())
                {
                    byte[] cBuf = new byte[48];
                    Buffer.BlockCopy(encKeySeed, 0, cBuf, 0, 32);
                    Buffer.BlockCopy(secret16OrNull, 0, cBuf, 32, 16);
                    c2sKey = sha.ComputeHash(cBuf);

                    byte[] sBuf = new byte[48];
                    Buffer.BlockCopy(decKeySeed, 0, sBuf, 0, 32);
                    Buffer.BlockCopy(secret16OrNull, 0, sBuf, 32, 16);
                    s2cKey = sha.ComputeHash(sBuf);
                }
            }

            clientDec = new AesCtrCipher(c2sKey, encIv);
            clientEnc = new AesCtrCipher(s2cKey, decIv);

            byte[] decrypted = new byte[64];
            Buffer.BlockCopy(init64, 0, decrypted, 0, 64);
            clientDec.Transform(decrypted, 0, 64);

            protoTag = BitConverter.ToUInt32(decrypted, 56);
            if (protoTag != 0xEFEFEFEFu && protoTag != 0xEEEEEEEEu && protoTag != 0xDDDDDDDDu)
            {
                clientDec.Dispose();
                clientEnc.Dispose();
                clientDec = null;
                clientEnc = null;
                return false;
            }

            signedDcId = BitConverter.ToInt16(decrypted, 60);
            int absDc = Math.Abs(signedDcId);
            if (!((absDc >= 1 && absDc <= 5) || absDc == 203))
            {
                clientDec.Dispose();
                clientEnc.Dispose();
                clientDec = null;
                clientEnc = null;
                return false;
            }

            return true;
        }

        private static bool TryExtractWithAnyKnownSecret(
            byte[] init64,
            string primarySecretHex,
            out int signedDcId,
            out uint protoTag,
            out AesCtrCipher clientDec,
            out AesCtrCipher clientEnc)
        {
            var candidates = new List<byte[]>();
            if (!string.IsNullOrWhiteSpace(primarySecretHex))
                candidates.Add(ParseHexSecret16(primarySecretHex));

            foreach (string extra in ExtraFallbackSecrets)
                candidates.Add(ParseHexSecret16(extra));

            candidates.Add(null);

            foreach (byte[] sec in candidates)
            {
                if (TryExtractObfuscated2Dc(init64, sec, out signedDcId, out protoTag, out clientDec, out clientEnc))
                    return true;
            }

            signedDcId = 0;
            protoTag = 0;
            clientDec = null;
            clientEnc = null;
            return false;
        }

        private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                bool backoff = false;
                try
                {
                    TcpClient client = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                    var unused = Task.Run(() => HandleMtprotoClientAsync(client, ct));
                }
                catch (ObjectDisposedException) { break; }
                catch (InvalidOperationException) { break; }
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

        private async Task HandleMtprotoClientAsync(TcpClient client, CancellationToken ct)
        {
            Interlocked.Increment(ref _wsTunnels);
            try
            {
                client.NoDelay = true;
                NetworkStream clientStream = client.GetStream();

                byte[] init64 = new byte[64];
                using (var initCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    initCts.CancelAfter(5000);
                    using (initCts.Token.Register(() => { try { client.Close(); } catch { } }))
                    {
                        await TlsBypassEngine.ReadExactAsync(clientStream, init64, 0, 64, initCts.Token).ConfigureAwait(false);
                    }
                }

                int signedDc;
                uint protoTag;
                AesCtrCipher clientDec;
                AesCtrCipher clientEnc;

                if (!TryExtractWithAnyKnownSecret(init64, _config.TgWsSecret, out signedDc, out protoTag, out clientDec, out clientEnc))
                {
                    long nowTicks = DateTime.UtcNow.Ticks;
                    long prevTicks = Interlocked.Read(ref _lastSecretWarnTicks);
                    if (TimeSpan.FromTicks(nowTicks - prevTicks).TotalSeconds > 15 &&
                        Interlocked.CompareExchange(ref _lastSecretWarnTicks, nowTicks, prevTicks) == prevTicks)
                    {
                        LoggerService.Warn(string.Format(
                            "TG WS Proxy: неизвестный секрет MTProto (first4={0:X2}{1:X2}{2:X2}{3:X2}). Нажмите 'Подключить Telegram (MTProto 1443)'.",
                            init64[0], init64[1], init64[2], init64[3]));
                    }
                    return;
                }

                using (clientDec)
                using (clientEnc)
                {
                    byte[] outInit = new byte[64];
                    FillRandomBytes(outInit);

                    outInit[0] = 0xAA;
                    outInit[56] = (byte)(protoTag & 0xFF);
                    outInit[57] = (byte)((protoTag >> 8) & 0xFF);
                    outInit[58] = (byte)((protoTag >> 16) & 0xFF);
                    outInit[59] = (byte)((protoTag >> 24) & 0xFF);
                    short dcShort = (short)signedDc;
                    outInit[60] = (byte)(dcShort & 0xFF);
                    outInit[61] = (byte)((dcShort >> 8) & 0xFF);

                    byte[] upKey = new byte[32];
                    byte[] upIv = new byte[16];
                    Buffer.BlockCopy(outInit, 8, upKey, 0, 32);
                    Buffer.BlockCopy(outInit, 40, upIv, 0, 16);

                    byte[] upRev = new byte[64];
                    for (int i = 0; i < 64; i++) upRev[i] = outInit[63 - i];
                    byte[] downKey = new byte[32];
                    byte[] downIv = new byte[16];
                    Buffer.BlockCopy(upRev, 8, downKey, 0, 32);
                    Buffer.BlockCopy(upRev, 40, downIv, 0, 16);

                    var wsOutEnc = new AesCtrCipher(upKey, upIv);
                    var wsOutDec = new AesCtrCipher(downKey, downIv);

                    byte[] encryptedOutInit = new byte[64];
                    Buffer.BlockCopy(outInit, 0, encryptedOutInit, 0, 64);
                    byte[] throwaway = new byte[64];
                    Buffer.BlockCopy(outInit, 0, throwaway, 0, 64);
                    wsOutEnc.Transform(throwaway, 0, 64);
                    Buffer.BlockCopy(throwaway, 56, encryptedOutInit, 56, 8);

                    using (wsOutEnc)
                    using (wsOutDec)
                    {
                        var routeSw = Stopwatch.StartNew();
                        Stream wsStream = await OpenTelegramWsStreamAsync(signedDc, _config, ct).ConfigureAwait(false);
                        routeSw.Stop();

                        if (wsStream == null)
                        {
                            // Fallback: try external SOCKS5/HTTP proxy pool as alternative MTProto transport
                            bool bridgedAlt = await TryBridgeViaUpstreamPoolAsync(
                                clientStream, clientDec, clientEnc, wsOutEnc, wsOutDec, signedDc, encryptedOutInit, _config, ct).ConfigureAwait(false);
                            if (bridgedAlt)
                                return;

                            string diagSummary = _lastOpenDiag;
                            DateTime lastWarn;
                            if (!_dcWarnRateLimit.TryGetValue(signedDc, out lastWarn) || (DateTime.UtcNow - lastWarn).TotalSeconds >= 8)
                            {
                                _dcWarnRateLimit[signedDc] = DateTime.UtcNow;
                                LoggerService.Warn(string.Format("TG WS Proxy: не удалось открыть WebSocket к DC{0}. {1}", signedDc, diagSummary ?? ""));
                            }
                            return;
                        }

                        using (wsStream)
                        using (var wsWriteLock = new SemaphoreSlim(1, 1))
                        {
                            await SendWsBinaryFrameAsync(wsStream, encryptedOutInit, 0, 64, wsWriteLock, ct).ConfigureAwait(false);

                            await RunLinkedPumpsAsync(
                                () =>
                                {
                                    try { wsStream.Close(); } catch { }
                                    try { client.Close(); } catch { }
                                },
                                pCt => PumpStreamToWsAsync(clientStream, clientDec, wsStream, wsOutEnc, wsWriteLock, pCt),
                                pCt => PumpWsToStreamAsync(wsStream, wsOutDec, clientStream, clientEnc, wsWriteLock, pCt),
                                ct).ConfigureAwait(false);
                        }
                    }
                }
            }
            catch { }
            finally
            {
                try { client.Close(); } catch { }
                Interlocked.Decrement(ref _wsTunnels);
            }
        }

        private static volatile string _lastOpenDiag = "";

        /// <summary>
        /// Bridges a SOCKS5 Telegram DC connection over WebSocket.
        /// Returns null if bridged, empty byte[0] if client closed before sending init64,
        /// or the consumed 64-byte header if WS failed so caller can fall back to upstream proxy.
        /// </summary>
        public static async Task<byte[]> BridgeSocks5ToWsAsync(NetworkStream clientStream, string targetIp, AppConfig config, CancellationToken ct)
        {
            byte[] init64 = new byte[64];
            try
            {
                using (var initCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    initCts.CancelAfter(15000);
                    using (initCts.Token.Register(() => { try { clientStream.Close(); } catch { } }))
                    {
                        await TlsBypassEngine.ReadExactAsync(clientStream, init64, 0, 64, initCts.Token).ConfigureAwait(false);
                    }
                }
            }
            catch
            {
                return new byte[0];
            }

            int signedDc;
            uint protoTag;
            AesCtrCipher dec, enc;
            if (!TryExtractObfuscated2Dc(init64, null, out signedDc, out protoTag, out dec, out enc))
            {
                if (dec != null) dec.Dispose();
                if (enc != null) enc.Dispose();
                // Non-obfuscated2 traffic (e.g. HTTP/TLS to Telegram IP): hand back to normal proxy relay
                return init64;
            }
            if (dec != null) dec.Dispose();
            if (enc != null) enc.Dispose();

            Stream wsStream = await OpenTelegramWsStreamAsync(signedDc, config, ct).ConfigureAwait(false);
            if (wsStream == null)
                return init64;

            using (wsStream)
            using (var wsWriteLock = new SemaphoreSlim(1, 1))
            {
                await SendWsBinaryFrameAsync(wsStream, init64, 0, 64, wsWriteLock, ct).ConfigureAwait(false);
                await RunLinkedPumpsAsync(
                    () =>
                    {
                        try { wsStream.Close(); } catch { }
                        try { clientStream.Close(); } catch { }
                    },
                    pCt => PumpStreamToWsAsync(clientStream, null, wsStream, null, wsWriteLock, pCt),
                    pCt => PumpWsToStreamAsync(wsStream, null, clientStream, null, wsWriteLock, pCt),
                    ct).ConfigureAwait(false);
                return null;
            }
        }

        /// <summary>
        /// Decodes Flowseal's obfuscated cfproxy-domains.txt entries (Caesar shift by letter count + '.co.uk').
        /// </summary>
        public static string DecodeCfProxyDomain(string rawLine)
        {
            string cleaned = SanitizeCfDomain(rawLine);
            if (string.IsNullOrEmpty(cleaned))
                return null;

            if (!cleaned.EndsWith(".com", StringComparison.OrdinalIgnoreCase))
                return cleaned;

            string prefix = cleaned.Substring(0, cleaned.Length - 4);
            int alphaCount = 0;
            foreach (char ch in prefix)
            {
                if ((ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z'))
                    alphaCount++;
            }

            if (alphaCount <= 0)
                return cleaned;

            var sb = new StringBuilder(prefix.Length + 6);
            foreach (char ch in prefix)
            {
                if (ch >= 'a' && ch <= 'z')
                {
                    int shifted = (((ch - 'a') - alphaCount) % 26 + 26) % 26;
                    sb.Append((char)('a' + shifted));
                }
                else if (ch >= 'A' && ch <= 'Z')
                {
                    int shifted = (((ch - 'A') - alphaCount) % 26 + 26) % 26;
                    sb.Append((char)('A' + shifted));
                }
                else
                {
                    sb.Append(ch);
                }
            }
            sb.Append(".co.uk");
            return SanitizeCfDomain(sb.ToString());
        }

        private static string SanitizeCfDomain(string rawLine)
        {
            if (string.IsNullOrWhiteSpace(rawLine))
                return null;

            string t = rawLine.Trim();
            int hashIdx = t.IndexOf('#');
            if (hashIdx >= 0) t = t.Substring(0, hashIdx).Trim();
            int slashComment = t.IndexOf("//");
            if (slashComment == 0) return null;

            // Strip scheme if present
            if (t.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) t = t.Substring(8);
            else if (t.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) t = t.Substring(7);
            else if (t.StartsWith("wss://", StringComparison.OrdinalIgnoreCase)) t = t.Substring(6);

            // Split on whitespace, comma, semicolon, pipe
            string[] tokens = t.Split(new[] { ' ', '\t', ',', ';', '|' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 0) return null;
            t = tokens[0].Trim().ToLowerInvariant();

            int pathIdx = t.IndexOf('/');
            if (pathIdx >= 0) t = t.Substring(0, pathIdx);
            int portIdx = t.IndexOf(':');
            if (portIdx >= 0) t = t.Substring(0, portIdx);

            if (t.StartsWith("*.", StringComparison.Ordinal))
                t = t.Substring(2);

            t = t.Trim('.');
            if (t.Length < 4 || t.IndexOf('.') <= 0)
                return null;

            foreach (char ch in t)
            {
                if (!((ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9') || ch == '.' || ch == '-'))
                    return null;
            }
            return t;
        }

        private static async Task<List<string>> GetCfProxyDomainsAsync(CancellationToken ct)
        {
            if (_cachedCfDomains.Count > 0 && _cfCacheTime > DateTime.UtcNow.AddMinutes(-30))
                return _cachedCfDomains;

            try
            {
                var handler = new System.Net.Http.HttpClientHandler { UseProxy = false };
                using (var http = new System.Net.Http.HttpClient(handler) { Timeout = TimeSpan.FromMilliseconds(1800) })
                {
                    http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "tg-ws-proxy");
                    using (var resp = await http.GetAsync("https://raw.githubusercontent.com/Flowseal/tg-ws-proxy/main/.github/cfproxy-domains.txt", ct).ConfigureAwait(false))
                    {
                        resp.EnsureSuccessStatusCode();
                        string txt = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                        var list = new List<string>();
                        foreach (string line in txt.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                        {
                            string decoded = DecodeCfProxyDomain(line);
                            if (!string.IsNullOrEmpty(decoded) && !list.Contains(decoded))
                                list.Add(decoded);
                        }
                        if (list.Count > 0)
                        {
                            _cachedCfDomains = list;
                            _cfCacheTime = DateTime.UtcNow;
                            string sample = list.Count >= 2 ? (list[0] + ", " + list[1]) : list[0];
                            LoggerService.Info(string.Format("TG WS: загружено {0} CF-прокси доменов ({1}...).", list.Count, sample));
                        }
                        else
                        {
                            LoggerService.Warn("TG WS: файл cfproxy-domains.txt пуст, используем встроенный пул.");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                LoggerService.Warn("TG WS: не удалось скачать cfproxy-domains.txt (" + ex.Message + "), используем встроенный пул (" + _cachedCfDomains.Count + ").");
            }

            if (_cachedCfDomains.Count == 0)
                _cachedCfDomains = new List<string>(BuiltinDecodedCfDomains);

            return _cachedCfDomains;
        }

        private static async Task ProbeAllCfDomainsAsync(CancellationToken ct, bool forceRefresh = false)
        {
            if (!await _cfProbeLock.WaitAsync(100, ct).ConfigureAwait(false))
                return;

            try
            {
                if (!forceRefresh && _verifiedCfDomains.Count > 0 && (DateTime.UtcNow - _verifiedCfTime).TotalMinutes < 10)
                    return;

                var cfDomains = await GetCfProxyDomainsAsync(ct).ConfigureAwait(false);
                if (cfDomains.Count == 0)
                    return;

                // Benchmark all Anycast edge IPs over 3 consecutive rounds; fallback to next CF domains if cfDomains[0] yields 0 edges
                var stableEdges = new List<EdgeStabilityResult>();
                for (int d = 0; d < Math.Min(3, cfDomains.Count) && stableEdges.Count == 0 && !ct.IsCancellationRequested; d++)
                {
                    stableEdges = await BenchmarkStableEdgeIpsAsync("kws2." + cfDomains[d], ct).ConfigureAwait(false);
                }
                _rankedEdges = stableEdges;

                if (stableEdges.Count > 0)
                {
                    var rankedEdgeStrings = new List<string>(SeedAltCloudflareAnycastIps.Length);
                    foreach (var edge in stableEdges)
                    {
                        string ipStr = edge.Ip.ToString();
                        if (!rankedEdgeStrings.Contains(ipStr))
                            rankedEdgeStrings.Add(ipStr);
                    }
                    if (rankedEdgeStrings.Count < 5)
                    {
                        foreach (string seedIp in SeedAltCloudflareAnycastIps)
                        {
                            if (!rankedEdgeStrings.Contains(seedIp))
                                rankedEdgeStrings.Add(seedIp);
                        }
                    }
                    AltCloudflareAnycastIps = rankedEdgeStrings.ToArray();
                }

                var topEdgeIps = new List<IPAddress>();
                for (int i = 0; i < Math.Min(4, stableEdges.Count); i++)
                    topEdgeIps.Add(stableEdges[i].Ip);

                var probeTasks = new List<Task<CfDomainStatus>>();
                foreach (string dom in cfDomains)
                    probeTasks.Add(ProbeSingleCfDomainAsync(dom, topEdgeIps, ct));

                CfDomainStatus[] results = await Task.WhenAll(probeTasks).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                var working = new List<CfDomainStatus>();
                foreach (CfDomainStatus r in results)
                {
                    if (r != null)
                        working.Add(r);
                }

                working.Sort((a, b) => a.LatencyMs.CompareTo(b.LatencyMs));
                if (working.Count > 0)
                {
                    _verifiedCfDomains = working;
                    _verifiedCfTime = DateTime.UtcNow;
                }
                // A failed background refresh must not erase previously working connections.

                if (working.Count > 0)
                {
                    string edgeInfo = stableEdges.Count > 0
                        ? string.Format(", джиттер {0} мс, {1}/3", stableEdges[0].JitterMs, stableEdges[0].OkCount)
                        : "";
                    LoggerService.Success(string.Format(
                        "TG WS CF-пробник: найдено {0}/{1} рабочих CF-доменов (лучший: {2} [{3}, {4}], {5} мс{6}, DC203={7}).",
                        working.Count, cfDomains.Count, working[0].Domain,
                        working[0].UseTls ? "WSS:443" : "WS:80",
                        working[0].BestIp, working[0].LatencyMs, edgeInfo, working[0].Supports203 ? "Да" : "Нет"));
                }
                else
                {
                    LoggerService.Warn(string.Format("TG WS CF-пробник: из {0} CF-доменов ни один не ответил WebSocket 101.", cfDomains.Count));
                }
            }
            finally
            {
                _cfProbeLock.Release();
            }
        }

        private static async Task<List<EdgeStabilityResult>> BenchmarkStableEdgeIpsAsync(string sampleWsHost, CancellationToken ct)
        {
            var uniqueIps = new List<IPAddress>();
            foreach (string ipStr in SeedAltCloudflareAnycastIps)
            {
                IPAddress ip;
                if (IPAddress.TryParse(ipStr, out ip) && !uniqueIps.Contains(ip))
                    uniqueIps.Add(ip);
            }

            var tasks = new List<Task<EdgeStabilityResult>>(uniqueIps.Count);
            foreach (IPAddress ip in uniqueIps)
                tasks.Add(MeasureSingleEdgeStabilityAsync(ip, sampleWsHost, ct));

            EdgeStabilityResult[] measured = await Task.WhenAll(tasks).ConfigureAwait(false);
            var valid = new List<EdgeStabilityResult>();
            foreach (var m in measured)
            {
                if (m != null && m.OkCount > 0)
                    valid.Add(m);
            }
            valid.Sort((a, b) => a.Score.CompareTo(b.Score));
            return valid;
        }

        private static async Task<EdgeStabilityResult> MeasureSingleEdgeStabilityAsync(IPAddress ip, string wsHost, CancellationToken ct)
        {
            int ok = 0;
            int minMs = int.MaxValue;
            int maxMs = 0;
            int sumMs = 0;

            for (int round = 0; round < 3; round++)
            {
                if (ct.IsCancellationRequested) break;
                var sw = Stopwatch.StartNew();
                WsAttemptResult res = await TryOpenSingleWsAsync(ip, wsHost, wsHost, DpiStrategy.Direct, false, 2, ct).ConfigureAwait(false);
                sw.Stop();
                if (res.Stream != null)
                {
                    try { res.Stream.Dispose(); } catch { }
                    int ms = Math.Max(1, (int)sw.ElapsedMilliseconds);
                    ok++;
                    sumMs += ms;
                    if (ms < minMs) minMs = ms;
                    if (ms > maxMs) maxMs = ms;
                }
                else if (round == 0)
                {
                    // Skip remaining rounds on unreachable/timed-out edge IP so warmup finishes fast
                    break;
                }
            }

            if (ok == 0) return null;
            return new EdgeStabilityResult
            {
                Ip = ip,
                OkCount = ok,
                AvgMs = sumMs / ok,
                JitterMs = maxMs - minMs
            };
        }

        private static async Task<CfDomainStatus> ProbeSingleCfDomainAsync(string cfDom, List<IPAddress> preferredEdges, CancellationToken ct)
        {
            try
            {
                string host2 = "kws2." + cfDom;
                var probeIps = new List<IPAddress>();
                if (preferredEdges != null)
                {
                    foreach (IPAddress eip in preferredEdges)
                    {
                        if (!probeIps.Contains(eip)) probeIps.Add(eip);
                    }
                }

                if (probeIps.Count < 4)
                {
                    var ips = await DohResolver.ResolveWithSystemFallbackAsync(host2, ct).ConfigureAwait(false);
                    if (ips.Count == 0)
                        ips = await DohResolver.ResolveWithSystemFallbackAsync(cfDom, ct).ConfigureAwait(false);
                    foreach (IPAddress ip in ips)
                    {
                        if (!probeIps.Contains(ip) && probeIps.Count < 4) probeIps.Add(ip);
                    }
                }
                foreach (string altStr in AltCloudflareAnycastIps)
                {
                    IPAddress altIp;
                    if (IPAddress.TryParse(altStr, out altIp) && !probeIps.Contains(altIp) && probeIps.Count < 5)
                        probeIps.Add(altIp);
                }
                if (probeIps.Count == 0)
                    return null;

                var sw = Stopwatch.StartNew();
                var attempts = new List<WsAttemptCandidate>();
                // Probe top 2 fastest stable edges first (WS:80 + WSS:443 Direct & Split)
                for (int i = 0; i < Math.Min(2, probeIps.Count); i++)
                {
                    attempts.Add(new WsAttemptCandidate { Ip = probeIps[i], Sni = host2, HttpHost = host2, Strategy = DpiStrategy.Direct, UseTls = false });
                    attempts.Add(new WsAttemptCandidate { Ip = probeIps[i], Sni = host2, HttpHost = host2, Strategy = DpiStrategy.Direct, UseTls = true });
                    attempts.Add(new WsAttemptCandidate { Ip = probeIps[i], Sni = host2, HttpHost = host2, Strategy = DpiStrategy.ZapretMultiSplit, UseTls = true });
                }

                WsAttemptResult winner = null;
                using (var probeCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    var tasks = new List<Task<WsAttemptResult>>(attempts.Count);
                    foreach (var att in attempts)
                        tasks.Add(TryOpenSingleWsAsync(att.Ip, att.Sni, att.HttpHost, att.Strategy, att.UseTls, 2, probeCts.Token, att));

                    while (tasks.Count > 0)
                    {
                        var finished = await Task.WhenAny(tasks).ConfigureAwait(false);
                        tasks.Remove(finished);
                        WsAttemptResult r = null;
                        try { r = await finished.ConfigureAwait(false); } catch { }
                        if (r != null && r.Stream != null)
                        {
                            winner = r;
                            sw.Stop();
                            probeCts.Cancel();
                            foreach (var rem in tasks)
                            {
                                var unused = rem.ContinueWith(t =>
                                {
                                    if (!t.IsFaulted && !t.IsCanceled && t.Result != null && t.Result.Stream != null)
                                    {
                                        try { t.Result.Stream.Dispose(); } catch { }
                                    }
                                    else { var ignored = t.Exception; }
                                }, TaskContinuationOptions.ExecuteSynchronously);
                            }
                            break;
                        }
                    }
                }

                if (winner != null && winner.Stream != null)
                {
                    sw.Stop();
                    try { winner.Stream.Dispose(); } catch { }

                    bool sup203 = false;
                    try
                    {
                        string host203 = "kws203." + cfDom;
                        IPAddress test203Ip = winner.Candidate.Ip;
                        WsAttemptResult r203 = await TryOpenSingleWsAsync(
                            test203Ip, host203, host203, winner.Candidate.Strategy, winner.Candidate.UseTls, 203, ct).ConfigureAwait(false);
                        if (r203.Stream != null)
                        {
                            sup203 = true;
                            try { r203.Stream.Dispose(); } catch { }
                        }
                    }
                    catch { }

                    return new CfDomainStatus
                    {
                        Domain = cfDom,
                        LatencyMs = (int)sw.ElapsedMilliseconds,
                        Supports203 = sup203,
                        BestIp = winner.Candidate.Ip,
                        UseTls = winner.Candidate.UseTls,
                        Strategy = winner.Candidate.Strategy
                    };
                }
            }
            catch { }
            return null;
        }

        private static string BuildCfHost(int dc, string cfDom)
        {
            // CF proxy pool only maps kws1..kws5 and kws203 (no kws*-1 subdomains).
            return dc == 203 ? ("kws203." + cfDom) : string.Format("kws{0}.{1}", dc, cfDom);
        }

        private static void TriggerBackgroundReprobe(int signedDc, int slowRttMs, CancellationToken ct)
        {
            long nowTicks = DateTime.UtcNow.Ticks;
            long prevTicks = Interlocked.Read(ref _lastAutoReprobeTicks);
            if (TimeSpan.FromTicks(nowTicks - prevTicks).TotalSeconds < 120 ||
                Interlocked.CompareExchange(ref _lastAutoReprobeTicks, nowTicks, prevTicks) != prevTicks)
                return;

            LoggerService.Info(string.Format("TG WS: узел к DC{0} отвечает медленно ({1} мс > {2} мс) — перепроверяю более быстрые альтернативы...",
                signedDc, slowRttMs, MaxHealthyHandshakeMs));
            Task.Run(() => ProbeAllCfDomainsAsync(ct, true));
        }

        private static async Task<Stream> OpenTelegramWsStreamAsync(int signedDc, AppConfig config, CancellationToken ct)
        {
            int dc = Math.Abs(signedDc);
            if (dc != 203 && (dc < 1 || dc > 5)) dc = 2;
            bool isMedia = signedDc < 0;

            var dcMap = ParseDcMappings(config != null ? config.TgDcMappings : null);
            var diagReasons = new List<string>();

            // 1. Fast path: try cached last working route for this DC; if too slow, keep stream but trigger background re-probe
            WsAttemptCandidate cachedCand;
            if (_lastWorkingRoutePerDc.TryGetValue(signedDc, out cachedCand))
            {
                var swCached = Stopwatch.StartNew();
                WsAttemptResult cachedRes = await TryOpenSingleWsAsync(
                    cachedCand.Ip, cachedCand.Sni, cachedCand.HttpHost, cachedCand.Strategy, cachedCand.UseTls, signedDc, ct, cachedCand).ConfigureAwait(false);
                swCached.Stop();
                if (cachedRes.Stream != null)
                {
                    int rtt = (int)swCached.ElapsedMilliseconds;
                    if (rtt > MaxHealthyHandshakeMs)
                    {
                        ((ICollection<KeyValuePair<int, WsAttemptCandidate>>)_lastWorkingRoutePerDc).Remove(
                            new KeyValuePair<int, WsAttemptCandidate>(signedDc, cachedCand));
                        TriggerBackgroundReprobe(signedDc, rtt, ct);
                    }
                    return cachedRes.Stream;
                }
                ((ICollection<KeyValuePair<int, WsAttemptCandidate>>)_lastWorkingRoutePerDc).Remove(
                    new KeyValuePair<int, WsAttemptCandidate>(signedDc, cachedCand));
            }

            // 2. Try verified CF domains FIRST sorted by lowest measured ping/RTT (plus explicit user DC override if configured)
            var primaryWave = new List<WsAttemptCandidate>();

            string primaryHost = dc == 203
                ? "kws203.web.telegram.org"
                : (isMedia ? string.Format("kws{0}-1.web.telegram.org", dc) : DcWsSubdomains[dc]);

            string mappedStr;
            IPAddress mappedIp = null;
            bool hasUserMappedDc = dcMap.TryGetValue(dc, out mappedStr) && IPAddress.TryParse(mappedStr, out mappedIp);

            var verifiedCopy = _verifiedCfDomains;
            if (verifiedCopy != null && verifiedCopy.Count > 0)
            {
                int limit = Math.Min(6, verifiedCopy.Count);
                for (int i = 0; i < limit; i++)
                {
                    CfDomainStatus cf = verifiedCopy[i];
                    if (dc == 203 && !cf.Supports203) continue;
                    string cfHost = BuildCfHost(dc, cf.Domain);
                    IPAddress targetIp = cf.BestIp;
                    if (targetIp == null)
                    {
                        var cfIps = await DohResolver.ResolveWithSystemFallbackAsync(cfHost, ct).ConfigureAwait(false);
                        if (cfIps.Count == 0)
                            cfIps = await DohResolver.ResolveWithSystemFallbackAsync(cf.Domain, ct).ConfigureAwait(false);
                        if (cfIps.Count > 0) targetIp = cfIps[0];
                    }
                    if (targetIp != null)
                    {
                        primaryWave.Add(new WsAttemptCandidate
                        {
                            Ip = targetIp,
                            Sni = cfHost,
                            HttpHost = cfHost,
                            Strategy = cf.Strategy,
                            UseTls = cf.UseTls,
                            CfDomainTag = cf.Domain
                        });
                    }
                }
            }
            else
            {
                var cachedCfSnapshot = _cachedCfDomains;
                if (cachedCfSnapshot != null && cachedCfSnapshot.Count > 0)
                {
                    // Warmup hasn't finished yet: immediately race first 4 decoded CF domains (both WSS:443 and WS:80)
                    var quickResolve = new List<Task<WsAttemptCandidate>>();
                    int quickCount = Math.Min(4, cachedCfSnapshot.Count);
                    for (int i = 0; i < quickCount; i++)
                        quickResolve.Add(ResolveCfCandidateAsync(cachedCfSnapshot[i], dc, isMedia, ct));
                    WsAttemptCandidate[] quickResolved = await Task.WhenAll(quickResolve).ConfigureAwait(false);
                    foreach (WsAttemptCandidate qc in quickResolved)
                    {
                        if (qc == null) continue;
                        primaryWave.Add(new WsAttemptCandidate { Ip = qc.Ip, Sni = qc.Sni, HttpHost = qc.HttpHost, Strategy = DpiStrategy.Direct, UseTls = false, CfDomainTag = qc.CfDomainTag });
                        primaryWave.Add(qc); // WSS 443
                    }
                }
            }

            if (hasUserMappedDc)
            {
                primaryWave.Add(new WsAttemptCandidate { Ip = mappedIp, Sni = primaryHost, HttpHost = primaryHost, Strategy = DpiStrategy.Direct, UseTls = true });
                primaryWave.Add(new WsAttemptCandidate { Ip = mappedIp, Sni = primaryHost, HttpHost = primaryHost, Strategy = DpiStrategy.ZapretMultiSplit, UseTls = true });
            }

            if (primaryWave.Count > 0)
            {
                Stream winner = await RaceCandidatesInBatchesAsync(primaryWave, 8, signedDc, diagReasons, ct).ConfigureAwait(false);
                if (winner != null)
                    return winner;
            }

            // 3. Fallback: try direct DC WS IPs whenever primary CF wave didn't yield a working connection
            var directIps = new List<IPAddress>();
            if (hasUserMappedDc)
                directIps.Add(mappedIp);

            {
                var resolvedDirect = await DohResolver.ResolveWithSystemFallbackAsync(primaryHost, ct).ConfigureAwait(false);
                foreach (IPAddress rip in resolvedDirect)
                {
                    if (!directIps.Contains(rip))
                        directIps.Add(rip);
                }

                string[] extraTgIps = dc == 203
                    ? new[] { "91.105.192.100", "149.154.167.220" }
                    : new[] { "149.154.167.220", "149.154.167.99", "149.154.167.50", "149.154.175.50", "91.108.56.100" };
                foreach (string sIp in extraTgIps)
                {
                    IPAddress parsed;
                    if (IPAddress.TryParse(sIp, out parsed) && !directIps.Contains(parsed))
                        directIps.Add(parsed);
                }

                var directWave = new List<WsAttemptCandidate>();
                int directLimit = Math.Min(2, directIps.Count);
                for (int i = 0; i < directLimit; i++)
                {
                    IPAddress dip = directIps[i];
                    directWave.Add(new WsAttemptCandidate { Ip = dip, Sni = primaryHost, HttpHost = primaryHost, Strategy = DpiStrategy.Direct, UseTls = true });
                    directWave.Add(new WsAttemptCandidate { Ip = dip, Sni = primaryHost, HttpHost = primaryHost, Strategy = DpiStrategy.ZapretMultiSplit, UseTls = true });
                }
                if (directIps.Count > 0)
                    directWave.Add(new WsAttemptCandidate { Ip = directIps[0], Sni = "sprinthost.ru", HttpHost = primaryHost, Strategy = DpiStrategy.Direct, UseTls = true });

                if (directWave.Count > 0)
                {
                    Stream directWinner = await RaceCandidatesInBatchesAsync(directWave, 6, signedDc, diagReasons, ct).ConfigureAwait(false);
                    if (directWinner != null)
                        return directWinner;
                }
            }

            // 4. Race ALL CF proxy domains in parallel waves (TLS 443 + plain WS 80 + alternate CF edge IPs)
            var allCf = await GetCfProxyDomainsAsync(ct).ConfigureAwait(false);
            if (allCf.Count > 0)
            {
                var cfResolveTasks = new List<Task<WsAttemptCandidate>>();
                foreach (string cfDom in allCf)
                    cfResolveTasks.Add(ResolveCfCandidateAsync(cfDom, dc, isMedia, ct));
                WsAttemptCandidate[] resolved = await Task.WhenAll(cfResolveTasks).ConfigureAwait(false);

                var expandedWave = new List<WsAttemptCandidate>();
                foreach (WsAttemptCandidate c in resolved)
                {
                    if (c == null) continue;
                    expandedWave.Add(c); // WSS 443 Direct
                    expandedWave.Add(new WsAttemptCandidate { Ip = c.Ip, Sni = c.Sni, HttpHost = c.HttpHost, Strategy = DpiStrategy.ZapretMultiSplit, UseTls = true, CfDomainTag = c.CfDomainTag });
                    expandedWave.Add(new WsAttemptCandidate { Ip = c.Ip, Sni = c.Sni, HttpHost = c.HttpHost, Strategy = DpiStrategy.Direct, UseTls = false, CfDomainTag = c.CfDomainTag }); // WS:80
                }

                // Fallback alternate Cloudflare edge IP with CF domain Host/SNI
                IPAddress altEdge;
                if (IPAddress.TryParse(AltCloudflareAnycastIps[0], out altEdge))
                {
                    foreach (string cfDom in allCf)
                    {
                        string cfHost = BuildCfHost(dc, cfDom);
                        expandedWave.Add(new WsAttemptCandidate { Ip = altEdge, Sni = cfHost, HttpHost = cfHost, Strategy = DpiStrategy.Direct, UseTls = true, CfDomainTag = cfDom });
                        expandedWave.Add(new WsAttemptCandidate { Ip = altEdge, Sni = cfHost, HttpHost = cfHost, Strategy = DpiStrategy.Direct, UseTls = false, CfDomainTag = cfDom });
                    }
                }

                if (expandedWave.Count > 0)
                {
                    Stream cfWinner = await RaceCandidatesInBatchesAsync(expandedWave, 10, signedDc, diagReasons, ct).ConfigureAwait(false);
                    if (cfWinner != null)
                        return cfWinner;
                }
                else
                {
                    diagReasons.Add("CF DNS=0");
                }
            }

            _lastOpenDiag = diagReasons.Count > 0 ? ("Причины: " + string.Join("; ", diagReasons.GetRange(0, Math.Min(4, diagReasons.Count)))) : "";
            return null;
        }

        private static async Task<WsAttemptCandidate> ResolveCfCandidateAsync(string cfDom, int dc, bool isMedia, CancellationToken ct)
        {
            try
            {
                string cfHost = BuildCfHost(dc, cfDom);
                var ips = await DohResolver.ResolveWithSystemFallbackAsync(cfHost, ct).ConfigureAwait(false);
                if (ips.Count == 0)
                    ips = await DohResolver.ResolveWithSystemFallbackAsync(cfDom, ct).ConfigureAwait(false);
                if (ips.Count == 0)
                {
                    IPAddress altIp;
                    if (!IPAddress.TryParse(AltCloudflareAnycastIps[0], out altIp))
                        return null;
                    ips.Add(altIp);
                }

                return new WsAttemptCandidate
                {
                    Ip = ips[0],
                    Sni = cfHost,
                    HttpHost = cfHost,
                    Strategy = DpiStrategy.Direct,
                    UseTls = true,
                    CfDomainTag = cfDom
                };
            }
            catch
            {
                return null;
            }
        }

        private static async Task<Stream> RaceCandidatesInBatchesAsync(
            List<WsAttemptCandidate> candidates,
            int batchSize,
            int signedDc,
            List<string> diagReasons,
            CancellationToken ct)
        {
            var raceSw = Stopwatch.StartNew();
            for (int offset = 0; offset < candidates.Count; offset += batchSize)
            {
                if (ct.IsCancellationRequested) return null;

                int take = Math.Min(batchSize, candidates.Count - offset);
                using (var waveCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    var tasks = new List<Task<WsAttemptResult>>(take);
                    for (int i = 0; i < take; i++)
                    {
                        WsAttemptCandidate c = candidates[offset + i];
                        tasks.Add(TryOpenSingleWsAsync(c.Ip, c.Sni, c.HttpHost, c.Strategy, c.UseTls, signedDc, waveCts.Token, c));
                    }

                    Stream winner = null;
                    while (tasks.Count > 0)
                    {
                        Task<WsAttemptResult> finished = await Task.WhenAny(tasks).ConfigureAwait(false);
                        tasks.Remove(finished);
                        WsAttemptResult res = null;
                        try { res = await finished.ConfigureAwait(false); } catch { }

                        if (res != null && res.Stream != null)
                        {
                            winner = res.Stream;
                            waveCts.Cancel();
                            if (res.Candidate != null)
                            {
                                _lastWorkingRoutePerDc[signedDc] = res.Candidate;
                            }
                            LoggerService.Info(string.Format("{0} [{1} мс]", res.Label, raceSw.ElapsedMilliseconds));
                            foreach (var rem in tasks)
                            {
                                var unused = rem.ContinueWith(t =>
                                {
                                    if (!t.IsFaulted && !t.IsCanceled && t.Result != null && t.Result.Stream != null)
                                    {
                                        try { t.Result.Stream.Dispose(); } catch { }
                                    }
                                    else { var ignored = t.Exception; }
                                }, TaskContinuationOptions.ExecuteSynchronously);
                            }
                            break;
                        }
                        else if (res != null && !string.IsNullOrEmpty(res.ErrorReason) && diagReasons.Count < 8)
                        {
                            if (!diagReasons.Contains(res.ErrorReason))
                                diagReasons.Add(res.ErrorReason);
                        }
                    }

                    if (winner != null)
                        return winner;
                }
            }
            return null;
        }

        private static async Task<WsAttemptResult> TryOpenSingleWsAsync(
            IPAddress ip,
            string sni,
            string httpHost,
            DpiStrategy strategy,
            bool useTls,
            int signedDc,
            CancellationToken ct,
            WsAttemptCandidate candidateRef = null)
        {
            TcpClient tcp = new TcpClient(ip.AddressFamily) { NoDelay = true };
            SslStream ssl = null;
            string errReason = null;
            int port = useTls ? 443 : 80;
            try
            {
                using (var connDelayCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    Task connectTask = tcp.ConnectAsync(ip, port);
                    if (await Task.WhenAny(connectTask, Task.Delay(2000, connDelayCts.Token)).ConfigureAwait(false) != connectTask)
                    {
                        connDelayCts.Cancel();
                        ObserveFaulted(connectTask);
                        errReason = string.Format("{0}:{1}: TCP таймаут", sni, port);
                        try { tcp.Close(); } catch { }
                        return new WsAttemptResult { ErrorReason = errReason };
                    }
                    connDelayCts.Cancel();
                    await connectTask.ConfigureAwait(false);
                }

                Stream wsTransport = tcp.GetStream();

                if (useTls)
                {
                    Stream inner = wsTransport;
                    if (strategy != DpiStrategy.Direct)
                        inner = new FragmentingStream(tcp.Client, tcp.GetStream(), strategy, 3);

                    bool isSniFronted = !string.Equals(sni, httpHost, StringComparison.OrdinalIgnoreCase);
                    ssl = new SslStream(inner, false, (s, cert, chain, errs) =>
                        ValidateWsServerCertificate(cert, errs, httpHost, isSniFronted));
                    using (var tlsDelayCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                    {
                        Task auth12 = ssl.AuthenticateAsClientAsync(sni, null, SslProtocols.Tls12, false);
                        if (await Task.WhenAny(auth12, Task.Delay(2400, tlsDelayCts.Token)).ConfigureAwait(false) != auth12)
                        {
                            tlsDelayCts.Cancel();
                            ObserveFaulted(auth12);
                            throw new TimeoutException("TLS1.2 таймаут");
                        }
                        tlsDelayCts.Cancel();
                        await auth12.ConfigureAwait(false);
                    }
                    wsTransport = ssl;
                }

                string wsStatus = await PerformWsUpgradeAsync(wsTransport, httpHost, ct).ConfigureAwait(false);
                if (wsStatus == "OK")
                {
                    string scheme = useTls ? "wss" : "ws";
                    return new WsAttemptResult
                    {
                        Stream = new TcpOwnedStream(wsTransport, tcp),
                        Candidate = candidateRef ?? new WsAttemptCandidate { Ip = ip, Sni = sni, HttpHost = httpHost, Strategy = strategy, UseTls = useTls },
                        Label = string.Format("TG WS -> DC{0} подключен через {1}://{2}/apiws ({3}, {4})", signedDc, scheme, httpHost, ip, strategy)
                    };
                }
                errReason = string.Format("{0}:{1}: {2}", sni, port, wsStatus);
                try { if (ssl != null) ssl.Dispose(); } catch { }
                try { tcp.Close(); } catch { }
            }
            catch (Exception ex)
            {
                errReason = string.Format("{0}:{1}: {2}", sni, port, ex.InnerException != null ? ex.InnerException.Message : ex.Message);
                try { if (ssl != null) ssl.Dispose(); } catch { }
                try { tcp.Close(); } catch { }
            }
            return new WsAttemptResult { ErrorReason = errReason };
        }

        private static async Task<string> PerformWsUpgradeAsync(Stream stream, string host, CancellationToken ct)
        {
            byte[] keyBytes = new byte[16];
            FillRandomBytes(keyBytes);
            string wsKey = Convert.ToBase64String(keyBytes);

            string req = string.Format(
                "GET /apiws HTTP/1.1\r\n" +
                "Host: {0}\r\n" +
                "Upgrade: websocket\r\n" +
                "Connection: Upgrade\r\n" +
                "Sec-WebSocket-Key: {1}\r\n" +
                "Sec-WebSocket-Version: 13\r\n" +
                "Sec-WebSocket-Protocol: binary\r\n" +
                "Origin: https://web.telegram.org\r\n" +
                "User-Agent: Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36\r\n\r\n",
                host, wsKey);

            byte[] reqBytes = Encoding.ASCII.GetBytes(req);
            await stream.WriteAsync(reqBytes, 0, reqBytes.Length, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);

            // Read HTTP 101 headers byte-by-byte so any piggybacked WebSocket frames after \r\n\r\n stay intact in stream
            byte[] buf = new byte[4096];
            int total = 0;
            bool headerEndFound = false;
            using (var wsReadCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                wsReadCts.CancelAfter(2200);
                Task deadlineTask = Task.Delay(2200, wsReadCts.Token);
                while (total < buf.Length)
                {
                    Task<int> readTask = stream.ReadAsync(buf, total, 1, wsReadCts.Token);
                    if (await Task.WhenAny(readTask, deadlineTask).ConfigureAwait(false) != readTask)
                    {
                        ObserveFaulted(readTask);
                        return "WS таймаут";
                    }
                    int n = await readTask.ConfigureAwait(false);
                    if (n <= 0) return "WS EOF";
                    total += n;
                    if (total >= 4 &&
                        buf[total - 4] == (byte)'\r' &&
                        buf[total - 3] == (byte)'\n' &&
                        buf[total - 2] == (byte)'\r' &&
                        buf[total - 1] == (byte)'\n')
                    {
                        headerEndFound = true;
                        break;
                    }
                }
                wsReadCts.Cancel();
            }
            if (!headerEndFound)
                return "WS заголовок > 4KB";
            string resp = Encoding.ASCII.GetString(buf, 0, total);
            string validationErr = ValidateWsUpgradeResponse(resp, wsKey);
            if (validationErr == null)
                return "OK";
            return validationErr;
        }

        private static bool ValidateWsServerCertificate(
            System.Security.Cryptography.X509Certificates.X509Certificate cert,
            SslPolicyErrors errs,
            string expectedHost,
            bool allowSniFrontingMismatch)
        {
            if (!allowSniFrontingMismatch)
                return errs == SslPolicyErrors.None;

            // For SNI-fronted routes, the chain MUST be valid and the leaf certificate MUST ALWAYS match expectedHost
            // (even if errs == None because the server happened to match the decoy SNI).
            if ((errs & ~SslPolicyErrors.RemoteCertificateNameMismatch) != SslPolicyErrors.None || cert == null)
                return false;
            try
            {
                var cert2 = cert as System.Security.Cryptography.X509Certificates.X509Certificate2
                    ?? new System.Security.Cryptography.X509Certificates.X509Certificate2(cert);
                string host = (expectedHost ?? "").Trim().ToLowerInvariant();
                foreach (var ext in cert2.Extensions)
                {
                    if (ext.Oid != null && ext.Oid.Value == "2.5.29.17") // Subject Alternative Name
                    {
                        string formatted = ext.Format(true);
                        string[] lines = formatted.Split(new[] { '\r', '\n', ',' }, StringSplitOptions.RemoveEmptyEntries);
                        foreach (string raw in lines)
                        {
                            int eq = raw.IndexOf('=');
                            if (eq <= 0) continue;
                            string label = raw.Substring(0, eq).Trim();
                            if (label.IndexOf("DNS", StringComparison.OrdinalIgnoreCase) < 0) continue;
                            string pattern = raw.Substring(eq + 1).Trim().ToLowerInvariant();
                            if (CertHostMatches(pattern, host))
                                return true;
                        }
                    }
                }
                string cn = cert2.GetNameInfo(System.Security.Cryptography.X509Certificates.X509NameType.DnsName, false);
                return !string.IsNullOrEmpty(cn) && CertHostMatches(cn.Trim().ToLowerInvariant(), host);
            }
            catch
            {
                return false;
            }
        }

        private static bool CertHostMatches(string pattern, string host)
        {
            if (string.IsNullOrEmpty(pattern) || string.IsNullOrEmpty(host))
                return false;
            if (string.Equals(pattern, host, StringComparison.OrdinalIgnoreCase))
                return true;
            if (pattern.StartsWith("*.", StringComparison.Ordinal) && pattern.Length > 2)
            {
                string suffix = pattern.Substring(1); // ".example.com"
                if (host.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    string prefix = host.Substring(0, host.Length - suffix.Length);
                    return prefix.Length > 0 && prefix.IndexOf('.') < 0;
                }
            }
            return false;
        }

        private static bool HeaderContainsToken(string value, string token)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            string[] parts = value.Split(',');
            for (int i = 0; i < parts.Length; i++)
            {
                if (string.Equals(parts[i].Trim(), token, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static string ValidateWsUpgradeResponse(string resp, string wsKey)
        {
            string[] lines = resp.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length == 0)
                return "WS пустой ответ";
            string statusLine = lines[0];
            string[] statusParts = statusLine.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (!statusLine.StartsWith("HTTP/1.1 ", StringComparison.OrdinalIgnoreCase) ||
                statusParts.Length < 2 || statusParts[1] != "101")
                return statusLine;

            bool upgradeOk = false;
            bool connectionOk = false;
            string acceptVal = null;
            int acceptCount = 0;

            for (int i = 1; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon <= 0) continue;
                string name = lines[i].Substring(0, colon).Trim();
                string val = lines[i].Substring(colon + 1).Trim();

                if (string.Equals(name, "Upgrade", StringComparison.OrdinalIgnoreCase))
                {
                    if (HeaderContainsToken(val, "websocket"))
                        upgradeOk = true;
                }
                else if (string.Equals(name, "Connection", StringComparison.OrdinalIgnoreCase))
                {
                    if (HeaderContainsToken(val, "upgrade"))
                        connectionOk = true;
                }
                else if (string.Equals(name, "Sec-WebSocket-Accept", StringComparison.OrdinalIgnoreCase))
                {
                    acceptCount++;
                    acceptVal = val;
                }
                else if (string.Equals(name, "Sec-WebSocket-Protocol", StringComparison.OrdinalIgnoreCase))
                {
                    if (!string.Equals(val, "binary", StringComparison.OrdinalIgnoreCase))
                        return "WS неверный subprotocol";
                }
                else if (string.Equals(name, "Sec-WebSocket-Extensions", StringComparison.OrdinalIgnoreCase))
                {
                    if (!string.IsNullOrWhiteSpace(val))
                        return "WS неожиданные extensions";
                }
            }

            if (!upgradeOk || !connectionOk || acceptCount != 1 || string.IsNullOrEmpty(acceptVal))
                return "WS неполные заголовки Upgrade";

            string expectedAccept;
            using (var sha1 = SHA1.Create())
            {
                byte[] hash = sha1.ComputeHash(Encoding.ASCII.GetBytes(wsKey + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11"));
                expectedAccept = Convert.ToBase64String(hash);
            }
            if (!string.Equals(acceptVal, expectedAccept, StringComparison.Ordinal))
                return "WS неверный Sec-WebSocket-Accept";

            return null;
        }

        public static byte[] BuildWsBinaryFrame(byte[] payload, int offset, int count, byte[] maskKey)
        {
            int headerLen = 2 + (count <= 125 ? 0 : (count <= 65535 ? 2 : 8)) + 4;
            byte[] frame = new byte[headerLen + count];
            frame[0] = 0x82; // FIN + Binary
            int pos = 2;

            if (count <= 125)
            {
                frame[1] = (byte)(0x80 | count);
            }
            else if (count <= 65535)
            {
                frame[1] = (byte)(0x80 | 126);
                frame[2] = (byte)(count >> 8);
                frame[3] = (byte)(count & 0xFF);
                pos = 4;
            }
            else
            {
                frame[1] = (byte)(0x80 | 127);
                long len64 = count;
                for (int i = 0; i < 8; i++)
                    frame[2 + i] = (byte)((len64 >> (56 - i * 8)) & 0xFF);
                pos = 10;
            }

            Buffer.BlockCopy(maskKey, 0, frame, pos, 4);
            pos += 4;

            for (int i = 0; i < count; i++)
                frame[pos + i] = (byte)(payload[offset + i] ^ maskKey[i & 3]);

            return frame;
        }

        private static async Task SendWsBinaryFrameAsync(Stream ws, byte[] buf, int offset, int count, SemaphoreSlim writeLock, CancellationToken ct)
        {
            byte[] mask = new byte[4];
            FillRandomBytes(mask);
            byte[] frame = BuildWsBinaryFrame(buf, offset, count, mask);
            await writeLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await ws.WriteAsync(frame, 0, frame.Length, ct).ConfigureAwait(false);
                await ws.FlushAsync(ct).ConfigureAwait(false);
            }
            finally
            {
                writeLock.Release();
            }
        }

        private sealed class WsFrameState
        {
            public bool ExpectingContinuation;
            public bool CloseSent;
        }

        private static async Task SendWsControlFrameAsync(Stream ws, byte opcode, byte[] payload, SemaphoreSlim writeLock, CancellationToken ct)
        {
            int len = payload != null ? Math.Min(payload.Length, 125) : 0;
            byte[] maskOut = new byte[4];
            FillRandomBytes(maskOut);
            byte[] frame = BuildWsBinaryFrame(payload ?? new byte[0], 0, len, maskOut);
            frame[0] = (byte)(0x80 | (opcode & 0x0F));
            await writeLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await ws.WriteAsync(frame, 0, frame.Length, ct).ConfigureAwait(false);
                await ws.FlushAsync(ct).ConfigureAwait(false);
            }
            finally
            {
                writeLock.Release();
            }
        }

        private static async Task<byte[]> ReadWsFrameAsync(Stream ws, SemaphoreSlim writeLock, WsFrameState state, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                byte[] hdr = new byte[2];
                await TlsBypassEngine.ReadExactAsync(ws, hdr, 0, 2, ct).ConfigureAwait(false);
                bool fin = (hdr[0] & 0x80) != 0;
                int rsv = hdr[0] & 0x70;
                int opcode = hdr[0] & 0x0F;
                bool masked = (hdr[1] & 0x80) != 0;
                long len = hdr[1] & 0x7F;

                if (rsv != 0)
                    throw new IOException("WS protocol error: non-zero RSV bits");
                if (masked)
                    throw new IOException("WS protocol error: server frame must not be masked");

                bool isControl = (opcode & 0x08) != 0;
                bool isValidOpcode = opcode == 0x00 || opcode == 0x01 || opcode == 0x02 ||
                                     opcode == 0x08 || opcode == 0x09 || opcode == 0x0A;
                if (!isValidOpcode)
                    throw new IOException("WS protocol error: reserved opcode");
                if (isControl && (!fin || len > 125))
                    throw new IOException("WS protocol error: invalid control frame");

                if (len == 126)
                {
                    byte[] ext = new byte[2];
                    await TlsBypassEngine.ReadExactAsync(ws, ext, 0, 2, ct).ConfigureAwait(false);
                    len = (ext[0] << 8) | ext[1];
                    if (len < 126)
                        throw new IOException("WS protocol error: non-minimal 16-bit length");
                }
                else if (len == 127)
                {
                    byte[] ext = new byte[8];
                    await TlsBypassEngine.ReadExactAsync(ws, ext, 0, 8, ct).ConfigureAwait(false);
                    if ((ext[0] & 0x80) != 0)
                        throw new IOException("WS protocol error: invalid 64-bit length");
                    len = 0;
                    for (int i = 0; i < 8; i++)
                        len = (len << 8) | ext[i];
                    if (len < 65536)
                        throw new IOException("WS protocol error: non-minimal 64-bit length");
                }

                if (len < 0 || len > 16 * 1024 * 1024)
                    throw new IOException("WS frame too large");

                byte[] payload = new byte[len];
                if (len > 0)
                    await TlsBypassEngine.ReadExactAsync(ws, payload, 0, (int)len, ct).ConfigureAwait(false);

                if (opcode == 0x08)
                {
                    if (payload.Length == 1)
                        throw new IOException("WS protocol error: invalid Close payload length 1");
                    if (payload.Length >= 2)
                    {
                        int closeCode = (payload[0] << 8) | payload[1];
                        bool validCode = (closeCode >= 1000 && closeCode <= 1003) ||
                                         (closeCode >= 1007 && closeCode <= 1011) ||
                                         (closeCode >= 3000 && closeCode <= 4999);
                        if (!validCode)
                            throw new IOException("WS protocol error: invalid Close status code " + closeCode);
                        if (payload.Length > 2)
                        {
                            try { new UTF8Encoding(false, true).GetString(payload, 2, payload.Length - 2); }
                            catch (DecoderFallbackException) { throw new IOException("WS protocol error: invalid UTF-8 Close reason"); }
                        }
                    }
                    if (!state.CloseSent)
                    {
                        state.CloseSent = true;
                        byte[] closeReply = payload.Length >= 2 ? new byte[] { payload[0], payload[1] } : new byte[] { 0x03, 0xE8 };
                        try
                        {
                            using (var closeCts = new CancellationTokenSource(1000))
                                await SendWsControlFrameAsync(ws, 0x08, closeReply, writeLock, closeCts.Token).ConfigureAwait(false);
                        }
                        catch { }
                    }
                    return null;
                }
                if (opcode == 0x09)
                {
                    await SendWsControlFrameAsync(ws, 0x0A, payload, writeLock, ct).ConfigureAwait(false);
                    continue;
                }
                if (opcode == 0x0A)
                    continue;

                if (opcode == 0x01 && fin && payload.Length > 0)
                {
                    try { new UTF8Encoding(false, true).GetString(payload); }
                    catch (DecoderFallbackException) { throw new IOException("WS protocol error: invalid UTF-8 text frame"); }
                }

                if (opcode == 0x00)
                {
                    if (!state.ExpectingContinuation)
                        throw new IOException("WS protocol error: unexpected continuation frame");
                    if (fin)
                        state.ExpectingContinuation = false;
                }
                else
                {
                    if (state.ExpectingContinuation)
                        throw new IOException("WS protocol error: expected continuation frame");
                    state.ExpectingContinuation = !fin;
                }

                return payload;
            }
            return null;
        }

        private async Task<bool> TryBridgeViaUpstreamPoolAsync(
            NetworkStream clientStream,
            AesCtrCipher clientDec,
            AesCtrCipher clientEnc,
            AesCtrCipher wsOutEnc,
            AesCtrCipher wsOutDec,
            int signedDc,
            byte[] encryptedOutInit,
            AppConfig config,
            CancellationToken ct)
        {
            if (config == null || (!config.AutoFailover && !config.UseUpstreamProxy))
                return false;

            var pool = TlsFragmentProxy.GetFilteredProxyPool(config, config.ProxyPort);
            if (pool.Count == 0)
                return false;

            int dc = Math.Abs(signedDc);
            var dcMap = ParseDcMappings(config.TgDcMappings);
            string dcIp;
            if (!dcMap.TryGetValue(dc, out dcIp))
                dcIp = dc == 203 ? "91.105.192.100" : "149.154.167.220";

            foreach (UpstreamProxyEntry entry in pool)
            {
                if (ct.IsCancellationRequested) break;
                TcpClient upstreamTcp = null;
                try
                {
                    var sw = Stopwatch.StartNew();
                    upstreamTcp = await TlsFragmentProxy.ConnectViaUpstreamEntryAsync(entry, dcIp, 443, ct).ConfigureAwait(false);
                    NetworkStream remoteStream = upstreamTcp.GetStream();
                    await remoteStream.WriteAsync(encryptedOutInit, 0, 64, ct).ConfigureAwait(false);
                    await remoteStream.FlushAsync(ct).ConfigureAwait(false);
                    sw.Stop();

                    LoggerService.Info(string.Format("TG Failover -> DC{0} через внешний прокси {1} ({2} мс)", signedDc, entry.DisplayName, sw.ElapsedMilliseconds));

                    // Once the tunnel is established and pumping, never retry another proxy with mutated AES-CTR ciphers / closed clientStream
                    try
                    {
                        await RunLinkedPumpsAsync(
                            () =>
                            {
                                try { upstreamTcp.Close(); } catch { }
                                try { clientStream.Close(); } catch { }
                            },
                            pCt => PumpReencryptedTcpAsync(clientStream, clientDec, remoteStream, wsOutEnc, pCt),
                            pCt => PumpReencryptedTcpAsync(remoteStream, wsOutDec, clientStream, clientEnc, pCt),
                            ct).ConfigureAwait(false);
                    }
                    catch { }
                    return true;
                }
                catch
                {
                }
                finally
                {
                    if (upstreamTcp != null) { try { upstreamTcp.Close(); } catch { } }
                }
            }
            return false;
        }

        private static async Task PumpReencryptedTcpAsync(Stream src, AesCtrCipher srcDec, Stream dst, AesCtrCipher dstEnc, CancellationToken ct)
        {
            byte[] buf = new byte[16384];
            while (!ct.IsCancellationRequested)
            {
                int n = await src.ReadAsync(buf, 0, buf.Length, ct).ConfigureAwait(false);
                if (n <= 0) break;
                srcDec.Transform(buf, 0, n);
                dstEnc.Transform(buf, 0, n);
                await dst.WriteAsync(buf, 0, n, ct).ConfigureAwait(false);
            }
        }

        private static async Task PumpStreamToWsAsync(NetworkStream src, AesCtrCipher srcDec, Stream ws, AesCtrCipher wsEnc, SemaphoreSlim wsWriteLock, CancellationToken ct)
        {
            byte[] buf = new byte[16384];
            while (!ct.IsCancellationRequested)
            {
                int n = await src.ReadAsync(buf, 0, buf.Length, ct).ConfigureAwait(false);
                if (n <= 0) break;
                if (srcDec != null) srcDec.Transform(buf, 0, n);
                if (wsEnc != null) wsEnc.Transform(buf, 0, n);
                await SendWsBinaryFrameAsync(ws, buf, 0, n, wsWriteLock, ct).ConfigureAwait(false);
            }
        }

        private static async Task PumpWsToStreamAsync(Stream ws, AesCtrCipher wsDec, NetworkStream dst, AesCtrCipher dstEnc, SemaphoreSlim wsWriteLock, CancellationToken ct)
        {
            var wsState = new WsFrameState();
            while (!ct.IsCancellationRequested)
            {
                byte[] payload = await ReadWsFrameAsync(ws, wsWriteLock, wsState, ct).ConfigureAwait(false);
                if (payload == null) break;
                if (payload.Length == 0) continue;
                if (wsDec != null) wsDec.Transform(payload, 0, payload.Length);
                if (dstEnc != null) dstEnc.Transform(payload, 0, payload.Length);
                await dst.WriteAsync(payload, 0, payload.Length, ct).ConfigureAwait(false);
            }
        }

        public void Dispose()
        {
            Stop();
        }
    }
}
