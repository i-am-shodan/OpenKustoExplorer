using OpenKustoExplorer.Application.Assistance;
using OpenKustoExplorer.Application.Execution;

namespace OpenKustoExplorer.Application.Tests.Assistance;

/// <summary>Verifies optional chart proposals without changing legacy query-response behavior.</summary>
public sealed class KustoAssistantProtocolTests
{
    /// <summary>Verifies every shared prompt explains the actual Localhost federation subset without assuming user data.</summary>
    [Fact]
    public void PromptIncludesLocalDatabaseAndFederationGuidance()
    {
        KustoCopilotContext context = new(Guid.NewGuid(), "Local query", string.Empty, "localhost / Scratch", "ShardedResults: IPAddress:string", string.Empty);

        string prompt = KustoAssistantProtocol.CreatePrompt(context, "Filter remote logs using my shard results");

        Assert.Contains("<oke_local_database_capabilities>", prompt, StringComparison.Ordinal);
        Assert.Contains("remote-only let expression", prompt, StringComparison.Ordinal);
        Assert.Contains("RemoteLogs | where IPAddress in (IPs)", prompt, StringComparison.Ordinal);
        Assert.Contains("join kind=inner", prompt, StringComparison.Ordinal);
        Assert.Contains("cluster('localhost').database('Scratch')", prompt, StringComparison.Ordinal);
        Assert.Contains("make-series and split()", prompt, StringComparison.Ordinal);
        Assert.Contains("not automatically uploaded", prompt, StringComparison.Ordinal);
        Assert.Contains("Agent-run query admission is a separate stricter policy", prompt, StringComparison.Ordinal);
    }

    /// <summary>Verifies timepivot roles survive canonical history serialization.</summary>
    [Fact]
    public void ChartOnlyResponseRoundTripsItsRolesAndOptions()
    {
        KustoCopilotReply reply = KustoAssistantProtocol.ParseResponse("""
            {"message":"Explore events by service.","query":null,"cypher":null,"visualization":{"kind":"timepivot","xColumn":"StartTime","seriesColumns":["Service"],"title":"Events"}}
            """);

        Assert.NotNull(reply.ProposedVisualization);
        Assert.Equal(KustoVisualizationKind.TimePivot, reply.ProposedVisualization.Kind);
        Assert.Equal(["Service"], reply.ProposedVisualization.SeriesColumns);
        Assert.Null(reply.ProposedQuery);
        KustoCopilotReply restored = KustoAssistantProtocol.ParseResponse(KustoAssistantProtocol.CreateResponse(reply));
        Assert.NotNull(restored.ProposedVisualization);
        Assert.Equal("StartTime", restored.ProposedVisualization.XColumn);
        Assert.Equal("Events", restored.ProposedVisualization.Title);
    }

    /// <summary>Verifies old responses preserve their canonical JSON representation.</summary>
    [Fact]
    public void LegacyQueryResponseRemainsCompatible()
    {
        const string Response = """{"message":"Count events.","query":"Events | count","cypher":null}""";
        KustoCopilotReply reply = KustoAssistantProtocol.ParseResponse(Response);

        Assert.Equal("Events | count", reply.ProposedQuery);
        Assert.Null(reply.ProposedVisualization);
        Assert.Equal(Response, KustoAssistantProtocol.CreateResponse(reply));
    }

    /// <summary>Verifies malformed and unsupported chart proposals cannot be applied.</summary>
    /// <param name="proposal">The invalid visualization object.</param>
    [Theory]
    [InlineData("""{"kind":"graph"}""")]
    [InlineData("""{"kind":"unknown"}""")]
    [InlineData("""{"kind":"timepivot","seriesColumns":42}""")]
    [InlineData("""{"kind":"timechart","yColumns":[42]}""")]
    [InlineData("""{"kind":"timechart","yMinimum":"not a number"}""")]
    public void InvalidChartProposalsRemainNonExecutable(string proposal)
    {
        KustoCopilotReply reply = KustoAssistantProtocol.ParseResponse("{\"message\":\"Proposal\",\"visualization\":" + proposal + "}");

        Assert.Null(reply.ProposedVisualization);
        Assert.Null(reply.ProposedQuery);
    }

    /// <summary>Verifies query proposals are not accompanied by a conflicting local render proposal.</summary>
    [Fact]
    public void QueryProposalKeepsItsOwnRenderInstructions()
    {
        KustoCopilotReply reply = KustoAssistantProtocol.ParseResponse("""
            {"message":"Query proposal.","query":"Events | count | render card","visualization":{"kind":"timepivot"}}
            """);

        Assert.NotNull(reply.ProposedQuery);
        Assert.Null(reply.ProposedVisualization);
    }

    /// <summary>Verifies every provider-neutral prompt includes the shared chart catalog.</summary>
    [Fact]
    public void PromptIncludesSharedVisualizationGuidance()
    {
        KustoCopilotContext context = new(Guid.NewGuid(), "Query", string.Empty, string.Empty, "Timestamp:datetime", string.Empty);

        string prompt = KustoAssistantProtocol.CreatePrompt(context, "Show a chart");

        Assert.Contains("timepivot:", prompt, StringComparison.Ordinal);
        Assert.Contains("numeric measures are not required", prompt, StringComparison.Ordinal);
        Assert.Contains("xcolumn", prompt, StringComparison.Ordinal);
    }
}
