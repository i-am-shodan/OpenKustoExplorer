using OpenKustoExplorer.Application.Agents;

namespace OpenKustoExplorer.Application.Tests.Execution;

/// <summary>Verifies portable connector definitions carry no imported authority or credential values.</summary>
public sealed class KustoAgentMcpProfileTests
{
    /// <summary>Verifies exact portable configuration and content identity survive import.</summary>
    [Fact]
    public void DefinitionPinsConfigurationWithoutTrustOrSecretValues()
    {
        const string Definition = """{"id":"intel","name":"Intelligence","transport":"http","endpoint":"https://intel.example/mcp","tools":["lookup"],"bearerTokenReference":"OKE_MCP_INTEL"}""";
        KustoAgentMcpProfile profile = KustoAgentMcpProfile.Parse(Definition);

        Assert.Equal("intel", profile.Id);
        Assert.Equal(["lookup"], profile.Tools);
        Assert.Equal("OKE_MCP_INTEL", profile.BearerTokenReference);
        Assert.Equal(profile.ContentHash, KustoAgentMcpProfile.Parse(profile.DefinitionJson).ContentHash);
        Assert.NotEqual(profile.ContentHash, KustoAgentMcpProfile.Parse(Definition.Replace("lookup", "search", StringComparison.Ordinal)).ContentHash);
    }

    /// <summary>Verifies Web cannot import executable definitions and authority/secret fields are rejected.</summary>
    [Fact]
    public void HostAndCredentialBoundariesAreFailClosed()
    {
        const string Process = """{"id":"local","name":"Local connector","transport":"stdio","command":"server.exe","tools":["lookup"]}""";
        Assert.Throws<ArgumentException>(() => KustoAgentMcpProfile.Parse(Process));
        Assert.Equal("stdio", KustoAgentMcpProfile.Parse(Process, allowStdio: true).Transport);
        Assert.Throws<ArgumentException>(() => KustoAgentMcpProfile.Parse("""{"id":"intel","name":"Intel","transport":"http","endpoint":"http://intel.example/mcp"}"""));
        Assert.Throws<ArgumentException>(() => KustoAgentMcpProfile.Parse("""{"id":"intel","name":"Intel","transport":"http","endpoint":"https://intel.example/mcp","trusted":true}"""));
        Assert.Throws<ArgumentException>(() => KustoAgentMcpProfile.Parse("""{"id":"intel","name":"Intel","transport":"http","endpoint":"https://intel.example/mcp","bearerTokenReference":"AZURE_OPENAI_API_KEY"}"""));
    }
}
