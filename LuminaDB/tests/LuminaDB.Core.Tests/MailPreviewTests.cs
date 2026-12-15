using LuminaDB.Core.Mail;
using Xunit;

namespace LuminaDB.Core.Tests
{
    public sealed class MailPreviewTests
    {
        private static string Preview(string body, string paper = "#18191A") =>
            MailPreviewHtml.Render(body, paper, "#EEEFEA", "#BBBBBB", "#89BBFF", "#424346");

        [Fact]
        public void FormattedEmailUsesLedgerPaletteAndKeepsTextStructure()
        {
            string result = Preview("<html><head><title>Head only</title></head><body><h2>It works</h2>" +
                "<table><tr><td colspan='2'><strong>Ready</strong> &amp; waiting</td></tr></table>" +
                "<a href='https://example.test/reset?q=1&amp;from=mail'>Reset</a></body></html>");
            Assert.Contains("background:#18191A;color:#EEEFEA", result);
            Assert.Contains("<h2>It works</h2>", result);
            Assert.Contains("<td colspan=\"2\"><strong>Ready</strong> &amp; waiting</td>", result);
            Assert.Contains("href=\"https://example.test/reset?q=1&amp;from=mail\"", result);
            Assert.DoesNotContain("Head only", result);
        }

        [Fact]
        public void ExternalImagesAndSenderCssDoNotEnterThePreview()
        {
            string result = Preview("<style>p { color: red; }</style><p style='color:red'>Test</p>" +
                "<img src='https://example.test/pixel.png' alt='Logotype'>" +
                "<img src='data:image/png;base64,iVBORw0KGgo=' alt='Local'>");
            Assert.Contains("<p>Test</p>", result);
            Assert.Contains("[Image blocked: Logotype]", result);
            Assert.Contains("<img src=\"data:image/png;base64,iVBORw0KGgo=\" alt=\"Local\">", result);
            Assert.DoesNotContain("example.test", result);
            Assert.DoesNotContain("color:red", result);
        }

        [Fact]
        public void DisplayTextStaysEscapedAndPreviewDoesNotOpenNonWebLinks()
        {
            string result = Preview("<p>&lt;invoice&gt;</p><a href='file:///invoice.txt'>Local</a>", "invalid");
            Assert.Contains("&lt;invoice&gt;", result);
            Assert.Contains("<a>Local</a>", result);
            Assert.Contains("background:#fbfaf7", result);
            Assert.False(MailPreviewHtml.TryOpenLink("file:///invoice.txt", out _));
            Assert.True(MailPreviewHtml.TryOpenLink("http://project.localhost/reset", out var uri));
            Assert.Equal("project.localhost", uri.Host);
        }
    }
}
