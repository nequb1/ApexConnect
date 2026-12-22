using System;
using System.Collections.Generic;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using ApexConnect.Models;

namespace ApexConnect.Services
{
    public enum DpiStrategy
    {
        ZapretMultiSplit = 0,
        TcpSniSplit = 1,
        TlsRecordSniSplit = 2,
        TlsRecordHeaderSplit = 3,
        OobSniSplit = 4,
        Direct = 5
    }

    /// <summary>
    /// Stream wrapper that applies a DPI bypass strategy to the initial TLS ClientHello write.
    /// </summary>
    public class FragmentingStream : System.IO.Stream
    {
        private readonly Socket _socket;
        private readonly NetworkStream _inner;
        private readonly DpiStrategy _strategy;
        private readonly int _fragSize;
        private readonly SemaphoreSlim _writeLock = new SemaphoreSlim(1, 1);
        private bool _firstWriteDone;

        public FragmentingStream(Socket socket, NetworkStream inner, DpiStrategy strategy, int fragSize)
        {
            _socket = socket;
            _inner = inner;
            _strategy = strategy;
            _fragSize = fragSize;
        }

        public override bool CanRead { get { return _inner.CanRead; } }
        public override bool CanSeek { get { return false; } }
        public override bool CanWrite { get { return _inner.CanWrite; } }
        public override bool CanTimeout { get { return _inner.CanTimeout; } }
        public override int ReadTimeout { get { return _inner.ReadTimeout; } set { _inner.ReadTimeout = value; } }
        public override int WriteTimeout { get { return _inner.WriteTimeout; } set { _inner.WriteTimeout = value; } }
        public override long Length { get { return _inner.Length; } }
        public override long Position { get { return _inner.Position; } set { throw new NotSupportedException(); } }
        public override void Flush() { _inner.Flush(); }
        public override long Seek(long offset, System.IO.SeekOrigin origin) { throw new NotSupportedException(); }
        public override void SetLength(long value) { throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            return _inner.Read(buffer, offset, count);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return _inner.ReadAsync(buffer, offset, count, cancellationToken);
        }

        public override IAsyncResult BeginRead(byte[] buffer, int offset, int count, AsyncCallback callback, object state)
        {
            return _inner.BeginRead(buffer, offset, count, callback, state);
        }

        public override int EndRead(IAsyncResult asyncResult)
        {
            return _inner.EndRead(asyncResult);
        }

        private static void ValidateBufferArgs(byte[] buffer, int offset, int count)
        {
            if (buffer == null) throw new ArgumentNullException("buffer");
            if (offset < 0 || count < 0 || offset + count > buffer.Length)
                throw new ArgumentOutOfRangeException("count");
        }

        public override IAsyncResult BeginWrite(byte[] buffer, int offset, int count, AsyncCallback callback, object state)
        {
            ValidateBufferArgs(buffer, offset, count);
            var tcs = new TaskCompletionSource<bool>(state);
            WriteAsync(buffer, offset, count, CancellationToken.None).ContinueWith(t =>
            {
                if (t.IsFaulted && t.Exception != null) tcs.TrySetException(t.Exception.InnerExceptions);
                else if (t.IsCanceled) tcs.TrySetCanceled();
                else tcs.TrySetResult(true);
                if (callback != null) callback(tcs.Task);
            });
            return tcs.Task;
        }

        public override void EndWrite(IAsyncResult asyncResult)
        {
            if (asyncResult is Task)
                ((Task)asyncResult).GetAwaiter().GetResult();
            else
                _inner.EndWrite(asyncResult);
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            WriteAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult();
        }

        public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            ValidateBufferArgs(buffer, offset, count);
            if (count == 0)
                return;

            await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (!_firstWriteDone)
                {
                    _firstWriteDone = true;
                    byte[] slice = new byte[count];
                    Buffer.BlockCopy(buffer, offset, slice, 0, count);
                    if (TlsBypassEngine.IsTlsClientHello(slice, count))
                    {
                        await TlsBypassEngine.SendWithStrategyAsync(_socket, _inner, slice, count, _strategy, _fragSize, cancellationToken).ConfigureAwait(false);
                        return;
                    }
                }
                await _inner.WriteAsync(buffer, offset, count, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _writeLock.Release();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try { _inner.Dispose(); } catch { }
                try { _writeLock.Dispose(); } catch { }
            }
            base.Dispose(disposing);
        }
    }

    public static class TlsBypassEngine
    {
        public static bool IsTlsClientHello(byte[] buf, int len)
        {
            return len > 45 && buf[0] == 0x16 && buf[1] == 0x03 && buf[5] == 0x01;
        }

        public static int FindSniOffset(byte[] buf, int len, out int sniLength)
        {
            sniLength = 0;
            if (!IsTlsClientHello(buf, len))
                return -1;

            try
            {
                int recLen = (buf[3] << 8) | buf[4];
                int end = Math.Min(len, 5 + recLen);

                int pos = 43;
                if (pos >= end) return -1;

                int sidLen = buf[pos];
                pos += 1 + sidLen;
                if (pos + 2 > end) return -1;

                int csLen = (buf[pos] << 8) | buf[pos + 1];
                pos += 2 + csLen;
                if (pos + 1 > end) return -1;

                int compLen = buf[pos];
                pos += 1 + compLen;
                if (pos + 2 > end) return -1;

                int extTotalLen = (buf[pos] << 8) | buf[pos + 1];
                pos += 2;
                int extEnd = Math.Min(end, pos + extTotalLen);

                while (pos + 4 <= extEnd)
                {
                    int extType = (buf[pos] << 8) | buf[pos + 1];
                    int extLen = (buf[pos + 2] << 8) | buf[pos + 3];
                    pos += 4;
                    if (extLen < 0 || pos + extLen > extEnd)
                        break;

                    int thisExtEnd = pos + extLen;
                    if (extType == 0x0000 && extLen >= 5)
                    {
                        int listLen = (buf[pos] << 8) | buf[pos + 1];
                        int listEnd = pos + 2 + listLen;
                        if (listLen >= 3 && listEnd <= thisExtEnd)
                        {
                            int entryPos = pos + 2;
                            while (entryPos + 3 <= listEnd)
                            {
                                byte nameType = buf[entryPos];
                                int nameLen = (buf[entryPos + 1] << 8) | buf[entryPos + 2];
                                int nameOffset = entryPos + 3;
                                if (nameOffset + nameLen > listEnd)
                                    break;
                                if (nameType == 0x00 && nameLen > 0)
                                {
                                    sniLength = nameLen;
                                    return nameOffset;
                                }
                                entryPos = nameOffset + nameLen;
                            }
                        }
                    }
                    pos = thisExtEnd;
                }
            }
            catch { }

            return -1;
        }

        public static List<byte[]> BuildSplitTlsRecords(byte[] buf, int len, int[] payloadSplitOffsets)
        {
            var chunks = new List<byte[]>();
            if (!IsTlsClientHello(buf, len))
            {
                var copy = new byte[len];
                Buffer.BlockCopy(buf, 0, copy, 0, len);
                chunks.Add(copy);
                return chunks;
            }

            int recLen = (buf[3] << 8) | buf[4];
            if (recLen <= 12)
            {
                var copy = new byte[len];
                Buffer.BlockCopy(buf, 0, copy, 0, len);
                chunks.Add(copy);
                return chunks;
            }
            if (5 + recLen > len)
            {
                // Multi-segment ClientHello (e.g. PQ/ML-KEM > 1400B): fall back to TCP-level slicing
                int sniLen;
                int sniPos = FindSniOffset(buf, len, out sniLen);
                int[] tcpPoints = sniPos > 0 ? new[] { 1, sniPos + 2 } : new[] { 1, Math.Min(len - 1, 24) };
                return SliceBuffer(buf, len, tcpPoints);
            }

            byte verMajor = buf[1];
            byte verMinor = buf[2];

            var points = new List<int> { 0 };
            foreach (int rawSplit in payloadSplitOffsets)
            {
                if (rawSplit >= 6 && rawSplit < recLen && !points.Contains(rawSplit))
                    points.Add(rawSplit);
            }
            points.Sort();
            points.Add(recLen);

            for (int i = 0; i < points.Count - 1; i++)
            {
                int start = points[i];
                int segLen = points[i + 1] - start;
                if (segLen <= 0) continue;

                byte[] record = new byte[5 + segLen];
                record[0] = 0x16;
                record[1] = verMajor;
                record[2] = verMinor;
                record[3] = (byte)(segLen >> 8);
                record[4] = (byte)(segLen & 0xFF);
                Buffer.BlockCopy(buf, 5 + start, record, 5, segLen);
                chunks.Add(record);
            }

            if (5 + recLen < len)
            {
                int tailLen = len - (5 + recLen);
                byte[] tail = new byte[tailLen];
                Buffer.BlockCopy(buf, 5 + recLen, tail, 0, tailLen);
                chunks.Add(tail);
            }

            return chunks;
        }

        public static async Task SendWithStrategyAsync(Socket socket, NetworkStream stream, byte[] buf, int len, DpiStrategy strategy, int fragSize, CancellationToken ct)
        {
            if (strategy == DpiStrategy.Direct || !IsTlsClientHello(buf, len))
            {
                await stream.WriteAsync(buf, 0, len, ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
                return;
            }

            int sniLen;
            int sniOffset = FindSniOffset(buf, len, out sniLen);

            // Zapret-style multisplit: split at 1, 3, sniStart, sniMid, sniEnd (equivalent to split-pos=1,sniext+1,host+1,midsld)
            if (strategy == DpiStrategy.ZapretMultiSplit)
            {
                int p1 = 1;
                int p2 = 3;
                int p3 = sniOffset > 8 ? sniOffset : Math.Min(len - 1, 24);
                int p4 = sniOffset > 8 ? (sniOffset + Math.Max(1, sniLen / 2)) : Math.Min(len - 1, 44);
                int p5 = sniOffset > 8 ? (sniOffset + sniLen) : Math.Min(len - 1, 64);
                var multiChunks = SliceBuffer(buf, len, new[] { p1, p2, p3, p4, p5 });
                await WriteChunksWithDelayAsync(stream, multiChunks, 1, ct).ConfigureAwait(false);
                return;
            }

            if (strategy == DpiStrategy.TcpSniSplit)
            {
                int tcpSplit1 = sniOffset > 8 ? sniOffset + Math.Max(1, sniLen / 3) : Math.Min(len - 1, 24);
                int tcpSplit2 = sniOffset > 8 ? sniOffset + Math.Max(2, (sniLen * 2) / 3) : Math.Min(len - 1, 52);
                var tcpChunks = SliceBuffer(buf, len, new[] { tcpSplit1, tcpSplit2 });
                await WriteChunksWithDelayAsync(stream, tcpChunks, 2, ct).ConfigureAwait(false);
                return;
            }

            if (strategy == DpiStrategy.TlsRecordSniSplit)
            {
                int payloadSniStart = sniOffset > 11 ? (sniOffset - 5) : 44;
                int split1 = payloadSniStart;
                int split2 = payloadSniStart + Math.Max(1, sniLen / 2);
                var records = BuildSplitTlsRecords(buf, len, new[] { split1, split2 });
                await WriteChunksWithDelayAsync(stream, records, 2, ct).ConfigureAwait(false);
                return;
            }

            if (strategy == DpiStrategy.TlsRecordHeaderSplit)
            {
                int cut = Math.Max(10, Math.Min(fragSize + 8, 32));
                int cut2 = sniOffset > 11 ? (sniOffset - 5 + Math.Max(1, sniLen / 2)) : (cut + 28);
                var records = BuildSplitTlsRecords(buf, len, new[] { cut, cut2 });
                await WriteChunksWithDelayAsync(stream, records, 2, ct).ConfigureAwait(false);
                return;
            }

            // Smart OOB split: insert TCP urgent byte strictly inside first subdomain/domain prefix (<=6 chars for www., <=4 chars otherwise)
            // and chunk long SNI hostnames (e.g. youtubei.googleapis.com / *.googlevideo.com) so TSPU sees no complete blocked keyword.
            if (sniOffset > 8 && sniLen > 3)
            {
                string sniStr = System.Text.Encoding.ASCII.GetString(buf, sniOffset, sniLen).ToLowerInvariant();
                int relCut = sniStr.StartsWith("www.", StringComparison.Ordinal)
                    ? Math.Min(sniLen - 1, 6)
                    : Math.Max(2, Math.Min(4, sniLen / 2));
                int oobSplit = Math.Min(len - 1, sniOffset + relCut);

                await stream.WriteAsync(buf, 0, oobSplit, ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
                await Task.Delay(2, ct).ConfigureAwait(false);
                socket.Send(new byte[] { 0x61 }, 0, 1, SocketFlags.OutOfBand);
                await Task.Delay(1, ct).ConfigureAwait(false);

                int sniEnd = Math.Min(len, sniOffset + sniLen);
                int pos = oobSplit;
                while (pos + 6 < sniEnd)
                {
                    await stream.WriteAsync(buf, pos, 5, ct).ConfigureAwait(false);
                    await stream.FlushAsync(ct).ConfigureAwait(false);
                    await Task.Delay(1, ct).ConfigureAwait(false);
                    pos += 5;
                }
                await stream.WriteAsync(buf, pos, len - pos, ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
                return;
            }

            int fallbackCut = Math.Min(len - 1, 36);
            await stream.WriteAsync(buf, 0, fallbackCut, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
            await Task.Delay(2, ct).ConfigureAwait(false);
            socket.Send(new byte[] { 0x61 }, 0, 1, SocketFlags.OutOfBand);
            await Task.Delay(1, ct).ConfigureAwait(false);
            await stream.WriteAsync(buf, fallbackCut, len - fallbackCut, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
        }

        private static List<byte[]> SliceBuffer(byte[] buf, int len, int[] splits)
        {
            var chunks = new List<byte[]>();
            var points = new List<int> { 0 };
            foreach (int p in splits)
            {
                if (p > 0 && p < len && !points.Contains(p))
                    points.Add(p);
            }
            points.Sort();
            points.Add(len);

            for (int i = 0; i < points.Count - 1; i++)
            {
                int start = points[i];
                int segLen = points[i + 1] - start;
                byte[] part = new byte[segLen];
                Buffer.BlockCopy(buf, start, part, 0, segLen);
                chunks.Add(part);
            }
            return chunks;
        }

        private static async Task WriteChunksWithDelayAsync(NetworkStream stream, List<byte[]> chunks, int delayMs, CancellationToken ct)
        {
            for (int i = 0; i < chunks.Count; i++)
            {
                byte[] c = chunks[i];
                await stream.WriteAsync(c, 0, c.Length, ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
                if (i < chunks.Count - 1 && delayMs > 0)
                    await Task.Delay(delayMs, ct).ConfigureAwait(false);
            }
        }

        public static List<UpstreamProxyEntry> ParseProxyPool(AppConfig cfg)
        {
            var result = new List<UpstreamProxyEntry>();
            if (cfg == null) return result;

            if (cfg.UseUpstreamProxy && !string.IsNullOrWhiteSpace(cfg.UpstreamHost))
            {
                result.Add(new UpstreamProxyEntry
                {
                    Protocol = string.Equals(cfg.UpstreamType, "HTTP", StringComparison.OrdinalIgnoreCase) ? "HTTP" : "SOCKS5",
                    Host = cfg.UpstreamHost.Trim(),
                    Port = cfg.UpstreamPort > 0 ? cfg.UpstreamPort : 1080,
                    Username = cfg.UpstreamUser ?? "",
                    Password = cfg.UpstreamPass ?? ""
                });
            }

            if (!string.IsNullOrWhiteSpace(cfg.FailoverProxyList))
            {
                string[] lines = cfg.FailoverProxyList.Split(new[] { '\r', '\n', ';', ',' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (string raw in lines)
                {
                    UpstreamProxyEntry entry = TryParseProxyLine(raw.Trim());
                    if (entry != null)
                        result.Add(entry);
                }
            }

            return result;
        }

        public static UpstreamProxyEntry TryParseProxyLine(string line)
        {
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith("#"))
                return null;

            try
            {
                string protocol = "SOCKS5";
                string work = line;

                int schemeIdx = work.IndexOf("://", StringComparison.Ordinal);
                if (schemeIdx > 0)
                {
                    string scheme = work.Substring(0, schemeIdx).Trim().ToUpperInvariant();
                    if (scheme == "HTTP")
                        protocol = "HTTP";
                    else if (scheme == "SOCKS5" || scheme == "SOCKS" || scheme == "SOCKS5H")
                        protocol = "SOCKS5";
                    else
                        return null;
                    work = work.Substring(schemeIdx + 3);
                }

                string user = "";
                string pass = "";
                int atIdx = work.LastIndexOf('@');
                if (atIdx > 0)
                {
                    string auth = work.Substring(0, atIdx);
                    work = work.Substring(atIdx + 1);
                    int colon = auth.IndexOf(':');
                    if (colon >= 0)
                    {
                        user = auth.Substring(0, colon);
                        pass = auth.Substring(colon + 1);
                    }
                    else
                    {
                        user = auth;
                    }
                }

                int portSep = work.LastIndexOf(':');
                if (portSep <= 0)
                    return null;

                string host = work.Substring(0, portSep).Trim('[', ']').Trim();
                if (string.IsNullOrWhiteSpace(host))
                    return null;
                int port;
                if (!int.TryParse(work.Substring(portSep + 1).Trim(), out port) || port <= 0 || port >= 65536)
                    return null;

                return new UpstreamProxyEntry
                {
                    Protocol = protocol,
                    Host = host,
                    Port = port,
                    Username = user,
                    Password = pass
                };
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Reads exactly <paramref name="count"/> bytes from <paramref name="stream"/> or throws <see cref="System.IO.EndOfStreamException"/>.
        /// </summary>
        internal static async Task ReadExactAsync(System.IO.Stream stream, byte[] buf, int offset, int count, CancellationToken ct)
        {
            int readTotal = 0;
            while (readTotal < count)
            {
                int n = await stream.ReadAsync(buf, offset + readTotal, count - readTotal, ct).ConfigureAwait(false);
                if (n <= 0) throw new System.IO.EndOfStreamException();
                readTotal += n;
            }
        }
    }
}
