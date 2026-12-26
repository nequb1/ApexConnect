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
using Microsoft.Win32;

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
        public const string CurrentVersion = "6.0.2";
        public const string DisplayVersion = "6.0.2";
        public const string DefaultRepoSlug = "nequb1/ApexConnect";
        private const long MaxUpdateDownloadBytes = 64L * 1024 * 1024;
        private const string UninstallSubKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\ApexConnect";

        private static readonly SemaphoreSlim UpdateLock = new SemaphoreSlim(1, 1);

        private static readonly Dictionary<string, string> ExpectedSha256ByUrl =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private static readonly HttpClient Http = CreateClient(TimeSpan.FromSeconds(8));

        private static HttpClient CreateClient(TimeSpan timeout, bool allowAutoRedirect = true)
        {
            var handler = new HttpClientHandler { UseProxy = false, AllowAutoRedirect = allowAutoRedirect };
            var client = new HttpClient(handler) { Timeout = timeout };
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "ApexConnect/" + CurrentVersion);
            client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/vnd.github+json");
            return client;
        }

        private static async Task<HttpResponseMessage> SendWithValidatedRedirectsAsync(HttpClient client, string initialUrl, CancellationToken ct)
        {
            string currentUrl = initialUrl;
            for (int hop = 0; hop <= 5; hop++)
            {
                if (!IsAllowedGitHubDownloadUri(currentUrl))
                    throw new InvalidOperationException("Редирект обновления ведёт на недоверенный источник.");
                using (var req = new HttpRequestMessage(HttpMethod.Get, currentUrl))
                {
                    req.Headers.ConnectionClose = true;
                    HttpResponseMessage resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                    int code = (int)resp.StatusCode;
                    if ((code == 301 || code == 302 || code == 303 || code == 307 || code == 308) && resp.Headers.Location != null)
                    {
                        Uri nextUri = resp.Headers.Location.IsAbsoluteUri
                            ? resp.Headers.Location
                            : new Uri(new Uri(currentUrl), resp.Headers.Location);
                        resp.Dispose();
                        currentUrl = nextUri.AbsoluteUri;
                        continue;
                    }
                    return resp;
                }
            }
            throw new InvalidOperationException("Слишком много редиректов при загрузке обновления.");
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
                        string exeUrl = "";
                        string exeSha = "";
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
                                exeUrl = dl;
                                exeSha = sha256;
                            }
                            else if (string.Equals(name, "ApexConnectSetup.exe", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(dl))
                            {
                                setupUrl = dl;
                                setupSha = sha256;
                            }
                        }

                        bool preferInstaller = IsRegisteredInstallation(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? "") ||
                                               IsProtectedInstallDir(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? "");

                        if (preferInstaller && !string.IsNullOrEmpty(setupUrl))
                        {
                            result.DownloadUrl = setupUrl;
                            result.ExpectedSha256 = setupSha;
                            result.IsInstallerAsset = true;
                            if (IsValidSha256Hex(setupSha)) lock (ExpectedSha256ByUrl) { ExpectedSha256ByUrl[setupUrl] = setupSha; }
                        }
                        else if (!string.IsNullOrEmpty(exeUrl))
                        {
                            result.DownloadUrl = exeUrl;
                            result.ExpectedSha256 = exeSha;
                            result.IsInstallerAsset = false;
                            if (IsValidSha256Hex(exeSha)) lock (ExpectedSha256ByUrl) { ExpectedSha256ByUrl[exeUrl] = exeSha; }
                        }
                        else if (!string.IsNullOrEmpty(setupUrl))
                        {
                            result.DownloadUrl = setupUrl;
                            result.ExpectedSha256 = setupSha;
                            result.IsInstallerAsset = true;
                            if (IsValidSha256Hex(setupSha)) lock (ExpectedSha256ByUrl) { ExpectedSha256ByUrl[setupUrl] = setupSha; }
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
            if (!IsAllowedGitHubDownloadUri(downloadUrl))
                throw new InvalidOperationException("Недопустимый источник обновления (разрешён только GitHub HTTPS).");

            if (string.IsNullOrWhiteSpace(expectedSha256))
            {
                lock (ExpectedSha256ByUrl)
                {
                    ExpectedSha256ByUrl.TryGetValue(downloadUrl, out expectedSha256);
                }
            }
            if (!IsValidSha256Hex(expectedSha256))
                throw new InvalidOperationException("GitHub не предоставил корректную SHA-256 контрольную сумму для автообновления. Пожалуйста, обновите приложение вручную со страницы релизов GitHub.");
            expectedSha256 = expectedSha256.Trim().ToLowerInvariant();

            if (!await UpdateLock.WaitAsync(0, ct).ConfigureAwait(false))
                throw new InvalidOperationException("Обновление уже выполняется.");

            string stagingDir = null;
            bool handoffSucceeded = false;
            try
            {
                string currentExe = Path.GetFullPath(Assembly.GetExecutingAssembly().Location);
                string exeDir = Path.GetDirectoryName(currentExe) ?? "";
                bool isProtectedTarget = IsProtectedInstallDir(exeDir);
                bool isAdmin = NetworkFixerService.IsAdministrator();

                // Never elevate an executable staged in user-writable %LocalAppData%
                if (isProtectedTarget && !isAdmin)
                    throw new InvalidOperationException("Для автоматического обновления в защищённой папке требуются права администратора. Перезапустите ApexConnect от имени администратора или установите релиз вручную с GitHub.");

                string updateBase = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "ApexConnect",
                    "update");
                if (!Directory.Exists(updateBase))
                    Directory.CreateDirectory(updateBase);

                stagingDir = Path.Combine(updateBase, "stage_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(stagingDir);

                string newExe = Path.Combine(stagingDir, isInstallerAsset ? "ApexConnectSetup.exe" : "ApexConnect.exe");
                Exception lastEx = null;
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    ct.ThrowIfCancellationRequested();

                    try
                    {
                        if (File.Exists(newExe))
                            File.Delete(newExe);
                        if (onProgress != null && attempt > 0)
                            onProgress(0);

                        using (var client = CreateClient(TimeSpan.FromSeconds(45), false))
                        using (var resp = await SendWithValidatedRedirectsAsync(client, downloadUrl, ct).ConfigureAwait(false))
                        {
                            resp.EnsureSuccessStatusCode();

                            long? total = resp.Content.Headers.ContentLength;
                            if (total.HasValue && total.Value > MaxUpdateDownloadBytes)
                                throw new InvalidOperationException("Размер файла обновления превышает допустимый лимит (64 МиБ).");

                            using (var src = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                            using (var dst = new FileStream(newExe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
                            {
                                byte[] buf = new byte[65536];
                                long readSum = 0;
                                int lastPct = -1;
                                while (true)
                                {
                                    int n = await ReadChunkWithStallTimeoutAsync(src, buf, 8000, ct).ConfigureAwait(false);
                                    if (n <= 0) break;
                                    readSum += n;
                                    if (readSum > MaxUpdateDownloadBytes)
                                        throw new InvalidOperationException("Размер файла обновления превышает допустимый лимит (64 МиБ).");
                                    await dst.WriteAsync(buf, 0, n, ct).ConfigureAwait(false);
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

                        lastEx = null;
                        break;
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (InvalidOperationException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        lastEx = ex;
                    }

                    if (lastEx != null && attempt < 2)
                    {
                        await Task.Delay(400, ct).ConfigureAwait(false);
                    }
                }

                if (lastEx != null)
                    throw lastEx;

                var fi = new FileInfo(newExe);
                if (!fi.Exists || fi.Length < 500 * 1024 || fi.Length > MaxUpdateDownloadBytes)
                    throw new InvalidOperationException("Скачанный файл обновления повреждён.");

                using (var fs = File.OpenRead(newExe))
                {
                    if (fs.ReadByte() != 'M' || fs.ReadByte() != 'Z')
                        throw new InvalidOperationException("Скачанный файл не является исполняемым PE-файлом.");

                    fs.Position = 0;
                    using (var sha = SHA256.Create())
                    {
                        byte[] hash = sha.ComputeHash(fs);
                        string actualHex = BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
                        if (!string.Equals(actualHex, expectedSha256, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException("Контрольная сумма SHA-256 файла обновления не совпадает.");
                    }
                }

                if (isInstallerAsset)
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = newExe,
                        Arguments = string.Format("--silent-update --dir=\"{0}\"", exeDir),
                        WorkingDirectory = stagingDir,
                        UseShellExecute = false
                    };
                    using (Process p = Process.Start(psi))
                    {
                        if (p == null)
                            throw new InvalidOperationException("Не удалось запустить установщик обновления.");
                    }
                    handoffSucceeded = true;
                    return;
                }

                if (isProtectedTarget)
                    throw new InvalidOperationException("Для обновления установленной версии используйте ApexConnectSetup.exe со страницы релизов GitHub.");

                int pid = Process.GetCurrentProcess().Id;
                var helperPsi = new ProcessStartInfo
                {
                    FileName = newExe,
                    Arguments = string.Format("--apply-portable-update --pid={0} --target=\"{1}\" --sha256={2}", pid, currentExe, expectedSha256),
                    WorkingDirectory = stagingDir,
                    UseShellExecute = false
                };
                using (Process p = Process.Start(helperPsi))
                {
                    if (p == null)
                        throw new InvalidOperationException("Не удалось запустить модуль обновления.");
                }
                handoffSucceeded = true;
            }
            finally
            {
                if (!handoffSucceeded && !string.IsNullOrEmpty(stagingDir))
                {
                    try { if (Directory.Exists(stagingDir)) Directory.Delete(stagingDir, true); } catch { }
                }
                UpdateLock.Release();
            }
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

        internal static bool IsValidSha256Hex(string hex)
        {
            if (string.IsNullOrWhiteSpace(hex))
                return false;
            string s = hex.Trim();
            if (s.Length != 64)
                return false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                bool ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!ok) return false;
            }
            return true;
        }

        internal static string ComputeFileSha256(string path)
        {
            using (var fs = File.OpenRead(path))
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(fs);
                return BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
            }
        }

        private static bool IsAllowedGitHubDownloadUri(string rawUrl)
        {
            Uri uri;
            if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out uri))
                return false;
            if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                return false;
            string host = uri.Host;
            return string.Equals(host, "github.com", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(host, "objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(host, "release-assets.githubusercontent.com", StringComparison.OrdinalIgnoreCase) ||
                   host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsRegisteredInstallation(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return false;
            try
            {
                string fullDir = NormalizeDirWithTrailingSep(dir);
                foreach (RegistryKey hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
                {
                    try
                    {
                        using (var key = hive.OpenSubKey(UninstallSubKey, false))
                        {
                            string loc = key != null ? key.GetValue("InstallLocation") as string : null;
                            if (!string.IsNullOrWhiteSpace(loc) &&
                                string.Equals(NormalizeDirWithTrailingSep(loc), fullDir, StringComparison.OrdinalIgnoreCase))
                                return true;
                        }
                    }
                    catch { }
                }
            }
            catch { }
            return false;
        }

        private static string NormalizeDirWithTrailingSep(string dir)
        {
            string full = Path.GetFullPath(dir);
            return full.EndsWith("\\", StringComparison.Ordinal) ? full : full + "\\";
        }

        internal static bool IsPathInsideDirectory(string candidateDir, string baseDir)
        {
            if (string.IsNullOrWhiteSpace(candidateDir) || string.IsNullOrWhiteSpace(baseDir))
                return false;
            try
            {
                string cand = NormalizeDirWithTrailingSep(candidateDir);
                string root = NormalizeDirWithTrailingSep(baseDir);
                return cand.StartsWith(root, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        internal static bool IsProtectedInstallDir(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return false;
            if (dir.Length < 3 || dir[1] != ':' || (dir[2] != '\\' && dir[2] != '/'))
                return false;
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            return IsPathInsideDirectory(dir, pf) ||
                   IsPathInsideDirectory(dir, pf86) ||
                   IsPathInsideDirectory(dir, win);
        }
    }
}
