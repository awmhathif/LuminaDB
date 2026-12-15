using System.Collections.Generic;
using LuminaDB.Core;
using Xunit;

namespace LuminaDB.Core.Tests
{
    public sealed class MenuCopyFormatTests
    {
        [Fact] public void CsvQuotesCommaQuotesAndNewlines()
        {
            Assert.Equal("\"row,1\",\"two \"\"quotes\"\"\",\"new\nline\",,\"\"",
                MenuCopyFormat.Csv(new[] { "row,1", "two \"quotes\"", "new\nline", null, "" }));
        }

        [Fact] public void JsonKeepsNullAndDuplicateLabelsAndEscapesControlCharacters()
        {
            var row = new[] { new KeyValuePair<string, string>("id", null), new KeyValuePair<string, string>("id", "a\n\"b\\") };
            Assert.Equal("{ \"id\": null, \"id (2)\": \"a\\u000a\\\"b\\\\\" }", MenuCopyFormat.Json(row));
        }
    }
}
