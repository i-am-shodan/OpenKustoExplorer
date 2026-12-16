using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Application.Language;
using OpenKustoExplorer.Graph;

namespace OpenKustoExplorer.Application.Agents;

/// <summary>
/// Maps a small verified raw-row query preview through the existing graph export normalizer.
/// </summary>
public static class KustoAgentGraphDraft
{
    /// <summary>Creates a deterministic proposal without importing into any graph.</summary>
    /// <param name="runId">The originating run.</param>
    /// <param name="evidence">The successful unmodified-row query evidence; the host validates its KQL lineage.</param>
    /// <param name="mapping">Explicit sourceColumn, targetColumn, relationshipColumn, sourceType and targetType JSON.</param>
    /// <returns>The evidence-backed additive batch requiring separate review.</returns>
    public static GraphImportBatch Create(Guid runId, KustoAgentQueryEvidence evidence, string mapping)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(runId, Guid.Empty);
        ArgumentNullException.ThrowIfNull(evidence);
        if (mapping.Length > 4_096 || evidence.Error is not null || evidence.Target.ClusterUri is null
            || evidence.Result is not { Tables.Count: > 0 } result)
        {
            throw new InvalidOperationException("Graph proposals require a successful ADX raw-row preview and a bounded explicit mapping.");
        }

        KustoResultTable table = result.Tables[0];
        if (table.Rows.Count is 0 or > 20 || table.Columns.Count > 50)
        {
            throw new InvalidOperationException("Preview between one and 20 unchanged source rows with at most 50 columns for graph staging.");
        }

        using JsonDocument document = JsonDocument.Parse(mapping, new JsonDocumentOptions { MaxDepth = 4 });
        JsonElement root = document.RootElement;
        string sourceColumn = Text(root, "sourceColumn");
        string targetColumn = Text(root, "targetColumn");
        string relationshipColumn = Text(root, "relationshipColumn");
        string sourceType = Text(root, "sourceType");
        string targetType = Text(root, "targetType");
        int sourceIndex = FindColumn(table, sourceColumn);
        int targetIndex = FindColumn(table, targetColumn);
        int relationshipIndex = FindColumn(table, relationshipColumn);
        string identity = $"{evidence.Id:N}\n{sourceColumn}\n{targetColumn}\n{relationshipColumn}\n{sourceType}\n{targetType}";
        Guid ingestionId = new(SHA256.HashData(Encoding.UTF8.GetBytes(identity)).AsSpan(0, 16));
        KustoGraphQueryPlan plan = new(
            new KustoQuerySelection(evidence.QueryText, 0, evidence.QueryText.Length),
            KustoGraphSourceKind.MakeGraph,
            evidence.QueryText,
            "AgentNodes",
            "AgentEdges",
            "__oke_agent_node",
            "__oke_agent_source",
            "__oke_agent_target",
            sourceColumn,
            targetColumn);
        KustoGraphExportNormalizer normalizer = new(plan, new KustoQueryRequest(evidence.Target.ClusterUri, evidence.Target.DatabaseName, evidence.QueryText), ingestionId);
        KustoGraphExportTableMetadata nodes = normalizer.CreateTableMetadata(
            KustoGraphExportTableKind.Nodes,
            plan.NodeTableName,
            [new KustoResultColumn(plan.NodeHashColumnName, "string"), new KustoResultColumn("id", "string"), new KustoResultColumn("entityType", "string")]);
        KustoGraphExportTableMetadata edges = normalizer.CreateTableMetadata(
            KustoGraphExportTableKind.Edges,
            plan.EdgeTableName,
            [new KustoResultColumn(plan.SourceHashColumnName, "string"), new KustoResultColumn(plan.TargetHashColumnName, "string"), new KustoResultColumn("relationshipType", "string"), new KustoResultColumn("retainedRow", "dynamic")]);
        List<GraphEvidence> rows = [];
        List<GraphEntityObservation> entities = [];
        List<GraphRelationshipObservation> relationships = [];
        for (int ordinal = 0; ordinal < table.Rows.Count; ordinal++)
        {
            KustoResultRow row = table.Rows[ordinal];
            string source = IdentityValue(row.ResultValues[sourceIndex]);
            string target = IdentityValue(row.ResultValues[targetIndex]);
            string relationship = IdentityValue(row.ResultValues[relationshipIndex]);
            KustoGraphExportRow sourceNode = normalizer.NormalizeRow(nodes, [source, source, sourceType], ordinal * 2);
            KustoGraphExportRow targetNode = normalizer.NormalizeRow(nodes, [target, target, targetType], (ordinal * 2) + 1);
            KustoGraphExportRow edge = normalizer.NormalizeRow(edges, [source, target, relationship, WriteRetainedRow(table, row)], ordinal);
            rows.Add(normalizer.CreateEvidence(sourceNode, nodes));
            rows.Add(normalizer.CreateEvidence(targetNode, nodes));
            rows.Add(normalizer.CreateEvidence(edge, edges));
            entities.Add(normalizer.CreateEntityObservation(sourceNode, nodes, evidence.StartedAtUtc));
            entities.Add(normalizer.CreateEntityObservation(targetNode, nodes, evidence.StartedAtUtc));
            relationships.Add(normalizer.CreateRelationshipObservation(
                edge, edges, normalizer.CreateEntityKey(sourceNode), normalizer.CreateEntityKey(targetNode), evidence.StartedAtUtc));
        }

        return new GraphImportBatch(
            new GraphIngestion(
                ingestionId,
                GraphIngestionSourceKind.Agent,
                runId,
                $"Agent evidence {evidence.Id:D}",
                evidence.Target.ClusterUri,
                evidence.Target.DatabaseName,
                evidence.QueryText,
                evidence.StartedAtUtc,
                evidence.StartedAtUtc.Add(result.Duration)),
            rows,
            entities,
            relationships);
    }

    private static int FindColumn(KustoResultTable table, string name)
    {
        for (int index = 0; index < table.Columns.Count; index++)
        {
            if (table.Columns[index].Name == name)
            {
                return index;
            }
        }

        throw new InvalidOperationException("A graph mapping column is not in the retained result.");
    }

    private static string IdentityValue(KustoResultValue value) => !value.IsNull && value.DisplayText.Length is > 0 and <= 256
        ? value.DisplayText
        : throw new InvalidOperationException("A graph identity or relationship field is null, empty, or too large.");

    private static string Text(JsonElement root, string name)
    {
        string value = root.GetProperty(name).GetString() ?? string.Empty;
        return !string.IsNullOrWhiteSpace(value) && value.Length <= 128
            ? value
            : throw new InvalidOperationException("A graph mapping field is missing or too large.");
    }

    private static string WriteRetainedRow(KustoResultTable table, KustoResultRow row)
    {
        using MemoryStream bytes = new();
        using (Utf8JsonWriter writer = new(bytes))
        {
            writer.WriteStartObject();
            for (int index = 0; index < table.Columns.Count; index++)
            {
                writer.WritePropertyName(table.Columns[index].Name);
                KustoResultValue value = row.ResultValues[index];
                if (value.RawJson is string raw)
                {
                    using JsonDocument original = JsonDocument.Parse(raw);
                    original.RootElement.WriteTo(writer);
                }
                else
                {
                    writer.WriteStringValue(value.DisplayText);
                }
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(bytes.ToArray());
    }
}
