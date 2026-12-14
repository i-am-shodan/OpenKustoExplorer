using System.IO.Compression;
using System.Net;
using System.Text;
using System.Xml.Linq;
using Avalonia.Input;
using OpenKustoExplorer.Application.Connections;
using OpenKustoExplorer.Application.Language;
using OpenKustoExplorer.Desktop.Editor;

namespace OpenKustoExplorer.Presentation.Tests.Desktop;

/// <summary>
/// Verifies rich KQL clipboard serialization.
/// </summary>
public sealed class KustoRichClipboardFormatterTests
{
    /// <summary>Verifies rich-text consumers can retain query lines without whitespace-preserving CSS.</summary>
    /// <param name="lineEnding">The source query's line separator.</param>
    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    [InlineData("\r")]
    public void CreateMakesHighlightedQueryLineBreaksExplicit(string lineEnding)
    {
        const string Query = """
            RawLogs
            | where Protocol == "SSH"
            | mv-expand Credentials
            //| project Credentials
            | extend
                User = tostring(Credentials.Key),
                Password = tostring(Credentials.Value)
            | where strlen(Password) >= 256
            // built in user accounts have short user names, this exludes cases when something has send large amount of binary data to the SSH handler
            | where strlen(User) <= 50
            | summarize count() by IPAddress, tostring(Commands)
            """;
        string query = Query.ReplaceLineEndings(lineEnding);
        KustoClassification[] classifications =
        [
            new KustoClassification("Table", 0, "RawLogs".Length),
            new KustoClassification("Comment", query.IndexOf("//| project", StringComparison.Ordinal), "//| project Credentials".Length + 1),
        ];

        KustoRichClipboardContent content = KustoRichClipboardFormatter.Create(
            query, 0, query.Length, classifications, _ => "#205FA2", "#18242D", "#F7F9FA");
        XElement code = Assert.Single(ReadFragment(content).Descendants("code"));

        Assert.Equal(query, content.PlainText);
        Assert.Equal(10, code.Descendants("br").Count());
        Assert.DoesNotContain("\r", code.Value, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", code.Value, StringComparison.Ordinal);
        Assert.Equal(query.ReplaceLineEndings("\n"), ReadCodeText(code));
    }

    /// <summary>Verifies partial selections retain indentation, blank lines, tabs, and escaped KQL.</summary>
    /// <param name="selectionStart">The selection offset around the first Windows line separator.</param>
    [Theory]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public void CreatePreservesWhitespaceInPartialSelections(int selectionStart)
    {
        const string Document = "prefix\r\n    print Value = \"<tag> &  value\"\r\n\r\n\t| take 1\r\nsuffix";
        int selectionLength = Document.IndexOf("suffix", StringComparison.Ordinal) - selectionStart;
        string selection = Document.Substring(selectionStart, selectionLength);

        KustoRichClipboardContent content = KustoRichClipboardFormatter.Create(
            Document, selectionStart, selectionLength, [], _ => null, "#18242D", "#F7F9FA");
        XElement code = Assert.Single(ReadFragment(content).Descendants("code"));

        Assert.Equal(selection, content.PlainText);
        Assert.Equal(selection.ReplaceLineEndings("\n").Replace("\t", "    ", StringComparison.Ordinal), ReadCodeText(code));
        Assert.Contains("&#160;&#160;&#160;&#160;", content.Html, StringComparison.Ordinal);
        Assert.Contains("&lt;tag&gt;", content.Html, StringComparison.Ordinal);
        Assert.Contains("<br /><br />", content.Html, StringComparison.Ordinal);
    }

    /// <summary>Verifies the written clipboard item includes a plain fallback and platform-native rich data.</summary>
    /// <returns>A task that completes after both representations are read from the immutable item.</returns>
    [Fact]
    public async Task ClipboardItemIncludesPlainTextAndNativeHtml()
    {
        const string Query = "print message = \"Téxas\"";
        KustoRichClipboardContent content = KustoRichClipboardFormatter.Create(Query, 0, Query.Length, [], _ => null, "#18242D", "#F7F9FA");
        IAsyncDataTransferItem item = KustoEditorController.CreateClipboardItem(content);

        Assert.Equal(Query, await item.TryGetRawAsync(DataFormat.Text));
        if (OperatingSystem.IsWindows())
        {
            byte[] bytes = Assert.IsType<byte[]>(await item.TryGetRawAsync(DataFormat.CreateBytesPlatformFormat("HTML Format")));
            Assert.Equal(0, bytes[^1]);
            Assert.Equal(content.WindowsHtml, Encoding.UTF8.GetString(bytes.AsSpan(0, bytes.Length - 1)));
        }
        else
        {
            string format = OperatingSystem.IsMacOS() || OperatingSystem.IsIOS() ? "public.html" : "text/html";
            Assert.Equal(content.Html, await item.TryGetRawAsync(DataFormat.CreateStringPlatformFormat(format)));
        }
    }

    /// <summary>Verifies rich pastes contain code and working encoded execution links, with a readable plain-text fallback.</summary>
    [Fact]
    public void CreateQueryIncludesTargetLinksAndExactCompressedKql()
    {
        const string Query = "RawLogs\n| where Protocol == \"HTTP\"\n| where Alerts contains \"Forti & <tag>\"\n| take 10";
        KustoDataSourceTarget target = KustoDataSourceTarget.CreateAdx(new Uri("https://telemetry.westeurope.kusto.windows.net"), "Honey pot");

        KustoRichClipboardContent content = KustoRichClipboardFormatter.Create(Query, 0, Query.Length, [], _ => null, "#18242D", "#F7F9FA", target);

        Assert.Contains(Query, content.PlainText, StringComparison.Ordinal);
        Assert.StartsWith("https://telemetry.westeurope.kusto.windows.net/Honey%20pot?query=", content.PlainText, StringComparison.Ordinal);
        Assert.Contains("Execute: [Web]", content.PlainText, StringComparison.Ordinal);
        XElement fragment = ReadFragment(content);
        XElement code = Assert.Single(fragment.Descendants("code"));
        Assert.Equal(Query, ReadCodeText(code));
        Assert.Equal("language-kusto", code.Attribute("class")?.Value);
        XElement web = Assert.Single(fragment.Descendants("a"), element => element.Value == "[Web]");
        XElement desktop = Assert.Single(fragment.Descendants("a"), element => element.Value == "[Desktop]");
        Assert.Contains("https://dataexplorer.azure.com/clusters/telemetry.westeurope.kusto.windows.net/databases/Honey%20pot?query=", web.Attribute("href")?.Value, StringComparison.Ordinal);
        Assert.Contains("&web=0", desktop.Attribute("href")?.Value, StringComparison.Ordinal);
        Assert.Equal(Query, DecodeQuery(new Uri(web.Attribute("href")!.Value)));
        Assert.Equal(Query, DecodeQuery(new Uri(desktop.Attribute("href")!.Value)));
    }

    /// <summary>Verifies sharing cannot leak URI credentials or unrelated authentication parameters.</summary>
    [Fact]
    public void QueryLinksExcludeCredentialsAndUnrelatedTargetParameters()
    {
        const string Query = "print Value=42";
        KustoDataSourceTarget target = KustoDataSourceTarget.CreateAdx(new Uri("https://private-user:private-password@telemetry.kusto.windows.net/?access_token=private-token#private-fragment"), "Samples");

        KustoRichClipboardContent content = KustoRichClipboardFormatter.Create(Query, 0, Query.Length, [], _ => null, "#18242D", "#F7F9FA", target);

        Assert.DoesNotContain("private-", content.PlainText, StringComparison.Ordinal);
        Assert.DoesNotContain("private-", content.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("access_token", content.PlainText, StringComparison.Ordinal);
        Assert.Equal(Query, ReadCodeText(Assert.Single(ReadFragment(content).Descendants("code"))));
    }

    /// <summary>Verifies virtual Localhost targets are not exported as executable external URLs.</summary>
    [Fact]
    public void LocalhostQueryDoesNotAdvertiseExternalExecutionLinks()
    {
        const string Query = "Events | take 10";

        KustoRichClipboardContent content = KustoRichClipboardFormatter.Create(Query, 0, Query.Length, [], _ => null, "#18242D", "#F7F9FA", KustoDataSourceTarget.CreateLocalhost("Scratch"));

        Assert.Equal(Query, content.PlainText);
        Assert.Empty(ReadFragment(content).Descendants("a"));
    }

    /// <summary>
    /// Verifies selected KQL retains semantic colors, HTML escaping, and a plain-text fallback.
    /// </summary>
    [Fact]
    public void CreatePreservesSelectionAndSemanticColors()
    {
        const string Query = "StormEvents | where State == \"Téxas\"";
        int selectionStart = Query.IndexOf("where", StringComparison.Ordinal);
        int stringStart = Query.IndexOf('"');
        KustoClassification[] classifications =
        [
            new KustoClassification("Table", 0, "StormEvents".Length),
            new KustoClassification("QueryOperator", selectionStart, "where".Length),
            new KustoClassification("StringLiteral", stringStart, "\"Téxas\"".Length),
        ];

        KustoRichClipboardContent content = KustoRichClipboardFormatter.Create(
            Query,
            selectionStart,
            Query.Length - selectionStart,
            classifications,
            kind => kind switch
            {
                "QueryOperator" => "#205FA2",
                "StringLiteral" => "#167A4E",
                _ => null,
            },
            "#18242D",
            "#F7F9FA");

        Assert.Equal("where State == \"Téxas\"", content.PlainText);
        Assert.DoesNotContain("StormEvents", content.Html, StringComparison.Ordinal);
        Assert.Contains("<span style=\"color:#205FA2\">where</span>", content.Html, StringComparison.Ordinal);
        Assert.Contains("</span> State == ", content.Html, StringComparison.Ordinal);
        Assert.Contains("<span style=\"color:#167A4E\">&quot;T&#233;xas&quot;</span>", content.Html, StringComparison.Ordinal);
        Assert.Contains("background-color:#F7F9FA", content.Html, StringComparison.Ordinal);
        Assert.Contains("<code class=\"language-kusto\">", content.Html, StringComparison.Ordinal);
        Assert.Contains("</code></pre>", content.Html, StringComparison.Ordinal);
    }

    /// <summary>
    /// Verifies Windows CF_HTML offsets address the UTF-8 HTML and selected fragment exactly.
    /// </summary>
    [Fact]
    public void CreateBuildsValidUtf8CfHtmlOffsets()
    {
        const string Query = "print message = \"Téxas\"\r\n    | project message";
        KustoRichClipboardContent content = KustoRichClipboardFormatter.Create(
            Query,
            0,
            Query.Length,
            [],
            _ => null,
            "#FFFFFF",
            "#000000");
        byte[] bytes = Encoding.UTF8.GetBytes(content.WindowsHtml);
        int startHtml = ReadOffset(content.WindowsHtml, "StartHTML:");
        int endHtml = ReadOffset(content.WindowsHtml, "EndHTML:");
        int startFragment = ReadOffset(content.WindowsHtml, "StartFragment:");
        int endFragment = ReadOffset(content.WindowsHtml, "EndFragment:");

        string html = Encoding.UTF8.GetString(bytes[startHtml..endHtml]);
        string fragment = Encoding.UTF8.GetString(bytes[startFragment..endFragment]);
        Assert.Equal(content.Html, html);
        Assert.StartsWith("<pre", fragment, StringComparison.Ordinal);
        Assert.EndsWith("</pre>", fragment, StringComparison.Ordinal);
        Assert.Contains("T&#233;xas", fragment, StringComparison.Ordinal);
    }

    private static string ReadCodeText(XElement code)
    {
        return string.Concat(code.Nodes().Select(node => node switch
        {
            XText text => text.Value.Replace('\u00A0', ' '),
            XElement element when element.Name.LocalName == "br" => "\n",
            XElement element => ReadCodeText(element),
            _ => string.Empty,
        }));
    }

    private static XElement ReadFragment(KustoRichClipboardContent content)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(content.WindowsHtml);
        int start = ReadOffset(content.WindowsHtml, "StartFragment:");
        int end = ReadOffset(content.WindowsHtml, "EndFragment:");
        return XElement.Parse("<fragment>" + Encoding.UTF8.GetString(bytes[start..end]) + "</fragment>");
    }

    private static string DecodeQuery(Uri uri)
    {
        string encoded = uri.Query.TrimStart('?').Split('&').Single(value => value.StartsWith("query=", StringComparison.Ordinal))["query=".Length..];
        byte[] bytes = Convert.FromBase64String(WebUtility.UrlDecode(encoded));
        using MemoryStream stream = new(bytes);
        using GZipStream gzip = new(stream, CompressionMode.Decompress);
        using StreamReader reader = new(gzip, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static int ReadOffset(string content, string fieldName)
    {
        int valueStart = content.IndexOf(fieldName, StringComparison.Ordinal) + fieldName.Length;
        return int.Parse(content.AsSpan(valueStart, 10), System.Globalization.CultureInfo.InvariantCulture);
    }
}
