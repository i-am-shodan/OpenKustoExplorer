using System.Text.Json;
using System.Text.Json.Nodes;
using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Application.Local;
using OpenKustoExplorer.Portable.Sessions;

namespace OpenKustoExplorer.Local;

/// <summary>
/// Persists the recorded-investigation metadata document in a reserved Localhost table.
/// </summary>
internal sealed class LocalhostRecordedSessionMetadataPersistence : IKustoRecordedSessionMetadataPersistence
{
    /// <summary>Gets the reserved Localhost database containing recording metadata.</summary>
    internal const string DatabaseName = "__oke_recordings";

    /// <summary>Gets the reserved metadata table name.</summary>
    internal const string TableName = "__oke_recording_metadata";
    private readonly IKustoLocalWorkspaceService workspace;

    /// <summary>
    /// Initializes a new instance of the <see cref="LocalhostRecordedSessionMetadataPersistence"/> class.
    /// </summary>
    /// <param name="workspace">The durable Localhost workspace.</param>
    internal LocalhostRecordedSessionMetadataPersistence(IKustoLocalWorkspaceService workspace)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        this.workspace = workspace;
    }

    /// <inheritdoc />
    public async Task<string?> LoadAsync(CancellationToken cancellationToken = default)
    {
        KustoLocalTable? table = await workspace
            .ReadTableAsync(DatabaseName, TableName, cancellationToken)
            .ConfigureAwait(false);
        string? metadataJson = table is { Columns.Count: 1, RowCount: 1 }
            ? table.Columns[0].Values[0] as string
            : null;
        if (metadataJson is null)
        {
            return null;
        }

        try
        {
            return await HydrateResultRowsAsync(metadataJson, cancellationToken).ConfigureAwait(false);
        }
        catch (RecordedResultHydrationException)
        {
            throw;
        }
        catch (Exception exception) when (exception is JsonException
            or InvalidDataException
            or ArgumentException
            or FormatException
            or OverflowException)
        {
            return metadataJson;
        }
    }

    /// <inheritdoc />
    public async Task SaveAsync(
        string metadataJson,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(metadataJson);
        await workspace.CreateDatabaseAsync(DatabaseName, cancellationToken).ConfigureAwait(false);
        string persistedMetadataJson = RemoveResultRows(metadataJson);
        await workspace.ReplaceTableAsync(
            new KustoLocalTable(
                DatabaseName,
                TableName,
                [new KustoLocalColumn("Json", typeof(string), [persistedMetadataJson])]),
            cancellationToken).ConfigureAwait(false);
    }

    private static JsonArray GetRequiredArray(JsonObject owner, string propertyName)
    {
        return owner[propertyName] as JsonArray
            ?? throw new InvalidDataException($"Recording metadata property '{propertyName}' is missing.");
    }

    private static JsonObject GetRequiredObject(JsonNode? node, string description)
    {
        return node as JsonObject
            ?? throw new InvalidDataException($"The recording metadata contains an invalid {description}.");
    }

    private static JsonObject ParseMetadata(string json)
    {
        return JsonNode.Parse(json) as JsonObject
            ?? throw new InvalidDataException("The recording metadata root is invalid.");
    }

    private static string RemoveResultRows(string json)
    {
        JsonObject root = ParseMetadata(json);
        foreach (JsonNode? sessionNode in GetRequiredArray(root, "sessions"))
        {
            JsonObject session = GetRequiredObject(sessionNode, "session");
            foreach (JsonNode? executionNode in GetRequiredArray(session, "executions"))
            {
                JsonObject execution = GetRequiredObject(executionNode, "execution");
                if (execution["result"] is not JsonObject result)
                {
                    continue;
                }

                foreach (JsonNode? tableNode in GetRequiredArray(result, "tables"))
                {
                    GetRequiredObject(tableNode, "result table")["rows"] = new JsonArray();
                }
            }
        }

        return root.ToJsonString();
    }

    private async Task<string> HydrateResultRowsAsync(
        string metadataJson,
        CancellationToken cancellationToken)
    {
        JsonObject root = ParseMetadata(metadataJson);
        foreach (JsonNode? sessionNode in GetRequiredArray(root, "sessions"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            JsonObject session = GetRequiredObject(sessionNode, "session");
            string databaseName = session["name"]?.GetValue<string>()
                ?? throw new InvalidDataException("The recording metadata session name is missing.");
            foreach (JsonNode? executionNode in GetRequiredArray(session, "executions"))
            {
                JsonObject execution = GetRequiredObject(executionNode, "execution");
                await HydrateExecutionResultAsync(databaseName, execution, cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        return root.ToJsonString();
    }

    private async Task HydrateExecutionResultAsync(
        string databaseName,
        JsonObject execution,
        CancellationToken cancellationToken)
    {
        if (execution["result"] is not JsonObject result)
        {
            return;
        }

        JsonArray resultTables = GetRequiredArray(result, "tables");
        if (resultTables.Count == 0)
        {
            return;
        }

        long sequence = execution["sequence"]?.GetValue<long>()
            ?? throw new InvalidDataException("The recording metadata execution sequence is missing.");
        JsonObject resultTable = GetRequiredObject(resultTables[0], "result table");
        KustoLocalTable? localTable = await workspace.ReadTableAsync(
            databaseName,
            LocalhostKustoRecordedSessionStore.GetResultTableName(sequence),
            cancellationToken).ConfigureAwait(false);
        if (localTable is null)
        {
            throw new RecordedResultHydrationException(
                $"Recorded result table '{databaseName}.Query_{sequence:D6}' is missing.");
        }

        string resultName = resultTable["name"]?.GetValue<string>() ?? "PrimaryResult";
        KustoResultTable hydrated;
        try
        {
            hydrated = KustoResultLocalTableMapper.CreateResult(localTable, resultName);
            hydrated = KustoRecordedResultLimiter.Limit(
                new KustoQueryResult([hydrated], TimeSpan.Zero),
                KustoRecordedSessionMetadataStore.MaximumRecordedRowsPerExecution,
                KustoRecordedSessionMetadataStore.MaximumRecordedResultBytesPerExecution).Tables[0];
        }
        catch (Exception exception) when (exception is InvalidDataException
            or ArgumentException
            or FormatException
            or OverflowException)
        {
            throw new RecordedResultHydrationException(
                $"Recorded result table '{databaseName}.{localTable.Name}' could not be read.",
                exception);
        }

        resultTable["columns"] = new JsonArray(hydrated.Columns.Select(column => (JsonNode)new JsonObject
        {
            ["name"] = column.Name,
            ["typeName"] = column.TypeName,
        }).ToArray());
        resultTable["rows"] = new JsonArray(hydrated.Rows.Select(row => (JsonNode)new JsonObject
        {
            ["values"] = new JsonArray(row.ResultValues.Select(value => (JsonNode)new JsonObject
            {
                ["displayText"] = value.DisplayText,
                ["isNull"] = value.IsNull,
                ["rawJson"] = value.RawJson,
            }).ToArray()),
        }).ToArray());
    }

    private sealed class RecordedResultHydrationException : IOException
    {
        internal RecordedResultHydrationException(string message)
            : base(message)
        {
        }

        internal RecordedResultHydrationException(string message, Exception innerException)
            : base(message, innerException)
        {
        }
    }
}
