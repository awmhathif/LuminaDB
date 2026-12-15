using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace LuminaDB.Core
{
    /// <summary>A single, displayed row. Empty text and NULL are distinct in JSON.</summary>
    public static class MenuCopyFormat
    {
        public static string Csv(IEnumerable<string> row) => string.Join(",", row.Select(v =>
            v == null ? "" : "\"" + v.Replace("\"", "\"\"") + "\""));

        public static string Json(IEnumerable<KeyValuePair<string, string>> row)
        {
            var keys = new HashSet<string>(System.StringComparer.Ordinal);
            var parts = new List<string>();
            foreach (var pair in row)
            {
                var stem = pair.Key ?? "column";
                var key = stem;
                for (int i = 2; !keys.Add(key); i++) key = stem + " (" + i + ")";
                parts.Add(Quote(key) + ": " + (pair.Value == null ? "null" : Quote(pair.Value)));
            }
            return "{ " + string.Join(", ", parts) + " }";
        }

        private static string Quote(string value)
        {
            var b = new StringBuilder("\"");
            foreach (char c in value)
            {
                if (c == '"' || c == '\\') b.Append('\\').Append(c);
                else if (c < 32) b.Append("\\u").Append(((int)c).ToString("x4", System.Globalization.CultureInfo.InvariantCulture));
                else b.Append(c);
            }
            return b.Append('"').ToString();
        }
    }
}
