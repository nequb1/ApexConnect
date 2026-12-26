using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ApexConnect.Services
{
    public class DpiProbeScore
    {
        public bool DiscordApiOk { get; set; }
        public bool DiscordGatewayOk { get; set; }
        public bool YouTubeOk { get; set; }
        public bool YtWebOk { get; set; }
        public bool YtApiOk { get; set; }
        public bool YtVideoOk { get; set; }
        public bool YtMediaOk { get; set; }
        public int DiscordLatencyMs { get; set; }
        public int YouTubeLatencyMs { get; set; }
        public DateTime CheckedAtUtc { get; set; }
        public string YouTubeDetail
        {
            get
            {
                return string.Format(
                    "web={0},api={1},video={2},img={3}",
                    YtWebOk ? "OK" : "FAIL",
                    YtApiOk ? "OK" : "FAIL",
                    YtVideoOk ? "OK" : "FAIL",
                    YtMediaOk ? "OK" : "FAIL");
            }
        }
        public int Score
        {
            get { return (DiscordApiOk ? 1 : 0) + (DiscordGatewayOk ? 1 : 0) + (YouTubeOk ? 1 : 0); }
        }
        public bool AllDiscordOk { get { return DiscordApiOk && DiscordGatewayOk; } }
        public bool AllOk { get { return DiscordApiOk && DiscordGatewayOk && YouTubeOk; } }
    }

    public class PresetAutoSearchResult
    {
        public bool FoundFull { get; set; }
        public bool AppliedSuccessfully { get; set; }
        public string SelectedPreset { get; set; }
        public string SelectedYoutubeWsMode { get; set; }
        public DpiProbeScore BestScore { get; set; }
    }

    public static class EmbeddedZapretEngine
    {
        public const string HybridPrefix = "HYBRID: ";
        private const string HybridSeparator = " || ";
        private const string ResourceName = "zapret_bundle.zip";
        private const string BundleVersion = "v2.0.0-apexconnect-8";

        // 'ws-4k' first: strict-TSPU-proven scale=1 + wssize_compensate + fake_default_tls + 4-point multidisorder (100% external GGC, 100+ Mbps).
        // 'ws-fast': native 16MB Windows TCP scale (no scale=1) for lenient ISPs.
        public static readonly string[] YoutubeWsModes = { "ws-4k", "ws-fast", "ws-fake", "ws-disorder", "ws-disorder2", "disabled" };
        public const string DefaultYoutubeWsMode = "ws-4k";
        private static volatile string _youtubeWsMode = DefaultYoutubeWsMode;
        private static volatile bool _isRestarting;

        public static bool IsRestarting
        {
            get { return _isRestarting; }
        }

        public static int YoutubeWsModeIndex(string mode)
        {
            string m = (mode ?? DefaultYoutubeWsMode).Trim().ToLowerInvariant();
            int idx = Array.IndexOf(YoutubeWsModes, m);
            return idx >= 0 ? idx : 0;
        }

        private static readonly string EngineRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ApexConnect",
            "engine");

        private static readonly string VersionMarker = Path.Combine(EngineRoot, ".bundle_version");
        internal static readonly object StartLock = new object();
        private static readonly object PresetCacheLock = new object();
        private static readonly object ProbeScoreLock = new object();
        private static Process _winwsProcess;
        private static int _ownedWinwsPid;
        private static DateTime _ownedWinwsStartTimeUtc;
        private static long _engineGeneration;
        private static volatile bool _shuttingDown;
        private static volatile string _activePresetName = "";
        private static volatile string _activeYoutubeWsMode = DefaultYoutubeWsMode;
        private static volatile DpiProbeScore _lastProbeScore;
        private static Dictionary<string, string> _presetArgsCache;
        private static string[] _loadedPresetNames;
        private static Dictionary<string, string> _expectedBundleHashes;

        public static void MarkShuttingDown()
        {
            lock (StartLock)
            {
                _shuttingDown = true;
            }
        }

        public static bool IsShuttingDown
        {
            get { return _shuttingDown; }
        }

        private static readonly string[] DefaultPresetNames =
        {
            "FAKE TLS AUTO (Рекомендуемый)",
            "FAKE TLS AUTO ALT4 (v2)",
            "FAKE TLS AUTO ALT3 (ts)",
            "FAKE TLS AUTO ALT2 (badseq)",
            "FAKE TLS AUTO ALT (fakedsplit + badseq)",
            "ALT4 (fake + multisplit + badseq 1000)",
            "ALT14 (v2)",
            "ALT12 (fake + multisplit + hostfakesplit)",
            "ALT13 (hostfakesplit mail.ru)",
            "ALT11 (fake + multisplit 664 + ts)",
            "ALT (fake + fakedsplit + ts)",
            "EXP (quic + multisplit + hostfakesplit)",
            "SIMPLE FAKE (ts + google)",
            "SIMPLE FAKE ALT (badseq 2)",
            "SIMPLE FAKE ALT2 (ts + stun2)",
            "Standard (general — multisplit 568)",
            "ALT2 (multisplit 652 + badseq)",
            "ALT3 (hostfakesplit ya.ru)",
            "ALT5 (syndata + multidisorder)",
            "ALT6 (multisplit 681)",
            "ALT7 (multisplit sniext+1 + syndata)",
            "ALT8 (fake + badseq 2)",
            "ALT9 (hostfakesplit ozon.ru)",
            "ALT10 (fake + ts)"
        };

        public static string[] BuiltInPresets
        {
            get
            {
                EnsurePresetsLoaded(false);
                return _loadedPresetNames ?? DefaultPresetNames;
            }
        }

        public static string ActivePresetName
        {
            get { return _activePresetName; }
        }

        private static volatile bool _enableGameFilterUdp = true;

        public static bool EnableGameFilterUdp
        {
            get { return _enableGameFilterUdp; }
        }

        public static void SetGameFilterUdp(bool enabled)
        {
            _enableGameFilterUdp = enabled;
        }

        public static string YoutubeWsMode
        {
            get { return _youtubeWsMode; }
        }

        public static void SetYoutubeWsMode(string mode)
        {
            if (string.IsNullOrWhiteSpace(mode))
            {
                _youtubeWsMode = DefaultYoutubeWsMode;
                return;
            }
            string m = mode.Trim().ToLowerInvariant();
            if (Array.IndexOf(YoutubeWsModes, m) >= 0)
                _youtubeWsMode = m;
            else
                _youtubeWsMode = DefaultYoutubeWsMode;
        }

        public static DpiProbeScore LastProbeScore
        {
            get { return _lastProbeScore; }
        }

        public static bool TryParseHybridPreset(string presetName, out string discordPreset, out string youtubePreset)
        {
            discordPreset = null;
            youtubePreset = null;
            if (string.IsNullOrWhiteSpace(presetName) ||
                !presetName.StartsWith(HybridPrefix, StringComparison.OrdinalIgnoreCase))
                return false;
            string body = presetName.Substring(HybridPrefix.Length);
            int sep = body.IndexOf(HybridSeparator, StringComparison.Ordinal);
            if (sep <= 0)
                return false;
            discordPreset = body.Substring(0, sep).Trim();
            youtubePreset = body.Substring(sep + HybridSeparator.Length).Trim();
            return !string.IsNullOrEmpty(discordPreset) && !string.IsNullOrEmpty(youtubePreset);
        }

        public static string FormatHybridPresetName(string discordPreset, string youtubePreset)
        {
            return HybridPrefix + (discordPreset ?? "").Trim() + HybridSeparator + (youtubePreset ?? "").Trim();
        }

        private static bool IsIntegrityCheckedEntry(string entryFullName)
        {
            string norm = (entryFullName ?? "").Replace('/', '\\');
            if (norm.Equals("presets.tsv", StringComparison.OrdinalIgnoreCase))
                return true;
            if (norm.StartsWith("bin\\", StringComparison.OrdinalIgnoreCase))
                return true;
            if (norm.StartsWith("lua\\", StringComparison.OrdinalIgnoreCase) &&
                !norm.Equals(@"lua\wssize-retry.lua", StringComparison.OrdinalIgnoreCase))
                return true;
            return false;
        }

        private static Dictionary<string, string> GetExpectedBundleHashes()
        {
            if (_expectedBundleHashes != null)
                return _expectedBundleHashes;

            var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            using (Stream resStream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName))
            {
                if (resStream == null)
                    throw new InvalidOperationException("Встроенный движок DPI не найден в ресурсах приложения.");

                using (var ms = new MemoryStream())
                {
                    resStream.CopyTo(ms);
                    ms.Position = 0;
                    using (var archive = new ZipArchive(ms, ZipArchiveMode.Read, false))
                    using (var sha = SHA256.Create())
                    {
                        foreach (ZipArchiveEntry entry in archive.Entries)
                        {
                            if (string.IsNullOrEmpty(entry.Name)) continue;
                            string rel = entry.FullName.Replace('/', '\\');
                            if (!IsIntegrityCheckedEntry(rel)) continue;
                            using (Stream es = entry.Open())
                            {
                                byte[] digest = sha.ComputeHash(es);
                                hashes[rel] = BitConverter.ToString(digest).Replace("-", "").ToLowerInvariant();
                            }
                        }
                    }
                }
            }
            _expectedBundleHashes = hashes;
            return hashes;
        }

        private static bool VerifyExtractedBundleIntegrity(string rootDir)
        {
            try
            {
                var expected = GetExpectedBundleHashes();
                using (var sha = SHA256.Create())
                {
                    foreach (var kv in expected)
                    {
                        string filePath = Path.Combine(rootDir, kv.Key);
                        if (!File.Exists(filePath))
                            return false;
                        using (var fs = File.OpenRead(filePath))
                        {
                            string actual = BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
                            if (!string.Equals(actual, kv.Value, StringComparison.OrdinalIgnoreCase))
                            {
                                LoggerService.Warn("Обнаружено несовпадение контрольной суммы файла движка: " + kv.Key);
                                return false;
                            }
                        }
                    }
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static string EnsureExtracted()
        {
            lock (StartLock)
            {
                // Recover from an interrupted swap if EngineRoot is missing but .prev backup exists
                string backupDir = EngineRoot + ".prev";
                if (!Directory.Exists(EngineRoot) && Directory.Exists(backupDir))
                {
                    try { Directory.Move(backupDir, EngineRoot); } catch { }
                }

                string winwsExe = Path.Combine(EngineRoot, "bin", "winws2.exe");
                string luaCompFile = Path.Combine(EngineRoot, "lua", "wssize-compensate.lua");
                string luaBlobsFile = Path.Combine(EngineRoot, "lua", "blobs.lua");
                string presetsPath = Path.Combine(EngineRoot, "presets.tsv");
                bool versionMatch = File.Exists(VersionMarker) &&
                                    string.Equals(File.ReadAllText(VersionMarker).Trim(), BundleVersion, StringComparison.Ordinal);
                bool needsExtract = !File.Exists(winwsExe) ||
                                    !File.Exists(luaCompFile) ||
                                    !File.Exists(luaBlobsFile) ||
                                    !File.Exists(presetsPath) ||
                                    !versionMatch ||
                                    !VerifyExtractedBundleIntegrity(EngineRoot);

                if (!needsExtract)
                {
                    EnsurePresetsLoaded(true);
                    EnsureGameExclusionsInLists(EngineRoot);
                    return EngineRoot;
                }

                // Preserve user custom domain lists across bundle upgrades; abort if reading an existing list fails
                var preservedUserFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                string[] userListNames = { "list-general-user.txt", "list-exclude-user.txt", "ipset-exclude-user.txt" };
                foreach (string uName in userListNames)
                {
                    string uPath = Path.Combine(EngineRoot, "lists", uName);
                    if (File.Exists(uPath))
                    {
                        preservedUserFiles[uName] = File.ReadAllText(uPath, Encoding.UTF8);
                    }
                }

                Stream resStream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName);
                if (resStream == null)
                    throw new InvalidOperationException("Встроенный движок DPI не найден в ресурсах приложения.");

                string parentDir = Path.GetDirectoryName(EngineRoot);
                if (!string.IsNullOrEmpty(parentDir) && !Directory.Exists(parentDir))
                    Directory.CreateDirectory(parentDir);

                string stageDir = EngineRoot + ".stage." + Guid.NewGuid().ToString("N");
                string tempZip = Path.Combine(parentDir ?? Path.GetTempPath(), "apexconnect_zapret_" + Guid.NewGuid().ToString("N") + ".zip");
                bool swapped = false;
                try
                {
                    Directory.CreateDirectory(stageDir);
                    using (resStream)
                    using (var fs = new FileStream(tempZip, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        resStream.CopyTo(fs);
                    }

                    using (ZipArchive archive = ZipFile.OpenRead(tempZip))
                    {
                        string fullStage = Path.GetFullPath(stageDir);
                        foreach (ZipArchiveEntry entry in archive.Entries)
                        {
                            if (string.IsNullOrEmpty(entry.Name))
                                continue;
                            string destPath = Path.GetFullPath(Path.Combine(stageDir, entry.FullName.Replace('/', '\\')));
                            if (!UpdateService.IsPathInsideDirectory(Path.GetDirectoryName(destPath), fullStage))
                                throw new InvalidOperationException("Обнаружен недопустимый путь в архиве движка: " + entry.FullName);
                            string destDir = Path.GetDirectoryName(destPath);
                            if (!string.IsNullOrEmpty(destDir) && !Directory.Exists(destDir))
                                Directory.CreateDirectory(destDir);
                            entry.ExtractToFile(destPath, true);
                        }
                    }

                    foreach (string uName in userListNames)
                    {
                        string uPath = Path.Combine(stageDir, "lists", uName);
                        string saved;
                        if (preservedUserFiles.TryGetValue(uName, out saved) && !string.IsNullOrWhiteSpace(saved))
                        {
                            File.WriteAllText(uPath, saved, new UTF8Encoding(false));
                        }
                        else if (!File.Exists(uPath))
                        {
                            File.WriteAllText(uPath, "", new UTF8Encoding(false));
                        }
                    }

                    if (!VerifyExtractedBundleIntegrity(stageDir))
                        throw new InvalidOperationException("Проверка целостности распакованного DPI-движка не пройдена.");

                    EnsureGameExclusionsInLists(stageDir);
                    File.WriteAllText(Path.Combine(stageDir, ".bundle_version"), BundleVersion, Encoding.UTF8);

                    StopProcessOnly();
                    Thread.Sleep(200);

                    if (Directory.Exists(backupDir))
                    {
                        try { Directory.Delete(backupDir, true); } catch { }
                    }

                    bool movedOld = false;
                    if (Directory.Exists(EngineRoot))
                    {
                        Directory.Move(EngineRoot, backupDir);
                        movedOld = true;
                    }
                    try
                    {
                        Directory.Move(stageDir, EngineRoot);
                        swapped = true;
                    }
                    catch
                    {
                        if (movedOld && !Directory.Exists(EngineRoot) && Directory.Exists(backupDir))
                        {
                            try { Directory.Move(backupDir, EngineRoot); } catch { }
                        }
                        throw;
                    }

                    if (Directory.Exists(backupDir))
                    {
                        try { Directory.Delete(backupDir, true); } catch { }
                    }

                    EnsurePresetsLoaded(true);
                    LoggerService.Info("Встроенный DPI-движок v2 (winws2 + GooglevideoWS) проверен и распакован (" + BuiltInPresets.Length + " стратегий): " + EngineRoot);
                }
                finally
                {
                    try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
                    if (!swapped && Directory.Exists(stageDir))
                    {
                        try { Directory.Delete(stageDir, true); } catch { }
                    }
                }

                return EngineRoot;
            }
        }

        private static void AppendMissingExactLines(string filePath, string[] required)
        {
            if (!File.Exists(filePath)) return;
            var existingLines = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in File.ReadAllLines(filePath, Encoding.UTF8))
            {
                string trimmed = (raw ?? "").Trim();
                if (!string.IsNullOrEmpty(trimmed) && !trimmed.StartsWith("#"))
                    existingLines.Add(trimmed);
            }
            var missing = new List<string>();
            foreach (string d in required)
            {
                if (!existingLines.Contains(d))
                    missing.Add(d);
            }
            if (missing.Count > 0)
                File.AppendAllText(filePath, Environment.NewLine + string.Join(Environment.NewLine, missing) + Environment.NewLine, new UTF8Encoding(false));
        }

        private static void EnsureGameExclusionsInLists(string engineRoot)
        {
            try
            {
                string exclPath = Path.Combine(engineRoot, "lists", "list-exclude.txt");
                string[] required = { "ea.com", "respawn.com", "split.io", "vivox.com", "easyanticheat.net", "anticheat.ac", "cloudflare-dns.com", "one.one.one.one", "dns.google" };
                AppendMissingExactLines(exclPath, required);

                string googleList = Path.Combine(engineRoot, "lists", "list-google.txt");
                string[] gReq =
                {
                    "googlevideo.com",
                    "redirector.googlevideo.com",
                    "youtubei.googleapis.com",
                    "youtube.googleapis.com",
                    "jnn-pa.googleapis.com",
                    "signaler-pa.googleapis.com",
                    "play.googleapis.com",
                    "ggpht.com",
                    "googleusercontent.com",
                    "gstatic.com",
                    "gvt1.com",
                    "gvt2.com",
                    "yt.be",
                    "nhacmp3youtube.com"
                };
                AppendMissingExactLines(googleList, gReq);

                // Exclude RFC 2544 / Fake-IP TUN range (198.18.0.0/15) in ipset-exclude.txt as defense-in-depth alongside --wf-raw-filter
                string ipsetExcl = Path.Combine(engineRoot, "lists", "ipset-exclude.txt");
                AppendMissingExactLines(ipsetExcl, new[] { "198.18.0.0/15" });
            }
            catch { }
        }

        private static void EnsurePresetsLoaded(bool forceReload)
        {
            lock (PresetCacheLock)
            {
                if (_presetArgsCache != null && !forceReload)
                    return;

                var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var names = new List<string>();
                string presetsPath = Path.Combine(EngineRoot, "presets.tsv");
                if (File.Exists(presetsPath))
                {
                    try
                    {
                        string[] lines = File.ReadAllLines(presetsPath, Encoding.UTF8);
                        foreach (string line in lines)
                        {
                            if (string.IsNullOrWhiteSpace(line)) continue;
                            int tab = line.IndexOf('\t');
                            if (tab <= 0) continue;
                            string name = line.Substring(0, tab).Trim();
                            string args = line.Substring(tab + 1).Trim();
                            if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(args) && !dict.ContainsKey(name))
                            {
                                dict[name] = args;
                                names.Add(name);
                            }
                        }
                    }
                    catch { }
                }

                _presetArgsCache = dict;
                _loadedPresetNames = names.Count > 0 ? names.ToArray() : DefaultPresetNames;
            }
        }

        public static bool IsApexRunning()
        {
            return NetworkFixerService.IsProcessRunning("r5apex") ||
                   NetworkFixerService.IsProcessRunning("r5apex_dx12");
        }

        private static bool IsOurWinwsProcess(Process p)
        {
            if (p == null) return false;
            try
            {
                if (p.HasExited) return false;
                if (_ownedWinwsPid > 0 && p.Id == _ownedWinwsPid)
                {
                    try
                    {
                        if (Math.Abs((p.StartTime.ToUniversalTime() - _ownedWinwsStartTimeUtc).TotalSeconds) < 5)
                            return true;
                    }
                    catch { return true; }
                }
                string fileName = p.MainModule != null ? p.MainModule.FileName : null;
                if (string.IsNullOrEmpty(fileName)) return false;
                string expectedDir = Path.GetFullPath(Path.Combine(EngineRoot, "bin"));
                return UpdateService.IsPathInsideDirectory(Path.GetDirectoryName(fileName), expectedDir);
            }
            catch
            {
                return false;
            }
        }

        public static bool IsRunning()
        {
            var proc = _winwsProcess;
            if (proc != null)
            {
                try
                {
                    if (!proc.HasExited)
                        return true;
                }
                catch { }
            }
            foreach (string name in new[] { "winws2", "winws" })
            {
                Process[] procs = null;
                try
                {
                    procs = Process.GetProcessesByName(name);
                    foreach (Process p in procs)
                    {
                        if (IsOurWinwsProcess(p))
                            return true;
                    }
                }
                catch { }
                finally
                {
                    if (procs != null)
                        foreach (Process p in procs) { try { p.Dispose(); } catch { } }
                }
            }
            return false;
        }

        private static string ResolveTemplatePlaceholders(string template, string bin, string lists, string wsModeOverride = null)
        {
            if (string.IsNullOrEmpty(template))
                return template;
            string root = Path.GetDirectoryName((bin ?? "").TrimEnd('\\', '/')) ?? EngineRoot;
            string lua = Path.Combine(root, "lua") + "\\";
            string ytOpts = "";
            string ytProfile = "";
            string mode = wsModeOverride ?? _youtubeWsMode ?? DefaultYoutubeWsMode;

            // All active WS modes omit wssize_first_retry (Windows winws2 v1.0.7 rawsend() forces Outbound=1, causing dropped ClientHello / 0:00 stalls)
            // and pair --wf-tcp-in=443 with matched wssize_compensate:scale=N + wssize:wsize=1:scale=N.
            if (string.Equals(mode, "ws-disorder", StringComparison.OrdinalIgnoreCase))
            {
                ytOpts = string.Format("--wf-tcp-in=443 --wf-tcp-empty=1 --ctrack-timeouts=60:600:60:60 --ipcache-hostname=1 --ipcache-lifetime=21600 --lua-init=@\"{0}wssize-compensate.lua\"", lua);
                ytProfile = "--name=GooglevideoWS --import=i --filter-tcp=443 --hostlist-domains=googlevideo.com --payload=all --in-range=-s1 --lua-desync=wssize_compensate:scale=4 --in-range=x --lua-desync=wssize:wsize=1:scale=4 --payload=tls_client_hello --lua-desync=multidisorder:pos=1,midsld-1:ip_id=zero --new";
            }
            else if (string.Equals(mode, "ws-fake", StringComparison.OrdinalIgnoreCase))
            {
                ytOpts = string.Format("--wf-tcp-in=443 --wf-tcp-empty=1 --ctrack-timeouts=60:600:60:60 --ipcache-hostname=1 --ipcache-lifetime=21600 --lua-init=@\"{0}wssize-compensate.lua\" --blob=gz:0x00000000", lua);
                ytProfile = "--name=GooglevideoWS --import=i --filter-tcp=443 --hostlist-domains=googlevideo.com --payload=all --in-range=-s1 --lua-desync=wssize_compensate:scale=4 --in-range=x --lua-desync=wssize:wsize=1:scale=4 --payload=tls_client_hello --lua-desync=fake:blob=gz:tcp_seq=-10000:tcp_ack=-66000:tcp_ts_up:ip_id=zero:repeats=5 --lua-desync=fake:blob=fake_default_tls:tls_mod=rnd,dupsid,sni=www.google.com:tcp_seq=-10000:tcp_ack=-66000:tcp_ts_up:ip_id=zero:repeats=5 --lua-desync=multidisorder:pos=1,midsld:ip_id=zero --new";
            }
            else if (string.Equals(mode, "ws-4k", StringComparison.OrdinalIgnoreCase))
            {
                // scale=5 advertises 1*32=32B during handshake (<< 1 MSS) while unlocking up to 2 MiB TCP window after cutoff for 4K60 on high-RTT CDNs.
                ytOpts = string.Format("--wf-tcp-in=443 --wf-tcp-empty=1 --ctrack-timeouts=60:600:60:60 --ipcache-hostname=1 --ipcache-lifetime=21600 --lua-init=@\"{0}wssize-compensate.lua\"", lua);
                ytProfile = "--name=GooglevideoWS --import=i --filter-tcp=443 --hostlist-domains=googlevideo.com --payload=all --in-range=-s1 --lua-desync=wssize_compensate:scale=5 --in-range=x --lua-desync=wssize:wsize=1:scale=5 --payload=tls_client_hello --lua-desync=fake:blob=fake_default_tls:tls_mod=rnd,dupsid,sni=www.google.com:tcp_seq=-10000:tcp_ack=-66000:tcp_ts_up:ip_id=zero:repeats=6 --lua-desync=multidisorder:pos=1,sld+2,midsld+2,endhost-3:ip_id=zero --new";
            }
            else if (string.Equals(mode, "ws-fast", StringComparison.OrdinalIgnoreCase))
            {
                ytOpts = "--wf-tcp-in=443 --wf-tcp-empty=1 --ipcache-hostname=1 --ipcache-lifetime=21600";
                ytProfile = "--name=GooglevideoWS --import=i --filter-tcp=443 --hostlist-domains=googlevideo.com --payload=all --in-range=x --lua-desync=wssize:wsize=1 --payload=tls_client_hello --lua-desync=fake:blob=fake_default_tls:tls_mod=rnd,dupsid,sni=www.google.com:tcp_seq=-10000:tcp_ack=-66000:tcp_ts_up:ip_id=zero:repeats=6 --lua-desync=multidisorder:pos=1,sld+2,midsld+2,endhost-3:ip_id=zero --new";
            }
            else if (string.Equals(mode, "ws-disorder2", StringComparison.OrdinalIgnoreCase))
            {
                // Strictest TSPU fallback: scale=1 (2B handshake window, 128 KiB compensated ceiling)
                ytOpts = string.Format("--wf-tcp-in=443 --wf-tcp-empty=1 --ctrack-timeouts=60:600:60:60 --ipcache-hostname=1 --ipcache-lifetime=21600 --lua-init=@\"{0}wssize-compensate.lua\"", lua);
                ytProfile = "--name=GooglevideoWS --import=i --filter-tcp=443 --hostlist-domains=googlevideo.com --payload=all --in-range=-s1 --lua-desync=wssize_compensate:scale=1 --in-range=x --lua-desync=wssize:wsize=1:scale=1 --payload=tls_client_hello --lua-desync=multidisorder:pos=1,sld+2,midsld+2,endhost-3:ip_id=zero --new";
            }

            // Ensure Youtube profile inherits ipset-exclude (--import=i) if it does not already import i or h
            // And when GameFilter UDP is enabled, expand UDP port placeholder 12 -> 1024-65535 and drop dummy ipset-all.txt
            // while keeping --import=i (private/LAN/Fake-IP exclusions) and --out-range=-n2/-n4 (first packets only)
            string[] resolvedBlocks = template.Split(new[] { " --new " }, StringSplitOptions.None);
            if (_enableGameFilterUdp && resolvedBlocks.Length > 0)
            {
                resolvedBlocks[0] = Regex.Replace(
                    resolvedBlocks[0],
                    @"(--wf-udp-out=[^\s]*),12(?=\s|$)",
                    "$1,1024-65535",
                    RegexOptions.IgnoreCase);
            }
            for (int i = 0; i < resolvedBlocks.Length; i++)
            {
                if (HasProfileName(resolvedBlocks[i], "Youtube") &&
                    resolvedBlocks[i].IndexOf("--import=i", StringComparison.OrdinalIgnoreCase) < 0 &&
                    resolvedBlocks[i].IndexOf("--import=h", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    resolvedBlocks[i] = Regex.Replace(resolvedBlocks[i], @"--name=""Youtube""", "--name=\"Youtube\" --import=i", RegexOptions.IgnoreCase);
                }
                if (_enableGameFilterUdp && HasProfileName(resolvedBlocks[i], "GameFilter UDP"))
                {
                    resolvedBlocks[i] = Regex.Replace(resolvedBlocks[i], @"--filter-udp=12(?=\s|$)", "--filter-udp=1024-65535", RegexOptions.IgnoreCase);
                    resolvedBlocks[i] = Regex.Replace(resolvedBlocks[i], @"--ipset=""\{LISTS\}ipset-all\.txt""\s*", "", RegexOptions.IgnoreCase);
                    resolvedBlocks[i] = Regex.Replace(resolvedBlocks[i], @"\s{2,}", " ").Trim();
                }
            }
            template = string.Join(" --new ", resolvedBlocks);

            // Exclude RFC 2544 / Fake-IP TUN range (198.18.0.0/15, used by Clash/sing-box/Mihomo TUN adapters) from WinDivert interception
            // so winws2 never injects fake/disorder/wssize into local user-space TUN TCP stacks while still bypassing physical NIC traffic.
            const string tunExcludeFilter =
                "--wf-raw-filter=\"(ipv6 or ((ip.SrcAddr < 198.18.0.0 or ip.SrcAddr > 198.19.255.255) and (ip.DstAddr < 198.18.0.0 or ip.DstAddr > 198.19.255.255)))\" ";

            return tunExcludeFilter + template
                .Replace("{YT_WS_OPTS}", ytOpts)
                .Replace("{YT_WS_PROFILE}", ytProfile)
                .Replace("{LUA}", lua)
                .Replace("{BIN}", bin)
                .Replace("{LISTS}", lists);
        }

        public static string BuildPresetArguments(string presetName, string bin, string lists, string wsModeOverride = null)
        {
            EnsurePresetsLoaded(false);

            if (!string.IsNullOrWhiteSpace(presetName) &&
                presetName.StartsWith(HybridPrefix, StringComparison.OrdinalIgnoreCase))
            {
                string body = presetName.Substring(HybridPrefix.Length);
                int sep = body.IndexOf(HybridSeparator, StringComparison.Ordinal);
                if (sep > 0)
                {
                    string discordPreset = body.Substring(0, sep).Trim();
                    string youtubePreset = body.Substring(sep + HybridSeparator.Length).Trim();
                    string hybrid = BuildHybridArguments(discordPreset, youtubePreset, bin, lists, wsModeOverride);
                    if (!string.IsNullOrEmpty(hybrid))
                        return hybrid;
                }
            }

            string template = GetPresetTemplate(presetName);
            if (!string.IsNullOrEmpty(template))
                return ResolveTemplatePlaceholders(template, bin, lists, wsModeOverride);

            string fallback =
                "--wf-tcp-out=80,443,2053,2083,2087,2096,8443,12 --wf-udp-out=443,19294-19344,50000-50100,12 {YT_WS_OPTS} " +
                "--blob=zero4:0x00000000 --lua-init=@\"{LUA}blobs.lua\" --lua-init=@\"{LUA}zapret-lib.lua\" --lua-init=@\"{LUA}zapret-antidpi.lua\" " +
                "--template=i --ipset-exclude=\"{LISTS}ipset-exclude.txt\" --ipset-exclude=\"{LISTS}ipset-exclude-user.txt\" --new " +
                "--template=h --hostlist-exclude=\"{LISTS}list-exclude.txt\" --hostlist-exclude=\"{LISTS}list-exclude-user.txt\" --import=i --new " +
                "{YT_WS_PROFILE} --name=\"Youtube\" --filter-tcp=443 --hostlist=\"{LISTS}list-google.txt\" --payload=tls_client_hello " +
                "--lua-desync=fake:blob=zero4:tcp_seq=-10000:tcp_ack=-66000:ip_id=zero:repeats=11 " +
                "--lua-desync=fake:blob=fake_default_tls:tls_mod=rnd,dupsid,sni=www.google.com:tcp_seq=-10000:tcp_ack=-66000:ip_id=zero:repeats=11 " +
                "--lua-desync=multidisorder:pos=1,midsld:ip_id=zero --new " +
                "--name=\"Domain TLS\" --filter-tcp=80,443 --hostlist=\"{LISTS}list-general.txt\" --hostlist=\"{LISTS}list-general-user.txt\" --import=h " +
                "--payload=tls_client_hello --lua-desync=fake:blob=tls_google:tcp_seq=-10000:tcp_ack=-66000:repeats=6 --lua-desync=multisplit:pos=1";
            return ResolveTemplatePlaceholders(fallback, bin, lists, wsModeOverride);
        }

        private static string GetPresetTemplate(string presetName)
        {
            lock (PresetCacheLock)
            {
                string template = null;
                if (_presetArgsCache != null && !string.IsNullOrEmpty(presetName))
                {
                    _presetArgsCache.TryGetValue(presetName, out template);
                    if (template == null)
                    {
                        foreach (var kv in _presetArgsCache)
                        {
                            if (kv.Key.IndexOf(presetName, StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                template = kv.Value;
                                break;
                            }
                        }
                    }
                }

                if (template == null && _presetArgsCache != null && _loadedPresetNames != null && _loadedPresetNames.Length > 0)
                    _presetArgsCache.TryGetValue(_loadedPresetNames[0], out template);

                return template;
            }
        }

        private static bool HasProfileName(string block, string profileName)
        {
            if (string.IsNullOrEmpty(block)) return false;
            return block.IndexOf("--name=\"" + profileName + "\"", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   block.IndexOf("--name=" + profileName + " ", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static string ReplaceBlobReferencesInBlock(string block, string oldName, string newName)
        {
            if (string.IsNullOrEmpty(block)) return block;
            block = Regex.Replace(block, @"(?<=blob=)" + Regex.Escape(oldName) + @"(?=[:\s]|$)", newName);
            block = Regex.Replace(block, @"(?<=pattern=)" + Regex.Escape(oldName) + @"(?=[:\s]|$)", newName);
            block = Regex.Replace(block, @"(?<=seqovl_pattern=)" + Regex.Escape(oldName) + @"(?=[:\s]|$)", newName);
            return block;
        }

        private static string BuildHybridArguments(string discordPreset, string youtubePreset, string bin, string lists, string wsModeOverride = null)
        {
            string discordTemplate = GetPresetTemplate(discordPreset);
            string youtubeTemplate = GetPresetTemplate(youtubePreset);
            if (string.IsNullOrEmpty(discordTemplate) || string.IsNullOrEmpty(youtubeTemplate))
                return null;

            string[] ytBlocks = youtubeTemplate.Split(new[] { " --new " }, StringSplitOptions.RemoveEmptyEntries);
            var importedYtBlocks = new List<string>();
            string ytGooglevideoBlock = null;
            string ytYoutubeBlock = null;
            string ytMergedDomainTlsBlock = null;

            foreach (string rawBlock in ytBlocks)
            {
                string block = rawBlock.Trim();
                if (HasProfileName(block, "Googlevideo"))
                    ytGooglevideoBlock = block;
                else if (HasProfileName(block, "Youtube"))
                    ytYoutubeBlock = block;
                else if (HasProfileName(block, "Domain TLS") && block.IndexOf("list-google.txt", StringComparison.OrdinalIgnoreCase) >= 0)
                    ytMergedDomainTlsBlock = block;
            }

            if (!string.IsNullOrEmpty(ytGooglevideoBlock))
                importedYtBlocks.Add(ytGooglevideoBlock);

            if (!string.IsNullOrEmpty(ytYoutubeBlock))
            {
                importedYtBlocks.Add(ytYoutubeBlock);
            }
            else if (!string.IsNullOrEmpty(ytMergedDomainTlsBlock))
            {
                // ALT5 merges Google + General into Domain TLS: extract a clean TCP 443 Youtube profile
                string extracted = Regex.Replace(ytMergedDomainTlsBlock, @"--name=""Domain TLS""", "--name=\"Youtube\"", RegexOptions.IgnoreCase);
                extracted = Regex.Replace(extracted, @"--filter-tcp=\S+", "--filter-tcp=443", RegexOptions.IgnoreCase);
                extracted = Regex.Replace(extracted, @"--hostlist=""\{LISTS\}list-general(-user)?\.txt""\s*", "", RegexOptions.IgnoreCase);
                extracted = Regex.Replace(extracted, @"\s{2,}", " ").Trim();
                importedYtBlocks.Add(extracted);
            }

            if (importedYtBlocks.Count == 0)
                return null;

            var discordBlocks = new List<string>();
            foreach (string rawBlock in discordTemplate.Split(new[] { " --new " }, StringSplitOptions.RemoveEmptyEntries))
            {
                string block = rawBlock.Trim();
                // Drop Discord-base Youtube and Googlevideo profiles (replaced by YouTube donor)
                if (HasProfileName(block, "Youtube") || HasProfileName(block, "Googlevideo"))
                    continue;
                // If Discord-base is ALT5 (merged Domain TLS), strip list-google.txt so imported Youtube profile owns it
                if (HasProfileName(block, "Domain TLS") && block.IndexOf("list-google.txt", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    block = Regex.Replace(block, @"--hostlist=""\{LISTS\}list-google\.txt""\s*", "", RegexOptions.IgnoreCase);
                    block = Regex.Replace(block, @"\s{2,}", " ").Trim();
                }
                discordBlocks.Add(block);
            }
            if (discordBlocks.Count == 0)
                return null;

            // Hoist global --blob=... (aliasing conflicting values like zero4=0x0F vs 0x00000000) and --lua-init=... from ytBlocks[0]
            string ytHead = ytBlocks[0];
            foreach (string token in ytHead.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (token.StartsWith("--blob=", StringComparison.OrdinalIgnoreCase))
                {
                    int colon = token.IndexOf(':', 7);
                    if (colon <= 7) continue;
                    string blobName = token.Substring(7, colon - 7);
                    string blobKey = "--blob=" + blobName + ":";
                    int existingIdx = discordBlocks[0].IndexOf(blobKey, StringComparison.OrdinalIgnoreCase);
                    if (existingIdx < 0)
                    {
                        int luaIdx = discordBlocks[0].IndexOf("--lua-init=", StringComparison.OrdinalIgnoreCase);
                        discordBlocks[0] = luaIdx > 0
                            ? discordBlocks[0].Insert(luaIdx, token + " ")
                            : (discordBlocks[0] + " " + token);
                    }
                    else
                    {
                        int endIdx = discordBlocks[0].IndexOf(' ', existingIdx);
                        string existingToken = endIdx > existingIdx
                            ? discordBlocks[0].Substring(existingIdx, endIdx - existingIdx)
                            : discordBlocks[0].Substring(existingIdx);
                        if (!string.Equals(existingToken, token, StringComparison.OrdinalIgnoreCase))
                        {
                            string aliasName = "yt_" + blobName;
                            string aliasToken = "--blob=" + aliasName + token.Substring(colon);
                            if (discordBlocks[0].IndexOf("--blob=" + aliasName + ":", StringComparison.OrdinalIgnoreCase) < 0)
                            {
                                int luaIdx = discordBlocks[0].IndexOf("--lua-init=", StringComparison.OrdinalIgnoreCase);
                                discordBlocks[0] = luaIdx > 0
                                    ? discordBlocks[0].Insert(luaIdx, aliasToken + " ")
                                    : (discordBlocks[0] + " " + aliasToken);
                            }
                            for (int b = 0; b < importedYtBlocks.Count; b++)
                                importedYtBlocks[b] = ReplaceBlobReferencesInBlock(importedYtBlocks[b], blobName, aliasName);
                        }
                    }
                }
                else if (token.StartsWith("--lua-init=", StringComparison.OrdinalIgnoreCase))
                {
                    if (discordBlocks[0].IndexOf(token, StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        int tplIdx = discordBlocks[0].IndexOf("--template=", StringComparison.OrdinalIgnoreCase);
                        discordBlocks[0] = tplIdx > 0
                            ? discordBlocks[0].Insert(tplIdx, token + " ")
                            : (discordBlocks[0] + " " + token);
                    }
                }
            }

            // Insert imported [Googlevideo, Youtube] blocks immediately before Domain TLS (keeping WS & Domain Quic intact)
            int insertAt = discordBlocks.Count;
            for (int i = 0; i < discordBlocks.Count; i++)
            {
                if (HasProfileName(discordBlocks[i], "Domain TLS"))
                {
                    insertAt = i;
                    break;
                }
            }
            for (int j = 0; j < importedYtBlocks.Count; j++)
                discordBlocks.Insert(insertAt + j, importedYtBlocks[j]);

            return ResolveTemplatePlaceholders(string.Join(" --new ", discordBlocks), bin, lists, wsModeOverride);
        }

        public static void Start(string presetName)
        {
            lock (StartLock)
            {
                _isRestarting = true;
                try
                {
                    StartCore(presetName);
                }
                finally
                {
                    _isRestarting = false;
                }
            }
        }

        private static void StartCore(string presetName)
        {
            if (_shuttingDown)
                throw new OperationCanceledException("Приложение завершается — запуск DPI-движка отменён.");

            string root = EnsureExtracted();
            if (!VerifyExtractedBundleIntegrity(root))
                throw new InvalidOperationException("Нарушена целостность файлов DPI-движка — запуск отменён.");

            Interlocked.Increment(ref _engineGeneration);
            // Kill previous owned winws2.exe without unloading the WinDivert kernel driver on every switch (prevents WFP DPC_WATCHDOG_VIOLATION freezes)
            StopProcessOnly();
            _activePresetName = null;
            _activeYoutubeWsMode = null;
            // cygwin1.dll shared memory needs ~300ms to tear down, otherwise winws2 dies with 0xC0000142
            Thread.Sleep(300);

            if (_shuttingDown)
                throw new OperationCanceledException("Приложение завершается — запуск DPI-движка отменён.");

            string resolvedName = string.IsNullOrWhiteSpace(presetName) ? BuiltInPresets[0] : presetName;
            string effectiveWsMode = _youtubeWsMode ?? DefaultYoutubeWsMode;
            string bin = Path.Combine(root, "bin") + "\\";
            string lists = Path.Combine(root, "lists") + "\\";
            string winwsExe = Path.Combine(bin, "winws2.exe");
            if (!File.Exists(winwsExe))
                winwsExe = Path.Combine(bin, "winws.exe");

            string args = BuildPresetArguments(resolvedName, bin, lists, effectiveWsMode);

            bool isAdmin = NetworkFixerService.IsAdministrator();
            var psi = new ProcessStartInfo
            {
                FileName = winwsExe,
                Arguments = args,
                WorkingDirectory = Path.Combine(root, "bin"),
                UseShellExecute = !isAdmin,
                CreateNoWindow = isAdmin,
                WindowStyle = ProcessWindowStyle.Hidden
            };

            if (!isAdmin)
                psi.Verb = "runas";

            const int maxAttempts = 3;
            for (int attempt = 1; attempt <= maxAttempts; attempt++)
            {
                if (_shuttingDown)
                    throw new OperationCanceledException("Приложение завершается — запуск DPI-движка отменён.");

                _winwsProcess = Process.Start(psi);
                if (_winwsProcess == null)
                    throw new InvalidOperationException("Не удалось запустить процесс winws2.exe.");
                try
                {
                    _ownedWinwsPid = _winwsProcess.Id;
                    _ownedWinwsStartTimeUtc = _winwsProcess.StartTime.ToUniversalTime();
                }
                catch { }
                _winwsProcess.WaitForExit(250);
                if (!_winwsProcess.HasExited)
                    break;

                int exitCode = _winwsProcess.ExitCode;
                try { _winwsProcess.Dispose(); } catch { }
                _winwsProcess = null;
                _ownedWinwsPid = 0;
                // 0xC0000142 (-1073741502) = cygwin DLL init failure after a too-fast restart: retry after a pause
                bool transient = exitCode == -1073741502;
                if (attempt < maxAttempts && transient)
                {
                    LoggerService.Info(string.Format("winws2 не успел перезапуститься (код {0}), повтор {1}/{2}...", exitCode, attempt + 1, maxAttempts));
                    StopProcessOnly();
                    Thread.Sleep(400);
                    continue;
                }
                LoggerService.Warn(string.Format("winws2.exe завершился сразу после запуска (код {0}) для стратегии: {1}", exitCode, resolvedName));
                throw new InvalidOperationException("DPI-движок завершился сразу после запуска (код " + exitCode + ").");
            }

            _activePresetName = resolvedName;
            _activeYoutubeWsMode = effectiveWsMode;
            LoggerService.Success("Встроенный DPI-движок (YouTube + Discord + голос UDP) запущен: " + resolvedName);
        }

        private static void StopProcessOnly()
        {
            try
            {
                if (_winwsProcess != null)
                {
                    try
                    {
                        if (!_winwsProcess.HasExited)
                        {
                            _winwsProcess.Kill();
                            _winwsProcess.WaitForExit(1500);
                        }
                    }
                    finally
                    {
                        try { _winwsProcess.Dispose(); } catch { }
                        _winwsProcess = null;
                        _ownedWinwsPid = 0;
                    }
                }
            }
            catch { _winwsProcess = null; _ownedWinwsPid = 0; }

            // Stop any lingering winws2/winws process specifically owned by our EngineRoot\bin directory
            foreach (string name in new[] { "winws2", "winws" })
            {
                Process[] procs = null;
                try
                {
                    procs = Process.GetProcessesByName(name);
                    foreach (Process p in procs)
                    {
                        try
                        {
                            if (IsOurWinwsProcess(p) && !p.HasExited)
                            {
                                p.Kill();
                                p.WaitForExit(1500);
                            }
                        }
                        catch { }
                    }
                }
                catch { }
                finally
                {
                    if (procs != null)
                        foreach (Process p in procs) { try { p.Dispose(); } catch { } }
                }
            }
        }

        public static void Stop(bool stopExternalWinDivertConflicts = false)
        {
            lock (StartLock)
            {
                Interlocked.Increment(ref _engineGeneration);
                lock (ProbeScoreLock) { _lastProbeScore = null; }
                _activePresetName = null;
                _activeYoutubeWsMode = null;
                StopProcessOnly();
                if (stopExternalWinDivertConflicts && NetworkFixerService.IsAdministrator())
                {
                    NetworkFixerService.StopAllWinDivertConflicts();
                }
            }
        }

        private static readonly HttpClient DirectProbeHttp = CreateDirectProbeClient();

        private static HttpClient CreateDirectProbeClient()
        {
            var handler = new HttpClientHandler
            {
                UseProxy = false,
                AllowAutoRedirect = false
            };
            var client = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromMilliseconds(5000)
            };
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) Discord/1.0");
            return client;
        }

        public static async Task<DpiProbeScore> ProbeDiscordAndYouTubeDirectAsync(CancellationToken ct)
        {
            long probeGen = Interlocked.Read(ref _engineGeneration);
            var score = new DpiProbeScore { CheckedAtUtc = DateTime.UtcNow };
            Task<int> tDiscordApi = ProbeSingleUrlTimedAsync(DirectProbeHttp, "https://discord.com/api/v10/gateway", ct);
            Task<int> tDiscordGw = ProbeSingleUrlTimedAsync(DirectProbeHttp, "https://gateway.discord.gg/", ct);
            Task<int> tYtWeb = ProbeSingleUrlTimedAsync(DirectProbeHttp, "https://www.youtube.com/generate_204", ct);
            Task<int> tYtApi = ProbeSingleUrlTimedAsync(DirectProbeHttp, "https://youtubei.googleapis.com/generate_204", ct);
            Task<int> tYtVideo = ProbeSingleUrlTimedAsync(DirectProbeHttp, "https://redirector.googlevideo.com/generate_204", ct);
            Task<bool> tYtMedia = ProbeBodyDownloadAsync(DirectProbeHttp, "https://i.ytimg.com/vi/dQw4w9WgXcQ/hqdefault.jpg", 10000, ct);

            await Task.WhenAll(tDiscordApi, tDiscordGw, tYtWeb, tYtApi, tYtVideo, tYtMedia).ConfigureAwait(false);
            score.DiscordApiOk = tDiscordApi.Result >= 0;
            score.DiscordGatewayOk = tDiscordGw.Result >= 0;
            score.YtWebOk = tYtWeb.Result >= 0;
            score.YtApiOk = tYtApi.Result >= 0;
            score.YtVideoOk = tYtVideo.Result >= 0;
            score.YtMediaOk = tYtMedia.Result;
            score.YouTubeOk = score.YtWebOk && score.YtApiOk && score.YtVideoOk && score.YtMediaOk;

            if (score.DiscordApiOk && score.DiscordGatewayOk)
                score.DiscordLatencyMs = Math.Max(1, (tDiscordApi.Result + tDiscordGw.Result) / 2);
            else if (score.DiscordApiOk)
                score.DiscordLatencyMs = Math.Max(1, tDiscordApi.Result);
            else if (score.DiscordGatewayOk)
                score.DiscordLatencyMs = Math.Max(1, tDiscordGw.Result);

            if (score.YtWebOk)
                score.YouTubeLatencyMs = Math.Max(1, tYtWeb.Result);
            else if (score.YtApiOk)
                score.YouTubeLatencyMs = Math.Max(1, tYtApi.Result);

            lock (ProbeScoreLock)
            {
                if (Interlocked.Read(ref _engineGeneration) == probeGen && IsRunning())
                    _lastProbeScore = score;
            }
            return score;
        }

        private static readonly HttpClient VideoProbeHttp = CreateVideoProbeClient();

        private static HttpClient CreateVideoProbeClient()
        {
            var handler = new HttpClientHandler
            {
                UseProxy = false,
                AllowAutoRedirect = true,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            };
            var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 8 * 1024 * 1024 };
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "com.google.ios.youtube/20.10.4 (iPhone16,2; U; CPU iOS 18_3_2 like Mac OS X;)");
            return client;
        }

        private static readonly string[] ThroughputProbeVideoIds =
        {
            "aqz-KE-bpKQ", // 10m 4K60 (popular, typically local GGC)
            "M7lc1UVf-VE", // 22m YouTube Developers Live (often redirects to external GGC)
            "LXb3EKWsInQ", // 5m 4K60 (popular, local GGC)
            "eRsGyueVLvQ", // 15m Sintel Open Movie (mid-popularity)
            "YE7VzlLtp-4", // 10m Blender Open Movie (different cluster)
            "R6MlUcmOul8"  // 12m Tears of Steel (less popular / external GGC)
        };
        private static int _throughputVideoCursor;

        private static readonly string[] ExternalGgcProbeHosts =
        {
            "rr2---sn-ixh7yn7e.googlevideo.com",
            "rr2---sn-4g5edndk.googlevideo.com",
            "rr2---sn-4g5ednsd.googlevideo.com"
        };

        /// <summary>
        /// Probes 3 external/foreign googlevideo.com GGC nodes with 2 fresh Connection: close attempts each
        /// (1st populates ipcache, 2nd validates wssize on SYN). Returns count of reachable nodes (0..3).
        /// </summary>
        public static async Task<int> ProbeExternalGgcNodesAsync(CancellationToken ct)
        {
            Task<bool>[] tasks = new Task<bool>[ExternalGgcProbeHosts.Length];
            for (int i = 0; i < ExternalGgcProbeHosts.Length; i++)
            {
                string url = "https://" + ExternalGgcProbeHosts[i] + "/generate_204";
                tasks[i] = ProbeExternalGgcSingleAsync(url, ct);
            }

            try
            {
                bool[] results = await Task.WhenAll(tasks).ConfigureAwait(false);
                int ok = 0;
                for (int i = 0; i < results.Length; i++)
                {
                    if (results[i]) ok++;
                }
                return ok;
            }
            catch
            {
                return 0;
            }
        }

        private static async Task<bool> ProbeExternalGgcSingleAsync(string url, CancellationToken ct)
        {
            using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                timeoutCts.CancelAfter(6000);
                CancellationToken tct = timeoutCts.Token;
                // Attempt 0 warms up ipcache; Attempt 1 strictly verifies GooglevideoWS on SYN (valid HTTP 2xx-4xx confirms TLS+HTTP passed TSPU)
                for (int attempt = 0; attempt < 2 && !tct.IsCancellationRequested; attempt++)
                {
                    try
                    {
                        using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                        {
                            req.Headers.ConnectionClose = true;
                            using (var resp = await DirectProbeHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, tct).ConfigureAwait(false))
                            {
                                int code = (int)resp.StatusCode;
                                if (attempt == 1)
                                    return code >= 200 && code < 500;
                            }
                        }
                    }
                    catch
                    {
                        if (attempt == 1)
                            return false;
                    }
                    if (attempt == 0)
                    {
                        try { await Task.Delay(120, tct).ConfigureAwait(false); } catch { return false; }
                    }
                }
                return false;
            }
        }

        /// <summary>
        /// Measures a short direct media download in KiB/s across a rotating pool of videos
        /// (different lengths and popularity, covering both local and external GGC clusters).
        /// Returns &gt;0 KiB/s on success, -1 on media download stall/timeout, or -2 when YouTube player API itself did not return a media URL (HTTP 403/429/etc.).
        /// </summary>
        public static async Task<int> MeasureGooglevideoThroughputAsync(CancellationToken ct)
        {
            int startIdx = (Interlocked.Increment(ref _throughputVideoCursor) & 0x7FFFFFFF) % ThroughputProbeVideoIds.Length;
            bool anyMediaUrlResolved = false;
            using (var budgetCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                budgetCts.CancelAfter(18000);
                CancellationToken bct = budgetCts.Token;

                for (int offset = 0; offset < 3 && !bct.IsCancellationRequested; offset++)
                {
                    string videoId = ThroughputProbeVideoIds[(startIdx + offset) % ThroughputProbeVideoIds.Length];
                    try
                    {
                        string body = "{\"context\":{\"client\":{\"clientName\":\"IOS\",\"clientVersion\":\"20.10.4\",\"deviceMake\":\"Apple\",\"deviceModel\":\"iPhone16,2\",\"osName\":\"iPhone\",\"osVersion\":\"18.3.2.22D82\",\"hl\":\"en\",\"gl\":\"US\"}},\"videoId\":\"" + videoId + "\",\"contentCheckOk\":true,\"racyCheckOk\":true}";
                        string json;
                        using (var req = new HttpRequestMessage(HttpMethod.Post, "https://www.youtube.com/youtubei/v1/player?prettyPrint=false"))
                        {
                            req.Content = new StringContent(body, Encoding.UTF8, "application/json");
                            using (var resp = await VideoProbeHttp.SendAsync(req, bct).ConfigureAwait(false))
                            {
                                if (!resp.IsSuccessStatusCode)
                                    continue;
                                json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                            }
                        }

                        Match m = Regex.Match(json ?? "", "\"url\"\\s*:\\s*\"(https://[^\"]+googlevideo\\.com/videoplayback[^\"]+)\"");
                        if (!m.Success)
                            continue;
                        anyMediaUrlResolved = true;
                        string rawUrl = m.Groups[1].Value.Replace("\\u0026", "&");
                        string targetUrl = rawUrl + "&range=0-3145727";

                        for (int attempt = 0; attempt < 2 && !bct.IsCancellationRequested; attempt++)
                        {
                            try
                            {
                                var sw = Stopwatch.StartNew();
                                using (var req = new HttpRequestMessage(HttpMethod.Get, targetUrl))
                                {
                                    req.Headers.ConnectionClose = true;
                                    using (var resp = await VideoProbeHttp.SendAsync(req, HttpCompletionOption.ResponseContentRead, bct).ConfigureAwait(false))
                                    {
                                        if ((int)resp.StatusCode >= 200 && (int)resp.StatusCode < 300)
                                        {
                                            byte[] data = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                                            sw.Stop();
                                            if (data != null && data.Length >= 500000)
                                            {
                                                double sec = Math.Max(0.001, sw.Elapsed.TotalSeconds);
                                                return (int)Math.Max(1, data.Length / 1024.0 / sec);
                                            }
                                        }
                                    }
                                }
                            }
                            catch
                            {
                                if (bct.IsCancellationRequested)
                                    return -1;
                            }
                            if (attempt == 0)
                            {
                                try { await Task.Delay(150, bct).ConfigureAwait(false); } catch { return -1; }
                            }
                        }
                    }
                    catch
                    {
                        if (bct.IsCancellationRequested)
                            return anyMediaUrlResolved ? -1 : -2;
                    }
                }
            }
            return anyMediaUrlResolved ? -1 : -2;
        }

        private static async Task<bool> ProbeBodyDownloadAsync(HttpClient http, string url, int minBytes, CancellationToken ct)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                    {
                        req.Headers.ConnectionClose = true;
                        using (var resp = await http.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false))
                        {
                            int code = (int)resp.StatusCode;
                            if (code >= 200 && code < 300)
                            {
                                byte[] data = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                                if (data != null && data.Length >= minBytes)
                                    return true;
                            }
                        }
                    }
                }
                catch
                {
                    if (ct.IsCancellationRequested)
                        return false;
                }
                if (attempt == 0)
                {
                    try { await Task.Delay(150, ct).ConfigureAwait(false); } catch { return false; }
                }
            }
            return false;
        }

        private static bool IsExpectedProbeResponse(string url, int code)
        {
            if (url.EndsWith("/generate_204", StringComparison.Ordinal)) return code == 204;
            if (url == "https://gateway.discord.gg/")
                return (code >= 200 && code < 300) || code == 400 || code == 404 || code == 405 || code == 426;
            return code >= 200 && code < 300;
        }

        private static async Task<int> ProbeSingleUrlTimedAsync(HttpClient http, string url, CancellationToken ct)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var sw = Stopwatch.StartNew();
                try
                {
                    using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                    {
                        // Force a fresh connection per probe so preset-switching never gets false positives from pooled keep-alive sockets
                        req.Headers.ConnectionClose = true;
                        using (var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                        {
                            sw.Stop();
                            int code = (int)resp.StatusCode;
                            if (IsExpectedProbeResponse(url, code))
                                return (int)sw.ElapsedMilliseconds;
                        }
                    }
                }
                catch
                {
                    if (ct.IsCancellationRequested)
                        return -1;
                }
                if (attempt == 0)
                {
                    try { await Task.Delay(150, ct).ConfigureAwait(false); } catch { return -1; }
                }
            }
            return -1;
        }

        public static async Task<PresetAutoSearchResult> AutoFindWorkingPresetAsync(
            string currentPreset,
            Action<string> onAttemptPreset,
            CancellationToken ct,
            bool stopIfApexRunning = false)
        {
            string initialWsMode = _youtubeWsMode ?? DefaultYoutubeWsMode;
            var result = new PresetAutoSearchResult
            {
                FoundFull = false,
                SelectedPreset = currentPreset,
                SelectedYoutubeWsMode = initialWsMode,
                BestScore = new DpiProbeScore()
            };

            string[] allPresets = BuiltInPresets;
            string[] preferredOrder =
            {
                "ALT14 (v2)",
                "FAKE TLS AUTO ALT (fakedsplit + badseq)",
                "ALT5 (syndata + multidisorder)",
                "ALT4 (fake + multisplit + badseq 1000)",
                "ALT11 (fake + multisplit 664 + ts)",
                "ALT12 (fake + multisplit + hostfakesplit)",
                "ALT13 (hostfakesplit mail.ru)",
                "EXP (quic + multisplit + hostfakesplit)",
                "ALT (fake + fakedsplit + ts)",
                "SIMPLE FAKE (ts + google)",
                "FAKE TLS AUTO ALT4 (v2)",
                "FAKE TLS AUTO (Рекомендуемый)"
            };
            var ordered = new List<string>();
            if (!string.IsNullOrWhiteSpace(currentPreset) &&
                (currentPreset.StartsWith(HybridPrefix, StringComparison.OrdinalIgnoreCase) || Array.IndexOf(allPresets, currentPreset) >= 0))
                ordered.Add(currentPreset);
            foreach (string p in preferredOrder)
            {
                if (Array.IndexOf(allPresets, p) >= 0 && !ordered.Contains(p))
                    ordered.Add(p);
            }
            foreach (string p in allPresets)
            {
                if (!ordered.Contains(p))
                    ordered.Add(p);
            }

            string bestPreset = ordered[0];
            string bestWsMode = initialWsMode;
            DpiProbeScore bestScore = new DpiProbeScore();
            string firstDiscordOkPreset = null;
            string firstYouTubeOkPreset = null;
            var testedHybrids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < ordered.Count; i++)
            {
                if (ct.IsCancellationRequested || (stopIfApexRunning && IsApexRunning()))
                    break;

                string preset = ordered[i];
                SetYoutubeWsMode(initialWsMode);
                if (onAttemptPreset != null)
                    onAttemptPreset(string.Format("Проверка ({0}/{1}): {2}", i + 1, ordered.Count, preset));

                try
                {
                    Start(preset);
                }
                catch (Exception ex)
                {
                    LoggerService.Warn("Пропуск стратегии '" + preset + "': " + ex.Message);
                    continue;
                }

                try { await Task.Delay(1200, ct).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
                DpiProbeScore sc = await ProbeDiscordAndYouTubeDirectAsync(ct).ConfigureAwait(false);

                LoggerService.Info(string.Format(
                    "Тест стратегии [{0} | {1}]: Discord API={2}, Discord GW={3}, YouTube={4} ({5}/3)",
                    preset,
                    _youtubeWsMode,
                    sc.DiscordApiOk ? "OK" : "FAIL",
                    sc.DiscordGatewayOk ? "OK" : "FAIL",
                    sc.YouTubeOk ? "OK" : "FAIL (" + sc.YouTubeDetail + ")",
                    sc.Score));

                if (sc.Score > bestScore.Score)
                {
                    bestScore = sc;
                    bestPreset = preset;
                    bestWsMode = _youtubeWsMode;
                }

                if (sc.AllOk)
                {
                    result.FoundFull = true;
                    result.AppliedSuccessfully = true;
                    result.SelectedPreset = preset;
                    result.SelectedYoutubeWsMode = _youtubeWsMode;
                    result.BestScore = sc;
                    return result;
                }

                // If current preset (i == 0) already unlocks Discord, immediately cycle alternative YouTube WS modes (ws-fake / ws-disorder2 / disabled)
                if (i == 0 && sc.AllDiscordOk && !sc.YouTubeOk)
                {
                    DpiProbeScore wsBest = await TryAlternativeYoutubeWsModesAsync(preset, initialWsMode, onAttemptPreset, ct, stopIfApexRunning).ConfigureAwait(false);
                    if (wsBest != null && wsBest.AllOk)
                    {
                        result.FoundFull = true;
                        result.AppliedSuccessfully = true;
                        result.SelectedPreset = preset;
                        result.SelectedYoutubeWsMode = _youtubeWsMode;
                        result.BestScore = wsBest;
                        return result;
                    }
                    SetYoutubeWsMode(initialWsMode);
                }

                if (firstDiscordOkPreset == null && sc.AllDiscordOk && !preset.StartsWith(HybridPrefix, StringComparison.OrdinalIgnoreCase))
                    firstDiscordOkPreset = preset;
                if (firstYouTubeOkPreset == null && sc.YouTubeOk && !preset.StartsWith(HybridPrefix, StringComparison.OrdinalIgnoreCase))
                    firstYouTubeOkPreset = preset;

                // As soon as we find both a working Discord preset and a working YouTube preset, test their hybrid immediately
                if (firstDiscordOkPreset != null && firstYouTubeOkPreset != null &&
                    !string.Equals(firstDiscordOkPreset, firstYouTubeOkPreset, StringComparison.OrdinalIgnoreCase))
                {
                    string hybridName = HybridPrefix + firstDiscordOkPreset + HybridSeparator + firstYouTubeOkPreset;
                    if (testedHybrids.Add(hybridName))
                    {
                        SetYoutubeWsMode(initialWsMode);
                        if (onAttemptPreset != null)
                            onAttemptPreset("Проверка гибрида Discord + YouTube...");
                        try
                        {
                            Start(hybridName);
                            try { await Task.Delay(1200, ct).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
                            DpiProbeScore hScore = await ProbeDiscordAndYouTubeDirectAsync(ct).ConfigureAwait(false);
                            LoggerService.Info(string.Format(
                                "Тест гибрида [{0} | {1}]: Discord API={2}, Discord GW={3}, YouTube={4} ({5}/3)",
                                hybridName,
                                _youtubeWsMode,
                                hScore.DiscordApiOk ? "OK" : "FAIL",
                                hScore.DiscordGatewayOk ? "OK" : "FAIL",
                                hScore.YouTubeOk ? "OK" : "FAIL (" + hScore.YouTubeDetail + ")",
                                hScore.Score));

                            if (hScore.Score > bestScore.Score)
                            {
                                bestScore = hScore;
                                bestPreset = hybridName;
                                bestWsMode = _youtubeWsMode;
                            }
                            if (hScore.AllOk)
                            {
                                result.FoundFull = true;
                                result.AppliedSuccessfully = true;
                                result.SelectedPreset = hybridName;
                                result.SelectedYoutubeWsMode = _youtubeWsMode;
                                result.BestScore = hScore;
                                return result;
                            }
                            if (hScore.AllDiscordOk && !hScore.YouTubeOk)
                            {
                                DpiProbeScore hWs = await TryAlternativeYoutubeWsModesAsync(hybridName, initialWsMode, onAttemptPreset, ct, stopIfApexRunning).ConfigureAwait(false);
                                if (hWs != null && hWs.AllOk)
                                {
                                    result.FoundFull = true;
                                    result.AppliedSuccessfully = true;
                                    result.SelectedPreset = hybridName;
                                    result.SelectedYoutubeWsMode = _youtubeWsMode;
                                    result.BestScore = hWs;
                                    return result;
                                }
                                SetYoutubeWsMode(initialWsMode);
                            }
                        }
                        catch (Exception hex)
                        {
                            LoggerService.Warn("Гибридная стратегия не запустилась: " + hex.Message);
                        }
                    }
                }
            }

            // Final pass: if Discord worked on bestPreset but YouTube didn't, cycle all YouTube WS modes on bestPreset
            if (!ct.IsCancellationRequested && !_shuttingDown && !(stopIfApexRunning && IsApexRunning()) && bestScore.AllDiscordOk && !bestScore.YouTubeOk)
            {
                DpiProbeScore finalWs = await TryAlternativeYoutubeWsModesAsync(bestPreset, initialWsMode, onAttemptPreset, ct, stopIfApexRunning).ConfigureAwait(false);
                if (finalWs != null && finalWs.AllOk)
                {
                    result.FoundFull = true;
                    result.AppliedSuccessfully = true;
                    result.SelectedPreset = bestPreset;
                    result.SelectedYoutubeWsMode = _youtubeWsMode;
                    result.BestScore = finalWs;
                    return result;
                }
            }

            // Never restart DPI during shutdown, cancellation, or while Apex is running
            string restoreTarget = (!ct.IsCancellationRequested && bestScore.Score > 0) ? bestPreset : currentPreset;
            string restoreWs = (!ct.IsCancellationRequested && bestScore.Score > 0) ? bestWsMode : initialWsMode;
            SetYoutubeWsMode(restoreWs);
            bool applied = false;
            if (!_shuttingDown && !ct.IsCancellationRequested && !(stopIfApexRunning && IsApexRunning()))
            {
                bool needRestart = !string.IsNullOrWhiteSpace(restoreTarget) &&
                    (!IsRunning() ||
                     !string.Equals(_activePresetName, restoreTarget, StringComparison.OrdinalIgnoreCase) ||
                     !string.Equals(_activeYoutubeWsMode, restoreWs, StringComparison.OrdinalIgnoreCase));
                if (needRestart)
                {
                    try
                    {
                        Start(restoreTarget);
                        applied = IsRunning();
                    }
                    catch (Exception rex)
                    {
                        LoggerService.Warn("Не удалось применить стратегию '" + restoreTarget + "': " + rex.Message);
                        applied = false;
                    }
                }
                else
                {
                    applied = IsRunning();
                }
            }

            result.FoundFull = bestScore.AllOk;
            result.AppliedSuccessfully = applied;
            result.SelectedPreset = restoreTarget;
            result.SelectedYoutubeWsMode = restoreWs;
            result.BestScore = bestScore;
            return result;
        }

        private static async Task<DpiProbeScore> TryAlternativeYoutubeWsModesAsync(
            string preset,
            string alreadyTestedMode,
            Action<string> onAttemptPreset,
            CancellationToken ct,
            bool stopIfApexRunning = false)
        {
            foreach (string wsMode in YoutubeWsModes)
            {
                if (ct.IsCancellationRequested || (stopIfApexRunning && IsApexRunning()))
                    break;
                if (string.Equals(wsMode, alreadyTestedMode, StringComparison.OrdinalIgnoreCase))
                    continue;

                SetYoutubeWsMode(wsMode);
                if (onAttemptPreset != null)
                    onAttemptPreset(string.Format("Подбор YouTube WS ({0}): {1}", wsMode, preset));

                try
                {
                    Start(preset);
                    await Task.Delay(1200, ct).ConfigureAwait(false);
                    DpiProbeScore sc = await ProbeDiscordAndYouTubeDirectAsync(ct).ConfigureAwait(false);
                    LoggerService.Info(string.Format(
                        "Тест YouTube WS [{0} | {1}]: Discord API={2}, Discord GW={3}, YouTube={4} ({5}/3)",
                        preset,
                        wsMode,
                        sc.DiscordApiOk ? "OK" : "FAIL",
                        sc.DiscordGatewayOk ? "OK" : "FAIL",
                        sc.YouTubeOk ? "OK" : "FAIL (" + sc.YouTubeDetail + ")",
                        sc.Score));

                    if (sc.AllOk)
                        return sc;
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    LoggerService.Warn(string.Format("Ошибка теста YouTube WS [{0} | {1}]: {2}", preset, wsMode, ex.Message));
                }
            }
            return null;
        }
    }
}
