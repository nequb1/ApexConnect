using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Threading;
using System.Windows;
using ApexConnect.Services;
using ApexConnect.UI;

namespace ApexConnect
{
    public static class Program
    {
        internal const string ShowWindowEventName = @"Local\ApexConnect_ShowWindow_Event";
        private static Mutex _singleInstanceMutex;

        internal static EventWaitHandleSecurity CreateEveryoneEventSecurity()
        {
            var sec = new EventWaitHandleSecurity();
            using (WindowsIdentity id = WindowsIdentity.GetCurrent())
            {
                if (id != null && id.User != null)
                {
                    sec.AddAccessRule(new EventWaitHandleAccessRule(
                        id.User,
                        EventWaitHandleRights.Modify | EventWaitHandleRights.Synchronize,
                        AccessControlType.Allow));
                }
            }
            sec.AddAccessRule(new EventWaitHandleAccessRule(
                new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                EventWaitHandleRights.Modify | EventWaitHandleRights.Synchronize,
                AccessControlType.Allow));
            return sec;
        }

        private static MutexSecurity CreateScopedMutexSecurity()
        {
            var sec = new MutexSecurity();
            using (WindowsIdentity id = WindowsIdentity.GetCurrent())
            {
                if (id != null && id.User != null)
                {
                    sec.AddAccessRule(new MutexAccessRule(
                        id.User,
                        MutexRights.Modify | MutexRights.Synchronize,
                        AccessControlType.Allow));
                }
            }
            sec.AddAccessRule(new MutexAccessRule(
                new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                MutexRights.Modify | MutexRights.Synchronize,
                AccessControlType.Allow));
            return sec;
        }

        internal static void ReleaseSingleInstanceMutex()
        {
            var m = Interlocked.Exchange(ref _singleInstanceMutex, null);
            if (m != null)
            {
                try { m.ReleaseMutex(); } catch { }
                try { m.Dispose(); } catch { }
            }
        }

        [STAThread]
        public static void Main(string[] args)
        {
            if (args != null && Array.Exists(args, a =>
                string.Equals(a, "--apply-portable-update", StringComparison.OrdinalIgnoreCase)))
            {
                RunPortableUpdateHelper(args);
                return;
            }

            if (args != null)
            {
                foreach (string arg in args)
                {
                    if (arg != null && arg.StartsWith("--cleanup-staging=", StringComparison.OrdinalIgnoreCase))
                    {
                        CleanupStagedUpdateDir(arg.Substring("--cleanup-staging=".Length).Trim('"'));
                        break;
                    }
                }
            }

            bool noElevate = args != null && Array.Exists(args, a =>
                string.Equals(a, "--no-elevate", StringComparison.OrdinalIgnoreCase));
            bool startMinimized = args != null && Array.Exists(args, a =>
                string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));

            const string mutexName = @"Local\ApexConnect_SingleInstance_Mutex";
            bool alreadyRunning = false;
            int waitAttempts = noElevate ? 80 : 2;
            for (int i = 0; i < waitAttempts; i++)
            {
                alreadyRunning = false;
                try
                {
                    using (Mutex existing = Mutex.OpenExisting(mutexName, MutexRights.Synchronize))
                    {
                        alreadyRunning = true;
                    }
                }
                catch (UnauthorizedAccessException)
                {
                    // Mutex exists and is owned by an elevated/admin instance
                    alreadyRunning = true;
                }
                catch (WaitHandleCannotBeOpenedException)
                {
                    alreadyRunning = false;
                }
                catch { }
                if (!alreadyRunning || i + 1 >= waitAttempts)
                    break;
                Thread.Sleep(100);
            }

            if (alreadyRunning)
            {
                if (!startMinimized)
                {
                    bool signaled = false;
                    try
                    {
                        using (EventWaitHandle showEv = EventWaitHandle.OpenExisting(ShowWindowEventName, EventWaitHandleRights.Modify))
                        {
                            signaled = showEv.Set();
                        }
                    }
                    catch { }

                    if (!signaled)
                    {
                        MessageBox.Show(
                            "ApexConnect уже запущен!\nПроверьте открытое окно или панель задач (чтобы не занимать повторно порты 18080 и 1443).",
                            "ApexConnect",
                            MessageBoxButton.OK,
                            MessageBoxImage.Information);
                    }
                }
                return;
            }

            if (!noElevate && !NetworkFixerService.IsAdministrator())
            {
                try
                {
                    using (Process elevated = Process.Start(new ProcessStartInfo
                    {
                        FileName = Assembly.GetExecutingAssembly().Location,
                        Arguments = startMinimized ? "--no-elevate --minimized" : "--no-elevate",
                        UseShellExecute = true,
                        Verb = "runas"
                    })) { }
                    return;
                }
                catch
                {
                    // UAC cancelled or unavailable: continue in standard mode gracefully
                }
            }

            bool createdNew;
            try
            {
                _singleInstanceMutex = new Mutex(true, mutexName, out createdNew, CreateScopedMutexSecurity());
            }
            catch
            {
                _singleInstanceMutex = new Mutex(true, mutexName, out createdNew);
            }
            if (!createdNew)
            {
                try { if (_singleInstanceMutex != null) { _singleInstanceMutex.Dispose(); _singleInstanceMutex = null; } } catch { }
                if (!startMinimized)
                {
                    bool signaled = false;
                    try
                    {
                        using (EventWaitHandle showEv = EventWaitHandle.OpenExisting(ShowWindowEventName, EventWaitHandleRights.Modify))
                        {
                            signaled = showEv.Set();
                        }
                    }
                    catch { }

                    if (!signaled)
                    {
                        MessageBox.Show(
                            "ApexConnect уже запущен!\nПроверьте открытое окно или панель задач (чтобы не занимать повторно порты 18080 и 1443).",
                            "ApexConnect",
                            MessageBoxButton.OK,
                            MessageBoxImage.Information);
                    }
                }
                return;
            }

            AppDomain.CurrentDomain.UnhandledException += (s, exArgs) =>
            {
                try
                {
                    ApexConnect.Services.LoggerService.Error("Unhandled AppDomain exception: " + exArgs.ExceptionObject);
                }
                catch { }
            };
            System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (s, exArgs) =>
            {
                exArgs.SetObserved();
                try
                {
                    ApexConnect.Services.LoggerService.Error("Unobserved Task exception: " + exArgs.Exception);
                }
                catch { }
            };

            try
            {
                ConfigureModernTls();
                var app = new Application();
                app.ShutdownMode = ShutdownMode.OnMainWindowClose;
                app.DispatcherUnhandledException += (s, exArgs) =>
                {
                    try
                    {
                        ApexConnect.Services.LoggerService.Error("Unhandled UI Dispatcher exception: " + exArgs.Exception);
                    }
                    catch { }
                    exArgs.Handled = true;
                };
                var window = new MainWindow(startMinimized);
                app.Run(window);
            }
            finally
            {
                ReleaseSingleInstanceMutex();
            }
        }

        private static void RunPortableUpdateHelper(string[] args)
        {
            try
            {
                int waitPid = 0;
                string targetExe = null;
                string expectedSha = null;

                foreach (string raw in args)
                {
                    if (string.IsNullOrEmpty(raw)) continue;
                    if (raw.StartsWith("--pid=", StringComparison.OrdinalIgnoreCase))
                        int.TryParse(raw.Substring(6).Trim(), out waitPid);
                    else if (raw.StartsWith("--target=", StringComparison.OrdinalIgnoreCase))
                        targetExe = raw.Substring(9).Trim().Trim('"');
                    else if (raw.StartsWith("--sha256=", StringComparison.OrdinalIgnoreCase))
                        expectedSha = raw.Substring(9).Trim().ToLowerInvariant();
                }

                string selfExe = Path.GetFullPath(Assembly.GetExecutingAssembly().Location);
                if (string.IsNullOrWhiteSpace(targetExe) || !UpdateService.IsValidSha256Hex(expectedSha))
                    return;

                string fullTarget = Path.GetFullPath(targetExe);
                if (!File.Exists(fullTarget) ||
                    !string.Equals(Path.GetFileName(fullTarget), "ApexConnect.exe", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(fullTarget, selfExe, StringComparison.OrdinalIgnoreCase))
                    return;

                string targetDir = Path.GetDirectoryName(fullTarget);
                if (string.IsNullOrEmpty(targetDir) || UpdateService.IsProtectedInstallDir(targetDir))
                    return;

                // Ensure self is located inside our update staging directory
                string updateBase = Path.GetFullPath(Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "ApexConnect",
                    "update"));
                string selfDir = Path.GetDirectoryName(selfExe) ?? "";
                if (!UpdateService.IsPathInsideDirectory(selfDir, updateBase))
                    return;

                // Verify our own binary SHA-256 matches the expected digest before copying
                string actualSha = UpdateService.ComputeFileSha256(selfExe);
                if (!string.Equals(actualSha, expectedSha, StringComparison.OrdinalIgnoreCase))
                    return;

                if (waitPid > 0)
                {
                    try
                    {
                        using (Process parent = Process.GetProcessById(waitPid))
                        {
                            parent.WaitForExit(15000);
                        }
                    }
                    catch { }
                }

                string stagedOnTargetVol = fullTarget + ".new." + Guid.NewGuid().ToString("N");
                string backupExe = fullTarget + ".bak";
                bool replaced = false;
                try
                {
                    File.Copy(selfExe, stagedOnTargetVol, true);
                    for (int i = 0; i < 12; i++)
                    {
                        try
                        {
                            if (File.Exists(backupExe))
                                try { File.Delete(backupExe); } catch { }
                            File.Replace(stagedOnTargetVol, fullTarget, backupExe, true);
                            replaced = true;
                            break;
                        }
                        catch
                        {
                            Thread.Sleep(500);
                        }
                    }
                    if (!replaced)
                        return;

                    try
                    {
                        using (Process restarted = Process.Start(new ProcessStartInfo
                        {
                            FileName = fullTarget,
                            Arguments = string.Format("--cleanup-staging=\"{0}\"", selfDir),
                            WorkingDirectory = targetDir,
                            UseShellExecute = true
                        })) { }
                        try { if (File.Exists(backupExe)) File.Delete(backupExe); } catch { }
                    }
                    catch
                    {
                        // Restore backup if restart failed
                        try
                        {
                            if (File.Exists(backupExe))
                                File.Replace(backupExe, fullTarget, null, true);
                        }
                        catch { }
                    }
                }
                finally
                {
                    try { if (File.Exists(stagedOnTargetVol)) File.Delete(stagedOnTargetVol); } catch { }
                }
            }
            catch { }
        }

        private static void CleanupStagedUpdateDir(string dir)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(dir)) return;
                string updateBase = Path.GetFullPath(Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "ApexConnect",
                    "update"));
                string fullDir = Path.GetFullPath(dir);
                if (!UpdateService.IsPathInsideDirectory(fullDir, updateBase) ||
                    string.Equals(fullDir.TrimEnd('\\'), updateBase.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                    return;

                ThreadPool.QueueUserWorkItem(_ =>
                {
                    for (int i = 0; i < 6; i++)
                    {
                        Thread.Sleep(1000);
                        try
                        {
                            if (Directory.Exists(fullDir))
                                Directory.Delete(fullDir, true);
                            break;
                        }
                        catch { }
                    }
                });
            }
            catch { }
        }

        private static void ConfigureModernTls()
        {
            try
            {
                int minW, minIo;
                ThreadPool.GetMinThreads(out minW, out minIo);
                ThreadPool.SetMinThreads(Math.Max(64, minW), Math.Max(64, minIo));
                ServicePointManager.DefaultConnectionLimit = 64;
                ServicePointManager.Expect100Continue = false;
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
                try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)12288; } catch { }
            }
            catch
            {
                try { ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12; } catch { }
            }

            try
            {
                Type appContext = typeof(object).Assembly.GetType("System.AppContext");
                if (appContext != null)
                {
                    MethodInfo setSwitch = appContext.GetMethod("SetSwitch", new[] { typeof(string), typeof(bool) });
                    if (setSwitch != null)
                    {
                        setSwitch.Invoke(null, new object[] { "Switch.System.Net.DontEnableSchUseStrongCrypto", false });
                        setSwitch.Invoke(null, new object[] { "Switch.System.Net.DontEnableSystemDefaultTlsVersions", false });
                    }
                }
            }
            catch { }
        }
    }
}
