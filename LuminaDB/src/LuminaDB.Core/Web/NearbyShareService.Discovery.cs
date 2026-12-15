using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace LuminaDB.Core.Web
{
    /// <summary>One permissioned, directed broadcast when Find PCs is clicked. Never sends names, files or credentials over UDP.</summary>
    public sealed partial class NearbyShareService
    {
        private const int SearchPort = 48138;
        private const string Hello = "LUMINA-NEARBY/1 FIND ";
        private const string Here = "LUMINA-NEARBY/1 HERE ";
        private const string Padding = " ........";
        private static readonly Regex IdPattern = new Regex(@"\A[A-Za-z0-9_-]{32}\z", RegexOptions.CultureInvariant);
        private static readonly Regex CodePattern = new Regex(@"\A[A-Za-z0-9_-]{12}\z", RegexOptions.CultureInvariant);
        private UdpClient _discovery;
        private Timer _pairTimer;
        private string _pairCode;
        private int _pairTries;
        private TimeSpan _pairUntil;

        public sealed class Peer
        {
            internal Peer(IPAddress address, int port) { Address = address; Port = port; }
            public IPAddress Address { get; }
            public int Port { get; }
            public override string ToString() => "LuminaDB at " + Address + ":" + Port.ToString(CultureInfo.InvariantCulture);
        }

        public bool Pairing { get { lock (_gate) return Alive && _pairCode != null && _clock.Elapsed < _pairUntil; } }

        public string EnablePairing()
        {
            lock (_gate)
            {
                if (!Alive) throw new InvalidOperationException("Start a session before enabling PC pairing.");
                EndPairing();
                var udp = new UdpClient(AddressFamily.InterNetwork);
                try
                {
                    udp.ExclusiveAddressUse = true;
                    udp.Client.Bind(new IPEndPoint(IPAddress.Any, SearchPort));
                    _discovery = udp;
                    string code = IssuePairCode();
                    _pairTimer = new Timer(_ =>
                    {
                        lock (_gate) if (_discovery == udp) EndPairing();
                    }, null, TimeSpan.FromMinutes(2), Timeout.InfiniteTimeSpan);
                    _ = ListenForPeersAsync(udp);
                    if (!Pairing) throw new InvalidOperationException("The discovery socket could not stay open.");
                    return code;
                }
                catch { udp.Dispose(); EndPairing(); throw; }
            }
        }

        internal string IssuePairCode()
        {
            lock (_gate)
            {
                if (!Alive) throw new InvalidOperationException("Start a session before enabling PC pairing.");
                _pairTries = 4;
                _pairUntil = _clock.Elapsed + TimeSpan.FromMinutes(2);
                return _pairCode = RandomId(9);
            }
        }

        public void EndPairing()
        {
            lock (_gate)
            {
                _pairCode = null;
                _pairTries = 0;
                _pairTimer?.Dispose();
                _pairTimer = null;
                _discovery?.Dispose();
                _discovery = null;
            }
        }

        private bool Redeem(string provided)
        {
            if (!CodePattern.IsMatch(provided ?? "")) return false;
            lock (_gate)
            {
                if (!Pairing || _pairTries <= 0) return false;
                int mismatch = 0;
                for (int i = 0; i < provided.Length; i++) mismatch |= provided[i] ^ _pairCode[i];
                if (--_pairTries == 0 || mismatch == 0) EndPairing();
                return mismatch == 0;
            }
        }

        private async Task ListenForPeersAsync(UdpClient receiver)
        {
            try
            {
                using (var sender = new UdpClient(new IPEndPoint(new IPAddress(_local), 0)))
                {
                    var replied = new Dictionary<IPAddress, TimeSpan>();
                    while (Pairing)
                    {
                        var msg = await receiver.ReceiveAsync().ConfigureAwait(false);
                        if (msg.Buffer.Length != Hello.Length + 32 + Padding.Length ||
                            msg.RemoteEndPoint.Address.Equals(new IPAddress(_local)) || !OnSubnet(msg.RemoteEndPoint.Address)) continue;
                        var query = Encoding.ASCII.GetString(msg.Buffer);
                        if (!query.StartsWith(Hello, StringComparison.Ordinal) || !query.EndsWith(Padding, StringComparison.Ordinal)) continue;
                        var nonce = query.Substring(Hello.Length, 32);
                        if (!IdPattern.IsMatch(nonce)) continue;
                        var now = _clock.Elapsed;
                        if ((replied.TryGetValue(msg.RemoteEndPoint.Address, out var previous) && now - previous < TimeSpan.FromSeconds(1)) ||
                            (replied.Count >= 24 && !replied.ContainsKey(msg.RemoteEndPoint.Address))) continue;
                        replied[msg.RemoteEndPoint.Address] = now;
                        byte[] reply = Encoding.ASCII.GetBytes(Here + nonce + " " + _host.Substring(_host.LastIndexOf(':') + 1));
                        lock (_gate)
                        {
                            if (_discovery != receiver || !Pairing) return;
                            sender.Send(reply, reply.Length, msg.RemoteEndPoint);
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is SocketException || ex is ObjectDisposedException)
            {
                lock (_gate) if (_discovery == receiver) EndPairing();
            }
        }

        private static IPAddress MaskFor(LanAddress adapter, IPAddress address)
        {
            var info = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.Name == adapter.AdapterName && n.OperationalStatus == OperationalStatus.Up)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .FirstOrDefault(a => a.Address.Equals(address));
            if (info?.IPv4Mask == null || info.IPv4Mask.Equals(IPAddress.Any))
                throw new InvalidOperationException("The selected adapter no longer has that address. Reopen Nearby Share to refresh it.");
            return info.IPv4Mask;
        }

        public static async Task<Peer[]> FindPeersAsync(LanAddress adapter)
        {
            if (adapter == null || !LanAddress.IsPrivate(adapter.Address))
                throw new ArgumentException("Choose the private network you want to search.");
            var ip = IPAddress.Parse(adapter.Address);
            var address = ip.GetAddressBytes();
            var mask = MaskFor(adapter, ip).GetAddressBytes();
            var broadcast = new IPAddress(address.Select((b, i) => (byte)(b | ~mask[i])).ToArray());
            var found = new Dictionary<string, Peer>();
            int expired = 0;
            using (var udp = new UdpClient(new IPEndPoint(ip, 0)) { EnableBroadcast = true })
            using (var timer = new Timer(_ => { Interlocked.Exchange(ref expired, 1); udp.Dispose(); }, null, 2100, Timeout.Infinite))
            {
                string nonce = RandomId(24);
                string prefix = Here + nonce + " ";
                byte[] query = Encoding.ASCII.GetBytes(Hello + nonce + Padding);
                try
                {
                    await udp.SendAsync(query, query.Length, new IPEndPoint(broadcast, SearchPort)).ConfigureAwait(false);
                    while (found.Count < 24)
                    {
                        var response = await udp.ReceiveAsync().ConfigureAwait(false);
                        var source = response.RemoteEndPoint.Address;
                        var other = source.GetAddressBytes();
                        if (other.Length != 4 || !LanAddress.IsPrivate(source.ToString()) ||
                            other.Where((b, i) => (b & mask[i]) != (address[i] & mask[i])).Any() ||
                            response.Buffer.Length < prefix.Length + 1 || response.Buffer.Length > prefix.Length + 5) continue;
                        var message = Encoding.ASCII.GetString(response.Buffer);
                        if (!message.StartsWith(prefix, StringComparison.Ordinal) ||
                            !int.TryParse(message.Substring(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int port) ||
                            port < 1024 || port > 65535) continue;
                        var peer = new Peer(source, port);
                        found[peer.ToString()] = peer;
                    }
                }
                catch (ObjectDisposedException) { }
                catch (SocketException) when (Volatile.Read(ref expired) != 0) { }
            }
            return found.Values.OrderBy(x => x.ToString(), StringComparer.Ordinal).ToArray();
        }

        public static async Task<string> PairWithPeerAsync(Peer peer, string code)
        {
            if (peer == null || !LanAddress.IsPrivate(peer.Address.ToString()) || peer.Port < 1024 || peer.Port > 65535 ||
                !CodePattern.IsMatch(code ?? ""))
                throw new ArgumentException("Choose the matching PC and enter its 12-character code.");
            var origin = new Uri("http://" + peer.Address + ":" + peer.Port.ToString(CultureInfo.InvariantCulture));
            try
            {
                using (var client = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(4) })
                using (var req = new HttpRequestMessage(HttpMethod.Post, new Uri(origin, "/pair")))
                {
                    req.Headers.Add("X-Lumina-Pair", code);
                    using (var result = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
                    {
                        if (!result.IsSuccessStatusCode || result.Content.Headers.ContentLength != 32)
                            throw new InvalidOperationException("The other PC did not accept that code. Ask for a fresh one.");
                        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4)))
                        using (var response = await result.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (timeout.Token.Register(() => response.Dispose()))
                        {
                            var bytes = new byte[32];
                            await ReadExactlyAsync(response, bytes, 0, bytes.Length).ConfigureAwait(false);
                            var id = Encoding.ASCII.GetString(bytes);
                            if (!IdPattern.IsMatch(id)) throw new InvalidOperationException("The other PC did not return a valid invite.");
                            return origin.AbsoluteUri + "#" + id;
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException ||
                ex is System.IO.IOException || ex is ObjectDisposedException)
            {
                throw new InvalidOperationException("Could not reach that PC. Recheck the network and its pairing code.", ex);
            }
        }
    }
}
