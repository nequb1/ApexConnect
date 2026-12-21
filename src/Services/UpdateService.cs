using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace ApexConnect.Services
{
    public class UpdateCheckResult
    {
        public bool HasUpdate { get; set; }
        public bool IsInstallerAsset { get; set; }
        public string CurrentVersion { get; set; }
        public string LatestVersion { get; set; }
        public string DownloadUrl { get; set; }
        public string ExpectedSha256 { get; set; }
        public string HtmlUrl { get; set; }
        public string ReleaseNotes { get; set; }
        public string Error { get; set; }
    }

    public static class UpdateService
    {
        public const string CurrentVersion = "6.0.0";
        public const string DisplayVersion = "6.0.0";
        public const string DefaultRepoSlug = "nequb1/ApexConnect";

        private static readonly Dictionary<string, string> ExpectedSha256ByUrl =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private static readonly HttpClient Http = CreateClient(TimeSpan.FromSeconds(8));

        private static HttpClient CreateClient(TimeSpan timeout)
        {
            var handler = new HttpClientHandler { UseProxy = false };
            var client = new HttpClient(handler) { Timeout = timeout };
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "ApexConnect/" + CurrentVersion);
            client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/vnd.github+json");
            return client;
        }

        public static async Task<UpdateCheckResult> CheckForUpdateAsync(string repoSlug, CancellationToken ct)
        {
            string slug = string.IsNullOrWhiteSpace(repoSlug) ? DefaultRepoSlug : repoSlug.Trim();
            var result = new UpdateCheckResult { CurrentVersion = CurrentVersion };
            try
            {
                string url = string.Format("https://api.github.com/repos/{0}/releases/latest", slug);
                using (var resp = await Http.GetAsync(url, ct).ConfigureAwait(false))
                {
                    if (!resp.IsSuccessStatusCode)
                    {
                        int code = (int)resp.StatusCode;
                        result.Error = code == 404
                            ? "Релизы на GitHub ещё не найдены (404)"
                            : string.Format("GitHub HTTP {0}", code);
                        return result;
                    }

                    string json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    var serializer = new JavaScriptSerializer();
                    var root = serializer.Deserialize<Dictionary<string, object>>(json);
                    if (root == null)
                    {
                        result.Error = "Пустой ответ GitHub";
                        return result;
                    }

                    string tag = root.ContainsKey("tag_name") ? Convert.ToString(root["tag_name"]) : "";
                    string cleanLatest = (tag ?? "").Trim().TrimStart('v', 'V');
                    result.LatestVersion = cleanLatest;
                    result.HtmlUrl = root.ContainsKey("html_url") ? Convert.ToString(root["html_url"]) : "";
                    result.ReleaseNotes = root.ContainsKey("body") ? Convert.ToString(root["body"]) : "";

                    if (root.ContainsKey("assets") && root["assets"] is ArrayList)
                    {
                        string setupUrl = "";
                        string setupSha = "";
                        foreach (object item in (ArrayList)root["assets"])
                        {
                            var asset = item as Dictionary<string, object>;
                            if (asset == null) continue;
                            string name = asset.ContainsKey("name") ? Convert.ToString(asset["name"]) : "";
                            string dl = asset.ContainsKey("browser_download_url") ? Convert.ToString(asset["browser_download_url"]) : "";
                            string digest = asset.ContainsKey("digest") ? Convert.ToString(asset["digest"]) : "";
                            string sha256 = (!string.IsNullOrEmpty(digest) && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                                ? digest.Substring(7).Trim().ToLowerInvariant()
                                : "";
                            if (string.Equals(name, "ApexConnect.exe", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(dl))
                            {
                                result.DownloadUrl = dl;
                                result.ExpectedSha256 = sha256;
                                result.IsInstallerAsset = false;
                                if (!string.IsNullOrEmpty(sha256)) lock (ExpectedSha256ByUrl) { ExpectedSha256ByUrl[dl] = sha256; }
                                break;
                            }
                            if (string.Equals(name, "ApexConnectSetup.exe", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(dl))
                            {
                                setupUrl = dl;
                                setupSha = sha256;
                            }
                        }

                        if (string.IsNullOrEmpty(result.DownloadUrl) && !string.IsNullOrEmpty(setupUrl))
                        {
                            result.DownloadUrl = setupUrl;
                            result.ExpectedSha256 = setupSha;
                            result.IsInstallerAsset = true;
                            if (!string.IsNullOrEmpty(setupSha)) lock (ExpectedSha256ByUrl) { ExpectedSha256ByUrl[setupUrl] = setupSha; }
                        }
                    }

                    Version vCur = ParseComparableVersion(CurrentVersion);
                    Version vLat = ParseComparableVersion(cleanLatest);
                    if (vCur != null &&
                        vLat != null &&
                        vLat > vCur &&
                        !string.IsNullOrEmpty(result.DownloadUrl))
                    {
                        result.HasUpdate = true;
                    }
                }
            }
            catch (Exception ex)
            {
                result.Error = ex.Message;
            }
            return result;
        }

        public static async Task DownloadAndScheduleInstallAsync(string downloadUrl, bool isInstallerAsset, Action<int> onProgress, CancellationToken ct, string expectedSha256 = null)
        {
            if (string.IsNullOrWhiteSpace(downloadUrl))
                throw new InvalidOperationException("Ссылка на обновление отсутствует.");
            if (!downloadUrl.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase) &&
                !downloadUrl.StartsWith("https://objects.githubusercontent.com/", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Недопустимый источник обновления (разрешён только GitHub HTTPS).");

            if (string.IsNullOrWhiteSpace(expectedSha256))
            {
                lock (ExpectedSha256ByUrl)
                {
                    ExpectedSha256ByUrl.TryGetValue(downloadUrl, out expectedSha256);
                }
            }

            string updateDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ApexConnect",
                "update");
            if (!Directory.Exists(updateDir))
                Directory.CreateDirectory(updateDir);

            string newExe = Path.Combine(updateDir, isInstallerAsset ? "ApexConnectSetup.exe" : "ApexConnect.exe.new");
            Exception lastEx = null;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (ct.IsCancellationRequested)
                    throw new OperationCanceledException(ct);

                try
                {
                    if (File.Exists(newExe))
                        File.Delete(newExe);
                    if (onProgress != null && attempt > 0)
                        onProgress(0);

                    using (var client = CreateClient(TimeSpan.FromSeconds(45)))
                    using (var req = new HttpRequestMessage(HttpMethod.Get, downloadUrl))
                    {
                        req.Headers.ConnectionClose = true;
                        using (var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                        {
                            resp.EnsureSuccessStatusCode();
                            long? total = resp.Content.Headers.ContentLength;
                            using (var src = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                            using (var dst = new FileStream(newExe, FileMode.Create, FileAccess.Write, FileShare.None, 65536, true))
                            {
                                byte[] buf = new byte[65536];
                                long readSum = 0;
                                int lastPct = -1;
                                while (true)
                                {
                                    int n = await ReadChunkWithStallTimeoutAsync(src, buf, 8000, ct).ConfigureAwait(false);
                                    if (n <= 0) break;
                                    await dst.WriteAsync(buf, 0, n, ct).ConfigureAwait(false);
                                    readSum += n;
                                    if (total.HasValue && total.Value > 0 && onProgress != null)
                                    {
                                        int pct = (int)Math.Min(100, (readSum * 100) / total.Value);
                                        if (pct != lastPct)
                                        {
                                            lastPct = pct;
                                            onProgress(pct);
                                        }
                                    }
                                }
                            }
                        }
                    }

                    lastEx = null;
                    break;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    lastEx = ex;
                }

                if (lastEx != null && attempt < 2)
                {
                    try { await Task.Delay(400, ct).ConfigureAwait(false); } catch { break; }
                }
            }

            if (lastEx != null)
                throw lastEx;

            var fi = new FileInfo(newExe);
            if (!fi.Exists || fi.Length < 500 * 1024)
                throw new InvalidOperationException("Скачанный файл обновления повреждён.");

            using (var fs = File.OpenRead(newExe))
            {
                if (fs.ReadByte() != 'M' || fs.ReadByte() != 'Z')
                    throw new InvalidOperationException("Скачанный файл не является исполняемым PE-файлом.");

                if (!string.IsNullOrWhiteSpace(expectedSha256))
                {
                    fs.Position = 0;
                    using (var sha = SHA256.Create())
                    {
                        byte[] hash = sha.ComputeHash(fs);
                        string actualHex = BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
                        if (!string.Equals(actualHex, expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException("Контрольная сумма SHA-256 файла обновления не совпадает.");
                    }
                }
            }

            string currentExe = Assembly.GetExecutingAssembly().Location;
            if (isInstallerAsset)
            {
                string targetDir = Path.GetDirectoryName(currentExe) ?? "";
                bool needsAdmin = !NetworkFixerService.IsAdministrator() && IsProtectedInstallDir(targetDir);
                var psi = new ProcessStartInfo
                {
                    FileName = newExe,
                    Arguments = string.Format("--silent-update --dir=\"{0}\"", targetDir),
                    UseShellExecute = true
                };
                if (needsAdmin)
                    psi.Verb = "runas";
                using (Process p = Process.Start(psi)) { }
                return;
            }

            int pid = Process.GetCurrentProcess().Id;
            string cmdPath = Path.Combine(updateDir, "apply_update.cmd");
            string exeDir = Path.GetDirectoryName(currentExe) ?? "";
            bool needsExeAdmin = !NetworkFixerService.IsAdministrator() && IsProtectedInstallDir(exeDir);

            string safeNewExe = newExe.Replace("%", "%%");
            string safeCurrentExe = currentExe.Replace("%", "%%");
            string script = string.Format(
                "@echo off\r\n" +
                "chcp 65001 > nul\r\n" +
                ":waitloop\r\n" +
                "tasklist /FI \"PID eq {0}\" 2>nul | find \"{0}\" >nul\r\n" +
                "if not errorlevel 1 (\r\n" +
                "  ping 127.0.0.1 -n 2 > nul\r\n" +
                "  goto waitloop\r\n" +
                ")\r\n" +
                "set RETRIES=0\r\n" +
                ":copyloop\r\n" +
                "copy /y \"{1}\" \"{2}\" > nul 2>&1\r\n" +
                "if not errorlevel 1 (\r\n" +
                "  del /f /q \"{1}\" > nul 2>&1\r\n" +
                "  start \"\" \"{2}\"\r\n" +
                "  goto cleanup\r\n" +
                ")\r\n" +
                "set /a RETRIES+=1\r\n" +
                "if %RETRIES% LSS 6 (\r\n" +
                "  ping 127.0.0.1 -n 2 > nul\r\n" +
                "  goto copyloop\r\n" +
                ")\r\n" +
                ":cleanup\r\n" +
                "del \"%~f0\"\r\n",
                pid, safeNewExe, safeCurrentExe);

            File.WriteAllText(cmdPath, script, new UTF8Encoding(false));

            var cmdPsi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = "/c \"" + cmdPath + "\"",
                UseShellExecute = needsExeAdmin,
                CreateNoWindow = !needsExeAdmin,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            if (needsExeAdmin)
                cmdPsi.Verb = "runas";
            using (Process p = Process.Start(cmdPsi)) { }
        }

        private static async Task<int> ReadChunkWithStallTimeoutAsync(Stream src, byte[] buf, int stallMs, CancellationToken ct)
        {
            Task<int> readTask = src.ReadAsync(buf, 0, buf.Length, ct);
            using (var delayCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                Task delayTask = Task.Delay(stallMs, delayCts.Token);
                if (await Task.WhenAny(readTask, delayTask).ConfigureAwait(false) != readTask)
                {
                    var unused = readTask.ContinueWith(
                        t => { var ignored = t.Exception; },
                        TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
                    ct.ThrowIfCancellationRequested();
                    throw new TimeoutException("Таймаут загрузки обновления (поток остановился).");
                }
                delayCts.Cancel();
            }
            return await readTask.ConfigureAwait(false);
        }

        private static Version ParseComparableVersion(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return null;
            string clean = raw.Trim().TrimStart('v', 'V');
            int dash = clean.IndexOf('-');
            if (dash > 0)
                clean = clean.Substring(0, dash);
            if (!clean.Contains("."))
                clean += ".0.0.0";
            Version v;
            if (!Version.TryParse(clean, out v))
                return null;
            return new Version(
                Math.Max(0, v.Major),
                Math.Max(0, v.Minor),
                Math.Max(0, v.Build),
                Math.Max(0, v.Revision));
        }

        private static bool IsProtectedInstallDir(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return false;
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            return (!string.IsNullOrEmpty(pf) && dir.StartsWith(pf, StringComparison.OrdinalIgnoreCase)) ||
                   (!string.IsNullOrEmpty(pf86) && dir.StartsWith(pf86, StringComparison.OrdinalIgnoreCase)) ||
                   (!string.IsNullOrEmpty(win) && dir.StartsWith(win, StringComparison.OrdinalIgnoreCase));
        }
    }
}
