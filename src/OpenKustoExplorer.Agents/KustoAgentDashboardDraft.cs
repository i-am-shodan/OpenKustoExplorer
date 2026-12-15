using System.Text.Json;
using OpenKustoExplorer.Application.Agents;
using OpenKustoExplorer.Application.Connections;
using OpenKustoExplorer.Application.Dashboards;
using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Domain.Schema;
using OpenKustoExplorer.Kusto.Language;

namespace OpenKustoExplorer.Agents;

/// <summary>
/// Builds existing dashboard definitions only from exact, successfully previewed run queries.
/// </summary>
internal static class KustoAgentDashboardDraft
{
    /// <summary>Validates a bounded widget proposal without publishing or starting refresh.</summary>
    /// <param name="definition">The proposed title and widget array.</param>
    /// <param name="request">The independently approved run.</param>
    /// <param name="evidence">The run's exact completed previews.</param>
    /// <param name="loadSchema">The host-owned schema loader.</param>
    /// <param name="cancellationToken">Cancels validation.</param>
    /// <returns>The staged existing dashboard model.</returns>
    internal static async Task<KustoDashboard> CreateAsync(
        string definition,
        KustoAgentRunRequest request,
        IReadOnlyList<KustoAgentQueryEvidence> evidence,
        Func<KustoDataSourceTarget, CancellationToken, Task<KustoDatabaseSchema>> loadSchema,
        CancellationToken cancellationToken)
    {
        if (definition.Length > 32_768)
        {
            throw new InvalidOperationException("The proposed dashboard exceeds its input limit.");
        }

        using JsonDocument document = JsonDocument.Parse(definition, new JsonDocumentOptions { MaxDepth = 16 });
        JsonElement root = document.RootElement;
        string title = ReadText(root, "title", 200);
        JsonElement definitions = root.GetProperty("widgets");
        if (definitions.ValueKind != JsonValueKind.Array || definitions.GetArrayLength() is < 1 or > 12)
        {
            throw new InvalidOperationException("A proposed dashboard must contain one to twelve previewed widgets.");
        }

        List<KustoDashboardWidget> widgets = [];
        foreach (JsonElement widget in definitions.EnumerateArray())
        {
            widgets.Add(await CreateWidgetAsync(widget, widgets.Count, request, evidence, loadSchema, cancellationToken).ConfigureAwait(false));
        }

        return new KustoDashboard(
            Guid.NewGuid(),
            title,
            "#F5F5F5",
            widgets,
            KustoDashboardTimeRange.CreateAbsolute(request.Grant.StartUtc, request.Grant.EndUtc));
    }

    private static async Task<KustoDashboardWidget> CreateWidgetAsync(
        JsonElement definition,
        int index,
        KustoAgentRunRequest request,
        IReadOnlyList<KustoAgentQueryEvidence> evidence,
        Func<KustoDataSourceTarget, CancellationToken, Task<KustoDatabaseSchema>> loadSchema,
        CancellationToken cancellationToken)
    {
        int targetIndex = definition.GetProperty("targetIndex").GetInt32();
        if (targetIndex < 0 || targetIndex >= request.Grant.Targets.Count)
        {
            throw new UnauthorizedAccessException("The widget target is outside the approved run.");
        }

        KustoDataSourceTarget target = request.Grant.Targets[targetIndex];
        if (target.ClusterUri is not Uri clusterUri)
        {
            throw new InvalidOperationException("The existing dashboard model requires an ADX widget target.");
        }

        string query = ReadText(definition, "query", 16_384);
        KustoDatabaseSchema schema = await loadSchema(target, cancellationToken).ConfigureAwait(false);
        string prepared = KustoAgentQueryPolicy.Prepare(query, target, schema, request.Grant);
        KustoAgentQueryEvidence preview = evidence.FirstOrDefault(item =>
            item.Target.Equals(target) && item.QueryText == prepared && item.Result is { Tables.Count: > 0 } && item.Error is null)
            ?? throw new InvalidOperationException("Every widget must first execute successfully through the run's query tool.");
        KustoVisualizationKind kind = ReadVisualization(definition, preview);
        return new KustoDashboardWidget(
            Guid.NewGuid(),
            ReadText(definition, "title", 200),
            clusterUri,
            target.DatabaseName,
            KustoAgentQueryPolicy.GetDashboardBody(prepared),
            TimeSpan.FromMinutes(5),
            kind == KustoVisualizationKind.Table ? KustoDashboardWidgetDisplayMode.Table : KustoDashboardWidgetDisplayMode.Visualization,
            kind,
            new KustoDashboardWidgetLayout((index % 2) * 24, (index / 2) * 12, 24, 12),
            "#FFFFFF",
            "#111827",
            "#2563EB",
            preview.Result,
            preview.StartedAtUtc);
    }

    private static KustoVisualizationKind ReadVisualization(JsonElement definition, KustoAgentQueryEvidence preview)
    {
        string visualization = definition.TryGetProperty("visualization", out JsonElement mode) ? mode.GetString() ?? "Table" : "Table";
        if (!Enum.TryParse(visualization, true, out KustoVisualizationKind kind) || !Enum.IsDefined(kind) || kind == KustoVisualizationKind.Graph)
        {
            throw new InvalidOperationException("Choose a supported table or chart visualization.");
        }

        KustoVisualization instructions = preview.Result!.Visualization is { } rendered && rendered.Kind == kind
            ? rendered
            : new KustoVisualization(kind);
        string? reason = KustoVisualizationRoleResolver.GetUnavailableReason(preview.Result.Tables[0].Columns, instructions);
        if (reason is not null)
        {
            throw new InvalidOperationException(reason);
        }

        return kind;
    }

    private static string ReadText(JsonElement element, string property, int limit)
    {
        string value = element.GetProperty(property).GetString() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(value) || value.Length > limit)
        {
            throw new InvalidOperationException("The proposed dashboard contains an invalid text field.");
        }

        return value;
    }
}
