using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace LuminaDB.Core.Tests
{
    public sealed class UpdateServiceTests
    {
        private const string Tag = "v1.2.0";
        private const string AssetRoot = "https://github.com/awmhathif/LuminaDB/releases/download/v1.2.0/";
        private static readonly Version Current = new Version(1, 0, 0, 0);
        private static readonly Version Offered = new Version(1, 2, 0);
        private static readonly byte[] Dummy = Encoding.UTF8.GetBytes("Not a program. Test bytes only.");

        private static byte[] Feed(string tag = Tag, bool preview = false, string assetRoot = AssetRoot)
        {
            string Entries(string name, int size) => "{\"name\":\"" + name + "\",\"size\":" + size +
                ",\"browser_download_url\":\"" + assetRoot + name + "\"}";
            return Encoding.UTF8.GetBytes("{\"tag_name\":\"" + tag + "\",\"prerelease\":" +
                (preview ? "true" : "false") + ",\"body\":\"Release notes fixture\",\"assets\":[" +
                Entries(UpdateService.ModernInstaller, Dummy.Length) + "," + Entries(UpdateService.DigestsFile, 120) + "," +
                Entries(UpdateService.SignatureFile, 256) + "]}");
        }

        private static byte[] Manifest(string version = "1.2.0", string installer = UpdateService.ModernInstaller)
        {
            using (var sha = SHA256.Create())
                return Encoding.UTF8.GetBytes("# LuminaDB update " + version + "\n" + UpdateService.Hex(sha.ComputeHash(Dummy)) + "  " + installer + "\n");
        }

        private static RSACryptoServiceProvider FixtureKey() =>
            new RSACryptoServiceProvider(2048, new CspParameters(24)) { PersistKeyInCsp = false };

        private sealed class FeedFixture : HttpMessageHandler
        {
            internal readonly List<Uri> Seen = new List<Uri>();
            internal Func<Uri, HttpResponseMessage> Respond;
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Seen.Add(request.RequestUri);
                cancellationToken.ThrowIfCancellationRequested();
                return Task.FromResult(Respond(request.RequestUri));
            }
        }

        private static HttpResponseMessage Bytes(byte[] content) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) };

        [Fact]
        public void FeedOffersNewerStableVersionWithOnlyCanonicalAssets()
        {
            var latest = UpdateService.ParseRelease(Feed(), Current);
            Assert.Equal(Offered, latest.Version);
            Assert.Equal("Release notes fixture", latest.Notes);
            Assert.Equal("https://github.com/awmhathif/LuminaDB/releases/tag/v1.2.0", latest.Page.AbsoluteUri);
            Assert.True(latest.HasInstaller(UpdateService.ModernInstaller));
            Assert.False(latest.HasInstaller(UpdateService.LegacyInstaller));
            Assert.False(UpdateService.ParseRelease(Feed(assetRoot:"https://elsewhere.invalid/"), Current).HasInstaller(UpdateService.ModernInstaller));
            Assert.Null(UpdateService.ParseRelease(Feed("v1.2.0-beta.1"), Current));
            Assert.Null(UpdateService.ParseRelease(Feed(preview:true), Current));
            Assert.Null(UpdateService.ParseRelease(Feed(), new Version(1, 2, 0, 9)));
            Assert.Null(UpdateService.ParseRelease(Feed(), new Version(2, 2, 0)));
        }

        [Fact]
        public void DailyLimitAndPlatformChoice()
        {
            var now = new DateTime(2026, 12, 15, 12, 0, 0, DateTimeKind.Utc);
            Assert.False(UpdateService.CheckDue(now.AddHours(-24).AddSeconds(1), now));
            Assert.True(UpdateService.CheckDue(now.AddHours(-24), now));
            Assert.True(UpdateService.CheckDue(default, now));
            Assert.Equal(UpdateService.ModernInstaller, UpdateService.InstallerFor(new WindowsInfo(new Version(10, 0), 19045, true, null), "AMD64"));
            Assert.Equal(UpdateService.LegacyInstaller, UpdateService.InstallerFor(new WindowsInfo(new Version(10, 0), 19045, false, null), "x86"));
            Assert.Equal(UpdateService.LegacyInstaller, UpdateService.InstallerFor(new WindowsInfo(new Version(6, 1), 7601, true, null), "AMD64"));
            Assert.Equal(UpdateService.LegacyInstaller, UpdateService.InstallerFor(new WindowsInfo(new Version(10, 0), 19045, true, null), "ARM64"));
            Assert.Equal(UpdateService.ModernInstaller, UpdateService.InstallerFor(new WindowsInfo(new Version(10, 0), 22631, true, null), "ARM64"));
            Assert.Null(UpdateService.ReadKey("", ""));
        }

        [Fact]
        public void SignedManifestRejectsOtherPublisherOtherVersionAndWrongInstaller()
        {
            using (var key = FixtureKey())
            using (var other = FixtureKey())
            {
                string oid = CryptoConfig.MapNameToOID("SHA256");
                byte[] manifest = Manifest(), sig = key.SignData(manifest, oid);
                var pub = key.ExportParameters(false);
                Assert.True(UpdateService.ReadKey(Convert.ToBase64String(pub.Modulus), Convert.ToBase64String(pub.Exponent)).HasValue);
                Assert.Throws<InvalidDataException>(() => UpdateService.VerifyManifest(manifest, sig, other.ExportParameters(false), Offered, UpdateService.ModernInstaller));
                Assert.Throws<InvalidDataException>(() => UpdateService.VerifyManifest(manifest, sig, pub, new Version(1, 3, 0), UpdateService.ModernInstaller));
                Assert.Throws<InvalidDataException>(() => UpdateService.VerifyManifest(manifest, sig, pub, Offered, UpdateService.LegacyInstaller));
                Assert.Throws<InvalidDataException>(() => UpdateService.VerifyManifest(Manifest("1.2.1"), sig, pub, Offered, UpdateService.ModernInstaller));
                Assert.Equal(64, UpdateService.VerifyManifest(manifest, sig, pub, Offered, UpdateService.ModernInstaller).Length);
            }
        }

        [Fact]
        public async Task SignedDownloadLocksRechecksAndRemovesStagedDummyWithoutExecuting()
        {
            string folder = Path.Combine(Path.GetTempPath(), "LuminaUpdateTest-" + Guid.NewGuid().ToString("N"));
            try
            {
                using (var key = FixtureKey())
                using (var http = FixtureHttp(key, Dummy, out var handler))
                {
                    var service = new UpdateService(http, key.ExportParameters(false));
                    var latest = await service.CheckAsync(Current);
                    using (var verified = await service.DownloadAsync(latest, UpdateService.ModernInstaller, folder))
                    {
                        using (var locked = verified.OpenVerifiedInstaller())
                        using (var mem = new MemoryStream())
                        {
                            await locked.CopyToAsync(mem);
                            Assert.Equal(Dummy, mem.ToArray());
                            Assert.Throws<IOException>(() => File.WriteAllBytes(locked.Name, new byte[Dummy.Length]));
                        }
                        string payload = Assert.Single(Directory.GetFiles(Assert.Single(Directory.GetDirectories(folder))));
                        File.WriteAllBytes(payload, new byte[Dummy.Length]);
                        Assert.Throws<InvalidDataException>(() => verified.OpenVerifiedInstaller());
                    }
                    Assert.Empty(Directory.GetFileSystemEntries(folder));
                    Assert.Contains(handler.Seen, u => u.Host == "release-assets.githubusercontent.com");
                }
            }
            finally { if (Directory.Exists(folder)) Directory.Delete(folder); }
        }

        [Fact]
        public async Task UnsignedOrCorruptDownloadDoesNotLeaveAnInstaller()
        {
            string folder = Path.Combine(Path.GetTempPath(), "LuminaUpdateTest-" + Guid.NewGuid().ToString("N"));
            try
            {
                using (var key = FixtureKey())
                using (var http = FixtureHttp(key, new byte[Dummy.Length], out var handler))
                {
                    var signed = new UpdateService(http, key.ExportParameters(false));
                    var release = await signed.CheckAsync(Current);
                    var noKey = new UpdateService(http, null);
                    await Assert.ThrowsAsync<InvalidOperationException>(() => noKey.DownloadAsync(release, UpdateService.ModernInstaller, folder));
                    Assert.Single(handler.Seen);
                    Assert.False(Directory.Exists(folder));
                    await Assert.ThrowsAsync<InvalidDataException>(() => signed.DownloadAsync(release, UpdateService.ModernInstaller, folder));
                    Assert.Empty(Directory.GetFileSystemEntries(folder));
                }
            }
            finally { if (Directory.Exists(folder)) Directory.Delete(folder); }
        }

        [Fact]
        public async Task CheckReportsMissingFeedAndNeverFollowsAnUnexpectedRedirect()
        {
            var h = new FeedFixture { Respond = _ => new HttpResponseMessage(HttpStatusCode.NotFound) };
            using (var http = new HttpClient(h))
            {
                var service = new UpdateService(http, null);
                await Assert.ThrowsAsync<UpdateFeedException>(() => service.CheckAsync(Current));
                h.Respond = _ => new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new Uri("https://elsewhere.invalid/") } };
                await Assert.ThrowsAsync<UpdateFeedException>(() => service.CheckAsync(Current));
                Assert.Equal(2, h.Seen.Count);
                Assert.All(h.Seen, uri => Assert.Equal(UpdateService.LatestFeed, uri));
            }
            Assert.False(UpdateService.IsTrustedCdn(new Uri("https://release-assets.githubusercontent.com.evil.invalid/x")));
            Assert.False(UpdateService.IsTrustedCdn(new Uri("http://release-assets.githubusercontent.com/x")));
            Assert.False(UpdateService.IsTrustedCdn(new Uri("https://user@objects.githubusercontent.com/x")));
            Assert.True(UpdateService.IsTrustedCdn(new Uri("https://release-assets.githubusercontent.com/x?ticket=abc")));
        }

        private static HttpClient FixtureHttp(RSACryptoServiceProvider key, byte[] installer, out FeedFixture handler)
        {
            byte[] manifest = Manifest(), sig = key.SignData(manifest, CryptoConfig.MapNameToOID("SHA256"));
            handler = new FeedFixture
            {
                Respond = uri =>
                {
                    if (uri == UpdateService.LatestFeed) return Bytes(Feed());
                    switch (uri.Segments[uri.Segments.Length - 1])
                    {
                        case UpdateService.DigestsFile: return Bytes(manifest);
                        case UpdateService.SignatureFile: return Bytes(sig);
                        case UpdateService.ModernInstaller:
                            return new HttpResponseMessage(HttpStatusCode.Redirect)
                            { Headers = { Location = new Uri("https://release-assets.githubusercontent.com/test") } };
                        case "test": return Bytes(installer);
                        default: throw new InvalidOperationException("Unexpected updater URL.");
                    }
                }
            };
            return new HttpClient(handler);
        }
    }
}
