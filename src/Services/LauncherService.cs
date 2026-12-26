using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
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
                            }
                            if (cfg.ConfigVersion < 4)
                            {
                                cfg.EnablePopularSites = true;
                                cfg.ConfigVersion = 4;
                            }
                            if (cfg.ConfigVersion < 5)
                            {
                                cfg.AutoRefreshAlternativesHourly = true;
                                cfg.ConfigVersion = 5;
                            }
                            if (cfg.ConfigVersion < 6)
                            {
                                cfg.DisableBrowserQuic = true;
                                cfg.ConfigVersion = 6;
                            }
                            if (cfg.ConfigVersion < 14)
                            {
                                if (string.IsNullOrWhiteSpace(cfg.BuiltInDpiPreset)) cfg.BuiltInDpiPreset = "ALT14 (v2)";
                                if (string.IsNullOrWhiteSpace(cfg.YoutubeWsMode)) cfg.YoutubeWsMode = "ws-4k";
                                cfg.ConfigVersion = 14;
                                SaveConfig(cfg);
                            }
                            if (cfg.ConfigVersion < 15)
                            {
                                cfg.EnableGameFilterUdp = true;
                                cfg.ConfigVersion = 15;
                                SaveConfig(cfg);
                            }
                            return cfg;
                        }
                    }
                }
                catch (UnauthorizedAccessException ex)
                {
                    LoggerService.Warn("Нет доступа к config.json: " + ex.Message);
                }
                catch (IOException ex)
                {
                    LoggerService.Warn("Ошибка чтения config.json: " + ex.Message);
                }
                catch (Exception ex)
                {
                    LoggerService.Warn("Повреждённый config.json (" + ex.Message + ") — сохраняем резервную копию.");
                    try
                    {
                        string corruptBak = ConfigPath + ".corrupt";
                        if (File.Exists(ConfigPath) && !File.Exists(corruptBak))
                            File.Copy(ConfigPath, corruptBak, false);
                    }
                    catch { }
                }
                return new AppConfig();
            }
        }

        public static bool SaveConfig(AppConfig config)
        {
            lock (ConfigSync)
            {
                try
                {
                    if (config != null && config.ConfigVersion < 14)
                        config.ConfigVersion = 14;
                    if (!Directory.Exists(ConfigDir))
                        Directory.CreateDirectory(ConfigDir);
                    var serializer = new JavaScriptSerializer();
                    string json = serializer.Serialize(config);
                    string tmpPath = ConfigPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        File.WriteAllText(tmpPath, json, new UTF8Encoding(false));
                        if (File.Exists(ConfigPath)) File.Replace(tmpPath, ConfigPath, null);
                        else File.Move(tmpPath, ConfigPath);
                        return true;
                    }
                    finally { try { File.Delete(tmpPath); } catch { } }
                }
                catch (Exception ex)
                {
                    LoggerService.Warn("Не удалось сохранить настройки: " + ex.Message);
                    return false;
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
            if (!SaveConfig(fresh))
                LoggerService.Warn("Сброс настроек выполнен только в памяти — запись на диск не удалась.");
            return fresh;
        }

        internal static bool IsDirectoryAdminProtected(string dirPath)
        {
            if (string.IsNullOrWhiteSpace(dirPath) || !Directory.Exists(dirPath))
                return false;
            try
            {
                string full = Path.GetFullPath(dirPath);
                if (!UpdateService.IsProtectedInstallDir(full))
                    return false;

                // Reject reparse points along the directory chain
                DirectoryInfo cur = new DirectoryInfo(full);
                while (cur != null)
                {
                    if ((cur.Attributes & FileAttributes.ReparsePoint) != 0)
                        return false;
                    cur = cur.Parent;
                }

                var acl = Directory.GetAccessControl(full);
                var rules = acl.GetAccessRules(true, true, typeof(SecurityIdentifier));
                var nonAdminSids = new[]
                {
                    new SecurityIdentifier(WellKnownSidType.WorldSid, null),
                    new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
                    new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null)
                };
                const FileSystemRights unsafeRights =
                    FileSystemRights.WriteData |
                    FileSystemRights.AppendData |
                    FileSystemRights.WriteExtendedAttributes |
                    FileSystemRights.WriteAttributes |
                    FileSystemRights.DeleteSubdirectoriesAndFiles |
                    FileSystemRights.Delete |
                    FileSystemRights.ChangePermissions |
                    FileSystemRights.TakeOwnership;

                foreach (FileSystemAccessRule rule in rules)
                {
                    if (rule.AccessControlType != AccessControlType.Allow)
                        continue;
                    var sid = rule.IdentityReference as SecurityIdentifier;
                    if (sid == null) continue;
                    foreach (var badSid in nonAdminSids)
                    {
                        if (sid.Equals(badSid) && (rule.FileSystemRights & unsafeRights) != 0)
                            return false;
                    }
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static void ApplyWindowsAutostart(bool enable)
        {
            const string taskName = "ApexConnect_AutoStart";
            const string runRegPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
            string schtasksExe = Path.Combine(Environment.SystemDirectory, "schtasks.exe");
            try
            {
                string exePath = Path.GetFullPath(System.Reflection.Assembly.GetExecutingAssembly().Location);
                string exeDir = Path.GetDirectoryName(exePath) ?? "";
                if (enable)
                {
                    bool taskOk = false;
                    if (NetworkFixerService.IsAdministrator() && IsDirectoryAdminProtected(exeDir))
                    {
                        try
                        {
                            string schArgs = string.Format(
                                "/Create /TN \"{0}\" /TR \"\\\"{1}\\\" --minimized\" /SC ONLOGON /RL HIGHEST /F",
                                taskName, exePath);
                            var psi = new ProcessStartInfo
                            {
                                FileName = schtasksExe,
                                Arguments = schArgs,
                                WorkingDirectory = Environment.SystemDirectory,
                                UseShellExecute = false,
                                CreateNoWindow = true
                            };
                            using (var p = Process.Start(psi))
                            {
                                if (p != null)
                                {
                                    if (!p.WaitForExit(4000))
                                    {
                                        try { p.Kill(); p.WaitForExit(1500); } catch { }
                                    }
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
                            FileName = schtasksExe,
                            Arguments = string.Format("/Delete /TN \"{0}\" /F", taskName),
                            WorkingDirectory = Environment.SystemDirectory,
                            UseShellExecute = false,
                            CreateNoWindow = true
                        };
                        using (var p = Process.Start(psi))
                        {
                            if (p != null)
                            {
                                if (!p.WaitForExit(3000))
                                {
                                    try { p.Kill(); p.WaitForExit(1500); } catch { }
                                }
                                if (p.HasExited && p.ExitCode != 0 && !NetworkFixerService.IsAdministrator())
                                    LoggerService.Warn("Для удаления задачи автозапуска Планировщика Windows требуются права администратора.");
                            }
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
                EmbeddedZapretEngine.Stop(true);
            }

            if (NetworkFixerService.IsAdministrator())
            {
                var conflicts = DiagnosticsService.ScanJavelinAndSystemConflicts();
                foreach (var c in conflicts)
                {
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

            // TelegramWsProxy implements obfuscated2 (dd), not Fake-TLS (ee).
            // Only strip dd/ee prefix when length indicates a prefixed secret (>=34 hex chars),
            // so a random 32-hex key starting with "dd" or "ee" is never truncated and reset.
            if (clean.Length == 34 && clean.StartsWith("dd"))
            {
                clean = clean.Substring(2);
            }
            else if (clean.Length >= 34 && clean.StartsWith("ee"))
            {
                clean = clean.Substring(2, 32);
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

            if (!validHex)
                return "dd" + defaultSecret;
            return "dd" + clean;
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

        private static Version ParseDiscordAppVersion(string dirPath)
        {
            string name = Path.GetFileName(dirPath) ?? "";
            if (name.StartsWith("app-", StringComparison.OrdinalIgnoreCase))
            {
                Version v;
                if (Version.TryParse(name.Substring(4), out v))
                    return v;
            }
            return new Version(0, 0);
        }

        private static bool TryLaunchViaExplorerShell(string exePath, string args, string workDir)
        {
            object shellWindows = null;
            object desktop = null;
            object doc = null;
            object app = null;
            try
            {
                Type swType = Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"));
                if (swType == null) return false;
                shellWindows = Activator.CreateInstance(swType);
                if (shellWindows == null) return false;

                // FindWindowSW(CSIDL_DESKTOP=0, empty, SWC_DESKTOP=8, out hwnd, SWFO_NEEDDISPATCH=1)
                object[] findArgs = new object[] { 0, Type.Missing, 8, 0, 1 };
                var mods = new ParameterModifier(5);
                mods[3] = true;
                desktop = swType.InvokeMember("FindWindowSW", BindingFlags.InvokeMethod, null, shellWindows, findArgs, new[] { mods }, null, null);
                if (desktop == null) return false;

                doc = desktop.GetType().InvokeMember("Document", BindingFlags.GetProperty, null, desktop, null);
                if (doc == null) return false;

                app = doc.GetType().InvokeMember("Application", BindingFlags.GetProperty, null, doc, null);
                if (app == null) return false;

                app.GetType().InvokeMember("ShellExecute", BindingFlags.InvokeMethod, null, app,
                    new object[] { exePath, args ?? "", workDir ?? "", "open", 1 });
                return true;
            }
            catch (Exception ex)
            {
                LoggerService.Warn("Запуск Discord от обычного пользователя через Explorer не удался: " + ex.Message);
                return false;
            }
            finally
            {
                try { if (app != null) System.Runtime.InteropServices.Marshal.ReleaseComObject(app); } catch { }
                try { if (doc != null) System.Runtime.InteropServices.Marshal.ReleaseComObject(doc); } catch { }
                try { if (desktop != null) System.Runtime.InteropServices.Marshal.ReleaseComObject(desktop); } catch { }
                try { if (shellWindows != null) System.Runtime.InteropServices.Marshal.ReleaseComObject(shellWindows); } catch { }
            }
        }

        private static void KillProcessesInDirCurrentSession(string procName, string canonicalDir)
        {
            int currentSession = -1;
            try { using (var cur = Process.GetCurrentProcess()) { currentSession = cur.SessionId; } } catch { }
            Process[] procs = null;
            try
            {
                procs = Process.GetProcessesByName(procName);
                foreach (var p in procs)
                {
                    try
                    {
                        if (currentSession >= 0 && p.SessionId != currentSession)
                            continue;
                        string path = p.MainModule != null ? p.MainModule.FileName : null;
                        if (string.IsNullOrEmpty(path))
                            continue;
                        string procDir = Path.GetDirectoryName(path) ?? "";
                        if (!UpdateService.IsPathInsideDirectory(procDir, canonicalDir))
                            continue;
                        if (!p.HasExited)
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
                {
                    foreach (var p in procs) { try { p.Dispose(); } catch { } }
                }
            }
        }

        public static bool TryLaunchDiscord(bool useBuiltInDpiEngine, int proxyPort)
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string discordDir = Path.GetFullPath(Path.Combine(local, "Discord"));
            if (!Directory.Exists(discordDir))
                return false;

            string discordUpdate = Path.Combine(discordDir, "Update.exe");
            string directExe = null;
            try
            {
                string[] appDirs = Directory.GetDirectories(discordDir, "app-*");
                Array.Sort(appDirs, (a, b) => ParseDiscordAppVersion(a).CompareTo(ParseDiscordAppVersion(b)));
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

            KillProcessesInDirCurrentSession("Discord", discordDir);
            KillProcessesInDirCurrentSession("Update", discordDir);

            EnsureDiscordSkipHostUpdate();

            bool isElevated = NetworkFixerService.IsAdministrator();

            if (useBuiltInDpiEngine)
            {
                if (!string.IsNullOrEmpty(directExe))
                {
                    if (!NetworkFixerService.VerifyAuthenticodeSignature(directExe, "Discord"))
                    {
                        LoggerService.Warn("Цифровая подпись Discord.exe не прошла проверку — запуск отменён.");
                        return false;
                    }
                    string workDir = Path.GetDirectoryName(directExe);
                    if (isElevated)
                    {
                        if (!TryLaunchViaExplorerShell(directExe, "--disable-quic", workDir))
                            return false;
                    }
                    else
                    {
                        using (Process p = Process.Start(new ProcessStartInfo
                        {
                            FileName = directExe,
                            Arguments = "--disable-quic",
                            WorkingDirectory = workDir,
                            UseShellExecute = false
                        })) { }
                    }
                    LoggerService.Success("Discord запущен напрямую (--disable-quic + встроенный DPI-движок).");
                    return true;
                }

                if (File.Exists(discordUpdate))
                {
                    if (!NetworkFixerService.VerifyAuthenticodeSignature(discordUpdate, "Discord"))
                    {
                        LoggerService.Warn("Цифровая подпись Discord Update.exe не прошла проверку — запуск отменён.");
                        return false;
                    }
                    if (isElevated)
                    {
                        if (!TryLaunchViaExplorerShell(discordUpdate, "--processStart Discord.exe", discordDir))
                            return false;
                    }
                    else
                    {
                        using (Process p = Process.Start(new ProcessStartInfo
                        {
                            FileName = discordUpdate,
                            Arguments = "--processStart Discord.exe",
                            WorkingDirectory = discordDir,
                            UseShellExecute = true
                        })) { }
                    }
                    LoggerService.Success("Discord перезапущен напрямую (через встроенный DPI-движок, с голосом UDP).");
                    return true;
                }
            }

            if (!string.IsNullOrEmpty(directExe))
            {
                if (!NetworkFixerService.VerifyAuthenticodeSignature(directExe, "Discord"))
                {
                    LoggerService.Warn("Цифровая подпись Discord.exe не прошла проверку — запуск отменён.");
                    return false;
                }
                string args = string.Format("--proxy-server=http://127.0.0.1:{0} --disable-quic --proxy-bypass-list=<-loopback>", proxyPort);
                string workDir = Path.GetDirectoryName(directExe);
                if (isElevated)
                {
                    if (!TryLaunchViaExplorerShell(directExe, args, workDir))
                        return false;
                }
                else
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = directExe,
                        Arguments = args,
                        WorkingDirectory = workDir,
                        UseShellExecute = false
                    };
                    psi.EnvironmentVariables["HTTPS_PROXY"] = string.Format("http://127.0.0.1:{0}", proxyPort);
                    psi.EnvironmentVariables["HTTP_PROXY"] = string.Format("http://127.0.0.1:{0}", proxyPort);
                    using (Process p = Process.Start(psi)) { }
                }
                LoggerService.Success(string.Format("Discord запущен через прокси 127.0.0.1:{0}.", proxyPort));
                return true;
            }

            return false;
        }

        public static void EnsureDiscordSkipHostUpdate()
        {
            string settingsPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "discord",
                "settings.json");
            string dir = Path.GetDirectoryName(settingsPath);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
                return;

            string tmpPath = settingsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                var serializer = new JavaScriptSerializer();
                Dictionary<string, object> dict = null;
                if (File.Exists(settingsPath))
                {
                    string json = File.ReadAllText(settingsPath, Encoding.UTF8);
                    dict = serializer.Deserialize<Dictionary<string, object>>(json);
                }
                if (dict == null)
                    dict = new Dictionary<string, object>();

                dict["SKIP_HOST_UPDATE"] = true;
                File.WriteAllText(tmpPath, serializer.Serialize(dict), new UTF8Encoding(false));
                if (File.Exists(settingsPath))
                    File.Replace(tmpPath, settingsPath, null);
                else
                    File.Move(tmpPath, settingsPath);
            }
            catch (Exception ex)
            {
                LoggerService.Warn("Не удалось обновить settings.json Discord: " + ex.Message);
            }
            finally
            {
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            }
        }
    }
}
