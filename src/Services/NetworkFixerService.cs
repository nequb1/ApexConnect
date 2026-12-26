using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Text.RegularExpressions;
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
        private static readonly object HostsSync = new object();

        private static string GetSystemExe(string relativeExe)
        {
            return Path.Combine(Environment.SystemDirectory, relativeExe);
        }

        private static bool IsSafeAdapterName(string name)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length > 256)
                return false;
            foreach (char c in name)
            {
                if (c == '"' || c == '\r' || c == '\n' || char.IsControl(c))
                    return false;
            }
            return true;
        }

        private static bool IsSafeServiceName(string name)
        {
            return !string.IsNullOrWhiteSpace(name) && Regex.IsMatch(name, @"^[A-Za-z0-9_.\- ]{1,128}$");
        }

        private static string ParseStrictIpv4(string raw, string paramLabel)
        {
            IPAddress ip;
            if (!IPAddress.TryParse((raw ?? "").Trim(), out ip) || ip.AddressFamily != AddressFamily.InterNetwork)
                throw new ArgumentException("Некорректный IPv4-адрес для " + paramLabel + ".");
            return ip.ToString();
        }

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
            if (!IsSafeAdapterName(adapterName))
                throw new ArgumentException("Выбран некорректный сетевой адаптер.");

            if (string.IsNullOrWhiteSpace(primaryDns))
            {
                RunNetsh(string.Format("interface ipv4 set dns name=\"{0}\" source=dhcp", adapterName));
                LoggerService.Success(string.Format("DNS для '{0}' сброшен на автоматический (DHCP).", adapterName));
            }
            else
            {
                string pIp = ParseStrictIpv4(primaryDns, "основного DNS");
                string sIp = string.IsNullOrWhiteSpace(secondaryDns) ? null : ParseStrictIpv4(secondaryDns, "резервного DNS");

                RunNetsh(string.Format("interface ipv4 set dns name=\"{0}\" static {1} primary", adapterName, pIp));
                if (!string.IsNullOrEmpty(sIp))
                    RunNetsh(string.Format("interface ipv4 add dns name=\"{0}\" {1} index=2", adapterName, sIp));

                TryEnableWindows11Doh(pIp);
                if (!string.IsNullOrEmpty(sIp))
                    TryEnableWindows11Doh(sIp);

                LoggerService.Success(string.Format("DNS для '{0}' установлен: {1}{2}", adapterName, pIp, string.IsNullOrEmpty(sIp) ? "" : ", " + sIp));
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
            RunCommand(GetSystemExe("ipconfig.exe"), "/flushdns");
            LoggerService.Info("Системный DNS-кэш очищен (ipconfig /flushdns).");
        }

        public static async Task PinCleanIpsToHostsAsync()
        {
            // Resolve DoH BEFORE acquiring HostsSync and reading hosts to avoid TOCTOU overwrite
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

            lock (HostsSync)
            {
                BackupHostsIfNeeded();
                var lines = ReadHostsWithoutApexConnect(true);
                lines.Add("");
                lines.AddRange(newEntries);
                WriteHostsAtomic(lines);
            }
            FlushDns();
            LoggerService.Success(string.Format("В hosts записано {0} проверенных DoH-маршрутов для Apex/EA.", added));
        }

        public static void CleanHosts()
        {
            lock (HostsSync)
            {
                BackupHostsIfNeeded();
                var lines = ReadHostsWithoutApexConnect(true);
                WriteHostsAtomic(lines);
            }
            FlushDns();
            LoggerService.Success("Файл hosts очищен от записей EA / Respawn / ApexConnect.");
        }

        private static void WriteHostsAtomic(List<string> lines)
        {
            string dir = Path.GetDirectoryName(HostsPath);
            string tmpPath = Path.Combine(dir, "hosts.apexconnect." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllLines(tmpPath, lines, new UTF8Encoding(false));
                if (File.Exists(HostsPath))
                    File.Replace(tmpPath, HostsPath, null, true);
                else
                    File.Move(tmpPath, HostsPath);
            }
            finally
            {
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            }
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
            bool inBlock = false;
            for (int i = 0; i < allLines.Length; i++)
            {
                string line = allLines[i];
                string trimmed = line.Trim();
                if (trimmed == BeginMarker)
                {
                    // Check for a matching EndMarker specifically for THIS block before skipping
                    bool blockHasEnd = false;
                    for (int j = i + 1; j < allLines.Length; j++)
                    {
                        string nextTrim = allLines[j].Trim();
                        if (nextTrim == EndMarker) { blockHasEnd = true; break; }
                        if (nextTrim == BeginMarker) break;
                    }
                    if (blockHasEnd)
                    {
                        inBlock = true;
                        continue;
                    }
                    // Unclosed corrupted marker: preserve user lines that follow
                    result.Add(line);
                    continue;
                }
                if (trimmed == EndMarker)
                {
                    if (inBlock)
                    {
                        inBlock = false;
                        continue;
                    }
                    result.Add(line);
                    continue;
                }
                if (inBlock)
                    continue;

                if (removeAllEaRespawn && IsEaRespawnHostsLine(line))
                {
                    string stripped = RemoveManagedHostnames(line);
                    if (!string.IsNullOrEmpty(stripped))
                        result.Add(stripped);
                    continue;
                }

                result.Add(line);
            }

            while (result.Count > 0 && string.IsNullOrWhiteSpace(result[result.Count - 1]))
                result.RemoveAt(result.Count - 1);

            return result;
        }

        private static bool IsManagedEaRespawnHost(string rawHost)
        {
            string h = rawHost.TrimEnd('.').ToLowerInvariant();
            return h == "ea.com" || h.EndsWith(".ea.com") ||
                   h == "respawn.com" || h.EndsWith(".respawn.com") ||
                   h == "sdk.split.io";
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
                if (IsManagedEaRespawnHost(tokens[i]))
                    return true;
            }
            return false;
        }

        private static string RemoveManagedHostnames(string line)
        {
            string comment = "";
            string body = line;
            int hash = line.IndexOf('#');
            if (hash >= 0)
            {
                comment = line.Substring(hash);
                body = line.Substring(0, hash);
            }
            string[] tokens = body.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 2)
                return null;

            var kept = new List<string>();
            for (int i = 1; i < tokens.Length; i++)
            {
                if (!IsManagedEaRespawnHost(tokens[i]))
                    kept.Add(tokens[i]);
            }
            if (kept.Count == 0)
                return null;

            string rebuilt = tokens[0] + " " + string.Join(" ", kept);
            return string.IsNullOrEmpty(comment) ? rebuilt : (rebuilt + " " + comment);
        }

        public static void FixConflict(ConflictItem item)
        {
            if (item == null) return;

            if (item.Type == "Driver/Service")
            {
                if (!IsSafeServiceName(item.TargetId))
                    throw new ArgumentException("Недопустимое имя службы.");
                bool stopped = false;
                try
                {
                    using (var sc = new ServiceController(item.TargetId))
                    {
                        if (sc.Status == ServiceControllerStatus.Stopped)
                        {
                            stopped = true;
                        }
                        else
                        {
                            sc.Stop();
                            sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(5));
                            stopped = sc.Status == ServiceControllerStatus.Stopped;
                        }
                    }
                }
                catch
                {
                    RunCommand(GetSystemExe("sc.exe"), string.Format("stop \"{0}\"", item.TargetId), true);
                    try
                    {
                        using (var sc2 = new ServiceController(item.TargetId))
                            stopped = sc2.Status == ServiceControllerStatus.Stopped;
                    }
                    catch { }
                }
                if (stopped)
                    LoggerService.Success(string.Format("Служба/драйвер '{0}' остановлена для совместимости с EA Javelin.", item.TargetId));
                else
                    LoggerService.Warn(string.Format("Не удалось подтвердить остановку службы/драйвера '{0}'.", item.TargetId));
            }
            else if (item.Type == "Process")
            {
                bool killed = KillProcessesByName(item.TargetId);
                if (killed)
                    LoggerService.Success(string.Format("Процесс '{0}.exe' завершен.", item.TargetId));
                else
                    LoggerService.Warn(string.Format("Процесс '{0}.exe' не удалось полностью завершить.", item.TargetId));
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

        public static bool KillProcessesByName(params string[] processNames)
        {
            if (processNames == null) return true;
            bool allStopped = true;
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
                                if (!p.WaitForExit(1500))
                                    allStopped = false;
                            }
                        }
                        catch { allStopped = false; }
                    }
                }
                catch { allStopped = false; }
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
            return allStopped;
        }

        public static void StopAllWinDivertConflicts()
        {
            string[] names = { "WinDivert", "WinDivert1.4", "WinDivert64", "zapret", "GoodbyeDPI" };
            string scExe = GetSystemExe("sc.exe");
            foreach (string name in names)
            {
                RunCommand(scExe, string.Format("stop \"{0}\"", name), true);
            }
            bool procsStopped = KillProcessesByName("winws2", "winws", "goodbyedpi");
            if (procsStopped)
                LoggerService.Success("Конфликтующие драйверы WinDivert/Zapret остановлены.");
            else
                LoggerService.Warn("Часть процессов WinDivert/Zapret не успела завершиться — проверьте диспетчер задач.");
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

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WINTRUST_FILE_INFO
        {
            public uint cbStruct;
            public string pcwszFilePath;
            public IntPtr hFile;
            public IntPtr pgKnownSubject;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WINTRUST_DATA
        {
            public uint cbStruct;
            public IntPtr pPolicyCallbackData;
            public IntPtr pSIPClientData;
            public uint dwUIChoice;
            public uint fdwRevocationChecks;
            public uint dwUnionChoice;
            public IntPtr pFile;
            public uint dwStateAction;
            public IntPtr hWVTStateData;
            public string pwszURLReference;
            public uint dwProvFlags;
            public uint dwUIContext;
        }

        [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = false, CharSet = CharSet.Unicode)]
        private static extern uint WinVerifyTrust(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] Guid pgActionID, IntPtr pWVTData);

        internal static bool VerifyAuthenticodeSignature(string filePath, string requiredPublisherSubstring)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                return false;
            IntPtr fileInfoPtr = IntPtr.Zero;
            IntPtr trustDataPtr = IntPtr.Zero;
            try
            {
                var actionGuid = new Guid("{00AAC56B-CD44-11d0-8CC2-00C04FC295EE}"); // WINTRUST_ACTION_GENERIC_VERIFY_V2
                var fileInfo = new WINTRUST_FILE_INFO
                {
                    cbStruct = (uint)Marshal.SizeOf(typeof(WINTRUST_FILE_INFO)),
                    pcwszFilePath = filePath,
                    hFile = IntPtr.Zero,
                    pgKnownSubject = IntPtr.Zero
                };
                fileInfoPtr = Marshal.AllocCoTaskMem(Marshal.SizeOf(typeof(WINTRUST_FILE_INFO)));
                Marshal.StructureToPtr(fileInfo, fileInfoPtr, false);

                var trustData = new WINTRUST_DATA
                {
                    cbStruct = (uint)Marshal.SizeOf(typeof(WINTRUST_DATA)),
                    dwUIChoice = 2, // WTD_UI_NONE
                    fdwRevocationChecks = 0, // WTD_REVOKE_NONE (fast offline-safe check)
                    dwUnionChoice = 1, // WTD_CHOICE_FILE
                    pFile = fileInfoPtr,
                    dwStateAction = 1, // WTD_STATEACTION_VERIFY
                    dwProvFlags = 0x00000080 // WTD_CACHE_ONLY_URL_RETRIEVAL
                };
                trustDataPtr = Marshal.AllocCoTaskMem(Marshal.SizeOf(typeof(WINTRUST_DATA)));
                Marshal.StructureToPtr(trustData, trustDataPtr, false);

                uint status = WinVerifyTrust(IntPtr.Zero, actionGuid, trustDataPtr);
                try
                {
                    // Read back native WINTRUST_DATA so hWVTStateData populated by VERIFY is properly closed
                    var verifiedData = (WINTRUST_DATA)Marshal.PtrToStructure(trustDataPtr, typeof(WINTRUST_DATA));
                    verifiedData.dwStateAction = 2; // WTD_STATEACTION_CLOSE
                    Marshal.StructureToPtr(verifiedData, trustDataPtr, false);
                    WinVerifyTrust(IntPtr.Zero, actionGuid, trustDataPtr);
                }
                catch { }

                if (status != 0)
                    return false;

                if (!string.IsNullOrEmpty(requiredPublisherSubstring))
                {
                    using (var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(filePath)))
                    {
                        string cn = cert.GetNameInfo(X509NameType.SimpleName, false) ?? "";
                        if (!cn.StartsWith(requiredPublisherSubstring, StringComparison.OrdinalIgnoreCase))
                            return false;
                    }
                }
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (trustDataPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(trustDataPtr);
                if (fileInfoPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(fileInfoPtr);
            }
        }

        public static void LaunchJavelinRepair(SteamApexInfo info)
        {
            if (info == null || string.IsNullOrEmpty(info.JavelinInstallerPath) || !File.Exists(info.JavelinInstallerPath))
                throw new FileNotFoundException("Установщик EAAntiCheat.Installer.exe (Javelin) не найден.");

            string fullPath = Path.GetFullPath(info.JavelinInstallerPath);
            if (!string.Equals(Path.GetFileName(fullPath), "EAAntiCheat.Installer.exe", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Недопустимое имя исполняемого файла установщика Javelin.");

            string parentDir = Path.GetDirectoryName(fullPath) ?? "";
            bool inAllowedDir = UpdateService.IsPathInsideDirectory(parentDir, @"C:\Program Files\EA\AC") ||
                                (!string.IsNullOrEmpty(info.ApexDir) && UpdateService.IsPathInsideDirectory(parentDir, info.ApexDir));
            if (!inAllowedDir)
                throw new InvalidOperationException("Установщик Javelin расположен вне доверенного каталога EA/Apex.");

            if (!VerifyAuthenticodeSignature(fullPath, "Electronic Arts"))
                throw new InvalidOperationException("Цифровая подпись EAAntiCheat.Installer.exe (Electronic Arts) не прошла проверку — запуск отменён.");

            using (Process p = Process.Start(new ProcessStartInfo
            {
                FileName = fullPath,
                WorkingDirectory = parentDir,
                UseShellExecute = true,
                Verb = "runas"
            })) { }
            LoggerService.Info("Запущен установщик EA Javelin Anticheat — выберите Apex Legends и нажмите Repair/Update.");
        }

        public static void AddDefenderExclusion(string apexDir)
        {
            var paths = new List<string>();
            if (!string.IsNullOrEmpty(apexDir) && Directory.Exists(apexDir))
                paths.Add(Path.GetFullPath(apexDir));

            string acDir = @"C:\Program Files\EA\AC";
            if (Directory.Exists(acDir))
                paths.Add(acDir);

            // Only exclude app directory if it is NOT a shared download/temp folder
            string selfDir = Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location);
            if (!string.IsNullOrEmpty(selfDir) && Directory.Exists(selfDir))
            {
                string fullSelf = Path.GetFullPath(selfDir);
                string tempRoot = Path.GetFullPath(Path.GetTempPath());
                string downloadsRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
                if (!UpdateService.IsPathInsideDirectory(fullSelf, tempRoot) &&
                    !UpdateService.IsPathInsideDirectory(fullSelf, downloadsRoot))
                    paths.Add(fullSelf);
            }

            // Narrow exclusion strictly to engine\bin (winws2.exe / WinDivert64.sys), NEVER %LocalAppData%\ApexConnect root or update/
            string engineBinDir = Path.Combine(LauncherService.GetDataDirectory(), "engine", "bin");
            if (Directory.Exists(engineBinDir))
                paths.Add(Path.GetFullPath(engineBinDir));

            if (paths.Count == 0)
                throw new DirectoryNotFoundException("Не найдены папки для добавления в исключения.");

            string joined = string.Join("|", paths.Distinct(StringComparer.OrdinalIgnoreCase));
            var env = new Dictionary<string, string> { { "APEX_DEFENDER_PATHS", joined } };
            const string script = "foreach ($p in ($env:APEX_DEFENDER_PATHS -split '\\|')) { if ($p -and (Test-Path -LiteralPath $p)) { Add-MpPreference -ExclusionPath $p -ErrorAction Stop } }";

            RunCommand(
                GetSystemExe(@"WindowsPowerShell\v1.0\powershell.exe"),
                "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"" + script + "\"",
                false,
                env);
            LoggerService.Success("Проверенные каталоги движка и Apex Legends добавлены в исключения Защитника Windows.");
        }

        public static int ClearSafeCaches()
        {
            int deleted = 0;
            var safeDirs = new List<string>
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Steam", "htmlcache"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Origin", "Origin", "Telemetry"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Electronic Arts", "EA Desktop", "cache")
            };

            string apexAssetsDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Saved Games", "Respawn", "Apex", "assets");
            if (Directory.Exists(apexAssetsDir))
            {
                if (EmbeddedZapretEngine.IsApexRunning())
                    LoggerService.Warn("Apex Legends запущен — кэш Saved Games\\Respawn\\Apex\\assets пропущен (закройте игру для очистки).");
                else
                    safeDirs.Add(apexAssetsDir);
            }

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
            RunCommand(GetSystemExe("netsh.exe"), args, ignoreError);
        }

        private static void RunCommand(string exe, string args, bool ignoreError = false, Dictionary<string, string> extraEnv = null)
        {
            using (var p = new Process())
            {
                var psi = new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = args,
                    WorkingDirectory = Environment.SystemDirectory,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                if (extraEnv != null)
                {
                    foreach (var kv in extraEnv)
                        psi.EnvironmentVariables[kv.Key] = kv.Value;
                }
                p.StartInfo = psi;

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
