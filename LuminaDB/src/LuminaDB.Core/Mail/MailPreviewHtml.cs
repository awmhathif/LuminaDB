using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace LuminaDB.Core.Mail
{
    /// <summary>Rebuilds a small, inert subset of email HTML. Unrecognized markup is never handed to the browser.</summary>
    public static class MailPreviewHtml
    {
        private const int MaximumInput = 4 * 1024 * 1024;
        private static readonly HashSet<string> Tags = new HashSet<string>(
            ("a b blockquote br caption center code dd div dl dt em h1 h2 h3 h4 h5 h6 hr i img li ol p pre s small span strong sub sup table tbody td th thead tfoot tr u ul").Split(' '));
        private static readonly HashSet<string> VoidTags = new HashSet<string>(new[] { "br", "hr", "img" });
        private static readonly HashSet<string> Hidden = new HashSet<string>(
            ("head title script style iframe object embed svg math template textarea select video audio").Split(' '));
        private static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(800);
        private static readonly Regex Token = new Regex(
            @"<!--[\s\S]*?(?:-->|\z)|</?[A-Za-z][A-Za-z0-9:-]*(?:[^<>""']|""[^""]*""|'[^']*')*>|<![^<>]*>|[^<]+|<",
            RegexOptions.CultureInvariant, Limit);
        private static readonly Regex Tag = new Regex(@"^<(?<end>/)?(?<name>[A-Za-z][A-Za-z0-9:-]*)(?=[\s/>])", RegexOptions.CultureInvariant, Limit);
        private static readonly Regex Attribute = new Regex(
            @"([A-Za-z][A-Za-z0-9:_-]*)(?:\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s""'=<>`]+)))?",
            RegexOptions.CultureInvariant, Limit);
        private static readonly Regex Color = new Regex(@"\A#[0-9a-fA-F]{6}\z", RegexOptions.CultureInvariant, Limit);
        private static readonly Regex RasterData = new Regex(@"\Adata:image/(?:png|jpeg|gif|bmp);base64,[A-Za-z0-9+/]+={0,2}\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Limit);

        public static string Render(string html, string paper, string ink, string muted, string link, string rule)
        {
            paper = CssColor(paper, "#fbfaf7"); ink = CssColor(ink, "#1c1b19");
            muted = CssColor(muted, "#544b43"); link = CssColor(link, "#235691"); rule = CssColor(rule, "#c5bdb3");
            var head = "<!DOCTYPE html><html><head><meta http-equiv=\"X-UA-Compatible\" content=\"IE=edge\"><meta charset=\"utf-8\">" +
                "<style>html,body{background:" + paper + ";color:" + ink + ";font:14px/1.55 'Segoe UI',sans-serif}" +
                "body{margin:18px;overflow-wrap:break-word;word-wrap:break-word}a{color:" + link + "}" +
                "blockquote{border-left:3px solid " + rule + ";padding-left:12px;margin-left:0;color:" + muted + "}" +
                "img{max-width:100%;height:auto}pre{white-space:pre-wrap;word-wrap:break-word}hr{border:0;border-top:1px solid " + rule + "}" +
                "table{max-width:100%;border-collapse:collapse}td,th{padding:3px 6px;word-wrap:break-word}</style></head><body>";
            try
            {
                if (html == null) html = "";
                bool truncated = html.Length > MaximumInput;
                if (truncated) html = html.Substring(0, MaximumInput);
                return head + Rebuild(html) + (truncated ? "<p>Preview shortened. Read the full message in Source.</p>" : "") + "</body></html>";
            }
            catch (RegexMatchTimeoutException)
            {
                return head + "<p>This message is too complex to preview. Open Plain text or Source.</p></body></html>";
            }
        }

        private static string CssColor(string input, string fallback) => input != null && Color.IsMatch(input) ? input : fallback;

        private static string Rebuild(string html)
        {
            var output = new StringBuilder(Math.Min(html.Length, 32768));
            string skip = null;
            foreach (Match token in Token.Matches(html))
            {
                string raw = token.Value;
                Match tag = Tag.Match(raw);
                if (!tag.Success)
                {
                    if (skip == null && !raw.StartsWith("<!", StringComparison.Ordinal))
                        output.Append(WebUtility.HtmlEncode(WebUtility.HtmlDecode(raw)));
                    continue;
                }
                string name = tag.Groups["name"].Value.ToLowerInvariant();
                bool closing = tag.Groups["end"].Success;
                if (skip != null)
                {
                    if (closing && name == skip) skip = null;
                    continue;
                }
                if (!closing && Hidden.Contains(name))
                {
                    if (name != "embed" && !raw.EndsWith("/>", StringComparison.Ordinal)) skip = name;
                    continue;
                }
                if (!Tags.Contains(name)) continue;
                if (closing)
                {
                    if (!VoidTags.Contains(name)) output.Append("</").Append(name).Append('>');
                    continue;
                }

                var attrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (Match attr in Attribute.Matches(raw.Substring(tag.Length, raw.Length - tag.Length - 1)))
                {
                    var value = attr.Groups[2].Success ? attr.Groups[2] : attr.Groups[3].Success ? attr.Groups[3] : attr.Groups[4];
                    if (value.Success && !attrs.ContainsKey(attr.Groups[1].Value))
                        attrs.Add(attr.Groups[1].Value, WebUtility.HtmlDecode(value.Value).Trim());
                }
                if (name == "img")
                {
                    var src = Value(attrs, "src");
                    if (src == null || src.Length > MaximumInput || !RasterData.IsMatch(src))
                    {
                        output.Append("<span>[Image blocked");
                        string alt = Value(attrs, "alt");
                        if (!string.IsNullOrEmpty(alt)) output.Append(": ").Append(WebUtility.HtmlEncode(alt));
                        output.Append("]</span>");
                        continue;
                    }
                }
                output.Append('<').Append(name);
                if (name == "a")
                {
                    var address = Value(attrs, "href");
                    if (TryOpenLink(address, out var uri)) Append(output, "href", uri.AbsoluteUri);
                }
                if (name == "img")
                {
                    Append(output, "src", Value(attrs, "src"));
                    Append(output, "alt", Value(attrs, "alt"));
                }
                if (name == "table" || name == "td" || name == "th" || name == "img")
                {
                    Size(output, attrs, "width", 2048);
                    if (name == "td" || name == "th")
                    {
                        Size(output, attrs, "colspan", 40);
                        Size(output, attrs, "rowspan", 40);
                    }
                }
                var align = Value(attrs, "align")?.ToLowerInvariant();
                if (align == "left" || align == "center" || align == "right") Append(output, "align", align);
                output.Append('>');
            }
            return output.ToString();
        }

        private static string Value(Dictionary<string, string> attrs, string name) => attrs.TryGetValue(name, out var value) ? value : null;

        private static void Append(StringBuilder output, string name, string val)
        {
            if (val != null) output.Append(' ').Append(name).Append("=\"").Append(WebUtility.HtmlEncode(val)).Append('"');
        }

        private static void Size(StringBuilder output, Dictionary<string, string> attrs, string name, int max)
        {
            if (int.TryParse(Value(attrs, name), NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value >= 1 && value <= max)
                Append(output, name, value.ToString(CultureInfo.InvariantCulture));
        }

        public static bool TryOpenLink(string address, out Uri uri)
        {
            return Uri.TryCreate(address, UriKind.Absolute, out uri) && uri.UserInfo.Length == 0 &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) && uri.Host.Length > 0;
        }
    }
}
