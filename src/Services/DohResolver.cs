using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace ApexConnect.Services
{
    public static class DohResolver
    {
        private class DohQueryResult
        {
            public List<IPAddress> Addresses = new List<IPAddress>();
            public int MinTtlSeconds = int.MaxValue;
            public bool HasValidTtl;
        }

        private class CacheEntry
        {
            public List<IPAddress> Addresses { get; set; }
            public DateTime ExpiresAt { get; set; }
        }

        private class DohEndpointDef
        {
            public string Name { get; set; }
            public string Template { get; set; }
        }

        private static readonly DohEndpointDef[] SeedEndpoints =
        {
            new DohEndpointDef { Name = "dns.google", Template = "https://dns.google/resolve?name={0}&type=A" },
            new DohEndpointDef { Name = "dns.adguard-dns.com", Template = "https://dns.adguard-dns.com/resolve?name={0}&type=A" },
            new DohEndpointDef { Name = "1.0.0.1", Template = "https://1.0.0.1/dns-query?name={0}&type=A" },
            new DohEndpointDef { Name = "1.1.1.1", Template = "https://1.1.1.1/dns-query?name={0}&type=A" }
        };

        private static volatile DohEndpointDef[] _orderedEndpoints = SeedEndpoints;
        public static volatile string LastDohSummary = "dns.google";

        private static readonly ConcurrentDictionary<string, CacheEntry> Cache =
            new ConcurrentDictionary<string, CacheEntry>(StringComparer.OrdinalIgnoreCase);

        private static readonly HttpClient Http;

        static DohResolver()
        {
            try
            {
                ServicePointManager.DefaultConnectionLimit = 64;
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            }
            catch { }

            var handler = new HttpClientHandler
            {
                UseProxy = false,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            };
            Http = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromMilliseconds(1500)
            };
            Http.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/dns-json");
            Http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "ApexConnect/2.0");
        }

        public static async Task<List<IPAddress>> ResolveWithSystemFallbackAsync(string hostname, CancellationToken ct = default(CancellationToken))
        {
            if (string.IsNullOrWhiteSpace(hostname))
                return new List<IPAddress>();

            IPAddress directIp;
            if (IPAddress.TryParse(hostname.Trim(), out directIp))
                return IsValidPublicIpv4(directIp) ? new List<IPAddress> { directIp } : new List<IPAddress>();

            List<IPAddress> dohIps = await ResolveAsync(hostname, ct).ConfigureAwait(false);
            if (dohIps != null && dohIps.Count > 0)
                return dohIps;

            // Only fall back to system DNS when DoH returned nothing, bounded to 1200ms so dead DNS never stalls connections
            return await ResolveSystemIpv4Async(hostname, 1200, ct).ConfigureAwait(false);
        }

        internal static bool IsValidPublicIpv4(IPAddress ip)
        {
            if (ip == null || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
                return false;
            if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.None))
                return false;
            byte[] b = ip.GetAddressBytes();
            if (b[0] == 0 || b[0] == 10 || b[0] == 127 || b[0] >= 224)
                return false;
            if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) // CGNAT 100.64.0.0/10
                return false;
            if (b[0] == 169 && b[1] == 254) // Link-local 169.254.0.0/16
                return false;
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) // RFC 1918 172.16.0.0/12
                return false;
            if (b[0] == 192 && b[1] == 168) // RFC 1918 192.168.0.0/16
                return false;
            if (b[0] == 198 && (b[1] == 18 || b[1] == 19)) // RFC 2544 / Fake-IP TUN (Clash/sing-box/Mihomo)
                return false;
            return true;
        }

        private static async Task<List<IPAddress>> ResolveSystemIpv4Async(string hostname, int timeoutMs, CancellationToken ct)
        {
            var list = new List<IPAddress>();
            try
            {
                Task<IPAddress[]> dnsTask = Dns.GetHostAddressesAsync(hostname);
                using (var delayCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    Task delayTask = Task.Delay(timeoutMs, delayCts.Token);
                    Task completed = await Task.WhenAny(dnsTask, delayTask).ConfigureAwait(false);
                    if (completed != dnsTask)
                    {
                        var unused = dnsTask.ContinueWith(
                            t => { var ignored = t.Exception; },
                            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
                        return list;
                    }
                    delayCts.Cancel();
                }

                IPAddress[] addrs = await dnsTask.ConfigureAwait(false);
                foreach (IPAddress ip in addrs)
                {
                    if (IsValidPublicIpv4(ip) && !list.Contains(ip))
                        list.Add(ip);
                }
            }
            catch (OperationCanceledException)
            {
                if (ct.IsCancellationRequested) throw;
            }
            catch { }
            return list;
        }

        public static async Task<List<IPAddress>> ResolveAsync(string hostname, CancellationToken ct = default(CancellationToken))
        {
            if (string.IsNullOrWhiteSpace(hostname))
                return new List<IPAddress>();

            IPAddress directIp;
            if (IPAddress.TryParse(hostname.Trim(), out directIp))
                return IsValidPublicIpv4(directIp) ? new List<IPAddress> { directIp } : new List<IPAddress>();

            CacheEntry cached;
            if (Cache.TryGetValue(hostname, out cached) && cached.ExpiresAt > DateTime.UtcNow)
                return new List<IPAddress>(cached.Addresses);

            DohEndpointDef[] currentEndpoints = _orderedEndpoints;
            string escaped = Uri.EscapeDataString(hostname);
            var merged = new List<IPAddress>();
            int minTtl = int.MaxValue;
            bool allAcceptedHavePositiveTtl = true;

            // Fast race: return quickly once any healthy DoH responds (+180ms grace for diverse IPs) instead of waiting 1500ms on a dead server
            using (var raceCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                var tasks = new List<Task<DohQueryResult>>(currentEndpoints.Length);
                foreach (DohEndpointDef ep in currentEndpoints)
                    tasks.Add(QuerySingleDohAsync(string.Format(ep.Template, escaped), raceCts.Token));

                DateTime? graceDeadlineUtc = null;
                while (tasks.Count > 0)
                {
                    Task<DohQueryResult> finished;
                    if (graceDeadlineUtc.HasValue)
                    {
                        int remainMs = (int)(graceDeadlineUtc.Value - DateTime.UtcNow).TotalMilliseconds;
                        if (remainMs <= 0)
                            break;
                        using (var graceCts = CancellationTokenSource.CreateLinkedTokenSource(raceCts.Token))
                        {
                            Task delayTask = Task.Delay(remainMs, graceCts.Token);
                            var waitList = new List<Task>(tasks.Count + 1);
                            waitList.AddRange(tasks);
                            waitList.Add(delayTask);
                            Task winner = await Task.WhenAny(waitList).ConfigureAwait(false);
                            graceCts.Cancel();
                            if (winner == delayTask)
                            {
                                ct.ThrowIfCancellationRequested();
                                break;
                            }
                            finished = (Task<DohQueryResult>)winner;
                        }
                    }
                    else
                    {
                        finished = await Task.WhenAny(tasks).ConfigureAwait(false);
                    }

                    tasks.Remove(finished);
                    DohQueryResult res = null;
                    try { res = await finished.ConfigureAwait(false); }
                    catch (OperationCanceledException) { if (ct.IsCancellationRequested) throw; }
                    catch { }
                    if (res == null || res.Addresses.Count == 0) continue;

                    bool contributed = false;
                    foreach (var ip in res.Addresses)
                    {
                        if (!merged.Contains(ip) && merged.Count < 8)
                        {
                            merged.Add(ip);
                            contributed = true;
                        }
                    }
                    if (contributed)
                    {
                        if (!res.HasValidTtl || res.MinTtlSeconds <= 0)
                            allAcceptedHavePositiveTtl = false;
                        else if (res.MinTtlSeconds < minTtl)
                            minTtl = res.MinTtlSeconds;
                    }
                    if (merged.Count >= 8)
                        break;
                    if (!graceDeadlineUtc.HasValue)
                        graceDeadlineUtc = DateTime.UtcNow.AddMilliseconds(180);
                }
                raceCts.Cancel();
            }

            ct.ThrowIfCancellationRequested();
            if (merged.Count > 0 && allAcceptedHavePositiveTtl && minTtl > 0 && minTtl < int.MaxValue)
            {
                int cacheSeconds = Math.Min(minTtl, 300);
                Cache[hostname] = new CacheEntry
                {
                    Addresses = new List<IPAddress>(merged),
                    ExpiresAt = DateTime.UtcNow.AddSeconds(cacheSeconds)
                };
                PruneCacheIfNeeded();
            }
            return merged;
        }

        private static void PruneCacheIfNeeded()
        {
            int remaining = Cache.Count;
            if (remaining <= 512)
                return;

            DateTime now = DateTime.UtcNow;
            foreach (var kv in Cache)
            {
                if (kv.Value.ExpiresAt <= now || remaining > 512)
                {
                    CacheEntry removed;
                    if (Cache.TryRemove(kv.Key, out removed))
                        remaining--;
                }
            }
        }

        public static async Task<string> RefreshEndpointOrderAsync(CancellationToken ct = default(CancellationToken))
        {
            ClearCache();
            var healthy = new List<KeyValuePair<int, DohEndpointDef>>();
            var failed = new List<DohEndpointDef>();

            var probeTasks = new List<Task<Tuple<DohEndpointDef, int, bool>>>(SeedEndpoints.Length);
            foreach (DohEndpointDef ep in SeedEndpoints)
                probeTasks.Add(ProbeDohEndpointAsync(ep, ct));

            Tuple<DohEndpointDef, int, bool>[] measured = await Task.WhenAll(probeTasks).ConfigureAwait(false);
            foreach (var item in measured)
            {
                if (item.Item3)
                    healthy.Add(new KeyValuePair<int, DohEndpointDef>(item.Item2, item.Item1));
                else
                    failed.Add(item.Item1);
            }

            if (healthy.Count > 0)
            {
                healthy.Sort((a, b) => a.Key.CompareTo(b.Key));
                var updated = new List<DohEndpointDef>(SeedEndpoints.Length);
                foreach (var h in healthy)
                    updated.Add(h.Value);
                foreach (var f in failed)
                    updated.Add(f);
                _orderedEndpoints = updated.ToArray();
                string best = string.Format("{0} ({1} мс, {2}/{3})", healthy[0].Value.Name, healthy[0].Key, healthy.Count, SeedEndpoints.Length);
                LastDohSummary = best;
                return best;
            }

            LastDohSummary = "оффлайн";
            return LastDohSummary;
        }

        private static async Task<Tuple<DohEndpointDef, int, bool>> ProbeDohEndpointAsync(DohEndpointDef ep, CancellationToken ct)
        {
            var sw = Stopwatch.StartNew();
            var res = await QuerySingleDohAsync(string.Format(ep.Template, "cloudflare.com"), ct).ConfigureAwait(false);
            sw.Stop();
            return Tuple.Create(ep, Math.Max(1, (int)sw.ElapsedMilliseconds), res != null && res.Addresses.Count > 0);
        }

        private static async Task<DohQueryResult> QuerySingleDohAsync(string url, CancellationToken ct)
        {
            var result = new DohQueryResult { HasValidTtl = true };
            try
            {
                using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                using (var resp = await Http.SendAsync(req, ct).ConfigureAwait(false))
                {
                    if (!resp.IsSuccessStatusCode)
                        return result;

                    string json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    var serializer = new JavaScriptSerializer();
                    var parsed = serializer.Deserialize<Dictionary<string, object>>(json);
                    if (parsed == null || !parsed.ContainsKey("Answer"))
                        return result;

                    var answers = parsed["Answer"] as ArrayList;
                    if (answers == null)
                        return result;

                    foreach (object item in answers)
                    {
                        var row = item as Dictionary<string, object>;
                        if (row == null) continue;
                        if (!row.ContainsKey("type") || Convert.ToInt32(row["type"]) != 1) continue;
                        if (!row.ContainsKey("data")) continue;
                        IPAddress ip;
                        if (IPAddress.TryParse(Convert.ToString(row["data"]), out ip) && IsValidPublicIpv4(ip) && !result.Addresses.Contains(ip))
                        {
                            result.Addresses.Add(ip);
                            int ttl;
                            if (row.ContainsKey("TTL") && int.TryParse(Convert.ToString(row["TTL"]), out ttl) && ttl > 0)
                            {
                                if (ttl < result.MinTtlSeconds)
                                    result.MinTtlSeconds = ttl;
                            }
                            else
                            {
                                result.HasValidTtl = false;
                                result.MinTtlSeconds = 0;
                            }
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                if (ct.IsCancellationRequested) throw;
            }
            catch { }
            return result;
        }

        public static void ClearCache()
        {
            Cache.Clear();
        }
    }
}
