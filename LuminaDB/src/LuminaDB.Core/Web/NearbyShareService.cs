using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace LuminaDB.Core.Web
{
    /// <summary>An ephemeral same-subnet file exchange. No application, web-root or database routes.</summary>
    public sealed partial class NearbyShareService : IDisposable
    {
        public const int MaxFileBytes = 32 * 1024 * 1024;
        private const int MaxItems = 8;
        private const int TotalBytes = 64 * 1024 * 1024;
        private const int MaxHeaders = 12288;
        private readonly object _gate = new object();
        private readonly Dictionary<string, Payload> _outgoing = new Dictionary<string, Payload>();
        private readonly Dictionary<string, Payload> _incoming = new Dictionary<string, Payload>();
        private readonly HashSet<TcpClient> _clients = new HashSet<TcpClient>();
        private readonly TcpListener _listener;
        private readonly byte[] _local, _mask;
        private readonly string _secret, _host;
        private readonly Timer _expiry;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly TimeSpan _lifetime;
        private bool _stopped, _receiving;
        private int _reserved, _uploadCount, _receiveEpoch;

        public sealed class Item
        {
            internal Item(string id, string name, int length, bool text) { Id = id; Name = name; Length = length; IsText = text; }
            public string Id { get; }
            public string Name { get; }
            public int Length { get; }
            public bool IsText { get; }
        }

        private sealed class Payload
        {
            internal Item Item;
            internal byte[] Bytes;
        }

        public static NearbyShareService Start(LanAddress adapter, int minutes)
        {
            if (adapter == null || !LanAddress.IsPrivate(adapter.Address) ||
                !new[] { 15, 30, 60 }.Contains(minutes))
                throw new ArgumentException("Pick a private network adapter and a session length.");
            var address = IPAddress.Parse(adapter.Address);
            return new NearbyShareService(address, MaskFor(adapter, address), TimeSpan.FromMinutes(minutes));
        }

        // Loopback is permitted only in the isolated test constructor.
        internal NearbyShareService(IPAddress address, IPAddress mask, TimeSpan lifetime)
        {
            _local = address.GetAddressBytes();
            _mask = mask.GetAddressBytes();
            _secret = RandomId(24);
            _lifetime = lifetime;
            _listener = new TcpListener(address, 0);
            _listener.Server.ExclusiveAddressUse = true;
            _listener.Start(12);
            _host = address + ":" + ((IPEndPoint)_listener.LocalEndpoint).Port.ToString(CultureInfo.InvariantCulture);
            _expiry = new Timer(_ => Dispose(), null, lifetime, Timeout.InfiniteTimeSpan);
            _ = AcceptAsync();
        }

        public string InviteUrl => "http://" + _host + "/#" + _secret;
        public bool Active { get { lock (_gate) return Alive; } }
        public TimeSpan Remaining => _lifetime > _clock.Elapsed ? _lifetime - _clock.Elapsed : TimeSpan.Zero;
        private bool Alive => !_stopped && _clock.Elapsed < _lifetime;
        public bool Receiving
        {
            get { lock (_gate) return Alive && _receiving; }
            set { lock (_gate) { if (Alive && _receiving != value) { _receiving = value; _receiveEpoch++; } } }
        }
        public Item[] Outgoing { get { lock (_gate) return _outgoing.Values.Select(p => p.Item).ToArray(); } }
        public Item[] Incoming { get { lock (_gate) return _incoming.Values.Select(p => p.Item).ToArray(); } }

        public async Task AddFileAsync(string file, string itemName = null)
        {
            var name = CleanName(itemName ?? Path.GetFileName(file), outbound: true);
            if (name == null) throw new InvalidOperationException("This file type cannot be sent with Nearby Share.");
            using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true))
            {
                if (stream.Length <= 0 || stream.Length > MaxFileBytes) throw new InvalidOperationException("Choose a file between 1 byte and 32 MB.");
                var bytes = new byte[(int)stream.Length];
                await ReadExactlyAsync(stream, bytes, 0, bytes.Length).ConfigureAwait(false);
                if (stream.ReadByte() != -1) throw new IOException("The file changed while reading it.");
                Add(name, bytes, false);
            }
        }

        public void AddText(string name, string contents)
        {
            var clean = CleanName(name, outbound: true);
            if (clean == null || !new[] { ".txt", ".sql", ".url" }.Contains(Path.GetExtension(clean).ToLowerInvariant()))
                throw new ArgumentException("Choose a text item name ending in .txt, .sql or .url.");
            if (string.IsNullOrWhiteSpace(contents) || Encoding.UTF8.GetByteCount(contents) > 256 * 1024)
                throw new InvalidOperationException("Enter text between 1 byte and 256 KB.");
            Add(clean, Encoding.UTF8.GetBytes(contents), true);
        }

        private void Add(string name, byte[] bytes, bool text)
        {
            lock (_gate)
            {
                if (!Alive) throw new InvalidOperationException("The Nearby Share session has ended.");
                if (_outgoing.Count >= MaxItems || _outgoing.Values.Sum(p => p.Bytes.Length) + bytes.Length > TotalBytes)
                    throw new InvalidOperationException("Remove an item first. The send tray holds up to 8 items and 64 MB.");
                var item = new Item(RandomId(12), name, bytes.Length, text);
                _outgoing.Add(item.Id, new Payload { Item = item, Bytes = bytes });
            }
        }

        public void Remove(string id) { lock (_gate) _outgoing.Remove(id); }
        public void Reject(string id) { lock (_gate) _incoming.Remove(id); }

        // Only a local UI action can persist a file. The browser never controls a filesystem path.
        public string SaveReceived(string id, string receivedDirectory)
        {
            string name;
            lock (_gate)
            {
                if (!Alive || !_incoming.TryGetValue(id, out var item)) throw new InvalidOperationException("That upload is no longer pending.");
                name = item.Item.Id.Substring(0, 10) + "-" + item.Item.Name;
            }
            var root = Path.GetFullPath(receivedDirectory);
            Directory.CreateDirectory(root);
            if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("The received folder must not be a Windows junction or symbolic link.");
            return SaveReceivedAs(id, Path.Combine(root, name));
        }

        public string SaveReceivedAs(string id, string destination)
        {
            Payload item;
            lock (_gate)
            {
                if (!Alive || !_incoming.TryGetValue(id, out item)) throw new InvalidOperationException("That upload is no longer pending.");
            }
            if (string.IsNullOrWhiteSpace(destination) || !Path.IsPathRooted(destination) ||
                destination.StartsWith(@"\\.\", StringComparison.Ordinal) || destination.StartsWith(@"\\?\", StringComparison.Ordinal))
                throw new IOException("Choose a normal file path in Save As.");
            var dest = Path.GetFullPath(destination);
            if (Path.GetFileName(dest).IndexOf(':') >= 0 ||
                !string.Equals(Path.GetExtension(dest), Path.GetExtension(item.Item.Name), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Keep the original " + Path.GetExtension(item.Item.Name) + " file extension.");
            if (File.Exists(dest) || Directory.Exists(dest))
                throw new IOException("That name already exists. Choose a different file name; nothing was overwritten.");

            // Write into the chosen folder first, then publish without overwriting an existing destination.
            // A failed or canceled save does not consume the pending upload or leave a partial destination.
            string temp = Path.Combine(Path.GetDirectoryName(dest), ".luminadb-" + Guid.NewGuid().ToString("N") + ".part");
            bool created = false;
            try
            {
                using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    output.Write(item.Bytes, 0, item.Bytes.Length);
                }
                // Mark received files as untrusted on filesystems that support the Windows zone stream.
                try { File.WriteAllText(temp + ":Zone.Identifier", "[ZoneTransfer]\\r\\nZoneId=3\\r\\n"); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException || ex is ArgumentException) { }
                lock (_gate)
                {
                    if (!Alive || !_incoming.TryGetValue(id, out var pending) || !ReferenceEquals(item, pending))
                        throw new InvalidOperationException("That upload is no longer pending.");
                    File.Move(temp, dest);
                    _incoming.Remove(id);
                }
                return dest;
            }
            finally
            {
                if (created) { try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
            }
        }

        private async Task AcceptAsync()
        {
            while (Active)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false); }
                catch (ObjectDisposedException) { break; }
                catch (SocketException) { Dispose(); break; }
                lock (_gate)
                {
                    if (!Alive || _clients.Count >= 6 || !(client.Client.RemoteEndPoint is IPEndPoint remote) ||
                        !OnSubnet(remote.Address))
                    { client.Close(); continue; }
                    _clients.Add(client);
                }
                _ = ServeAsync(client);
            }
        }

        private bool OnSubnet(IPAddress address)
        {
            var b = address.GetAddressBytes();
            if (b.Length != 4) return false;
            bool loopbackTest = _local[0] == 127;
            if (!loopbackTest && !LanAddress.IsPrivate(address.ToString())) return false;
            for (int i = 0; i < 4; i++) if ((b[i] & _mask[i]) != (_local[i] & _mask[i])) return false;
            return true;
        }

        private async Task ServeAsync(TcpClient client)
        {
            try
            {
                using (var deadline = new Timer(_ => client.Close(), null, 15000, Timeout.Infinite))
                using (var stream = client.GetStream())
                {
                    var req = await ReadRequestAsync(stream).ConfigureAwait(false);
                    if (req == null) { await Error(stream, "400 Bad Request").ConfigureAwait(false); return; }
                    if (!req.Headers.TryGetValue("Host", out var host) || host != _host ||
                        (req.Headers.TryGetValue("Origin", out var origin) && origin != "http://" + _host))
                    { await Error(stream, "403 Forbidden").ConfigureAwait(false); return; }

                    if (req.Method == "GET" && req.Length == 0 && req.Path == "/")
                    { await Reply(stream, "200 OK", Page, "text/html; charset=utf-8").ConfigureAwait(false); return; }
                    if (req.Method == "GET" && req.Length == 0 && req.Path == "/app.js")
                    { await Reply(stream, "200 OK", Script, "application/javascript; charset=utf-8").ConfigureAwait(false); return; }
                    if (req.Method == "POST" && req.Length == 0 && req.Path == "/pair")
                    {
                        if (!req.Headers.TryGetValue("X-Lumina-Pair", out var provided) || !Redeem(provided))
                            await Error(stream, "403 Forbidden").ConfigureAwait(false);
                        else await Reply(stream, "200 OK", Encoding.ASCII.GetBytes(_secret)).ConfigureAwait(false);
                        return;
                    }
                    if (!req.Headers.TryGetValue("X-Lumina-Invite", out var key) || !ValidSecret(key))
                    { await Error(stream, "403 Forbidden").ConfigureAwait(false); return; }
                    if (!Active) { await Error(stream, "410 Gone").ConfigureAwait(false); return; }

                    if (req.Method == "GET" && req.Length == 0 && req.Path == "/items")
                    {
                        var list = string.Join("\n", Outgoing.Select(item =>
                            item.Id + "\t" + (item.IsText ? "1" : "0") + "\t" + item.Length.ToString(CultureInfo.InvariantCulture) + "\t" + item.Name));
                        await Reply(stream, "200 OK", Encoding.UTF8.GetBytes((Receiving ? "1\n" : "0\n") + list)).ConfigureAwait(false);
                    }
                    else if (req.Method == "GET" && req.Length == 0 && req.Path.StartsWith("/file/", StringComparison.Ordinal))
                    {
                        Payload file;
                        lock (_gate) _outgoing.TryGetValue(req.Path.Substring(6), out file);
                        if (file == null) await Error(stream, "404 Not Found").ConfigureAwait(false);
                        else
                        {
                            deadline.Change(60000, Timeout.Infinite);
                            await Reply(stream, "200 OK", file.Bytes, "application/octet-stream").ConfigureAwait(false);
                        }
                    }
                    else if (req.Method == "POST" && req.Path == "/upload")
                    {
                        deadline.Change(60000, Timeout.Infinite);
                        await UploadAsync(stream, req).ConfigureAwait(false);
                    }
                    else await Error(stream, "404 Not Found").ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException || ex is SocketException || ex is InvalidOperationException) { }
            finally { lock (_gate) _clients.Remove(client); client.Close(); }
        }

        private async Task UploadAsync(Stream stream, Request req)
        {
            if (req.Length <= 0 || req.Length > MaxFileBytes) { await Error(stream, "413 Content Too Large").ConfigureAwait(false); return; }
            if (!req.Headers.TryGetValue("Content-Type", out var type) || type != "application/octet-stream" ||
                !req.Headers.TryGetValue("X-Lumina-Name", out var encoded))
            { await Error(stream, "400 Bad Request").ConfigureAwait(false); return; }
            var name = CleanName(Uri.UnescapeDataString(encoded), outbound: false);
            if (name == null) { await Error(stream, "415 Unsupported Media Type").ConfigureAwait(false); return; }
            string denied = null;
            int epoch;
            lock (_gate)
            {
                epoch = _receiveEpoch;
                if (!Alive || !_receiving) denied = "403 Forbidden";
                else if (_uploadCount >= 2 || _incoming.Count + _uploadCount >= MaxItems ||
                    _reserved + _incoming.Values.Sum(p => p.Bytes.Length) + req.Length > TotalBytes)
                    denied = "429 Too Many Requests";
                else { _reserved += req.Length; _uploadCount++; }
            }
            if (denied != null) { await Error(stream, denied).ConfigureAwait(false); return; }

            bool accepted;
            try
            {
                if (req.Headers.ContainsKey("Expect"))
                {
                    byte[] ready = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
                    await stream.WriteAsync(ready, 0, ready.Length).ConfigureAwait(false);
                }
                var bytes = new byte[req.Length];
                int start = Math.Min(req.Prefix.Length, bytes.Length);
                Buffer.BlockCopy(req.Prefix, 0, bytes, 0, start);
                await ReadExactlyAsync(stream, bytes, start, bytes.Length - start).ConfigureAwait(false);
                lock (_gate)
                {
                    accepted = Alive && _receiving && _receiveEpoch == epoch;
                    if (accepted)
                    {
                        var item = new Item(RandomId(12), name, bytes.Length, false);
                        _incoming.Add(item.Id, new Payload { Item = item, Bytes = bytes });
                    }
                }
            }
            finally { lock (_gate) { _reserved -= req.Length; _uploadCount--; } }
            await Error(stream, accepted ? "202 Accepted" : "403 Forbidden").ConfigureAwait(false);
        }

        private sealed class Request
        {
            internal string Method, Path;
            internal int Length;
            internal Dictionary<string, string> Headers;
            internal byte[] Prefix;
        }

        private static async Task<Request> ReadRequestAsync(Stream stream)
        {
            var buf = new byte[MaxHeaders];
            int n = 0, end = -1;
            while (n < buf.Length && end < 0)
            {
                int got = await stream.ReadAsync(buf, n, buf.Length - n).ConfigureAwait(false);
                if (got == 0) return null;
                int previous = n;
                n += got;
                for (int i = Math.Max(3, previous); i < n; i++)
                    if (buf[i-3] == 13 && buf[i-2] == 10 && buf[i-1] == 13 && buf[i] == 10) { end = i + 1; break; }
            }
            if (end < 0) return null;
            for (int i = 0; i < end; i++) if ((buf[i] < 32 && buf[i] != 13 && buf[i] != 10 && buf[i] != 9) || buf[i] > 126) return null;
            var lines = Encoding.ASCII.GetString(buf, 0, end - 4).Split(new[] { "\r\n" }, StringSplitOptions.None);
            var request = lines[0].Split(' ');
            if (request.Length != 3 || request[2] != "HTTP/1.1" || request[1].Length > 256) return null;
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in lines.Skip(1))
            {
                int colon = line.IndexOf(':');
                if (colon <= 0) return null;
                var field = line.Substring(0, colon);
                var value = line.Substring(colon + 1).Trim();
                if (!HeaderName.IsMatch(field) || value.Any(char.IsControl) || headers.ContainsKey(field)) return null;
                headers.Add(field, value);
            }
            if (headers.ContainsKey("Transfer-Encoding") ||
                (headers.TryGetValue("Expect", out var expect) && !string.Equals(expect, "100-continue", StringComparison.OrdinalIgnoreCase))) return null;
            int length = 0;
            if (headers.TryGetValue("Content-Length", out var cl) &&
                (!int.TryParse(cl, NumberStyles.None, CultureInfo.InvariantCulture, out length) || length < 0)) return null;
            if (n - end > length) return null;
            var prefix = new byte[n - end];
            Buffer.BlockCopy(buf, end, prefix, 0, prefix.Length);
            return new Request { Method = request[0], Path = request[1], Headers = headers, Length = length, Prefix = prefix };
        }

        private static readonly Regex HeaderName = new Regex(@"\A[A-Za-z0-9-]+\z", RegexOptions.CultureInvariant);
        private static readonly Regex FileName = new Regex(@"\A[\p{L}\p{M}\p{Nd} _().-]{1,100}\z", RegexOptions.CultureInvariant);
        internal static string CleanName(string name, bool outbound)
        {
            if (string.IsNullOrEmpty(name) || name.Length > 100 || name.Trim() != name ||
                name.StartsWith(".", StringComparison.Ordinal) || !FileName.IsMatch(name)) return null;
            string ext = Path.GetExtension(name).ToLowerInvariant();
            if (Array.IndexOf(outbound ? SendExtensions : ReceiveExtensions, ext) < 0) return null;
            return name;
        }

        private static readonly string[] ReceiveExtensions = { ".sql", ".csv", ".xlsx", ".zip" };
        private static readonly string[] SendExtensions = { ".sql", ".csv", ".xlsx", ".zip", ".txt", ".svg", ".png", ".pdf", ".json", ".mmd", ".url" };

        private bool ValidSecret(string key)
        {
            if (key.Length != _secret.Length) return false;
            int mismatch = 0;
            for (int i = 0; i < key.Length; i++) mismatch |= key[i] ^ _secret[i];
            return mismatch == 0;
        }

        private static async Task ReadExactlyAsync(Stream stream, byte[] bytes, int offset, int count)
        {
            while (count > 0)
            {
                int got = await stream.ReadAsync(bytes, offset, count).ConfigureAwait(false);
                if (got == 0) throw new EndOfStreamException();
                offset += got;
                count -= got;
            }
        }

        private static string RandomId(int size)
        {
            var bytes = new byte[size];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        private static Task Error(Stream stream, string status) => Reply(stream, status, Encoding.UTF8.GetBytes(status));
        private static async Task Reply(Stream stream, string status, byte[] bytes, string type = "text/plain; charset=utf-8")
        {
            var headers = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + "\r\nConnection: close\r\nContent-Length: " +
                bytes.Length.ToString(CultureInfo.InvariantCulture) + "\r\nContent-Type: " + type +
                "\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nX-Content-Type-Options: nosniff\r\n" +
                "X-Frame-Options: DENY\r\nContent-Security-Policy: default-src 'none'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'; " +
                "script-src 'self'; style-src 'unsafe-inline'; connect-src 'self'\r\n\r\n");
            await stream.WriteAsync(headers, 0, headers.Length).ConfigureAwait(false);
            await stream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_stopped) return;
                _stopped = true;
                _expiry?.Dispose();
                EndPairing();
                _listener.Stop();
                foreach (var client in _clients) client.Close();
                _clients.Clear();
                _outgoing.Clear();
                _incoming.Clear();
            }
        }
    }
}

