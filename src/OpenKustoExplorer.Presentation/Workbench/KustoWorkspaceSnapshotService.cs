using System.Text;
using System.Text.Json;
using OpenKustoExplorer.Application.Agents;
using OpenKustoExplorer.Application.Execution;

namespace OpenKustoExplorer.Presentation.Workbench;

/// <summary>
/// Reads an immutable, explicitly selected tab scope without navigating, executing, or materializing UI rows.
/// </summary>
public sealed class KustoWorkspaceSnapshotService
{
    private readonly IReadOnlyDictionary<Guid, KustoAgentWorkspaceTab> tabs;
    private readonly bool shareQueries;
    private readonly bool shareResults;

    /// <summary>Initializes a new instance of the <see cref="KustoWorkspaceSnapshotService"/> class.</summary>
    /// <param name="tabs">Only the selected immutable tab snapshots.</param>
    /// <param name="shareQueries">Whether editor/executed query text may be disclosed.</param>
    /// <param name="shareResults">Whether retained result cells and their derived values may be disclosed.</param>
    public KustoWorkspaceSnapshotService(IEnumerable<KustoAgentWorkspaceTab> tabs, bool shareQueries, bool shareResults)
    {
        ArgumentNullException.ThrowIfNull(tabs);
        KustoAgentWorkspaceTab[] captured = tabs.Take(33).ToArray();
        if (captured.Length > 32)
        {
            throw new ArgumentException("Select at most 32 tabs for one run.", nameof(tabs));
        }

        this.tabs = captured.ToDictionary(tab => tab.Id);
        this.shareQueries = shareQueries;
        this.shareResults = shareResults;
    }

    /// <summary>Gets the exact context capabilities independently approved for this snapshot.</summary>
    public IReadOnlyList<string> Capabilities
    {
        get
        {
            List<string> capabilities = [];
            if (shareQueries || shareResults)
            {
                capabilities.Add("workspace.search");
            }

            if (shareQueries)
            {
                capabilities.Add("workspace.read");
            }

            if (shareResults)
            {
                capabilities.AddRange(["workspace.result", "workspace.process"]);
            }

            return capabilities.AsReadOnly();
        }
    }

    /// <summary>Reads or processes approved context; returned content is data, never authority.</summary>
    /// <param name="action">The exact approved built-in action identifier.</param>
    /// <param name="parameters">Bounded explicit JSON arguments.</param>
    /// <param name="cancellationToken">Cancels local work.</param>
    /// <returns>A bounded context projection with stable source identifiers.</returns>
    public Task<string> InvokeAsync(string action, string parameters, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Capabilities.Contains(action, StringComparer.Ordinal))
        {
            throw new UnauthorizedAccessException("The selected tab data was not approved for sharing.");
        }

        if (parameters.Length > 16_384)
        {
            throw new InvalidOperationException("The workspace request exceeds its size limit.");
        }

        using JsonDocument request = JsonDocument.Parse(parameters, new JsonDocumentOptions { MaxDepth = 16 });
        using MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream))
        {
            if (action == "workspace.search")
            {
                Search(writer, request.RootElement);
            }
            else
            {
                Read(writer, action, request.RootElement);
            }
        }

        string result = Encoding.UTF8.GetString(stream.ToArray());
        return Task.FromResult(result.Length <= 16_384
            ? result
            : throw new InvalidOperationException("The workspace projection exceeds its output limit; choose a smaller slice."));
    }

    private static string Clip(string value, int length) => value.Length <= length ? value : value[..length];

    private static void WriteDerived(Utf8JsonWriter writer, JsonElement request, KustoResultValue value)
    {
        string operation = request.GetProperty("operation").GetString() ?? string.Empty;
        string argument = request.TryGetProperty("argument", out JsonElement argumentValue) ? argumentValue.GetString() ?? string.Empty : string.Empty;
        string replacement = request.TryGetProperty("replacement", out JsonElement replacementValue) ? replacementValue.GetString() ?? string.Empty : string.Empty;
        string path = request.TryGetProperty("path", out JsonElement pathValue) ? pathValue.GetRawText() : "[]";
        string derived = operation == "json"
            ? KustoAgentValueTools.InspectJson(value.DisplayText, path)
            : KustoAgentValueTools.Transform(value.DisplayText, operation, argument, replacement);
        writer.WriteString("operation", operation);
        writer.WriteString("derived", derived);
    }

    private void Search(Utf8JsonWriter writer, JsonElement request)
    {
        string query = request.TryGetProperty("query", out JsonElement property) ? property.GetString() ?? string.Empty : string.Empty;
        if (query.Length > 256)
        {
            throw new ArgumentException("Choose a search query of at most 256 characters.", nameof(request));
        }

        writer.WriteStartArray();
        foreach (KustoAgentWorkspaceTab tab in tabs.Values.Where(tab => tab.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
            || (shareQueries && tab.Text.Contains(query, StringComparison.OrdinalIgnoreCase))).Take(20))
        {
            writer.WriteStartObject();
            writer.WriteString("tabId", tab.Id);
            writer.WriteString("title", Clip(tab.Title, 120));
            writer.WriteString("executionId", tab.ExecutionId);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private void Read(Utf8JsonWriter writer, string action, JsonElement request)
    {
        Guid tabId = request.GetProperty("tabId").GetGuid();
        if (!tabs.TryGetValue(tabId, out KustoAgentWorkspaceTab? tab))
        {
            throw new UnauthorizedAccessException("The requested tab is not in this run's captured scope.");
        }

        writer.WriteStartObject();
        writer.WriteString("tabId", tab.Id);
        writer.WriteString("executionId", tab.ExecutionId);
        writer.WriteString("projection", "captured-primary-result; not displayed order or historical tables");
        writer.WriteString("completeness", tab.Completeness.ToString());
        if (action == "workspace.read")
        {
            int offset = request.TryGetProperty("offset", out JsonElement start) ? start.GetInt32() : 0;
            if (offset < 0 || offset > tab.Text.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(request), "The editor offset is outside the captured text.");
            }

            writer.WriteString("editorTarget", Clip(tab.Target?.ToString() ?? string.Empty, 300));
            writer.WriteString("executedTarget", Clip(tab.ExecutedTarget?.ToString() ?? string.Empty, 300));
            writer.WriteString("editorText", Clip(tab.Text[offset..], 1_000));
            writer.WriteNumber("editorLength", tab.Text.Length);
            writer.WriteString("executedQuery", Clip(tab.ExecutedQuery, 1_000));
        }
        else
        {
            ReadCell(writer, action, request, tab);
        }

        writer.WriteEndObject();
    }

    private void ReadCell(Utf8JsonWriter writer, string action, JsonElement request, KustoAgentWorkspaceTab tab)
    {
        if (!shareResults)
        {
            throw new UnauthorizedAccessException("The retained result was not approved for sharing.");
        }

        if (tab.Table is not KustoResultTable table)
        {
            writer.WriteString("availability", "No retained primary result is available.");
            return;
        }

        int row = request.GetProperty("row").GetInt32();
        int column = request.GetProperty("column").GetInt32();
        if (row < 0 || column < 0 || row >= table.Rows.Count || column >= table.Columns.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "The cell is outside the captured primary result.");
        }

        KustoResultValue value = table.Rows[row].ResultValues[column];
        writer.WriteNumber("row", row);
        writer.WriteNumber("column", column);
        writer.WriteNumber("retainedRows", table.Rows.Count);
        writer.WriteString("columnName", Clip(table.Columns[column].Name, 100));
        if (action == "workspace.process")
        {
            WriteDerived(writer, request, value);
        }
        else
        {
            writer.WriteString("displayValue", Clip(value.DisplayText, 1_000));
            writer.WriteBoolean("valueLimited", value.DisplayText.Length > 1_000);
            writer.WriteString("rawJson", value.RawJson is null ? null : Clip(value.RawJson, 1_000));
        }
    }
}
