using System.Text.Json;
using OpenKustoExplorer.Application.Agents;
using OpenKustoExplorer.Application.Assistance;
using OpenKustoExplorer.Application.Connections;
using OpenKustoExplorer.Application.Dashboards;
using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Graph;
using OpenKustoExplorer.Kusto.Gateway.V1;
using OpenKustoExplorer.Portable.Storage;

namespace OpenKustoExplorer.Portable.Assistance;

/// <summary>
/// Exchanges and checkpoints bounded application run data using explicit trimming-safe JSON.
/// </summary>
public static class KustoAgentRunJson
{
    /// <summary>Gets the maximum run request size.</summary>
    public const int MaximumRequestBytes = 1024 * 1024;

    /// <summary>Gets the maximum retained result/checkpoint size.</summary>
    public const int MaximumResultBytes = 64 * 1024 * 1024;

    /// <summary>Writes a run request without credentials, SDK sessions, or owner identifiers.</summary>
    /// <param name="request">The immutable approved request.</param>
    /// <returns>The bounded UTF-8 payload.</returns>
    public static byte[] WriteRequest(KustoAgentRunRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Write(
            writer =>
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 2);
            writer.WriteString("runId", request.RunId);
            writer.WriteString("goal", request.Goal);
            writer.WriteNumber("provider", (int)request.ProviderKind);
            writer.WriteString("model", request.Model);
            writer.WriteString("publicResearchBrief", request.PublicResearchBrief);
            writer.WriteBoolean("keepHistory", request.KeepHistory);
            writer.WriteBoolean("resume", request.Resume);
            if (request.GraphScope is GraphWriteTarget graph)
            {
                writer.WriteStartObject("graphScope");
                writer.WriteString("graphId", graph.GraphId);
                writer.WriteString("generationId", graph.ExpectedGenerationId);
                writer.WriteNumber("revision", graph.ExpectedIngestionCount!.Value);
                writer.WriteEndObject();
            }

            writer.WriteString("startUtc", request.Grant.StartUtc);
            writer.WriteString("endUtc", request.Grant.EndUtc);
            writer.WriteBoolean("timeWindowApproved", request.Grant.TimeWindowApproved);
            writer.WriteBoolean("autonomousQueries", request.Grant.AutonomousQueries);
            writer.WriteBoolean("shareResults", request.Grant.ShareResults);
            writer.WriteNumber("maximumQueries", request.Grant.MaximumQueries);
            writer.WriteNumber("activeSeconds", request.Grant.ActiveTimeout.TotalSeconds);
            writer.WriteStartArray("extensions");
            foreach (KustoAgentExtensionSelection extension in request.Extensions)
            {
                writer.WriteStartObject();
                writer.WriteString("id", extension.Id);
                writer.WriteString("hash", extension.ContentHash);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteStartArray("clientCapabilities");
            foreach (string capability in request.ClientCapabilities)
            {
                writer.WriteStringValue(capability);
            }

            writer.WriteEndArray();
            writer.WriteStartArray("targets");
            foreach (KustoDataSourceTarget target in request.Grant.Targets)
            {
                WriteTarget(writer, target);
            }

            writer.WriteEndArray();
            writer.WriteStartArray("tables");
            foreach (KustoAgentTableScope table in request.Grant.TableScopes)
            {
                writer.WriteStartObject();
                writer.WritePropertyName("target");
                WriteTarget(writer, table.Target);
                writer.WriteString("table", table.TableName);
                writer.WriteString("timestamp", table.TimestampColumn);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        },
            MaximumRequestBytes);
    }

    /// <summary>Reads and validates application grant data; authentication still belongs to the host.</summary>
    /// <param name="payload">The bounded UTF-8 request.</param>
    /// <returns>The immutable validated request.</returns>
    public static KustoAgentRunRequest ReadRequest(ReadOnlyMemory<byte> payload)
    {
        using JsonDocument document = Parse(payload, MaximumRequestBytes);
        JsonElement root = document.RootElement;
        RequireVersion(root);
        KustoDataSourceTarget[] targets = root.GetProperty("targets").EnumerateArray().Take(33).Select(ReadTarget).ToArray();
        KustoAgentTableScope[] tables = root.GetProperty("tables").EnumerateArray().Take(3_201).Select(table => new KustoAgentTableScope(
            ReadTarget(table.GetProperty("target")), Text(table, "table"), Text(table, "timestamp"))).ToArray();
        if (tables.Length > 3_200)
        {
            throw new InvalidDataException("The run has too many table scopes.");
        }

        KustoAgentRunGrant grant = new(
            targets,
            root.GetProperty("startUtc").GetDateTimeOffset(),
            root.GetProperty("endUtc").GetDateTimeOffset(),
            root.GetProperty("autonomousQueries").GetBoolean(),
            root.GetProperty("shareResults").GetBoolean(),
            root.GetProperty("maximumQueries").GetInt32(),
            TimeSpan.FromSeconds(root.GetProperty("activeSeconds").GetDouble()),
            tables,
            ReadTimeWindowApproval(root));
        string[] capabilities = root.TryGetProperty("clientCapabilities", out JsonElement approved)
            ? approved.EnumerateArray().Take(17).Select(item => item.GetString() ?? string.Empty).ToArray()
            : [];
        KustoAgentExtensionSelection[] extensions = root.TryGetProperty("extensions", out JsonElement selected)
            ? selected.EnumerateArray().Take(17).Select(item => new KustoAgentExtensionSelection(Text(item, "id"), Text(item, "hash"))).ToArray()
            : [];
        GraphWriteTarget? graphScope = root.TryGetProperty("graphScope", out JsonElement graph)
            ? new GraphWriteTarget(graph.GetProperty("graphId").GetGuid(), graph.GetProperty("generationId").GetGuid(), graph.GetProperty("revision").GetInt64())
            : null;
        return new KustoAgentRunRequest(
            Text(root, "goal"),
            grant,
            (KustoAIProviderKind)root.GetProperty("provider").GetInt32(),
            Text(root, "model"),
            root.GetProperty("runId").GetGuid(),
            capabilities,
            extensions,
            root.TryGetProperty("publicResearchBrief", out JsonElement brief) ? brief.GetString() : null,
            root.TryGetProperty("keepHistory", out JsonElement history) && history.GetBoolean(),
            root.TryGetProperty("resume", out JsonElement resume) && resume.GetBoolean(),
            graphScope);
    }

    /// <summary>Writes retained typed evidence and staged definitions using existing application codecs.</summary>
    /// <param name="result">The reviewed or interrupted result.</param>
    /// <returns>The bounded checkpoint/transport payload.</returns>
    public static byte[] WriteResult(KustoAgentRunResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return Write(
            writer =>
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 2);
            writer.WriteString("runId", result.RunId);
            writer.WriteString("report", result.Report);
            writer.WriteBoolean("partial", result.IsPartial);
            WriteGoal(writer, result);
            writer.WriteStartArray("graphProposals");
            foreach (KustoAgentGraphProposal proposal in result.GraphProposals)
            {
                writer.WriteStartObject();
                writer.WriteString("id", proposal.Id);
                writer.WriteString("evidenceId", proposal.EvidenceId);
                writer.WriteString("mapping", proposal.Mapping);
                writer.WriteString("graphId", proposal.GraphId);
                writer.WriteString("generationId", proposal.GenerationId);
                writer.WriteNumber("revision", proposal.IngestionRevision);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteStartArray("externalReceipts");
            foreach (KustoAgentExternalReceipt receipt in result.ExternalReceipts)
            {
                writer.WriteStartObject();
                writer.WriteString("id", receipt.Id);
                writer.WriteString("tool", receipt.ToolName);
                writer.WriteString("provenance", receipt.Provenance);
                writer.WriteString("inputHash", receipt.InputHash);
                writer.WriteString("startedUtc", receipt.StartedAtUtc);
                writer.WriteBoolean("completed", receipt.HasCompleted);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteStartArray("research");
            foreach (KustoAgentResearchEvidence source in result.Research)
            {
                writer.WriteStartObject();
                writer.WriteString("id", source.Id);
                writer.WriteString("url", source.Url.AbsoluteUri);
                writer.WriteString("retrievedUtc", source.RetrievedAtUtc);
                writer.WriteString("excerpt", source.Excerpt);
                writer.WriteBoolean("limited", source.IsLimited);
                writer.WriteBoolean("completed", source.HasCompleted);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteStartArray("evidence");
            foreach (KustoAgentQueryEvidence evidence in result.Evidence)
            {
                writer.WriteStartObject();
                writer.WriteString("id", evidence.Id);
                writer.WriteNumber("outcome", (int)evidence.Outcome);
                writer.WritePropertyName("target");
                WriteTarget(writer, evidence.Target);
                writer.WriteString("query", evidence.QueryText);
                writer.WriteString("startedUtc", evidence.StartedAtUtc);
                writer.WriteString("error", evidence.Error);
                writer.WritePropertyName("result");
                if (evidence.Result is null)
                {
                    writer.WriteNullValue();
                }
                else
                {
                    JsonSerializer.Serialize(writer, KustoGatewayMapper.ToGatewayQueryResponse(evidence.Result), KustoGatewayJsonContext.Default.KustoGatewayQueryResponse);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            using MemoryStream connectionBytes = new();
            KustoConnectionCatalogJson.Write(connectionBytes, new KustoConnectionCatalog(result.Connections));
            using JsonDocument connections = JsonDocument.Parse(connectionBytes.ToArray());
            writer.WritePropertyName("connectionCatalog");
            connections.RootElement.WriteTo(writer);
            using MemoryStream dashboardBytes = new();
            KustoDashboardCatalogJson.Write(dashboardBytes, new KustoDashboardCatalog(result.Dashboards));
            using JsonDocument catalog = JsonDocument.Parse(dashboardBytes.ToArray());
            writer.WritePropertyName("dashboardCatalog");
            catalog.RootElement.WriteTo(writer);
            writer.WriteEndObject();
        },
            MaximumResultBytes);
    }

    /// <summary>Reads typed evidence and staged definitions without replaying any action.</summary>
    /// <param name="payload">The bounded checkpoint/transport payload.</param>
    /// <returns>The retained application result.</returns>
    public static KustoAgentRunResult ReadResult(ReadOnlyMemory<byte> payload)
    {
        using JsonDocument document = Parse(payload, MaximumResultBytes);
        JsonElement root = document.RootElement;
        RequireVersion(root);
        List<KustoAgentQueryEvidence> evidence = [];
        foreach (JsonElement element in root.GetProperty("evidence").EnumerateArray().Take(101))
        {
            JsonElement rawResult = element.GetProperty("result");
            KustoQueryResult? result = rawResult.ValueKind == JsonValueKind.Null
                ? null
                : KustoGatewayMapper.ToDomainResult(
                  JsonSerializer.Deserialize(rawResult, KustoGatewayJsonContext.Default.KustoGatewayQueryResponse)
                  ?? throw new InvalidDataException("The retained query result is invalid."));
            evidence.Add(new KustoAgentQueryEvidence(
                element.GetProperty("id").GetGuid(),
                ReadTarget(element.GetProperty("target")),
                Text(element, "query"),
                element.GetProperty("startedUtc").GetDateTimeOffset(),
                result,
                element.GetProperty("error").GetString(),
                element.TryGetProperty("outcome", out JsonElement outcome) ? (KustoAgentQueryOutcome)outcome.GetInt32() : KustoAgentQueryOutcome.Completed));
        }

        if (evidence.Count > 100)
        {
            throw new InvalidDataException("The retained evidence count exceeds its limit.");
        }

        using MemoryStream dashboards = new(System.Text.Encoding.UTF8.GetBytes(root.GetProperty("dashboardCatalog").GetRawText()));
        KustoClusterConnection[] connections = [];
        if (root.TryGetProperty("connectionCatalog", out JsonElement captured))
        {
            using MemoryStream connectionBytes = new(System.Text.Encoding.UTF8.GetBytes(captured.GetRawText()));
            connections = KustoConnectionCatalogJson.Read(connectionBytes).Clusters.Take(5).ToArray();
            if (connections.Length > 4)
            {
                throw new InvalidDataException("The run-local connection catalogue exceeds its limit.");
            }
        }

        KustoAgentResearchEvidence[] research = root.TryGetProperty("research", out JsonElement sources)
            ? sources.EnumerateArray().Take(9).Select(source => new KustoAgentResearchEvidence(
                source.GetProperty("id").GetGuid(),
                new Uri(Text(source, "url"), UriKind.Absolute),
                source.GetProperty("retrievedUtc").GetDateTimeOffset(),
                source.GetProperty("excerpt").GetString(),
                source.GetProperty("limited").GetBoolean(),
                !source.TryGetProperty("completed", out JsonElement completed) || completed.GetBoolean())).ToArray()
            : [];
        if (research.Length > 8)
        {
            throw new InvalidDataException("The public research source count exceeds its limit.");
        }

        KustoAgentExternalReceipt[] externalReceipts = root.TryGetProperty("externalReceipts", out JsonElement receipts)
            ? receipts.EnumerateArray().Take(11).Select(receipt => new KustoAgentExternalReceipt(
                receipt.GetProperty("id").GetGuid(),
                Text(receipt, "tool"),
                Text(receipt, "provenance"),
                Text(receipt, "inputHash"),
                receipt.GetProperty("startedUtc").GetDateTimeOffset(),
                receipt.GetProperty("completed").GetBoolean())).ToArray()
            : [];
        if (externalReceipts.Length > 10)
        {
            throw new InvalidDataException("The opaque external receipt count exceeds its limit.");
        }

        return new KustoAgentRunResult(root.GetProperty("runId").GetGuid(), Text(root, "report"), evidence, KustoDashboardCatalogJson.Read(dashboards).Dashboards, root.GetProperty("partial").GetBoolean(), connections, research, externalReceipts, ReadGraphProposals(root), ReadQueries(root), ReadTasks(root));
    }

    private static void WriteGoal(Utf8JsonWriter writer, KustoAgentRunResult result)
    {
        writer.WriteStartArray("tasks");
        foreach (KustoAgentTask task in result.Tasks)
        {
            writer.WriteStartObject();
            writer.WriteString("id", task.Id);
            writer.WriteString("description", task.Description);
            writer.WriteNumber("kind", (int)task.Kind);
            writer.WriteBoolean("requiresExecution", task.RequiresExecution);
            writer.WriteString("artifactId", task.ArtifactId);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartArray("queries");
        foreach (KustoAgentQueryProposal query in result.Queries)
        {
            writer.WriteStartObject();
            writer.WriteString("id", query.Id);
            writer.WritePropertyName("target");
            WriteTarget(writer, query.Target);
            writer.WriteString("title", query.Title);
            writer.WriteString("query", query.QueryText);
            if (query.EvidenceId is Guid previewId)
            {
                writer.WriteString("evidenceId", previewId);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static KustoAgentTask[] ReadTasks(JsonElement root) => root.TryGetProperty("tasks", out JsonElement planned)
        ? planned.EnumerateArray().Take(13).Select(task => new KustoAgentTask(
            Text(task, "id"),
            Text(task, "description"),
            (KustoAgentTaskKind)task.GetProperty("kind").GetInt32(),
            task.GetProperty("requiresExecution").GetBoolean(),
            task.GetProperty("artifactId").GetString())).ToArray()
        : [];

    private static KustoAgentQueryProposal[] ReadQueries(JsonElement root) => root.TryGetProperty("queries", out JsonElement proposed)
        ? proposed.EnumerateArray().Take(9).Select(query => new KustoAgentQueryProposal(
            query.GetProperty("id").GetGuid(),
            ReadTarget(query.GetProperty("target")),
            Text(query, "title"),
            Text(query, "query"),
            query.TryGetProperty("evidenceId", out JsonElement previewId) ? previewId.GetGuid() : null)).ToArray()
        : [];

    private static KustoAgentGraphProposal[] ReadGraphProposals(JsonElement root)
    {
        KustoAgentGraphProposal[] graphProposals = root.TryGetProperty("graphProposals", out JsonElement proposedGraphs)
            ? proposedGraphs.EnumerateArray().Take(5).Select(proposal => new KustoAgentGraphProposal(
                proposal.GetProperty("id").GetGuid(),
                proposal.GetProperty("evidenceId").GetGuid(),
                Text(proposal, "mapping"),
                proposal.GetProperty("graphId").GetGuid(),
                proposal.GetProperty("generationId").GetGuid(),
                proposal.GetProperty("revision").GetInt64())).ToArray()
            : [];
        if (graphProposals.Length > 4)
        {
            throw new InvalidDataException("The observed graph proposal count exceeds its limit.");
        }

        return graphProposals;
    }

    private static byte[] Write(Action<Utf8JsonWriter> write, int limit)
    {
        using MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream))
        {
            write(writer);
        }

        if (stream.Length > limit)
        {
            throw new InvalidDataException("The agent payload exceeds its byte limit.");
        }

        return stream.ToArray();
    }

    private static JsonDocument Parse(ReadOnlyMemory<byte> payload, int limit)
    {
        if (payload.Length > limit)
        {
            throw new InvalidDataException("The agent payload exceeds its byte limit.");
        }

        return JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 32 });
    }

    private static void RequireVersion(JsonElement root)
    {
        if (root.GetProperty("version").GetInt32() is not (1 or 2))
        {
            throw new InvalidDataException("Unsupported agent payload version.");
        }
    }

    private static bool ReadTimeWindowApproval(JsonElement root)
    {
        if (root.TryGetProperty("timeWindowApproved", out JsonElement approved))
        {
            return approved.GetBoolean();
        }

        return root.GetProperty("version").GetInt32() == 1
            ? true
            : throw new InvalidDataException("A goal-oriented request must explicitly specify whether execution time is approved.");
    }

    private static string Text(JsonElement element, string name) => element.GetProperty(name).GetString()
        ?? throw new InvalidDataException("A required agent text field is missing.");

    private static void WriteTarget(Utf8JsonWriter writer, KustoDataSourceTarget target)
    {
        writer.WriteStartObject();
        writer.WriteBoolean("local", target.Kind == KustoDataSourceKind.Localhost);
        writer.WriteString("cluster", target.ClusterUri?.AbsoluteUri);
        writer.WriteString("database", target.DatabaseName);
        writer.WriteEndObject();
    }

    private static KustoDataSourceTarget ReadTarget(JsonElement element) => element.GetProperty("local").GetBoolean()
        ? KustoDataSourceTarget.CreateLocalhost(Text(element, "database"))
        : KustoDataSourceTarget.CreateAdx(new Uri(Text(element, "cluster"), UriKind.Absolute), Text(element, "database"));
}
