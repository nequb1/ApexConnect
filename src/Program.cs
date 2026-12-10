using System;
using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Security.AccessControl;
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
            sec.AddAccessRule(new EventWaitHandleAccessRule(
                new SecurityIdentifier(WellKnownSidType.WorldSid, null),
                EventWaitHandleRights.FullControl,
                AccessControlType.Allow));
            return sec;
        }

        private static MutexSecurity CreateEveryoneMutexSecurity()
        {
            var sec = new MutexSecurity();
            sec.AddAccessRule(new MutexAccessRule(
                new SecurityIdentifier(WellKnownSidType.WorldSid, null),
                MutexRights.FullControl,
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
                    using (Mutex existing = Mutex.OpenExisting(mutexName))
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
                        using (EventWaitHandle showEv = EventWaitHandle.OpenExisting(ShowWindowEventName))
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
                _singleInstanceMutex = new Mutex(true, mutexName, out createdNew, CreateEveryoneMutexSecurity());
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
                        using (EventWaitHandle showEv = EventWaitHandle.OpenExisting(ShowWindowEventName))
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

        private static void ConfigureModernTls()
        {
            try
            {
                int minW, minIo;
                ThreadPool.GetMinThreads(out minW, out minIo);
                ThreadPool.SetMinThreads(Math.Max(64, minW), Math.Max(64, minIo));
                ServicePointManager.DefaultConnectionLimit = 64;
                ServicePointManager.Expect100Continue = false;
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | SecurityProtocolType.Tls11;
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
