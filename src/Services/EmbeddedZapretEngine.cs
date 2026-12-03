using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ApexConnect.Services
{
    public class DpiProbeScore
    {
        public bool DiscordApiOk { get; set; }
        public bool DiscordGatewayOk { get; set; }
        public bool YouTubeOk { get; set; }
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
        public DpiProbeScore BestScore { get; set; }
    }

    public static class EmbeddedZapretEngine
    {
        private const string ResourceName = "zapret_bundle.zip";
        private const string BundleVersion = "v1.10.4-apexconnect-4";

        private static readonly string EngineRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ApexConnect",
            "engine");

        private static readonly string VersionMarker = Path.Combine(EngineRoot, ".bundle_version");
        private static readonly object StartLock = new object();
        private static Process _winwsProcess;
        private static string _activePresetName = "";
        private static Dictionary<string, string> _presetArgsCache;
        private static string[] _loadedPresetNames;

        private static readonly string[] DefaultPresetNames =
        {
            "YOUTUBE ULTRA (multisplit sniext+1 + ts)",
            "YOUTUBE AUTOTTL + MD5SIG (ntc.party)",
            "YOUTUBE AUTOTTL + DISORDER (badseq + md5sig)",
            "YOUTUBE HOSTFAKESPLIT ULTRA (ts + dupsid)",
            "YOUTUBE FAKE-DISORDER ULTRA (ts + badseq)",
            "FAKE TLS AUTO (Рекомендуемый)",
            "ALT (fake + fakedsplit + ts)",
            "ALT2 (multisplit 652 + badseq)",
            "ALT5 (syndata + multidisorder)",
            "ALT6 (multisplit 681)",
            "ALT7 (multisplit sniext+1 + syndata)",
            "ALT11 (fake + multisplit 664 + ts)",
            "FAKE TLS AUTO ALT2 (badseq)",
            "FAKE TLS AUTO ALT3 (ts)",
            "FAKE TLS AUTO ALT (fakedsplit + badseq)",
            "Standard (general — multisplit 568)",
            "ALT3 (hostfakesplit ya.ru)",
            "ALT4 (fake + multisplit + badseq 1000)",
            "ALT8 (fake + badseq 2)",
            "ALT9 (hostfakesplit ozon.ru)",
            "ALT10 (fake + ts)",
            "ALT12 (fake + multisplit + hostfakesplit)",
            "ALT13 (hostfakesplit mail.ru)",
            "SIMPLE FAKE (ts + google)",
            "SIMPLE FAKE ALT (badseq 2)",
            "SIMPLE FAKE ALT2 (ts + stun2)",
            "EXP (quic + multisplit + hostfakesplit)"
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

        public static string EnsureExtracted()
        {
            string winwsExe = Path.Combine(EngineRoot, "bin", "winws.exe");
            string presetsPath = Path.Combine(EngineRoot, "presets.tsv");
            bool needsExtract = !File.Exists(winwsExe) ||
                                !File.Exists(presetsPath) ||
                                !File.Exists(VersionMarker) ||
                                File.ReadAllText(VersionMarker).Trim() != BundleVersion;

            if (!needsExtract)
            {
                EnsurePresetsLoaded(true);
                EnsureGameExclusionsInLists(EngineRoot);
                return EngineRoot;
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
                        try
                        {
                            entry.ExtractToFile(destPath, true);
                        }
                        catch (IOException)
                        {
                            if (!File.Exists(destPath))
                                throw;
                        }
                        catch (UnauthorizedAccessException)
                        {
                            if (!File.Exists(destPath))
                                throw;
                        }
                    }
                }
                File.WriteAllText(VersionMarker, BundleVersion, Encoding.UTF8);
                _presetArgsCache = null;
                EnsurePresetsLoaded(true);
                EnsureGameExclusionsInLists(EngineRoot);
                LoggerService.Info("Встроенный DPI-движок распакован (" + BuiltInPresets.Length + " стратегий): " + EngineRoot);
            }
            finally
            {
                try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
            }

            return EngineRoot;
        }

        private static void EnsureGameExclusionsInLists(string engineRoot)
        {
            try
            {
                string exclPath = Path.Combine(engineRoot, "lists", "list-exclude.txt");
                if (!File.Exists(exclPath)) return;
                string existing = File.ReadAllText(exclPath, Encoding.UTF8);
                string[] required = { "ea.com", "respawn.com", "split.io", "vivox.com", "easyanticheat.net", "anticheat.ac" };
                var missing = new List<string>();
                foreach (string d in required)
                {
                    if (existing.IndexOf(d, StringComparison.OrdinalIgnoreCase) < 0)
                        missing.Add(d);
                }
                if (missing.Count > 0)
                    File.AppendAllText(exclPath, Environment.NewLine + string.Join(Environment.NewLine, missing) + Environment.NewLine, Encoding.UTF8);

                string googleList = Path.Combine(engineRoot, "lists", "list-google.txt");
                if (File.Exists(googleList))
                {
                    string gExisting = File.ReadAllText(googleList, Encoding.UTF8);
                    string[] gReq =
                    {
                        "googlevideo.com",
                        "redirector.googlevideo.com",
                        "youtubei.googleapis.com",
                        "youtube.googleapis.com",
                        "jnn-pa.googleapis.com",
                        "ggpht.com",
                        "googleusercontent.com",
                        "gstatic.com"
                    };
                    var gMissing = new List<string>();
                    foreach (string d in gReq)
                    {
                        if (gExisting.IndexOf(d, StringComparison.OrdinalIgnoreCase) < 0)
                            gMissing.Add(d);
                    }
                    if (gMissing.Count > 0)
                        File.AppendAllText(googleList, Environment.NewLine + string.Join(Environment.NewLine, gMissing) + Environment.NewLine, Encoding.UTF8);
                }
            }
            catch { }
        }

        private static void EnsurePresetsLoaded(bool forceReload)
        {
            if (_presetArgsCache != null && !forceReload)
                return;

            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var names = new List<string>();

            var customPresets = new[]
            {
                new KeyValuePair<string, string>(
                    "YOUTUBE ULTRA (multisplit sniext+1 + ts)",
                    "--wf-tcp=80,443,2053,2083,2087,2096,8443,12 --wf-udp=443,19294-19344,50000-50100,12 " +
                    "--filter-udp=443 --hostlist=\"{LISTS}list-general.txt\" --hostlist=\"{LISTS}list-google.txt\" --hostlist=\"{LISTS}list-general-user.txt\" --hostlist-exclude=\"{LISTS}list-exclude.txt\" --hostlist-exclude=\"{LISTS}list-exclude-user.txt\" --ipset-exclude=\"{LISTS}ipset-exclude.txt\" --ipset-exclude=\"{LISTS}ipset-exclude-user.txt\" " +
                    "--dpi-desync=fake --dpi-desync-repeats=11 --dpi-desync-fake-quic=\"{BIN}quic_initial_www_google_com.bin\" --new " +
                    "--filter-udp=19294-19344,50000-50100 --filter-l7=discord,stun --dpi-desync=fake --dpi-desync-fake-discord=\"{BIN}ACTIVE_DISCORD_UDP.bin\" --dpi-desync-fake-stun=\"{BIN}ACTIVE_DISCORD_UDP.bin\" --dpi-desync-repeats=6 --new " +
                    "--filter-tcp=2053,2083,2087,2096,8443 --hostlist-domains=discord.media --dpi-desync=fake,multisplit --dpi-desync-split-seqovl=681 --dpi-desync-split-pos=1 --dpi-desync-fooling=ts --dpi-desync-repeats=8 --dpi-desync-split-seqovl-pattern=\"{BIN}tls_clienthello_www_google_com.bin\" --dpi-desync-fake-tls=\"{BIN}tls_clienthello_www_google_com.bin\" --new " +
                    "--filter-tcp=443 --hostlist=\"{LISTS}list-google.txt\" --ip-id=zero --dpi-desync=fake,multisplit --dpi-desync-split-pos=1,sniext+1,midsld --dpi-desync-split-seqovl=681 --dpi-desync-fooling=ts,badseq --dpi-desync-badseq-increment=1000 --dpi-desync-repeats=8 --dpi-desync-split-seqovl-pattern=\"{BIN}tls_clienthello_www_google_com.bin\" --dpi-desync-fake-tls=\"{BIN}tls_clienthello_www_google_com.bin\" --dpi-desync-fake-tls-mod=rnd,dupsid,sni=www.google.com --new " +
                    "--filter-tcp=80,443 --hostlist=\"{LISTS}list-general.txt\" --hostlist=\"{LISTS}list-general-user.txt\" --hostlist-exclude=\"{LISTS}list-exclude.txt\" --hostlist-exclude=\"{LISTS}list-exclude-user.txt\" --ipset-exclude=\"{LISTS}ipset-exclude.txt\" --ipset-exclude=\"{LISTS}ipset-exclude-user.txt\" " +
                    "--dpi-desync=fake,multisplit --dpi-desync-split-seqovl=681 --dpi-desync-split-pos=1,sniext+1 --dpi-desync-fooling=ts --dpi-desync-repeats=8 --dpi-desync-split-seqovl-pattern=\"{BIN}tls_clienthello_www_google_com.bin\" --dpi-desync-fake-tls=\"{BIN}tls_clienthello_www_google_com.bin\" --dpi-desync-fake-tls-mod=rnd,dupsid,sni=www.google.com"),
                new KeyValuePair<string, string>(
                    "YOUTUBE AUTOTTL + MD5SIG (ntc.party)",
                    "--wf-tcp=80,443,2053,2083,2087,2096,8443,12 --wf-udp=443,19294-19344,50000-50100,12 " +
                    "--filter-udp=443 --hostlist=\"{LISTS}list-general.txt\" --hostlist=\"{LISTS}list-google.txt\" --hostlist=\"{LISTS}list-general-user.txt\" --hostlist-exclude=\"{LISTS}list-exclude.txt\" --hostlist-exclude=\"{LISTS}list-exclude-user.txt\" --ipset-exclude=\"{LISTS}ipset-exclude.txt\" --ipset-exclude=\"{LISTS}ipset-exclude-user.txt\" " +
                    "--dpi-desync=fake --dpi-desync-repeats=11 --dpi-desync-fake-quic=\"{BIN}quic_initial_www_google_com.bin\" --new " +
                    "--filter-udp=19294-19344,50000-50100 --filter-l7=discord,stun --dpi-desync=fake --dpi-desync-fake-discord=\"{BIN}ACTIVE_DISCORD_UDP.bin\" --dpi-desync-fake-stun=\"{BIN}ACTIVE_DISCORD_UDP.bin\" --dpi-desync-repeats=6 --new " +
                    "--filter-tcp=2053,2083,2087,2096,8443 --hostlist-domains=discord.media --dpi-desync=fake,multisplit --dpi-desync-split-seqovl=681 --dpi-desync-split-pos=1 --dpi-desync-autottl=2 --dpi-desync-fooling=md5sig --dpi-desync-repeats=6 --dpi-desync-split-seqovl-pattern=\"{BIN}tls_clienthello_www_google_com.bin\" --dpi-desync-fake-tls=\"{BIN}tls_clienthello_www_google_com.bin\" --new " +
                    "--filter-tcp=443 --hostlist=\"{LISTS}list-google.txt\" --ip-id=zero --dpi-desync=fake,multisplit --dpi-desync-split-pos=1,sniext+1 --dpi-desync-autottl=2 --dpi-desync-fooling=md5sig --dpi-desync-repeats=6 --dpi-desync-fake-tls=\"{BIN}tls_clienthello_www_google_com.bin\" --dpi-desync-fake-tls-mod=rnd,dupsid,sni=www.google.com --new " +
                    "--filter-tcp=80,443 --hostlist=\"{LISTS}list-general.txt\" --hostlist=\"{LISTS}list-general-user.txt\" --hostlist-exclude=\"{LISTS}list-exclude.txt\" --hostlist-exclude=\"{LISTS}list-exclude-user.txt\" --ipset-exclude=\"{LISTS}ipset-exclude.txt\" --ipset-exclude=\"{LISTS}ipset-exclude-user.txt\" " +
                    "--dpi-desync=fake,multisplit --dpi-desync-split-pos=1,sniext+1 --dpi-desync-autottl=2 --dpi-desync-fooling=md5sig --dpi-desync-repeats=6 --dpi-desync-fake-tls=\"{BIN}tls_clienthello_www_google_com.bin\" --dpi-desync-fake-tls-mod=rnd,dupsid,sni=www.google.com"),
                new KeyValuePair<string, string>(
                    "YOUTUBE AUTOTTL + DISORDER (badseq + md5sig)",
                    "--wf-tcp=80,443,2053,2083,2087,2096,8443,12 --wf-udp=443,19294-19344,50000-50100,12 " +
                    "--filter-udp=443 --hostlist=\"{LISTS}list-general.txt\" --hostlist=\"{LISTS}list-google.txt\" --hostlist=\"{LISTS}list-general-user.txt\" --hostlist-exclude=\"{LISTS}list-exclude.txt\" --hostlist-exclude=\"{LISTS}list-exclude-user.txt\" --ipset-exclude=\"{LISTS}ipset-exclude.txt\" --ipset-exclude=\"{LISTS}ipset-exclude-user.txt\" " +
                    "--dpi-desync=fake --dpi-desync-repeats=11 --dpi-desync-fake-quic=\"{BIN}quic_initial_www_google_com.bin\" --new " +
                    "--filter-udp=19294-19344,50000-50100 --filter-l7=discord,stun --dpi-desync=fake --dpi-desync-fake-discord=\"{BIN}ACTIVE_DISCORD_UDP.bin\" --dpi-desync-fake-stun=\"{BIN}ACTIVE_DISCORD_UDP.bin\" --dpi-desync-repeats=6 --new " +
                    "--filter-tcp=2053,2083,2087,2096,8443 --hostlist-domains=discord.media --dpi-desync=fake,multidisorder --dpi-desync-split-pos=1 --dpi-desync-autottl=2 --dpi-desync-fooling=badseq,md5sig --dpi-desync-repeats=6 --dpi-desync-fake-tls=\"{BIN}tls_clienthello_www_google_com.bin\" --new " +
                    "--filter-tcp=443 --hostlist=\"{LISTS}list-google.txt\" --ip-id=zero --dpi-desync=fake,multidisorder --dpi-desync-split-pos=1,sniext+1,midsld --dpi-desync-autottl=2 --dpi-desync-fooling=badseq,md5sig --dpi-desync-repeats=6 --dpi-desync-fake-tls=\"{BIN}tls_clienthello_www_google_com.bin\" --dpi-desync-fake-tls-mod=rnd,dupsid,sni=www.google.com --new " +
                    "--filter-tcp=80,443 --hostlist=\"{LISTS}list-general.txt\" --hostlist=\"{LISTS}list-general-user.txt\" --hostlist-exclude=\"{LISTS}list-exclude.txt\" --hostlist-exclude=\"{LISTS}list-exclude-user.txt\" --ipset-exclude=\"{LISTS}ipset-exclude.txt\" --ipset-exclude=\"{LISTS}ipset-exclude-user.txt\" " +
                    "--dpi-desync=fake,multidisorder --dpi-desync-split-pos=1,sniext+1,midsld --dpi-desync-autottl=2 --dpi-desync-fooling=badseq,md5sig --dpi-desync-repeats=6 --dpi-desync-fake-tls=\"{BIN}tls_clienthello_www_google_com.bin\" --dpi-desync-fake-tls-mod=rnd,dupsid,sni=www.google.com"),
                new KeyValuePair<string, string>(
                    "YOUTUBE HOSTFAKESPLIT ULTRA (ts + dupsid)",
                    "--wf-tcp=80,443,2053,2083,2087,2096,8443,12 --wf-udp=443,19294-19344,50000-50100,12 " +
                    "--filter-udp=443 --hostlist=\"{LISTS}list-general.txt\" --hostlist=\"{LISTS}list-google.txt\" --hostlist=\"{LISTS}list-general-user.txt\" --hostlist-exclude=\"{LISTS}list-exclude.txt\" --hostlist-exclude=\"{LISTS}list-exclude-user.txt\" --ipset-exclude=\"{LISTS}ipset-exclude.txt\" --ipset-exclude=\"{LISTS}ipset-exclude-user.txt\" " +
                    "--dpi-desync=fake --dpi-desync-repeats=11 --dpi-desync-fake-quic=\"{BIN}quic_initial_www_google_com.bin\" --new " +
                    "--filter-udp=19294-19344,50000-50100 --filter-l7=discord,stun --dpi-desync=fake --dpi-desync-fake-discord=\"{BIN}ACTIVE_DISCORD_UDP.bin\" --dpi-desync-fake-stun=\"{BIN}ACTIVE_DISCORD_UDP.bin\" --dpi-desync-repeats=6 --new " +
                    "--filter-tcp=2053,2083,2087,2096,8443 --hostlist-domains=discord.media --dpi-desync=fake,multisplit --dpi-desync-split-seqovl=681 --dpi-desync-split-pos=1 --dpi-desync-fooling=ts --dpi-desync-repeats=7 --dpi-desync-split-seqovl-pattern=\"{BIN}tls_clienthello_www_google_com.bin\" --dpi-desync-fake-tls=\"{BIN}tls_clienthello_www_google_com.bin\" --new " +
                    "--filter-tcp=443 --hostlist=\"{LISTS}list-google.txt\" --ip-id=zero --dpi-desync=fake,hostfakesplit --dpi-desync-fooling=ts --dpi-desync-repeats=6 --dpi-desync-hostfakesplit-mod=host=www.google.com,altorder=1 --dpi-desync-fake-tls=\"{BIN}tls_clienthello_www_google_com.bin\" --dpi-desync-fake-tls-mod=rnd,dupsid,sni=www.google.com --new " +
                    "--filter-tcp=80,443 --hostlist=\"{LISTS}list-general.txt\" --hostlist=\"{LISTS}list-general-user.txt\" --hostlist-exclude=\"{LISTS}list-exclude.txt\" --hostlist-exclude=\"{LISTS}list-exclude-user.txt\" --ipset-exclude=\"{LISTS}ipset-exclude.txt\" --ipset-exclude=\"{LISTS}ipset-exclude-user.txt\" " +
                    "--dpi-desync=fake,hostfakesplit --dpi-desync-fooling=ts --dpi-desync-repeats=6 --dpi-desync-hostfakesplit-mod=host=www.google.com,altorder=1 --dpi-desync-fake-tls=\"{BIN}tls_clienthello_www_google_com.bin\" --dpi-desync-fake-tls-mod=rnd,dupsid,sni=www.google.com"),
                new KeyValuePair<string, string>(
                    "YOUTUBE FAKE-DISORDER ULTRA (ts + badseq)",
                    "--wf-tcp=80,443,2053,2083,2087,2096,8443,12 --wf-udp=443,19294-19344,50000-50100,12 " +
                    "--filter-udp=443 --hostlist=\"{LISTS}list-general.txt\" --hostlist=\"{LISTS}list-google.txt\" --hostlist=\"{LISTS}list-general-user.txt\" --hostlist-exclude=\"{LISTS}list-exclude.txt\" --hostlist-exclude=\"{LISTS}list-exclude-user.txt\" --ipset-exclude=\"{LISTS}ipset-exclude.txt\" --ipset-exclude=\"{LISTS}ipset-exclude-user.txt\" " +
                    "--dpi-desync=fake --dpi-desync-repeats=11 --dpi-desync-fake-quic=\"{BIN}quic_initial_www_google_com.bin\" --new " +
                    "--filter-udp=19294-19344,50000-50100 --filter-l7=discord,stun --dpi-desync=fake --dpi-desync-fake-discord=\"{BIN}ACTIVE_DISCORD_UDP.bin\" --dpi-desync-fake-stun=\"{BIN}ACTIVE_DISCORD_UDP.bin\" --dpi-desync-repeats=6 --new " +
                    "--filter-tcp=2053,2083,2087,2096,8443 --hostlist-domains=discord.media --dpi-desync=fake,multisplit --dpi-desync-split-seqovl=681 --dpi-desync-split-pos=1 --dpi-desync-fooling=ts --dpi-desync-repeats=7 --dpi-desync-split-seqovl-pattern=\"{BIN}tls_clienthello_www_google_com.bin\" --dpi-desync-fake-tls=\"{BIN}tls_clienthello_www_google_com.bin\" --new " +
                    "--filter-tcp=443 --hostlist=\"{LISTS}list-google.txt\" --ip-id=zero --dpi-desync=fake,multidisorder --dpi-desync-split-pos=1,sniext+1,midsld --dpi-desync-fooling=ts,badseq --dpi-desync-badseq-increment=2 --dpi-desync-repeats=11 --dpi-desync-fake-tls=\"{BIN}tls_clienthello_www_google_com.bin\" --dpi-desync-fake-tls-mod=rnd,dupsid,sni=www.google.com --new " +
                    "--filter-tcp=80,443 --hostlist=\"{LISTS}list-general.txt\" --hostlist=\"{LISTS}list-general-user.txt\" --hostlist-exclude=\"{LISTS}list-exclude.txt\" --hostlist-exclude=\"{LISTS}list-exclude-user.txt\" --ipset-exclude=\"{LISTS}ipset-exclude.txt\" --ipset-exclude=\"{LISTS}ipset-exclude-user.txt\" " +
                    "--dpi-desync=fake,multidisorder --dpi-desync-split-pos=1,sniext+1,midsld --dpi-desync-fooling=ts,badseq --dpi-desync-badseq-increment=2 --dpi-desync-repeats=11 --dpi-desync-fake-tls=\"{BIN}tls_clienthello_www_google_com.bin\" --dpi-desync-fake-tls-mod=rnd,dupsid,sni=www.google.com")
            };
            foreach (var cp in customPresets)
            {
                dict[cp.Key] = cp.Value;
                names.Add(cp.Key);
            }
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

        public static bool IsApexRunning()
        {
            return NetworkFixerService.IsProcessRunning("r5apex") ||
                   NetworkFixerService.IsProcessRunning("r5apex_dx12");
        }

        public static bool IsRunning()
        {
            return NetworkFixerService.IsProcessRunning("winws");
        }

        public static string BuildPresetArguments(string presetName, string bin, string lists)
        {
            EnsurePresetsLoaded(false);

            string template = null;
            if (_presetArgsCache != null && !string.IsNullOrEmpty(presetName))
            {
                _presetArgsCache.TryGetValue(presetName, out template);
                if (template == null)
                {
                    // Fuzzy match for renamed preset titles from older configs
                    foreach (var kv in _presetArgsCache)
                    {
                        if (kv.Key.IndexOf(presetName, StringComparison.OrdinalIgnoreCase) >= 0 ||
                            presetName.IndexOf(kv.Key.Split(' ')[0], StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            template = kv.Value;
                            break;
                        }
                    }
                }
            }

            if (template == null && _presetArgsCache != null && _loadedPresetNames != null && _loadedPresetNames.Length > 0)
            {
                _presetArgsCache.TryGetValue(_loadedPresetNames[0], out template);
            }

            if (!string.IsNullOrEmpty(template))
            {
                string resolved = template.Replace("{BIN}", bin).Replace("{LISTS}", lists);
                // Ensure YouTube / googlevideo QUIC (UDP 443 / filter-l7=quic) is covered by winws instead of being skipped when ipset-all.txt is empty
                string googleHostArg = "--hostlist=\"" + lists + "list-google.txt\"";
                string[] quicTargets =
                {
                    "--filter-udp=443 --hostlist=\"" + lists + "list-general.txt\"",
                    "--filter-l7=quic --hostlist=\"" + lists + "list-general.txt\""
                };
                foreach (string quicTarget in quicTargets)
                {
                    int qIdx = resolved.IndexOf(quicTarget, StringComparison.OrdinalIgnoreCase);
                    if (qIdx >= 0)
                    {
                        int nextNew = resolved.IndexOf("--new", qIdx, StringComparison.OrdinalIgnoreCase);
                        string quicBlock = nextNew > qIdx ? resolved.Substring(qIdx, nextNew - qIdx) : resolved.Substring(qIdx);
                        if (quicBlock.IndexOf("list-google.txt", StringComparison.OrdinalIgnoreCase) < 0)
                        {
                            resolved = resolved.Substring(0, qIdx) + quicTarget + " " + googleHostArg + resolved.Substring(qIdx + quicTarget.Length);
                        }
                    }
                }
                return resolved;
            }

            return string.Format(
                "--wf-tcp=80,443,2053,2083,2087,2096,8443,12 --wf-udp=443,19294-19344,50000-50100,12 " +
                "--filter-udp=443 --hostlist=\"{0}list-general.txt\" --hostlist=\"{0}list-google.txt\" --hostlist-exclude=\"{0}list-exclude.txt\" --ipset-exclude=\"{0}ipset-exclude.txt\" " +
                "--dpi-desync=fake --dpi-desync-repeats=11 --dpi-desync-fake-quic=\"{1}quic_initial_www_google_com.bin\" --new " +
                "--filter-udp=19294-19344,50000-50100 --filter-l7=discord,stun --dpi-desync=fake --dpi-desync-fake-discord=\"{1}ACTIVE_DISCORD_UDP.bin\" --dpi-desync-fake-stun=\"{1}ACTIVE_DISCORD_UDP.bin\" --dpi-desync-repeats=6 --new " +
                "--filter-tcp=80,443,8443 --hostlist=\"{0}list-general.txt\" --hostlist-exclude=\"{0}list-exclude.txt\" --ipset-exclude=\"{0}ipset-exclude.txt\" " +
                "--dpi-desync=fake,multidisorder --dpi-desync-split-pos=1,midsld --dpi-desync-repeats=11 --dpi-desync-fooling=badseq --dpi-desync-fake-tls=0x00000000 --dpi-desync-fake-tls=! --dpi-desync-fake-tls-mod=rnd,dupsid,sni=www.google.com",
                lists, bin);
        }

        public static void Start(string presetName)
        {
            lock (StartLock)
            {
                string root = EnsureExtracted();
                Stop();

                string resolvedName = string.IsNullOrWhiteSpace(presetName) ? BuiltInPresets[0] : presetName;
                string bin = Path.Combine(root, "bin") + "\\";
                string lists = Path.Combine(root, "lists") + "\\";
                string winwsExe = Path.Combine(bin, "winws.exe");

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

                _winwsProcess = Process.Start(psi);
                if (_winwsProcess != null)
                {
                    _winwsProcess.WaitForExit(250);
                    if (_winwsProcess.HasExited)
                    {
                        int exitCode = _winwsProcess.ExitCode;
                        try { _winwsProcess.Dispose(); } catch { }
                        _winwsProcess = null;
                        LoggerService.Warn(string.Format("winws.exe завершился сразу после запуска (код {0}) для стратегии: {1}", exitCode, resolvedName));
                        throw new InvalidOperationException("DPI-движок завершился сразу после запуска (код " + exitCode + ").");
                    }
                }

                _activePresetName = resolvedName;
                LoggerService.Success("Встроенный DPI-движок (YouTube + Discord + голос UDP) запущен: " + resolvedName);
            }
        }

        public static void Stop()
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

            if (NetworkFixerService.IsAdministrator())
            {
                NetworkFixerService.StopAllWinDivertConflicts();
            }
            else
            {
                NetworkFixerService.KillProcessesByName("winws");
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
                Timeout = TimeSpan.FromMilliseconds(3500)
            };
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) Discord/1.0");
            return client;
        }

        public static async Task<DpiProbeScore> ProbeDiscordAndYouTubeDirectAsync(CancellationToken ct)
        {
            var score = new DpiProbeScore();
            Task<bool> tDiscordApi = ProbeSingleUrlAsync(DirectProbeHttp, "https://discord.com/api/v9/experiments", ct);
            Task<bool> tDiscordGw = ProbeSingleUrlAsync(DirectProbeHttp, "https://gateway.discord.gg/", ct);
            Task<bool> tYtWeb = ProbeSingleUrlAsync(DirectProbeHttp, "https://www.youtube.com/generate_204", ct);
            Task<bool> tYtApi = ProbeSingleUrlAsync(DirectProbeHttp, "https://youtubei.googleapis.com/generate_204", ct);
            Task<bool> tYtVideo = ProbeSingleUrlAsync(DirectProbeHttp, "https://redirector.googlevideo.com/generate_204", ct);
            Task<bool> tYtMedia = ProbeBodyDownloadAsync(DirectProbeHttp, "https://i.ytimg.com/vi/dQw4w9WgXcQ/hqdefault.jpg", 10000, ct);

            await Task.WhenAll(tDiscordApi, tDiscordGw, tYtWeb, tYtApi, tYtVideo, tYtMedia).ConfigureAwait(false);
            score.DiscordApiOk = tDiscordApi.Result;
            score.DiscordGatewayOk = tDiscordGw.Result;
            score.YouTubeOk = tYtWeb.Result && tYtApi.Result && tYtVideo.Result && tYtMedia.Result;
            return score;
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

        private static async Task<bool> ProbeSingleUrlAsync(HttpClient http, string url, CancellationToken ct)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    using (var req = new HttpRequestMessage(HttpMethod.Head, url))
                    {
                        // Force a fresh connection per probe so preset-switching never gets false positives from pooled keep-alive sockets
                        req.Headers.ConnectionClose = true;
                        using (var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                        {
                            int code = (int)resp.StatusCode;
                            if (code >= 200 && code < 500)
                                return true;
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

        public static async Task<PresetAutoSearchResult> AutoFindWorkingPresetAsync(
            string currentPreset,
            Action<string> onAttemptPreset,
            CancellationToken ct)
        {
            var result = new PresetAutoSearchResult
            {
                FoundFull = false,
                SelectedPreset = currentPreset,
                BestScore = new DpiProbeScore()
            };

            string[] allPresets = BuiltInPresets;
            var ordered = new List<string>();
            if (!string.IsNullOrWhiteSpace(currentPreset))
                ordered.Add(currentPreset);
            foreach (string p in allPresets)
            {
                if (!ordered.Contains(p))
                    ordered.Add(p);
            }

            string bestPreset = ordered[0];
            DpiProbeScore bestScore = new DpiProbeScore();

            for (int i = 0; i < ordered.Count; i++)
            {
                if (ct.IsCancellationRequested || IsApexRunning())
                    break;

                string preset = ordered[i];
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

                // Wait for WinDivert filter initialization
                await Task.Delay(1000, ct).ConfigureAwait(false);
                DpiProbeScore sc = await ProbeDiscordAndYouTubeDirectAsync(ct).ConfigureAwait(false);

                LoggerService.Info(string.Format(
                    "Тест стратегии [{0}]: Discord API={1}, Discord GW={2}, YouTube={3} ({4}/3)",
                    preset,
                    sc.DiscordApiOk ? "OK" : "FAIL",
                    sc.DiscordGatewayOk ? "OK" : "FAIL",
                    sc.YouTubeOk ? "OK" : "FAIL",
                    sc.Score));

                if (sc.Score > bestScore.Score)
                {
                    bestScore = sc;
                    bestPreset = preset;
                }

                if (sc.AllOk)
                {
                    result.FoundFull = true;
                    result.SelectedPreset = preset;
                    result.BestScore = sc;
                    return result;
                }
            }

            // Apply best partial strategy if any worked, otherwise restore caller's original preset
            if (!ct.IsCancellationRequested && !IsApexRunning())
            {
                string restoreTarget = bestScore.Score > 0 ? bestPreset : currentPreset;
                if (!string.IsNullOrWhiteSpace(restoreTarget) && !string.Equals(_activePresetName, restoreTarget, StringComparison.OrdinalIgnoreCase))
                {
                    try { Start(restoreTarget); } catch { }
                }
            }

            result.FoundFull = bestScore.AllDiscordOk;
            result.SelectedPreset = bestPreset;
            result.BestScore = bestScore;
            return result;
        }
    }
}
