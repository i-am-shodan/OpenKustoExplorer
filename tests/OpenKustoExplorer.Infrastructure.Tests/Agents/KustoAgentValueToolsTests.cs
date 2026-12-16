using System.Text.Json;
using OpenKustoExplorer.Application.Agents;

namespace OpenKustoExplorer.Infrastructure.Tests.Agents;

/// <summary>
/// Verifies full-cell processing is deterministic, bounded, and never evaluates code or decoded text.
/// </summary>
public sealed class KustoAgentValueToolsTests
{
    /// <summary>Verifies nested fields can be extracted beyond a display/model preview boundary.</summary>
    [Fact]
    public void NestedJsonUsesTheFullRetainedValue()
    {
        string payload = "{\"padding\":\"" + new string('x', 2_000) + "\",\"actor\":{\"ips\":[\"192.0.2.1\",null]}}";

        string result = KustoAgentValueTools.InspectJson(payload, "[\"actor\",\"ips\",0]");
        string missingValue = KustoAgentValueTools.InspectJson(payload, "[\"actor\",\"ips\",1]");

        Assert.Equal("192.0.2.1", JsonDocument.Parse(result).RootElement.GetString());
        Assert.Equal("null", missingValue);
        Assert.Throws<KeyNotFoundException>(() => KustoAgentValueTools.InspectJson(payload, "[\"absent\"]"));
    }

    /// <summary>Verifies fixed string operations preserve original input and return ordinary data.</summary>
    [Fact]
    public void StringOperationsDoNotExecuteTheirOutput()
    {
        Assert.Equal("VALUE", KustoAgentValueTools.Transform(" value ", "trim").ToUpperInvariant());
        Assert.Equal("a/b", KustoAgentValueTools.Transform("a%2Fb", "url_decode"));
        Assert.Equal("print('data')", KustoAgentValueTools.Transform("cHJpbnQoJ2RhdGEnKQ==", "base64_decode"));
        Assert.Equal("[\"alpha\",\"beta\"]", KustoAgentValueTools.Transform("alpha,beta", "split", ","));
        Assert.Equal("alpha|beta", KustoAgentValueTools.Transform("[\"alpha\",\"beta\"]", "join", "|"));
        Assert.Throws<InvalidOperationException>(() => KustoAgentValueTools.Transform("data", "execute_csharp"));
    }

    /// <summary>Verifies oversized values and malformed/deep JSON fail before broad data expansion.</summary>
    [Fact]
    public void InputAndExpansionLimitsAreExplicit()
    {
        Assert.Throws<InvalidOperationException>(() => KustoAgentValueTools.Transform(new string('x', 300_000), "trim"));
        Assert.Throws<InvalidOperationException>(() => KustoAgentValueTools.Transform(new string('x', 20_000), "upper"));
        Assert.ThrowsAny<JsonException>(() => KustoAgentValueTools.InspectJson("{invalid"));
        Assert.Throws<InvalidOperationException>(() => KustoAgentValueTools.InspectJson("{}", "{}"));
        string input = new('x', 20_000);
        string expansion = new('y', 1_000);
        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<InvalidOperationException>(() => KustoAgentValueTools.Transform(input, "replace", "x", expansion));
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 1024 * 1024);
    }
}
