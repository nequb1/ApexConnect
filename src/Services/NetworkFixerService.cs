using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Threading.Tasks;
using ApexConnect.Models;
using Microsoft.Win32;

namespace ApexConnect.Services
{
    public static class NetworkFixerService
    {
        private static readonly string HostsPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            @"drivers\etc\hosts");

        private const string BeginMarker = "# BEGIN APEXCONNECT";
        private const string EndMarker = "# END APEXCONNECT";

        private static readonly string[] ManagedHosts =
        {
            "stryder.respawn.com",
            "accounts.ea.com",
            "signin.ea.com",
            "gateway.ea.com",
            "sdk.split.io",
            "river.data.ea.com"
        };

        private static bool? _cachedIsAdmin;

        public static bool IsAdministrator()
        {
            if (_cachedIsAdmin.HasValue)
                return _cachedIsAdmin.Value;
            try
            {
                using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                {
                    var principal = new WindowsPrincipal(id);
                    bool val = principal.IsInRole(WindowsBuiltInRole.Administrator);
                    _cachedIsAdmin = val;
                    return val;
                }
            }
            catch
            {
                return false;
            }
        }

        public static List<NetworkAdapterInfo> GetActiveAdapters()
        {
            var list = new List<NetworkAdapterInfo>();
            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up)
                    continue;
                if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                    nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel)
                    continue;

                var props = nic.GetIPProperties();
                var dns = props.DnsAddresses
                    .Where(a => a.AddressFamily == AddressFamily.InterNetwork)
                    .Select(a => a.ToString())
                    .ToArray();

                list.Add(new NetworkAdapterInfo
                {
                    Name = nic.Name,
                    Description = nic.Description,
                    CurrentDns = dns.Length > 0 ? string.Join(", ", dns) : "Авто (DHCP)"
                });
            }
            return list;
        }

        public static void SetAdapterDns(string adapterName, string primaryDns, string secondaryDns)
        {
            if (string.IsNullOrWhiteSpace(adapterName))
                throw new ArgumentException("Адаптер не выбран.");

            if (string.IsNullOrWhiteSpace(primaryDns))
            {
                RunNetsh(string.Format("interface ipv4 set dns name=\"{0}\" source=dhcp", adapterName));
                LoggerService.Success(string.Format("DNS для '{0}' сброшен на автоматический (DHCP).", adapterName));
            }
            else
            {
                RunNetsh(string.Format("interface ipv4 set dns name=\"{0}\" static {1} primary", adapterName, primaryDns));
                if (!string.IsNullOrWhiteSpace(secondaryDns))
                    RunNetsh(string.Format("interface ipv4 add dns name=\"{0}\" {1} index=2", adapterName, secondaryDns));

                TryEnableWindows11Doh(primaryDns);
                if (!string.IsNullOrWhiteSpace(secondaryDns))
                    TryEnableWindows11Doh(secondaryDns);

                LoggerService.Success(string.Format("DNS для '{0}' установлен: {1}, {2}", adapterName, primaryDns, secondaryDns));
            }

            FlushDns();
        }

        private static void TryEnableWindows11Doh(string dnsIp)
        {
            string dohTemplate = null;
            if (dnsIp == "1.1.1.1" || dnsIp == "1.0.0.1")
                dohTemplate = "https://cloudflare-dns.com/dns-query";
            else if (dnsIp == "8.8.8.8" || dnsIp == "8.8.4.4")
                dohTemplate = "https://dns.google/dns-query";
            else if (dnsIp == "94.140.14.14" || dnsIp == "94.140.15.15")
                dohTemplate = "https://dns.adguard-dns.com/dns-query";

            if (dohTemplate == null) return;

            try
            {
                RunNetsh(string.Format("dns add encryption server={0} dohtemplate={1} autoupgrade=yes udpfallback=yes", dnsIp, dohTemplate), true);
            }
            catch { }
        }

        public static void FlushDns()
        {
            RunCommand("ipconfig", "/flushdns");
            LoggerService.Info("Системный DNS-кэш очищен (ipconfig /flushdns).");
        }

        public static async Task PinCleanIpsToHostsAsync()
        {
            BackupHostsIfNeeded();
            var lines = ReadHostsWithoutApexConnect(true);

            var tasks = new Task<List<System.Net.IPAddress>>[ManagedHosts.Length];
            for (int i = 0; i < ManagedHosts.Length; i++)
                tasks[i] = DohResolver.ResolveAsync(ManagedHosts[i]);

            var allIps = await Task.WhenAll(tasks).ConfigureAwait(false);

            var newEntries = new List<string> { BeginMarker };
            int added = 0;

            for (int i = 0; i < ManagedHosts.Length; i++)
            {
                var ips = allIps[i];
                if (ips != null && ips.Count > 0)
                {
                    newEntries.Add(string.Format("{0} {1}", ips[0], ManagedHosts[i]));
                    added++;
                    LoggerService.Info(string.Format("DoH -> {0} = {1}", ManagedHosts[i], ips[0]));
                }
            }
            newEntries.Add(EndMarker);

            if (added == 0)
                throw new InvalidOperationException("Не удалось получить IP через DoH (нет ответа от 1.1.1.1 / dns.google).");

            lines.Add("");
            lines.AddRange(newEntries);
            File.WriteAllLines(HostsPath, lines, new UTF8Encoding(false));
            FlushDns();
            LoggerService.Success(string.Format("В hosts записано {0} проверенных DoH-маршрутов для Apex/EA.", added));
        }

        public static void CleanHosts()
        {
            BackupHostsIfNeeded();
            var lines = ReadHostsWithoutApexConnect(true);
            File.WriteAllLines(HostsPath, lines, new UTF8Encoding(false));
            FlushDns();
            LoggerService.Success("Файл hosts очищен от записей EA / Respawn / ApexConnect.");
        }

        private static void BackupHostsIfNeeded()
        {
            string backup = HostsPath + ".apexconnect.bak";
            if (File.Exists(HostsPath) && !File.Exists(backup))
                File.Copy(HostsPath, backup, false);
        }

        private static List<string> ReadHostsWithoutApexConnect(bool removeAllEaRespawn)
        {
            if (!File.Exists(HostsPath))
                return new List<string>();

            string[] allLines = File.ReadAllLines(HostsPath);
            var result = new List<string>();
            bool hasPairedEnd = false;
            int firstBegin = -1;
            for (int i = 0; i < allLines.Length; i++)
            {
                string t = allLines[i].Trim();
                if (firstBegin < 0 && t == BeginMarker) firstBegin = i;
                else if (firstBegin >= 0 && t == EndMarker) { hasPairedEnd = true; break; }
            }

            bool inBlock = false;
            for (int i = 0; i < allLines.Length; i++)
            {
                string line = allLines[i];
                string trimmed = line.Trim();
                if (trimmed == BeginMarker)
                {
                    // Only enter block-skipping mode if a matching EndMarker exists, so a corrupted marker never truncates user hosts
                    if (hasPairedEnd)
                        inBlock = true;
                    continue;
                }
                if (trimmed == EndMarker)
                {
                    inBlock = false;
                    continue;
                }
                if (inBlock)
                    continue;

                if (removeAllEaRespawn && IsEaRespawnHostsLine(line))
                    continue;

                result.Add(line);
            }

            while (result.Count > 0 && string.IsNullOrWhiteSpace(result[result.Count - 1]))
                result.RemoveAt(result.Count - 1);

            return result;
        }

        internal static bool IsEaRespawnHostsLine(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return false;
            string t = line.TrimStart();
            if (t.StartsWith("#")) return false;
            int hash = t.IndexOf('#');
            if (hash >= 0) t = t.Substring(0, hash);
            string[] tokens = t.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 1; i < tokens.Length; i++)
            {
                string h = tokens[i].TrimEnd('.').ToLowerInvariant();
                if (h == "ea.com" || h.EndsWith(".ea.com") ||
                    h == "respawn.com" || h.EndsWith(".respawn.com") ||
                    h == "split.io" || h.EndsWith(".split.io"))
                    return true;
            }
            return false;
        }

        public static void FixConflict(ConflictItem item)
        {
            if (item == null) return;

            if (item.Type == "Driver/Service")
            {
                try
                {
                    using (var sc = new ServiceController(item.TargetId))
                    {
                        if (sc.Status != ServiceControllerStatus.Stopped)
                        {
                            sc.Stop();
                            sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(5));
                        }
                    }
                }
                catch
                {
                    RunCommand("sc.exe", string.Format("stop \"{0}\"", item.TargetId), true);
                }
                LoggerService.Success(string.Format("Служба/драйвер '{0}' остановлена для совместимости с EA Javelin.", item.TargetId));
            }
            else if (item.Type == "Process")
            {
                KillProcessesByName(item.TargetId);
                LoggerService.Success(string.Format("Процесс '{0}.exe' завершен.", item.TargetId));
            }
            else if (item.Type == "Registry" && item.TargetId == "SCHANNEL")
            {
                FixSchannelRegistry();
            }
            else if (item.Type == "Hosts")
            {
                CleanHosts();
            }
        }

        public static bool IsProcessRunning(string processName)
        {
            if (string.IsNullOrWhiteSpace(processName)) return false;
            Process[] procs = null;
            try
            {
                procs = Process.GetProcessesByName(processName);
                return procs.Length > 0;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (procs != null)
                {
                    foreach (Process p in procs)
                    {
                        try { p.Dispose(); } catch { }
                    }
                }
            }
        }

        public static void KillProcessesByName(params string[] processNames)
        {
            if (processNames == null) return;
            foreach (string procName in processNames)
            {
                if (string.IsNullOrWhiteSpace(procName)) continue;
                Process[] procs = null;
                try
                {
                    procs = Process.GetProcessesByName(procName);
                    foreach (Process p in procs)
                    {
                        try
                        {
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
                        foreach (Process p in procs)
                        {
                            try { p.Dispose(); } catch { }
                        }
                    }
                }
            }
        }

        public static void StopAllWinDivertConflicts()
        {
            string[] names = { "WinDivert", "WinDivert1.4", "WinDivert64", "zapret", "GoodbyeDPI" };
            foreach (string name in names)
            {
                RunCommand("sc.exe", string.Format("stop \"{0}\"", name), true);
            }
            KillProcessesByName("winws2", "winws", "goodbyedpi");
            LoggerService.Success("Конфликтующие драйверы WinDivert/Zapret остановлены.");
        }

        public static void FixSchannelRegistry()
        {
            using (var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecurityProviders\SCHANNEL", true))
            {
                if (key == null)
                    throw new InvalidOperationException("Не найден ключ реестра SCHANNEL.");
                key.SetValue("ManualCredValidation", 0, RegistryValueKind.DWord);
            }
            LoggerService.Success("Параметр SCHANNEL\\ManualCredValidation установлен в 0.");
        }

        public static void EnsureSchannelFixedSilently()
        {
            try
            {
                if (!IsAdministrator()) return;
                using (var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecurityProviders\SCHANNEL", true))
                {
                    if (key == null) return;
                    object val = key.GetValue("ManualCredValidation");
                    if (val == null || Convert.ToInt32(val) != 0)
                    {
                        key.SetValue("ManualCredValidation", 0, RegistryValueKind.DWord);
                        LoggerService.Success("Автонастройка: SCHANNEL\\ManualCredValidation установлен в 0 для EA/Apex.");
                    }
                }
            }
            catch { }
        }

        public static void ApplyBrowserQuicPolicy(bool disableQuic)
        {
            RegistryKey[] hives = IsAdministrator()
                ? new[] { Registry.LocalMachine, Registry.CurrentUser }
                : new[] { Registry.CurrentUser };
            string[] policyPaths =
            {
                @"SOFTWARE\Policies\Google\Chrome",
                @"SOFTWARE\Policies\Microsoft\Edge"
            };
            foreach (RegistryKey hive in hives)
            {
                foreach (string path in policyPaths)
                {
                    try
                    {
                        const string marker = "ApexConnectOwnsQuic";
                        using (var key = disableQuic ? hive.CreateSubKey(path) : hive.OpenSubKey(path, true))
                        {
                            if (key == null) continue;
                            bool owned = object.Equals(key.GetValue(marker), 1);
                            object current = key.GetValue("QuicAllowed");
                            if (owned && (!disableQuic || !object.Equals(current, 0)))
                            {
                                if (!disableQuic && object.Equals(current, 0))
                                    key.DeleteValue("QuicAllowed", false);
                                key.DeleteValue(marker, false);
                            }
                            if (disableQuic && current == null)
                            {
                                key.SetValue("QuicAllowed", 0, RegistryValueKind.DWord);
                                key.SetValue(marker, 1, RegistryValueKind.DWord);
                            }
                        }
                    }
                    catch (Exception ex) { LoggerService.Warn("QUIC: " + path + " — " + ex.Message); }
                }
            }
        }

        public static void LaunchJavelinRepair(SteamApexInfo info)
        {
            if (info == null || string.IsNullOrEmpty(info.JavelinInstallerPath) || !File.Exists(info.JavelinInstallerPath))
                throw new FileNotFoundException("Установщик EAAntiCheat.Installer.exe (Javelin) не найден.");

            using (Process p = Process.Start(new ProcessStartInfo
            {
                FileName = info.JavelinInstallerPath,
                UseShellExecute = true,
                Verb = "runas"
            })) { }
            LoggerService.Info("Запущен установщик EA Javelin Anticheat — выберите Apex Legends и нажмите Repair/Update.");
        }

        public static void AddDefenderExclusion(string apexDir)
        {
            var paths = new List<string>();
            if (!string.IsNullOrEmpty(apexDir) && Directory.Exists(apexDir))
                paths.Add(apexDir);

            string acDir = @"C:\Program Files\EA\AC";
            if (Directory.Exists(acDir))
                paths.Add(acDir);

            string selfDir = Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location);
            if (!string.IsNullOrEmpty(selfDir) && Directory.Exists(selfDir))
                paths.Add(selfDir);

            string dataDir = LauncherService.GetDataDirectory();
            if (!string.IsNullOrEmpty(dataDir))
            {
                if (!Directory.Exists(dataDir))
                    Directory.CreateDirectory(dataDir);
                paths.Add(dataDir);
            }

            if (paths.Count == 0)
                throw new DirectoryNotFoundException("Не найдены папки для добавления в исключения.");

            var cmds = new List<string>(paths.Count);
            foreach (string path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
                cmds.Add(string.Format("Add-MpPreference -ExclusionPath '{0}'", path.Replace("'", "''")));

            RunCommand("powershell.exe", string.Format("-NoProfile -ExecutionPolicy Bypass -Command \"{0}\"", string.Join("; ", cmds)));
            LoggerService.Success("Папки ApexConnect, движка и Apex Legends добавлены в исключения Защитника Windows.");
        }

        public static int ClearSafeCaches()
        {
            int deleted = 0;
            string[] safeDirs =
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Steam", "htmlcache"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Origin", "Origin", "Telemetry"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Electronic Arts", "EA Desktop", "cache")
            };

            foreach (string dir in safeDirs)
            {
                if (!Directory.Exists(dir)) continue;
                try
                {
                    Directory.Delete(dir, true);
                    deleted++;
                    LoggerService.Info("Очищен кэш: " + dir);
                }
                catch { }
            }

            FlushDns();
            LoggerService.Success(string.Format("Очистка завершена (удалено папок кэша: {0}; настройки игры сохранены).", deleted));
            return deleted;
        }

        private static void RunNetsh(string args, bool ignoreError = false)
        {
            RunCommand("netsh.exe", args, ignoreError);
        }

        private static void RunCommand(string exe, string args, bool ignoreError = false)
        {
            using (var p = new Process())
            {
                p.StartInfo = new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = args,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };

                var errSb = new StringBuilder();
                p.OutputDataReceived += (s, e) => { };
                p.ErrorDataReceived += (s, e) =>
                {
                    if (!string.IsNullOrEmpty(e.Data))
                        errSb.AppendLine(e.Data);
                };

                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();

                if (!p.WaitForExit(10000))
                {
                    try { p.Kill(); } catch { }
                    if (!ignoreError)
                        throw new System.TimeoutException(string.Format("Команда {0} превысила таймаут ожидания.", exe));
                    return;
                }

                // Flush async stderr event handlers after WaitForExit(int)
                p.WaitForExit();
                string err = errSb.ToString().Trim();
                if (!ignoreError && p.ExitCode != 0)
                    throw new Exception(string.IsNullOrWhiteSpace(err) ? string.Format("Команда {0} завершилась с кодом {1}", exe, p.ExitCode) : err);
            }
        }
    }
}
