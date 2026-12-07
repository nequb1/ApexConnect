using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Web.Script.Serialization;
using ApexConnect.Models;

namespace ApexConnect.Services
{
    public static class LauncherService
    {
        private static readonly string ConfigDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ApexConnect");
        private static readonly string ConfigPath = Path.Combine(ConfigDir, "config.json");
        private static readonly object ConfigSync = new object();

        public static AppConfig LoadConfig()
        {
            lock (ConfigSync)
            {
                try
                {
                    if (File.Exists(ConfigPath))
                    {
                        string json = File.ReadAllText(ConfigPath);
                        var serializer = new JavaScriptSerializer();
                        var cfg = serializer.Deserialize<AppConfig>(json);
                        if (cfg != null)
                        {
                            bool hasVersion = json.IndexOf("\"ConfigVersion\"", StringComparison.OrdinalIgnoreCase) >= 0;
                            if (!hasVersion || cfg.ConfigVersion < 2)
                            {
                                cfg.AutoPauseZapretForApex = false;
                                cfg.ConfigVersion = 2;
                            }
                            if (cfg.ConfigVersion < 3)
                            {
                                cfg.AutoStartWithWindows = true;
                                cfg.MinimizeToTrayOnClose = true;
                                cfg.ConfigVersion = 3;
                                SaveConfig(cfg);
                            }
                            if (cfg.ConfigVersion < 4)
                            {
                                cfg.EnablePopularSites = true;
                                cfg.ConfigVersion = 4;
                                SaveConfig(cfg);
                            }
                            if (cfg.ConfigVersion < 5)
                            {
                                cfg.AutoRefreshAlternativesHourly = true;
                                cfg.ConfigVersion = 5;
                                SaveConfig(cfg);
                            }
                            if (cfg.ConfigVersion < 6)
                            {
                                cfg.DisableBrowserQuic = true;
                                cfg.ConfigVersion = 6;
                                SaveConfig(cfg);
                            }
                            if (cfg.ConfigVersion < 10)
                            {
                                cfg.BuiltInDpiPreset = "HYBRID: ALT4 (fake + multisplit + badseq 1000) || FAKE TLS AUTO (Рекомендуемый)";
                                cfg.ConfigVersion = 10;
                                SaveConfig(cfg);
                            }
                            if (cfg.ConfigVersion < 11)
                            {
                                // v3.0.1: GooglevideoWS (wssize + first-retry RST) caused YouTube spinner; full-speed FAKE TLS by default
                                cfg.YoutubeWsMode = "disabled";
                                cfg.ConfigVersion = 11;
                                SaveConfig(cfg);
                            }
                            if (cfg.ConfigVersion < 12)
                            {
                                // v3.0.2: Chrome 145+ forces 1800B X25519MLKEM768; ALT14 (v2) + ws-fake passes both local & external googlevideo.com nodes
                                cfg.BuiltInDpiPreset = "ALT14 (v2)";
                                cfg.YoutubeWsMode = "ws-fake";
                                cfg.ConfigVersion = 12;
                                SaveConfig(cfg);
                            }
                            if (cfg.ConfigVersion < 13)
                            {
                                // v3.0.5: ws-4k (native 16MB TCP window + wsize=1 + tcp_ts_up + fake_default_tls + 3600s ipcache) = 3x faster 4K60
                                cfg.YoutubeWsMode = "ws-4k";
                                cfg.ConfigVersion = 13;
                                SaveConfig(cfg);
                            }
                            return cfg;
                        }
                    }
                }
                catch { }
                return new AppConfig();
            }
        }

        public static void SaveConfig(AppConfig config)
        {
            lock (ConfigSync)
            {
                try
                {
                    if (config != null && config.ConfigVersion < 13)
                        config.ConfigVersion = 13;
                    if (!Directory.Exists(ConfigDir))
                        Directory.CreateDirectory(ConfigDir);
                    var serializer = new JavaScriptSerializer();
                    string json = serializer.Serialize(config);
                    string tmpPath = ConfigPath + ".tmp";
                    File.WriteAllText(tmpPath, json, new System.Text.UTF8Encoding(false));
                    File.Copy(tmpPath, ConfigPath, true);
                    try { File.Delete(tmpPath); } catch { }
                }
                catch (Exception ex)
                {
                    LoggerService.Warn("Не удалось сохранить настройки: " + ex.Message);
                }
            }
        }

        public static string GetDataDirectory()
        {
            return ConfigDir;
        }

        public static AppConfig ResetConfigToDefaults()
        {
            var fresh = new AppConfig();
            SaveConfig(fresh);
            return fresh;
        }

        public static void ApplyWindowsAutostart(bool enable)
        {
            const string taskName = "ApexConnect_AutoStart";
            const string runRegPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
            try
            {
                string exePath = System.Reflection.Assembly.GetExecutingAssembly().Location;
                if (enable)
                {
                    bool taskOk = false;
                    if (NetworkFixerService.IsAdministrator())
                    {
                        try
                        {
                            string schArgs = string.Format(
                                "/Create /TN \"{0}\" /TR \"\\\"{1}\\\" --minimized\" /SC ONLOGON /RL HIGHEST /F",
                                taskName, exePath);
                            var psi = new ProcessStartInfo
                            {
                                FileName = "schtasks.exe",
                                Arguments = schArgs,
                                UseShellExecute = false,
                                CreateNoWindow = true,
                                RedirectStandardOutput = true,
                                RedirectStandardError = true
                            };
                            using (var p = Process.Start(psi))
                            {
                                if (p != null)
                                {
                                    p.WaitForExit(4000);
                                    taskOk = p.HasExited && (p.ExitCode == 0);
                                }
                            }
                        }
                        catch { }
                    }

                    using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(runRegPath, true))
                    {
                        if (key != null)
                        {
                            if (taskOk)
                                key.DeleteValue("ApexConnect", false);
                            else
                                key.SetValue("ApexConnect", string.Format("\"{0}\" --minimized", exePath));
                        }
                    }
                }
                else
                {
                    try
                    {
                        var psi = new ProcessStartInfo
                        {
                            FileName = "schtasks.exe",
                            Arguments = string.Format("/Delete /TN \"{0}\" /F", taskName),
                            UseShellExecute = false,
                            CreateNoWindow = true
                        };
                        using (var p = Process.Start(psi))
                        {
                            if (p != null) p.WaitForExit(3000);
                        }
                    }
                    catch { }

                    using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(runRegPath, true))
                    {
                        if (key != null)
                            key.DeleteValue("ApexConnect", false);
                    }
                }
            }
            catch (Exception ex)
            {
                LoggerService.Warn("Автозапуск Windows: " + ex.Message);
            }
        }

        public static void LaunchApexViaSteam(SteamApexInfo steamInfo, AppConfig config, TlsFragmentProxy proxy, TelegramWsProxy tgWs)
        {
            if (steamInfo == null || !steamInfo.SteamFound)
                throw new InvalidOperationException("Steam не найден на этом компьютере.");

            if (config.AutoPauseZapretForApex)
            {
                EmbeddedZapretEngine.Stop();
            }

            if (NetworkFixerService.IsAdministrator())
            {
                var conflicts = DiagnosticsService.ScanJavelinAndSystemConflicts();
                foreach (var c in conflicts)
                {
                    bool isZapretOrWinDivert =
                        (c.TargetId != null && c.TargetId.IndexOf("WinDivert", StringComparison.OrdinalIgnoreCase) >= 0) ||
                        string.Equals(c.TargetId, "winws", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(c.TargetId, "zapret", StringComparison.OrdinalIgnoreCase);

                    if (!config.AutoPauseZapretForApex && isZapretOrWinDivert)
                        continue;

                    if (c.Type == "Driver/Service" || (c.Type == "Process" && c.TargetId != "vgtray"))
                    {
                        try { NetworkFixerService.FixConflict(c); } catch { }
                    }
                }
            }

            if (config.EnableUserModeDpiProxy && !proxy.IsRunning)
                proxy.Start(config);

            if (config.EnableTgWsProxy && !tgWs.IsRunning)
                tgWs.Start(config);

            NetworkFixerService.FlushDns();

            var argsList = new List<string>();
            if (config.SkipIntroVideo) argsList.Add("-novid");
            if (config.UseDx12) argsList.Add("-dx12");
            if (!string.IsNullOrWhiteSpace(config.ExtraLaunchArgs))
                argsList.Add(config.ExtraLaunchArgs.Trim());

            string gameArgs = string.Join(" ", argsList);

            if (steamInfo.IsSteamRunning)
            {
                string uri = "steam://run/1172470";
                if (!string.IsNullOrWhiteSpace(gameArgs))
                    uri += "//" + Uri.EscapeDataString(gameArgs);

                using (Process p = Process.Start(new ProcessStartInfo
                {
                    FileName = uri,
                    UseShellExecute = true
                })) { }
                LoggerService.Success("Отправлена команда запуска Apex Legends в Steam (" + (string.IsNullOrEmpty(gameArgs) ? "стандартные параметры" : gameArgs) + ").");
            }
            else
            {
                var psi = new ProcessStartInfo
                {
                    FileName = steamInfo.SteamExePath,
                    Arguments = string.IsNullOrWhiteSpace(gameArgs)
                        ? "-applaunch 1172470"
                        : string.Format("-applaunch 1172470 {0}", gameArgs),
                    UseShellExecute = false
                };

                using (Process p = Process.Start(psi)) { }
                LoggerService.Success("Запущен Steam с переходом в Apex Legends.");
            }
        }

        public static string NormalizeMtprotoSecret(string secretHex)
        {
            const string defaultSecret = "e667e2a08249e263573165bad243eca0";
            string clean = (secretHex ?? "").Trim().ToLowerInvariant();
            string prefix = "dd";
            if (clean.StartsWith("ee"))
            {
                prefix = "ee";
                clean = clean.Substring(2);
            }
            else if (clean.StartsWith("dd"))
            {
                clean = clean.Substring(2);
            }

            bool validHex = clean.Length == 32;
            if (validHex)
            {
                foreach (char ch in clean)
                {
                    if (!((ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f')))
                    {
                        validHex = false;
                        break;
                    }
                }
            }

            return prefix + (validHex ? clean : defaultSecret);
        }

        public static string BuildTelegramMtprotoUri(int port, string secretHex)
        {
            return string.Format("tg://proxy?server=127.0.0.1&port={0}&secret={1}", port, NormalizeMtprotoSecret(secretHex));
        }

        public static void OpenTelegramMtprotoSetup(int port, string secretHex)
        {
            string uri = BuildTelegramMtprotoUri(port, secretHex);
            using (Process p = Process.Start(new ProcessStartInfo
            {
                FileName = uri,
                UseShellExecute = true
            })) { }
            LoggerService.Success(string.Format("Открыто подключение TG WS Proxy в Telegram: 127.0.0.1:{0}", port));
        }

        public static void OpenTelegramSocksSetup(int proxyPort)
        {
            string uri = string.Format("tg://socks?server=127.0.0.1&port={0}", proxyPort);
            using (Process p = Process.Start(new ProcessStartInfo
            {
                FileName = uri,
                UseShellExecute = true
            })) { }
            LoggerService.Success("Открыта настройка локального SOCKS5-прокси в Telegram Desktop (" + uri + ").");
        }

        public static bool TryLaunchDiscord(bool useBuiltInDpiEngine, int proxyPort)
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string discordDir = Path.Combine(local, "Discord");
            if (!Directory.Exists(discordDir))
                return false;

            string discordUpdate = Path.Combine(discordDir, "Update.exe");
            string directExe = null;
            try
            {
                string[] appDirs = Directory.GetDirectories(discordDir, "app-*");
                Array.Sort(appDirs, StringComparer.OrdinalIgnoreCase);
                for (int i = appDirs.Length - 1; i >= 0; i--)
                {
                    string candidate = Path.Combine(appDirs[i], "Discord.exe");
                    if (File.Exists(candidate))
                    {
                        directExe = candidate;
                        break;
                    }
                }
            }
            catch { }

            if (string.IsNullOrEmpty(directExe) && (!useBuiltInDpiEngine || !File.Exists(discordUpdate)))
                return false;

            NetworkFixerService.KillProcessesByName("Discord");
            Process[] updates = Process.GetProcessesByName("Update");
            try
            {
                foreach (var p in updates)
                {
                    try
                    {
                        if (p.MainModule != null && p.MainModule.FileName.IndexOf("Discord", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            p.Kill();
                            p.WaitForExit(1500);
                        }
                    }
                    catch { }
                }
            }
            finally
            {
                foreach (var p in updates) { try { p.Dispose(); } catch { } }
            }

            EnsureDiscordSkipHostUpdate();

            if (useBuiltInDpiEngine)
            {
                if (!string.IsNullOrEmpty(directExe))
                {
                    using (Process p = Process.Start(new ProcessStartInfo
                    {
                        FileName = directExe,
                        Arguments = "--disable-quic",
                        WorkingDirectory = Path.GetDirectoryName(directExe),
                        UseShellExecute = false
                    })) { }
                    LoggerService.Success("Discord запущен напрямую (--disable-quic + встроенный DPI-движок).");
                    return true;
                }

                if (File.Exists(discordUpdate))
                {
                    using (Process p = Process.Start(new ProcessStartInfo
                    {
                        FileName = discordUpdate,
                        Arguments = "--processStart Discord.exe",
                        WorkingDirectory = discordDir,
                        UseShellExecute = true
                    })) { }
                    LoggerService.Success("Discord перезапущен напрямую (через встроенный DPI-движок, с голосом UDP).");
                    return true;
                }
            }

            if (!string.IsNullOrEmpty(directExe))
            {
                var psi = new ProcessStartInfo
                {
                    FileName = directExe,
                    Arguments = string.Format("--proxy-server=http://127.0.0.1:{0} --disable-quic --proxy-bypass-list=<-loopback>", proxyPort),
                    WorkingDirectory = Path.GetDirectoryName(directExe),
                    UseShellExecute = false
                };
                psi.EnvironmentVariables["HTTPS_PROXY"] = string.Format("http://127.0.0.1:{0}", proxyPort);
                psi.EnvironmentVariables["HTTP_PROXY"] = string.Format("http://127.0.0.1:{0}", proxyPort);
                using (Process p = Process.Start(psi)) { }
                LoggerService.Success(string.Format("Discord запущен через прокси 127.0.0.1:{0}.", proxyPort));
                return true;
            }

            return false;
        }

        public static void EnsureDiscordSkipHostUpdate()
        {
            try
            {
                string settingsPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "discord",
                    "settings.json");
                if (!Directory.Exists(Path.GetDirectoryName(settingsPath)))
                    return;

                var serializer = new JavaScriptSerializer();
                Dictionary<string, object> dict = null;
                if (File.Exists(settingsPath))
                {
                    string json = File.ReadAllText(settingsPath);
                    dict = serializer.Deserialize<Dictionary<string, object>>(json);
                }
                if (dict == null)
                    dict = new Dictionary<string, object>();

                dict["SKIP_HOST_UPDATE"] = true;
                string dir = Path.GetDirectoryName(settingsPath);
                if (!Directory.Exists(dir))
                    Directory.CreateDirectory(dir);
                File.WriteAllText(settingsPath, serializer.Serialize(dict));
            }
            catch { }
        }
    }
}
