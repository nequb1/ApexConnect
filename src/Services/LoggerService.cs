using System;
using System.IO;
using System.Text;

namespace ApexConnect.Services
{
    public static class LoggerService
    {
        private static readonly object Sync = new object();
        private static readonly string LogDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ApexConnect");
        private static readonly string LogFile = Path.Combine(LogDir, "apexconnect.log");

        public static event Action<string> OnLog;

        public static void Info(string message) { Write("INFO", message); }
        public static void Warn(string message) { Write("WARN", message); }
        public static void Error(string message) { Write("ERR", message); }
        public static void Success(string message) { Write("OK", message); }

        private static int _writesSinceRotationCheck;

        private static void Write(string level, string message)
        {
            string line = string.Format("[{0:HH:mm:ss}] [{1}] {2}", DateTime.Now, level, message);
            lock (Sync)
            {
                try
                {
                    if (!Directory.Exists(LogDir))
                        Directory.CreateDirectory(LogDir);

                    if ((_writesSinceRotationCheck++ % 100) == 0 && File.Exists(LogFile))
                    {
                        var info = new FileInfo(LogFile);
                        if (info.Length > 2 * 1024 * 1024)
                        {
                            string archivedLog = LogFile + ".old";
                            if (File.Exists(archivedLog))
                                File.Delete(archivedLog);
                            File.Move(LogFile, archivedLog);
                        }
                    }

                    File.AppendAllText(LogFile, line + Environment.NewLine, Encoding.UTF8);
                }
                catch
                {
                }
            }
            var handler = OnLog;
            if (handler != null)
            {
                try { handler(line); } catch { }
            }
        }

        public static string GetLogFilePath()
        {
            return LogFile;
        }
    }
}
