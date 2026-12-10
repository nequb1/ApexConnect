using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Reflection;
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
        public string SelectedPreset { get; set; }
        public string SelectedYoutubeWsMode { get; set; }
        public DpiProbeScore BestScore { get; set; }
    }

    public static class EmbeddedZapretEngine
    {
        public const string HybridPrefix = "HYBRID: ";
        private const string HybridSeparator = " || ";
        private const string ResourceName = "zapret_bundle.zip";
        private const string BundleVersion = "v2.0.0-apexconnect-7";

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
        private static readonly object StartLock = new object();
        private static readonly object PresetCacheLock = new object();
        private static Process _winwsProcess;
        private static volatile string _activePresetName = "";
        private static volatile string _activeYoutubeWsMode = DefaultYoutubeWsMode;
        private static volatile DpiProbeScore _lastProbeScore;
        private static Dictionary<string, string> _presetArgsCache;
        private static string[] _loadedPresetNames;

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

        public static string EnsureExtracted()
        {
            string winwsExe = Path.Combine(EngineRoot, "bin", "winws2.exe");
            string luaFile = Path.Combine(EngineRoot, "lua", "wssize-compensate.lua");
            string presetsPath = Path.Combine(EngineRoot, "presets.tsv");
            bool needsExtract = !File.Exists(winwsExe) ||
                                !File.Exists(luaFile) ||
                                !File.Exists(presetsPath) ||
                                !File.Exists(VersionMarker) ||
                                File.ReadAllText(VersionMarker).Trim() != BundleVersion;

            if (!needsExtract)
            {
                EnsurePresetsLoaded(true);
                EnsureGameExclusionsInLists(EngineRoot);
                return EngineRoot;
            }

            // Preserve user custom domain lists across bundle upgrades
            var preservedUserFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string[] userListNames = { "list-general-user.txt", "list-exclude-user.txt", "ipset-exclude-user.txt" };
            foreach (string uName in userListNames)
            {
                string uPath = Path.Combine(EngineRoot, "lists", uName);
                if (File.Exists(uPath))
                {
                    try { preservedUserFiles[uName] = File.ReadAllText(uPath, Encoding.UTF8); } catch { }
                }
            }

            Stop();
            Thread.Sleep(150);

            if (Directory.Exists(EngineRoot))
            {
                try { Directory.Delete(EngineRoot, true); } catch { }
            }
            Directory.CreateDirectory(EngineRoot);

            Stream resStream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName);
            if (resStream == null)
                throw new InvalidOperationException("Встроенный движок DPI не найден в ресурсах приложения.");

            string tempZip = Path.Combine(Path.GetTempPath(), "apexconnect_zapret_" + Guid.NewGuid().ToString("N") + ".zip");
            try
            {
                using (resStream)
                using (var fs = new FileStream(tempZip, FileMode.Create, FileAccess.Write))
                {
                    resStream.CopyTo(fs);
                }

                bool anyExtractionFailed = false;
                using (ZipArchive archive = ZipFile.OpenRead(tempZip))
                {
                    foreach (ZipArchiveEntry entry in archive.Entries)
                    {
                        if (string.IsNullOrEmpty(entry.Name))
                            continue;
                        string destPath = Path.Combine(EngineRoot, entry.FullName.Replace('/', '\\'));
                        string destDir = Path.GetDirectoryName(destPath);
                        if (!string.IsNullOrEmpty(destDir) && !Directory.Exists(destDir))
                            Directory.CreateDirectory(destDir);
                        bool extracted = false;
                        for (int attempt = 0; attempt < 2 && !extracted; attempt++)
                        {
                            try
                            {
                                entry.ExtractToFile(destPath, true);
                                extracted = true;
                            }
                            catch (IOException)
                            {
                                if (attempt == 0) { Thread.Sleep(200); continue; }
                                if (!File.Exists(destPath))
                                    throw;
                                anyExtractionFailed = true;
                                LoggerService.Warn("Не удалось обновить занятый файл движка: " + entry.FullName);
                            }
                            catch (UnauthorizedAccessException)
                            {
                                if (attempt == 0) { Thread.Sleep(200); continue; }
                                if (!File.Exists(destPath))
                                    throw;
                                anyExtractionFailed = true;
                                LoggerService.Warn("Нет доступа для обновления файла движка: " + entry.FullName);
                            }
                        }
                    }
                }
                foreach (string uName in userListNames)
                {
                    string uPath = Path.Combine(EngineRoot, "lists", uName);
                    string saved;
                    if (preservedUserFiles.TryGetValue(uName, out saved) && !string.IsNullOrWhiteSpace(saved))
                    {
                        try { File.WriteAllText(uPath, saved, new UTF8Encoding(false)); } catch { }
                    }
                    else if (!File.Exists(uPath))
                    {
                        try { File.WriteAllText(uPath, "", new UTF8Encoding(false)); } catch { }
                    }
                }
                if (!anyExtractionFailed)
                    File.WriteAllText(VersionMarker, BundleVersion, Encoding.UTF8);
                EnsurePresetsLoaded(true);
                EnsureGameExclusionsInLists(EngineRoot);
                LoggerService.Info("Встроенный DPI-движок v2 (winws2 + GooglevideoWS) распакован (" + BuiltInPresets.Length + " стратегий): " + EngineRoot);
            }
            finally
            {
                try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
            }

            return EngineRoot;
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

                // Tune wssize-retry.lua budget for parallel 2K/4K60 Chrome streams (prevent mid-video RST exhaustion)
                string wsRetryLua = Path.Combine(engineRoot, "lua", "wssize-retry.lua");
                if (File.Exists(wsRetryLua))
                {
                    string luaSrc = File.ReadAllText(wsRetryLua, Encoding.UTF8);
                    const string oldBudget = "local reset_limit, reset_period, destination_limit = 8, 10, 256";
                    const string newBudget = "local reset_limit, reset_period, destination_limit = 24, 10, 512";
                    if (luaSrc.IndexOf(oldBudget, StringComparison.Ordinal) >= 0)
                        File.WriteAllText(wsRetryLua, luaSrc.Replace(oldBudget, newBudget), new UTF8Encoding(false));
                }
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
            return NetworkFixerService.IsProcessRunning("winws2") ||
                   NetworkFixerService.IsProcessRunning("winws");
        }

        private static string ResolveTemplatePlaceholders(string template, string bin, string lists)
        {
            if (string.IsNullOrEmpty(template))
                return template;
            string root = Path.GetDirectoryName((bin ?? "").TrimEnd('\\', '/')) ?? EngineRoot;
            string lua = Path.Combine(root, "lua") + "\\";
            string ytOpts = "";
            string ytProfile = "";
            string mode = _youtubeWsMode ?? DefaultYoutubeWsMode;

            if (string.Equals(mode, "ws-disorder", StringComparison.OrdinalIgnoreCase))
            {
                ytOpts = string.Format("--wf-tcp-empty=1 --ipcache-hostname=1 --ipcache-lifetime=21600 --lua-init=@\"{0}wssize-compensate.lua\" --lua-init=@\"{0}wssize-retry.lua\"", lua);
                ytProfile = "--name=GooglevideoWS --filter-tcp=443 --hostlist-domains=googlevideo.com --payload=all --in-range=-s1 --lua-desync=wssize_first_retry --lua-desync=wssize_compensate --in-range=x --lua-desync=wssize:wsize=1:scale=1 --payload=tls_client_hello --lua-desync=multidisorder:pos=1,midsld-1:ip_id=zero --new";
            }
            else if (string.Equals(mode, "ws-fake", StringComparison.OrdinalIgnoreCase))
            {
                ytOpts = string.Format("--wf-tcp-empty=1 --ipcache-hostname=1 --ipcache-lifetime=21600 --lua-init=@\"{0}wssize-compensate.lua\" --lua-init=@\"{0}wssize-retry.lua\" --blob=gz:0x00000000", lua);
                ytProfile = "--name=GooglevideoWS --filter-tcp=443 --hostlist-domains=googlevideo.com --payload=all --in-range=-s1 --lua-desync=wssize_first_retry --lua-desync=wssize_compensate --in-range=x --lua-desync=wssize:wsize=1:scale=1 --payload=tls_client_hello --lua-desync=fake:blob=gz:tcp_seq=-10000:tcp_ack=-66000:tcp_ts_up:ip_id=zero:repeats=5 --lua-desync=fake:blob=fake_default_tls:tls_mod=rnd,dupsid,sni=www.google.com:tcp_seq=-10000:tcp_ack=-66000:tcp_ts_up:ip_id=zero:repeats=5 --lua-desync=multidisorder:pos=1,midsld:ip_id=zero --new";
            }
            else if (string.Equals(mode, "ws-4k", StringComparison.OrdinalIgnoreCase))
            {
                ytOpts = string.Format("--wf-tcp-empty=1 --ipcache-hostname=1 --ipcache-lifetime=21600 --lua-init=@\"{0}wssize-compensate.lua\" --lua-init=@\"{0}wssize-retry.lua\"", lua);
                ytProfile = "--name=GooglevideoWS --filter-tcp=443 --hostlist-domains=googlevideo.com --payload=all --in-range=-s1 --lua-desync=wssize_first_retry --lua-desync=wssize_compensate --in-range=x --lua-desync=wssize:wsize=1:scale=1 --payload=tls_client_hello --lua-desync=fake:blob=fake_default_tls:tls_mod=rnd,dupsid,sni=www.google.com:tcp_seq=-10000:tcp_ack=-66000:tcp_ts_up:ip_id=zero:repeats=6 --lua-desync=multidisorder:pos=1,sld+2,midsld+2,endhost-3:ip_id=zero --new";
            }
            else if (string.Equals(mode, "ws-fast", StringComparison.OrdinalIgnoreCase))
            {
                ytOpts = string.Format("--wf-tcp-empty=1 --ipcache-hostname=1 --ipcache-lifetime=21600 --lua-init=@\"{0}wssize-retry.lua\"", lua);
                ytProfile = "--name=GooglevideoWS --filter-tcp=443 --hostlist-domains=googlevideo.com --payload=all --in-range=-s1 --lua-desync=wssize_first_retry --in-range=x --lua-desync=wssize:wsize=1 --payload=tls_client_hello --lua-desync=fake:blob=fake_default_tls:tls_mod=rnd,dupsid,sni=www.google.com:tcp_seq=-10000:tcp_ack=-66000:tcp_ts_up:ip_id=zero:repeats=6 --lua-desync=multidisorder:pos=1,sld+2,midsld+2,endhost-3:ip_id=zero --new";
            }
            else if (string.Equals(mode, "ws-disorder2", StringComparison.OrdinalIgnoreCase))
            {
                ytOpts = string.Format("--wf-tcp-empty=1 --ipcache-hostname=1 --ipcache-lifetime=21600 --lua-init=@\"{0}wssize-compensate.lua\" --lua-init=@\"{0}wssize-retry.lua\"", lua);
                ytProfile = "--name=GooglevideoWS --filter-tcp=443 --hostlist-domains=googlevideo.com --payload=all --in-range=-s1 --lua-desync=wssize_first_retry --lua-desync=wssize_compensate --in-range=x --lua-desync=wssize:wsize=1:scale=1 --payload=tls_client_hello --lua-desync=multidisorder:pos=1,sld+2,midsld+2,endhost-3:ip_id=zero --new";
            }

            return template
                .Replace("{YT_WS_OPTS}", ytOpts)
                .Replace("{YT_WS_PROFILE}", ytProfile)
                .Replace("{LUA}", lua)
                .Replace("{BIN}", bin)
                .Replace("{LISTS}", lists);
        }

        public static string BuildPresetArguments(string presetName, string bin, string lists)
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
                    string hybrid = BuildHybridArguments(discordPreset, youtubePreset, bin, lists);
                    if (!string.IsNullOrEmpty(hybrid))
                        return hybrid;
                }
            }

            string template = GetPresetTemplate(presetName);
            if (!string.IsNullOrEmpty(template))
                return ResolveTemplatePlaceholders(template, bin, lists);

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
            return ResolveTemplatePlaceholders(fallback, bin, lists);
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

        private static string BuildHybridArguments(string discordPreset, string youtubePreset, string bin, string lists)
        {
            string discordTemplate = GetPresetTemplate(discordPreset);
            string youtubeTemplate = GetPresetTemplate(youtubePreset);
            if (string.IsNullOrEmpty(discordTemplate) || string.IsNullOrEmpty(youtubeTemplate))
                return null;

            string[] ytBlocks = youtubeTemplate.Split(new[] { " --new " }, StringSplitOptions.RemoveEmptyEntries);
            string ytGoogleBlock = null;
            foreach (string block in ytBlocks)
            {
                if (block.IndexOf("list-google.txt", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    ytGoogleBlock = block.Trim();
                    break;
                }
            }
            if (string.IsNullOrEmpty(ytGoogleBlock))
                return null;

            var discordBlocks = new List<string>(
                discordTemplate.Split(new[] { " --new " }, StringSplitOptions.RemoveEmptyEntries));
            if (discordBlocks.Count == 0)
                return null;

            // Ensure any global --blob=... or --lua-init=... required by youtubePreset exist in discordBlocks[0]
            string ytHead = ytBlocks[0];
            foreach (string token in ytHead.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (token.StartsWith("--blob=", StringComparison.OrdinalIgnoreCase))
                {
                    int colon = token.IndexOf(':', 7);
                    string blobKey = colon > 7 ? token.Substring(0, colon + 1) : token;
                    if (discordBlocks[0].IndexOf(blobKey, StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        int luaIdx = discordBlocks[0].IndexOf("--lua-init=", StringComparison.OrdinalIgnoreCase);
                        discordBlocks[0] = luaIdx > 0
                            ? discordBlocks[0].Insert(luaIdx, token + " ")
                            : (discordBlocks[0] + " " + token);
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

            bool replaced = false;
            for (int i = 0; i < discordBlocks.Count; i++)
            {
                if (discordBlocks[i].IndexOf("list-google.txt", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    discordBlocks[i] = ytGoogleBlock;
                    replaced = true;
                    break;
                }
            }
            if (!replaced)
            {
                int insertAt = discordBlocks.Count;
                for (int i = 0; i < discordBlocks.Count; i++)
                {
                    if (discordBlocks[i].IndexOf("list-general.txt", StringComparison.OrdinalIgnoreCase) >= 0 &&
                        discordBlocks[i].IndexOf("--filter-tcp=", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        insertAt = i;
                        break;
                    }
                }
                discordBlocks.Insert(insertAt, ytGoogleBlock);
            }

            return ResolveTemplatePlaceholders(string.Join(" --new ", discordBlocks), bin, lists);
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
            {
                string root = EnsureExtracted();
                // Kill previous winws2.exe/winws.exe without unloading the WinDivert kernel driver on every switch (prevents WFP DPC_WATCHDOG_VIOLATION freezes)
                StopProcessOnly();
                // cygwin1.dll shared memory needs ~300ms to tear down, otherwise winws2 dies with 0xC0000142
                Thread.Sleep(300);

                string resolvedName = string.IsNullOrWhiteSpace(presetName) ? BuiltInPresets[0] : presetName;
                string bin = Path.Combine(root, "bin") + "\\";
                string lists = Path.Combine(root, "lists") + "\\";
                string winwsExe = Path.Combine(bin, "winws2.exe");
                if (!File.Exists(winwsExe))
                    winwsExe = Path.Combine(bin, "winws.exe");

                string args = BuildPresetArguments(resolvedName, bin, lists);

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
                    _winwsProcess = Process.Start(psi);
                    if (_winwsProcess == null)
                        break;
                    _winwsProcess.WaitForExit(250);
                    if (!_winwsProcess.HasExited)
                        break;

                    int exitCode = _winwsProcess.ExitCode;
                    try { _winwsProcess.Dispose(); } catch { }
                    _winwsProcess = null;
                    // 0xC0000142 (-1073741502) = cygwin DLL init failure after a too-fast restart: retry after a pause
                    bool transient = exitCode == -1073741502;
                    if (attempt < maxAttempts && transient)
                    {
                        LoggerService.Info(string.Format("winws2 не успел перезапуститься (код {0}), повтор {1}/{2}...", exitCode, attempt + 1, maxAttempts));
                        NetworkFixerService.KillProcessesByName("winws2", "winws");
                        Thread.Sleep(400);
                        continue;
                    }
                    LoggerService.Warn(string.Format("winws.exe завершился сразу после запуска (код {0}) для стратегии: {1}", exitCode, resolvedName));
                    throw new InvalidOperationException("DPI-движок завершился сразу после запуска (код " + exitCode + ").");
                }

                _activePresetName = resolvedName;
                _activeYoutubeWsMode = _youtubeWsMode ?? DefaultYoutubeWsMode;
                LoggerService.Success("Встроенный DPI-движок (YouTube + Discord + голос UDP) запущен: " + resolvedName);
            }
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
                    }
                }
            }
            catch { _winwsProcess = null; }

            NetworkFixerService.KillProcessesByName("winws2", "winws");
        }

        public static void Stop()
        {
            lock (StartLock)
            {
                _lastProbeScore = null;
                StopProcessOnly();
                if (NetworkFixerService.IsAdministrator())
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
            var score = new DpiProbeScore { CheckedAtUtc = DateTime.UtcNow };
            Task<int> tDiscordApi = ProbeSingleUrlTimedAsync(DirectProbeHttp, "https://discord.com/api/v9/experiments", ct);
            Task<int> tDiscordGw = ProbeSingleUrlTimedAsync(DirectProbeHttp, "https://gateway.discord.gg/", ct);
            Task<int> tYtWeb = ProbeSingleUrlTimedAsync(DirectProbeHttp, "https://www.youtube.com/generate_204", ct);
            Task<int> tYtApi = ProbeSingleUrlTimedAsync(DirectProbeHttp, "https://youtubei.googleapis.com/generate_204", ct);
            Task<int> tYtVideo = ProbeSingleUrlTimedAsync(DirectProbeHttp, "https://redirector.googlevideo.com/generate_204", ct);
            Task<int> tYtExt = ProbeSingleUrlTimedAsync(DirectProbeHttp, "https://rr1---sn-4g5ednsd.googlevideo.com/generate_204", ct);
            Task<bool> tYtMedia = ProbeBodyDownloadAsync(DirectProbeHttp, "https://i.ytimg.com/vi/dQw4w9WgXcQ/hqdefault.jpg", 10000, ct);

            await Task.WhenAll(tDiscordApi, tDiscordGw, tYtWeb, tYtApi, tYtVideo, tYtExt, tYtMedia).ConfigureAwait(false);
            score.DiscordApiOk = tDiscordApi.Result >= 0;
            score.DiscordGatewayOk = tDiscordGw.Result >= 0;
            score.YtWebOk = tYtWeb.Result >= 0;
            score.YtApiOk = tYtApi.Result >= 0;
            score.YtVideoOk = tYtVideo.Result >= 0 && tYtExt.Result >= 0;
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

            _lastProbeScore = score;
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
            var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(12) };
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "com.google.ios.youtube/20.10.4 (iPhone16,2; U; CPU iOS 18_3_2 like Mac OS X;)");
            return client;
        }

        /// <summary>
        /// Real YouTube playback test: asks the player API for a videoplayback URL, checks that the EXTERNAL fallback
        /// googlevideo.com node (mn[1], outside local ISP cache) responds (required for Chrome 145+ MLKEM768),
        /// and downloads a 3 MB range. Returns throughput in KB/s, or -1 when the external node or stream fails.
        /// </summary>
        public static async Task<int> MeasureGooglevideoThroughputAsync(CancellationToken ct)
        {
            try
            {
                const string body = "{\"context\":{\"client\":{\"clientName\":\"IOS\",\"clientVersion\":\"20.10.4\",\"deviceMake\":\"Apple\",\"deviceModel\":\"iPhone16,2\",\"osName\":\"iPhone\",\"osVersion\":\"18.3.2.22D82\",\"hl\":\"en\",\"gl\":\"US\"}},\"videoId\":\"aqz-KE-bpKQ\",\"contentCheckOk\":true,\"racyCheckOk\":true}";
                string json;
                using (var req = new HttpRequestMessage(HttpMethod.Post, "https://www.youtube.com/youtubei/v1/player?prettyPrint=false"))
                {
                    req.Content = new StringContent(body, Encoding.UTF8, "application/json");
                    using (var resp = await VideoProbeHttp.SendAsync(req, ct).ConfigureAwait(false))
                    {
                        if (!resp.IsSuccessStatusCode)
                            return -1;
                        json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    }
                }

                Match m = Regex.Match(json ?? "", "\"url\"\\s*:\\s*\"(https://[^\"]+googlevideo\\.com/videoplayback[^\"]+)\"");
                if (!m.Success)
                    return -1;
                string rawUrl = m.Groups[1].Value.Replace("\\u0026", "&");

                // 1. Verify the EXTERNAL fallback GGC node (mn[1]) is reachable through TSPU (local ISP GGC mn[0] masks broken strategies!)
                string extUrl = null;
                Match mnMatch = Regex.Match(rawUrl, "mn=([^&]+)");
                if (mnMatch.Success)
                {
                    string[] mnParts = Uri.UnescapeDataString(mnMatch.Groups[1].Value).Split(',');
                    if (mnParts.Length >= 2 && !string.Equals(mnParts[0], mnParts[1], StringComparison.OrdinalIgnoreCase))
                    {
                        string primaryHost = new Uri(rawUrl).Host;
                        string extHost = primaryHost.Replace(mnParts[0], mnParts[1]);
                        if (!string.Equals(extHost, primaryHost, StringComparison.OrdinalIgnoreCase))
                        {
                            extUrl = rawUrl.Replace(primaryHost, extHost);
                            // Require 2 successful probes to extHost (attempt #0 warms up ipcache via wssize_first_retry)
                            // so flaky ~15% strategies cannot pass by luck and break 4K playback.
                            int extSuccesses = 0;
                            for (int a = 0; a < 4 && extSuccesses < 2 && !ct.IsCancellationRequested; a++)
                            {
                                try
                                {
                                    using (var extReq = new HttpRequestMessage(HttpMethod.Get, "https://" + extHost + "/generate_204"))
                                    {
                                        extReq.Headers.ConnectionClose = true;
                                        using (var extResp = await DirectProbeHttp.SendAsync(extReq, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                                        {
                                            int code = (int)extResp.StatusCode;
                                            if (code >= 200 && code < 500)
                                                extSuccesses++;
                                        }
                                    }
                                }
                                catch
                                {
                                    if (ct.IsCancellationRequested)
                                        return -1;
                                }
                                if (extSuccesses < 2 && a < 3)
                                {
                                    try { await Task.Delay(120, ct).ConfigureAwait(false); } catch { return -1; }
                                }
                            }
                            if (extSuccesses < 2)
                                return -1;
                        }
                    }
                }

                string url = rawUrl + "&range=0-3145727";
                string fallbackUrl = !string.IsNullOrEmpty(extUrl) ? (extUrl + "&range=0-3145727") : null;

                for (int attempt = 0; attempt < 3 && !ct.IsCancellationRequested; attempt++)
                {
                    string targetUrl = (attempt == 2 && !string.IsNullOrEmpty(fallbackUrl)) ? fallbackUrl : url;
                    try
                    {
                        var sw = Stopwatch.StartNew();
                        using (var req = new HttpRequestMessage(HttpMethod.Get, targetUrl))
                        {
                            req.Headers.ConnectionClose = true;
                            using (var resp = await VideoProbeHttp.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false))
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
                        if (ct.IsCancellationRequested)
                            return -1;
                    }
                    if (attempt < 2)
                    {
                        try { await Task.Delay(150, ct).ConfigureAwait(false); } catch { return -1; }
                    }
                }
            }
            catch { }
            return -1;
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
                            if (code >= 200 && code < 400)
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
                            if (code >= 200 && code < 500)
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
                    result.SelectedPreset = preset;
                    result.SelectedYoutubeWsMode = _youtubeWsMode;
                    result.BestScore = sc;
                    return result;
                }

                // If current preset (i == 0) already unlocks Discord, immediately cycle alternative YouTube WS modes (ws-fake / ws-disorder2 / disabled)
                if (i == 0 && sc.AllDiscordOk && !sc.YouTubeOk)
                {
                    DpiProbeScore wsBest = await TryAlternativeYoutubeWsModesAsync(preset, initialWsMode, onAttemptPreset, ct, stopIfApexRunning).ConfigureAwait(false);
                    if (wsBest != null)
                    {
                        if (wsBest.Score > bestScore.Score)
                        {
                            bestScore = wsBest;
                            bestPreset = preset;
                            bestWsMode = _youtubeWsMode;
                        }
                        if (wsBest.AllOk)
                        {
                            result.FoundFull = true;
                            result.SelectedPreset = preset;
                            result.SelectedYoutubeWsMode = _youtubeWsMode;
                            result.BestScore = wsBest;
                            return result;
                        }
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
            if (!ct.IsCancellationRequested && !(stopIfApexRunning && IsApexRunning()) && bestScore.AllDiscordOk && !bestScore.YouTubeOk)
            {
                DpiProbeScore finalWs = await TryAlternativeYoutubeWsModesAsync(bestPreset, initialWsMode, onAttemptPreset, ct, stopIfApexRunning).ConfigureAwait(false);
                if (finalWs != null && finalWs.AllOk)
                {
                    result.FoundFull = true;
                    result.SelectedPreset = bestPreset;
                    result.SelectedYoutubeWsMode = _youtubeWsMode;
                    result.BestScore = finalWs;
                    return result;
                }
            }

            // Apply best partial strategy if any worked, otherwise restore caller's original preset
            string restoreTarget = bestScore.Score > 0 ? bestPreset : currentPreset;
            string restoreWs = bestScore.Score > 0 ? bestWsMode : initialWsMode;
            SetYoutubeWsMode(restoreWs);
            if (!ct.IsCancellationRequested && !(stopIfApexRunning && IsApexRunning()))
            {
                bool needRestart = !string.IsNullOrWhiteSpace(restoreTarget) &&
                    (!string.Equals(_activePresetName, restoreTarget, StringComparison.OrdinalIgnoreCase) ||
                     !string.Equals(_activeYoutubeWsMode, restoreWs, StringComparison.OrdinalIgnoreCase));
                if (needRestart)
                {
                    try { Start(restoreTarget); } catch { }
                }
            }

            result.FoundFull = bestScore.AllOk;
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
                catch { }
            }
            return null;
        }
    }
}
