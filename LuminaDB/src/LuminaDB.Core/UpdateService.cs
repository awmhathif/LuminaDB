using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace LuminaDB.Core
{
    public sealed class UpdateRelease
    {
        internal UpdateRelease(Version version, string tag, string notes, Dictionary<string, UpdateAsset> assets)
        { Version = version; Tag = tag; Notes = notes; Assets = assets; }
        public Version Version { get; }
        public string Tag { get; }
        public string Notes { get; }
        public Uri Page => new Uri(UpdateService.ReleasesPage, "tag/" + Tag);
        internal Dictionary<string, UpdateAsset> Assets { get; }
        public bool HasInstaller(string file) => Assets.ContainsKey(file) &&
            Assets.ContainsKey(UpdateService.DigestsFile) && Assets.ContainsKey(UpdateService.SignatureFile);
    }

    internal sealed class UpdateAsset
    {
        internal UpdateAsset(Uri uri, long size) { Uri = uri; Size = size; }
        internal Uri Uri { get; }
        internal long Size { get; }
    }

    /// <summary>Checks the public project release feed. A signed, version-bound checksum is required before downloading setup.</summary>
    public sealed class UpdateService
    {
        public static readonly Uri ReleasesPage = new Uri("https://github.com/awmhathif/LuminaDB/releases/");
        internal static readonly Uri LatestFeed = new Uri("https://api.github.com/repos/awmhathif/LuminaDB/releases/latest");
        public const string ModernInstaller = "LuminaDB-Setup.exe";
        public const string LegacyInstaller = "LuminaDB-Setup-Win7-32bit.exe";
        public const string DigestsFile = "SHA256SUMS.txt";
        public const string SignatureFile = "SHA256SUMS.sig";
        private const int MaxInstaller = 350 * 1024 * 1024;
        private const int MaxFeed = 512 * 1024;
        private static readonly HashSet<string> AssetNames = new HashSet<string>(StringComparer.Ordinal)
            { ModernInstaller, LegacyInstaller, DigestsFile, SignatureFile };
        private static readonly Regex StableTag = new Regex(@"\Av?(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})\z", RegexOptions.CultureInvariant);
        private static readonly Regex DigestLine = new Regex(@"\A([0-9a-fA-F]{64}) [ *]([A-Za-z0-9.-]{1,100})\z", RegexOptions.CultureInvariant);
        private static readonly HttpClient Client = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.None
        }) { Timeout = Timeout.InfiniteTimeSpan };
        private readonly HttpClient _http;
        private readonly RSAParameters? _trustedKey;

        public UpdateService(string modulus, string exponent) : this(Client, ReadKey(modulus, exponent)) { }
        internal UpdateService(HttpClient http, RSAParameters? trustedKey) { _http = http; _trustedKey = trustedKey; }
        public bool HasTrustedKey => _trustedKey.HasValue;

        internal static RSAParameters? ReadKey(string modulus, string exponent)
        {
            if (string.IsNullOrWhiteSpace(modulus) || string.IsNullOrWhiteSpace(exponent)) return null;
            try
            {
                byte[] m = Convert.FromBase64String(modulus), e = Convert.FromBase64String(exponent);
                if (m.Length < 256 || m.Length > 512 || m[0] < 128 || (m[m.Length - 1] & 1) == 0 ||
                    e.Length < 1 || e.Length > 4 || (e[e.Length - 1] & 1) == 0 || (e.Length == 1 && e[0] < 3)) return null;
                return new RSAParameters { Modulus = m, Exponent = e };
            }
            catch (FormatException) { return null; }
        }

        public static string InstallerFor(WindowsInfo windows, string architecture)
        {
            if (windows == null || windows.IsBelowWindows7) return null;
            bool arm = string.Equals(architecture, "ARM64", StringComparison.OrdinalIgnoreCase);
            return windows.IsWindows10OrNewer && windows.Is64BitOs && (!arm || windows.IsWindows11)
                ? ModernInstaller : LegacyInstaller;
        }

        public static bool CheckDue(DateTime lastUtc, DateTime nowUtc) =>
            lastUtc == default || lastUtc > nowUtc || nowUtc - lastUtc >= TimeSpan.FromHours(24);

        public async Task<UpdateRelease> CheckAsync(Version current, CancellationToken cancellation = default)
        {
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            {
                deadline.CancelAfter(TimeSpan.FromSeconds(12));
                byte[] json = await SmallAsync(LatestFeed, MaxFeed, false, deadline.Token).ConfigureAwait(false);
                return ParseRelease(json, current);
            }
        }

        [DataContract] private sealed class Feed
        {
            [DataMember(Name = "tag_name")] public string Tag { get; set; }
            [DataMember(Name = "draft")] public bool Draft { get; set; }
            [DataMember(Name = "prerelease")] public bool Preview { get; set; }
            [DataMember(Name = "body")] public string Body { get; set; }
            [DataMember(Name = "assets")] public FeedAsset[] Assets { get; set; }
        }
        [DataContract] private sealed class FeedAsset
        {
            [DataMember(Name = "name")] public string Name { get; set; }
            [DataMember(Name = "size")] public long Size { get; set; }
            [DataMember(Name = "browser_download_url")] public string Url { get; set; }
        }

        internal static UpdateRelease ParseRelease(byte[] data, Version current)
        {
            Feed feed;
            using (var stream = new MemoryStream(data, writable: false))
                feed = (Feed)new DataContractJsonSerializer(typeof(Feed), new DataContractJsonSerializerSettings
                    { MaxItemsInObjectGraph = 10000 }).ReadObject(stream);
            if (feed == null || feed.Draft || feed.Preview || !StableTag.IsMatch(feed.Tag ?? "") ||
                !Version.TryParse(feed.Tag.TrimStart('v'), out var version)) return null;
            if (current == null) throw new ArgumentNullException(nameof(current));
            var normalized = new Version(current.Major, current.Minor, Math.Max(0, current.Build));
            if (version <= normalized) return null;

            var entries = new Dictionary<string, UpdateAsset>(StringComparer.Ordinal);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in feed.Assets ?? Array.Empty<FeedAsset>())
            {
                if (entry?.Name == null || !AssetNames.Contains(entry.Name)) continue;
                if (!seen.Add(entry.Name)) { entries.Remove(entry.Name); continue; }
                if (entry.Size <= 0 || entry.Size > MaxInstaller) continue;
                var expected = new Uri(ReleasesPage, "download/" + feed.Tag + "/" + entry.Name);
                if (!Uri.TryCreate(entry.Url, UriKind.Absolute, out var actual) ||
                    !string.Equals(actual.AbsoluteUri, expected.AbsoluteUri, StringComparison.Ordinal)) continue;
                entries.Add(entry.Name, new UpdateAsset(expected, entry.Size));
            }
            string notes = (feed.Body ?? "").Trim();
            if (notes.Length > 16000) notes = notes.Substring(0, 16000) + "\n\n[Read the full notes on the release page.]";
            return new UpdateRelease(version, feed.Tag, notes, entries);
        }

        public async Task<VerifiedUpdate> DownloadAsync(UpdateRelease release, string installer, string parentFolder,
            IProgress<int> progress = null, CancellationToken cancellation = default)
        {
            if (!HasTrustedKey) throw new InvalidOperationException("No publisher key is built into this LuminaDB copy.");
            if ((installer != ModernInstaller && installer != LegacyInstaller) || release == null || !release.HasInstaller(installer))
                throw new InvalidOperationException("This release does not have the signed installer for this Windows edition.");

            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            {
                deadline.CancelAfter(TimeSpan.FromMinutes(8));
                var ct = deadline.Token;
                var manifest = await SmallAsync(release.Assets[DigestsFile].Uri, 32768, true, ct).ConfigureAwait(false);
                var signature = await SmallAsync(release.Assets[SignatureFile].Uri, 512, true, ct).ConfigureAwait(false);
                string expected = VerifyManifest(manifest, signature, _trustedKey.Value, release.Version, installer);
                ct.ThrowIfCancellationRequested();
                string root = Path.GetFullPath(parentFolder);
                Directory.CreateDirectory(root);
                if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("The temporary folder cannot be a shortcut.");
                string work = Path.Combine(root, "luminadb-update-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(work);
                string path = Path.Combine(work, installer);
                string part = path + ".part";
                try
                {
                    var asset = release.Assets[installer];
                    using (var response = await OpenAsync(asset.Uri, true, ct).ConfigureAwait(false))
                    {
                        var declared = response.Content.Headers.ContentLength;
                        if (declared.HasValue && declared.Value != asset.Size) throw new InvalidDataException("Installer size does not match the release.");
                        using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var output = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
                        using (var sha = SHA256.Create())
                        using (ct.Register(() => stream.Dispose()))
                        {
                            var buffer = new byte[65536];
                            long count = 0;
                            int shown = -1;
                            while (true)
                            {
                                int got = await stream.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false);
                                if (got == 0) break;
                                count += got;
                                if (count > asset.Size || count > MaxInstaller) throw new InvalidDataException("Installer is larger than expected.");
                                await output.WriteAsync(buffer, 0, got, ct).ConfigureAwait(false);
                                sha.TransformBlock(buffer, 0, got, buffer, 0);
                                int percent = (int)(count * 100 / asset.Size);
                                if (percent != shown) { progress?.Report(percent); shown = percent; }
                            }
                            sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                            if (count != asset.Size || !string.Equals(Hex(sha.Hash), expected, StringComparison.OrdinalIgnoreCase))
                                throw new InvalidDataException("Installer failed its signed SHA-256 check.");
                        }
                    }
                    ct.ThrowIfCancellationRequested();
                    File.Move(part, path);
                    return new VerifiedUpdate(path, work, expected, release.Version);
                }
                catch
                {
                    TryDelete(part);
                    TryDelete(path);
                    TryDeleteFolder(work);
                    throw;
                }
            }
        }

        internal static string VerifyManifest(byte[] manifest, byte[] signature, RSAParameters key, Version version, string installer)
        {
            using (var rsa = new RSACryptoServiceProvider(new CspParameters(24)) { PersistKeyInCsp = false })
            {
                rsa.ImportParameters(key);
                if (signature.Length != rsa.KeySize / 8 ||
                    !rsa.VerifyData(manifest, CryptoConfig.MapNameToOID("SHA256"), signature))
                    throw new InvalidDataException("The checksum list is not signed by LuminaDB’s trusted publisher key.");
            }
            string[] lines = new UTF8Encoding(false, true).GetString(manifest).Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
            if (lines.Length < 2 || lines[0] != "# LuminaDB update " + version.ToString(3))
                throw new InvalidDataException("The signed checksum list belongs to another product or version.");
            var digests = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var line in lines.Skip(1))
            {
                var match = DigestLine.Match(line);
                if (!match.Success || digests.ContainsKey(match.Groups[2].Value))
                    throw new InvalidDataException("The signed checksum list is malformed.");
                digests.Add(match.Groups[2].Value, match.Groups[1].Value);
            }
            if (!digests.TryGetValue(installer, out var hash)) throw new InvalidDataException("No signed checksum for this Windows installer.");
            return hash;
        }

        private async Task<byte[]> SmallAsync(Uri uri, int cap, bool allowAssetRedirect, CancellationToken ct)
        {
            using (var response = await OpenAsync(uri, allowAssetRedirect, ct).ConfigureAwait(false))
            {
                if (response.Content.Headers.ContentLength > cap) throw new InvalidDataException("The release returned too much metadata.");
                using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                using (var cancel = ct.Register(() => stream.Dispose()))
                using (var memory = new MemoryStream())
                {
                    var bytes = new byte[8192];
                    for (int n; (n = await stream.ReadAsync(bytes, 0, bytes.Length, ct).ConfigureAwait(false)) > 0;)
                    {
                        if (memory.Length + n > cap) throw new InvalidDataException("The release returned too much metadata.");
                        memory.Write(bytes, 0, n);
                    }
                    return memory.ToArray();
                }
            }
        }

        private async Task<HttpResponseMessage> OpenAsync(Uri uri, bool allowAssetRedirect, CancellationToken ct)
        {
            for (int i = 0; i < 4; i++)
            {
                using (var request = new HttpRequestMessage(HttpMethod.Get, uri))
                {
                    request.Headers.UserAgent.ParseAdd("LuminaDB-Updater/1");
                    if (!allowAssetRedirect) request.Headers.Accept.ParseAdd("application/vnd.github+json");
                    var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                    if (response.IsSuccessStatusCode) return response;
                    var next = response.Headers.Location;
                    int code = (int)response.StatusCode;
                    response.Dispose();
                    if (allowAssetRedirect && code >= 300 && code < 400 && IsTrustedCdn(next))
                    { uri = next; continue; }
                    if (code == 404 && !allowAssetRedirect)
                        throw new UpdateFeedException("GitHub does not currently list a public release for LuminaDB.");
                    throw new UpdateFeedException("The release server could not provide the update (HTTP " +
                        code.ToString(CultureInfo.InvariantCulture) + ").");
                }
            }
            throw new UpdateFeedException("The installer download redirected too many times.");
        }

        internal static bool IsTrustedCdn(Uri uri) => uri?.IsAbsoluteUri == true && uri.Scheme == "https" &&
            uri.IsDefaultPort && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 &&
            (uri.Host == "release-assets.githubusercontent.com" || uri.Host == "objects.githubusercontent.com");

        internal static string Hex(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", "");
        internal static void TryDelete(string path) { try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        internal static void TryDeleteFolder(string path) { try { Directory.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    public sealed class UpdateFeedException : IOException
    {
        internal UpdateFeedException(string message) : base(message) { }
    }

    public sealed class VerifiedUpdate : IDisposable
    {
        private readonly string _path, _folder, _hash;
        private bool _retained, _disposed;
        internal VerifiedUpdate(string path, string folder, string hash, Version version)
        { _path = path; _folder = folder; _hash = hash; Version = version; }
        public Version Version { get; }

        /// <summary>Lock the verified file against local modification/replacement while the caller opens it.</summary>
        public FileStream OpenVerifiedInstaller()
        {
            if (_disposed || _retained) throw new InvalidOperationException("This installer is no longer available.");
            var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read);
            try
            {
                using (var sha = SHA256.Create())
                    if (!string.Equals(UpdateService.Hex(sha.ComputeHash(stream)), _hash, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("The downloaded installer changed. It was not opened.");
                stream.Position = 0;
                return stream;
            }
            catch { stream.Dispose(); throw; }
        }

        public void RetainForInstaller() { _retained = true; }
        public void Dispose()
        {
            _disposed = true;
            if (!_retained) { UpdateService.TryDelete(_path); UpdateService.TryDeleteFolder(_folder); }
        }
    }
}
