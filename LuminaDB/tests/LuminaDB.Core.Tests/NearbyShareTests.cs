using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using LuminaDB.Core.Web;
using Xunit;

namespace LuminaDB.Core.Tests
{
    public sealed class NearbyShareTests
    {
        private static NearbyShareService Session(int ms = 12000) =>
            new NearbyShareService(IPAddress.Loopback, IPAddress.Parse("255.0.0.0"), TimeSpan.FromMilliseconds(ms));

        private static HttpClient Browser() => new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(4) };

        private static async Task<HttpResponseMessage> Request(HttpClient browser, NearbyShareService service, string path,
            bool authorised = true, string name = null, byte[] data = null, string host = null, string origin = null)
        {
            var invite = new Uri(service.InviteUrl);
            using (var r = new HttpRequestMessage(data == null ? HttpMethod.Get : HttpMethod.Post, new Uri(invite, path)))
            {
                if (host != null) r.Headers.Host = host;
                if (origin != null) r.Headers.TryAddWithoutValidation("Origin", origin);
                if (authorised) r.Headers.Add("X-Lumina-Invite", invite.Fragment.Substring(1));
                if (name != null) r.Headers.Add("X-Lumina-Name", Uri.EscapeDataString(name));
                if (data != null)
                {
                    r.Content = new ByteArrayContent(data);
                    r.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
                }
                return await browser.SendAsync(r);
            }
        }

        [Fact]
        public async Task CompanionOnlyReadsFilesExplicitlyAddedAndRemoved()
        {
            using (var s = Session())
            using (var c = Browser())
            {
                Assert.False(s.Receiving);
                s.AddText("My SQL.sql", "SELECT 'hello';");
                string path = "/file/" + s.Outgoing[0].Id;
                using (var html = await Request(c, s, "/", authorised:false))
                {
                    Assert.Equal(HttpStatusCode.OK, html.StatusCode);
                    Assert.Contains("Nearby Share", await html.Content.ReadAsStringAsync());
                    Assert.DoesNotContain("My SQL.sql", await html.Content.ReadAsStringAsync());
                    Assert.DoesNotContain(new Uri(s.InviteUrl).Fragment.Substring(1), await html.Content.ReadAsStringAsync());
                    Assert.True(html.Headers.CacheControl.NoStore);
                }
                using (var no = await Request(c, s, "/items", authorised:false)) Assert.Equal(HttpStatusCode.Forbidden, no.StatusCode);
                using (var list = await Request(c, s, "/items")) Assert.Contains("My SQL.sql", await list.Content.ReadAsStringAsync());
                using (var file = await Request(c, s, path))
                {
                    Assert.Equal("application/octet-stream", file.Content.Headers.ContentType.MediaType);
                    Assert.Equal("SELECT 'hello';", await file.Content.ReadAsStringAsync());
                }
                using (var blocked = await Request(c, s, "/unshared.sql")) Assert.Equal(HttpStatusCode.NotFound, blocked.StatusCode);
                using (var wrong = await Request(c, s, "/items", host:"some-other-host")) Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);
                using (var wrong = await Request(c, s, "/items", origin:"http://other.invalid")) Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);
                s.Remove(s.Outgoing[0].Id);
                using (var removed = await Request(c, s, path)) Assert.Equal(HttpStatusCode.NotFound, removed.StatusCode);
            }
        }

        [Fact]
        public async Task UploadWaitsForLocalDecisionAndIsSavedWithOriginalContents()
        {
            string root = Path.Combine(Path.GetTempPath(), "LuminaNearbyTest-" + Guid.NewGuid().ToString("N"));
            string saved = null;
            byte[] data = { 0x31, 0x2c, 0x32, 0x0a };
            try
            {
                using (var s = Session())
                using (var c = Browser())
                {
                    using (var no = await Request(c, s, "/upload", name:"example.csv", data:data)) Assert.Equal(HttpStatusCode.Forbidden, no.StatusCode);
                    s.Receiving = true;
                    using (var wrong = await Request(c, s, "/upload", name:"readme.exe", data:data)) Assert.Equal(415, (int)wrong.StatusCode);
                    using (var uninvited = await Request(c, s, "/upload", authorised:false, name:"example.csv", data:data)) Assert.Equal(HttpStatusCode.Forbidden, uninvited.StatusCode);
                    using (var example = await Request(c, s, "/upload", name:"example.csv", data:data)) Assert.Equal(HttpStatusCode.Accepted, example.StatusCode);
                    Assert.False(Directory.Exists(root));
                    var first = Assert.Single(s.Incoming);
                    Assert.Equal(data.Length, first.Length);
                    s.Reject(first.Id);
                    Assert.Empty(s.Incoming);
                    using (var again = await Request(c, s, "/upload", name:"example.csv", data:data)) Assert.Equal(HttpStatusCode.Accepted, again.StatusCode);
                    var item = Assert.Single(s.Incoming);
                    saved = s.SaveReceived(item.Id, root);
                    Assert.Equal(root, Path.GetDirectoryName(saved));
                    Assert.Equal(data, File.ReadAllBytes(saved));
                    Assert.Empty(s.Incoming);
                    Assert.Empty(s.Outgoing);
                }
            }
            finally { if (saved != null) File.Delete(saved); if (Directory.Exists(root)) Directory.Delete(root); }
        }

        [Fact]
        public async Task SaveAsKeepsChosenNameAndLocationWithoutOverwriting()
        {
            string folder = Path.Combine(Path.GetTempPath(), "LuminaNearbySaveAs-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            string chosen = Path.Combine(folder, "Renamed sample.csv");
            string historical = Path.Combine(folder, "existing.csv");
            var data = new byte[] { 42, 43, 44 };
            try
            {
                File.WriteAllText(historical, "keep this");
                using (var s = Session())
                using (var c = Browser())
                {
                    s.Receiving = true;
                    using (var r = await Request(c, s, "/upload", name:"from phone.csv", data:data))
                        Assert.Equal(HttpStatusCode.Accepted, r.StatusCode);
                    var item = Assert.Single(s.Incoming);
                    Assert.False(File.Exists(chosen));
                    Assert.Throws<IOException>(() => s.SaveReceivedAs(item.Id, historical));
                    Assert.Throws<InvalidOperationException>(() => s.SaveReceivedAs(item.Id, Path.Combine(folder, "wrong.sql")));
                    Assert.Throws<DirectoryNotFoundException>(() => s.SaveReceivedAs(item.Id, Path.Combine(folder, "missing", "file.csv")));
                    Assert.Single(s.Incoming);
                    Assert.Equal("keep this", File.ReadAllText(historical));
                    Assert.Equal(chosen, s.SaveReceivedAs(item.Id, chosen));
                    Assert.Equal(data, File.ReadAllBytes(chosen));
                    Assert.Empty(s.Incoming);
                    Assert.Empty(Directory.GetFiles(folder, "*.part"));
                }
            }
            finally { File.Delete(chosen); File.Delete(historical); Directory.Delete(folder); }
        }

        [Fact]
        public async Task PendingLimitIsEnforced()
        {
            using (var s = Session())
            using (var c = Browser())
            {
                s.Receiving = true;
                for (int n = 0; n < 8; n++)
                    using (var r = await Request(c, s, "/upload", name:n.ToString(CultureInfo.InvariantCulture) + ".sql", data:new byte[] { 42 }))
                        Assert.Equal(HttpStatusCode.Accepted, r.StatusCode);
                using (var r = await Request(c, s, "/upload", name:"extra.sql", data:new byte[] { 42 })) Assert.Equal(429, (int)r.StatusCode);
                Assert.Equal(8, s.Incoming.Length);
            }
        }

        [Fact]
        public async Task DesktopPairingIsOneUseAndEndsAfterFourBadCodes()
        {
            using (var s = Session())
            using (var c = Browser())
            {
                async Task<HttpResponseMessage> Pair(string candidate)
                {
                    using (var r = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(s.InviteUrl), "/pair")))
                    {
                        r.Headers.Add("X-Lumina-Pair", candidate);
                        return await c.SendAsync(r);
                    }
                }

                var code = s.IssuePairCode(); // no UDP or non-loopback traffic in tests
                var wrong = (code[0] == 'Z' ? "A" : "Z") + code.Substring(1);
                for (int i = 0; i < 4; i++)
                    using (var r = await Pair(wrong)) Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
                Assert.False(s.Pairing);
                using (var r = await Pair(code)) Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
                code = s.IssuePairCode();
                using (var r = await Pair(code))
                {
                    Assert.Equal(HttpStatusCode.OK, r.StatusCode);
                    Assert.Equal(new Uri(s.InviteUrl).Fragment.Substring(1), await r.Content.ReadAsStringAsync());
                }
                Assert.False(s.Pairing);
                using (var r = await Pair(code)) Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
            }
        }

        [Fact]
        public async Task ExpiryRevokesInviteAndClearsTrays()
        {
            using (var s = Session(300))
            using (var c = Browser())
            {
                s.AddText("Example.txt", "sample");
                Assert.True(s.Active);
                await Task.Delay(700);
                Assert.False(s.Active);
                Assert.Empty(s.Outgoing);
                Assert.Throws<InvalidOperationException>(() => s.AddText("No.txt", "sample"));
                await Assert.ThrowsAsync<HttpRequestException>(async () => { using (await Request(c, s, "/items")) { } });
            }
        }

        [Theory]
        [InlineData("../draft.sql", false)]
        [InlineData("work\\draft.sql", false)]
        [InlineData("draft.sql.exe", false)]
        [InlineData("draft.sql:stream", false)]
        [InlineData("draft.svg", false)]
        [InlineData("draft.csv", true)]
        [InlineData("résultat 2.xlsx", true)]
        public void ReceiveFileNameIsBounded(string name, bool valid) => Assert.Equal(valid, NearbyShareService.CleanName(name, outbound:false) != null);
    }
}
