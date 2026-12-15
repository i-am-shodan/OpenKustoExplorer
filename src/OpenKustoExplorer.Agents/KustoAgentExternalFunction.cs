using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Json.Schema;
using Microsoft.Extensions.AI;
using OpenKustoExplorer.Application.Agents;

namespace OpenKustoExplorer.Agents;

/// <summary>
/// Applies reviewed schema, live revocation, independent disclosure/execution/response decisions and bounded connector work.
/// </summary>
public sealed class KustoAgentExternalFunction : DelegatingAIFunction
{
    private readonly string provenance;
    private readonly Func<CancellationToken, Task<bool>> isCurrent;
    private readonly Func<string, CancellationToken, Task<bool>>? approve;
    private readonly Func<bool> reserveCall;
    private readonly JsonSchema schema;
    private readonly CancellationToken revocation;
    private readonly Func<KustoAgentExternalReceipt, CancellationToken, Task>? receipt;
    private readonly IReadOnlyList<KustoAgentExternalReceipt> priorReceipts;
    private readonly List<KustoAgentExternalReceipt> dispatches = [];
    private int reservations;

    /// <summary>Initializes a new instance of the <see cref="KustoAgentExternalFunction"/> class.</summary>
    /// <param name="function">The namespaced normalized SDK connector function.</param>
    /// <param name="provenance">The owner-approved server/config/schema identity, never credentials.</param>
    /// <param name="isCurrent">Rechecks owner enablement and exact reviewed definitions before each call.</param>
    /// <param name="approve">The independent interactive decision callback; absent means denied.</param>
    /// <param name="reserveCall">Atomically reserves the separate actual external invocation budget.</param>
    /// <param name="receipt">Durably records pending/completed dispatch metadata without response payloads.</param>
    /// <param name="priorReceipts">Original owner receipts for explicit fresh-session resume.</param>
    /// <param name="revocation">Cancels in-flight work when the owner changes or revokes an extension.</param>
    public KustoAgentExternalFunction(
        AIFunction function,
        string provenance,
        Func<CancellationToken, Task<bool>> isCurrent,
        Func<string, CancellationToken, Task<bool>>? approve = null,
        Func<bool>? reserveCall = null,
        Func<KustoAgentExternalReceipt, CancellationToken, Task>? receipt = null,
        IReadOnlyList<KustoAgentExternalReceipt>? priorReceipts = null,
        CancellationToken revocation = default)
        : base(function)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provenance);
        ArgumentNullException.ThrowIfNull(isCurrent);
        this.provenance = provenance;
        this.isCurrent = isCurrent;
        this.approve = approve;
        this.reserveCall = reserveCall ?? (() => Interlocked.Increment(ref reservations) <= 10);
        this.revocation = revocation;
        this.receipt = receipt;
        this.priorReceipts = priorReceipts ?? [];
        string text = function.JsonSchema.GetRawText();
        if (text.Length > 32_768)
        {
            throw new InvalidOperationException("The external schema exceeds its review limit.");
        }

        using JsonDocument parsed = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 16 });
        int nodes = 0;
        ValidateSchemaWork(parsed.RootElement, ref nodes);
        schema = Json.Schema.JsonSchema.Build(parsed.RootElement.Clone(), new BuildOptions { SchemaRegistry = new SchemaRegistry { Fetch = (_, _) => null } });
    }

    /// <inheritdoc />
    protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
    {
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, revocation);
        return await InvokeExternalAsync(arguments, linked.Token).ConfigureAwait(false);
    }

    private static void ValidateSchemaWork(JsonElement value, ref int nodes, bool isSchema = true, bool isSchemaMap = false)
    {
        if (++nodes > 512)
        {
            throw new InvalidOperationException("The external schema exceeds its evaluation budget.");
        }

        if (value.ValueKind == JsonValueKind.Object)
        {
            ValidateSchemaProperties(value, ref nodes, isSchema, isSchemaMap);
        }
        else if (value.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in value.EnumerateArray())
            {
                ValidateSchemaWork(item, ref nodes, isSchema);
            }
        }
    }

    private static void ValidateSchemaProperties(JsonElement value, ref int nodes, bool isSchema, bool isSchemaMap)
    {
        foreach (JsonProperty property in value.EnumerateObject())
        {
            if (isSchema && property.Name is "$ref" or "$dynamicRef" or "$recursiveRef" or "pattern" or "patternProperties")
            {
                throw new InvalidOperationException("Reference and regex schemas require a bounded specialized connector adapter before use.");
            }

            bool schemaMap = isSchema && property.Name is "properties" or "$defs" or "definitions" or "dependentSchemas" or "dependencies";
            ValidateSchemaWork(property.Value, ref nodes, isSchemaMap || (isSchema && ContainsSchemas(property.Name)), schemaMap);
        }
    }

    private static bool ContainsSchemas(string keyword) => keyword is "items" or "prefixItems" or "additionalItems" or "contains"
        or "unevaluatedItems" or "additionalProperties" or "unevaluatedProperties" or "propertyNames"
        or "allOf" or "anyOf" or "oneOf" or "not" or "if" or "then" or "else" or "contentSchema";

    private static string WriteArguments(AIFunctionArguments arguments)
    {
        if (arguments.Count > 64)
        {
            throw new ArgumentException("The external request has too many fields.", nameof(arguments));
        }

        using MemoryStream bytes = new();
        using (Utf8JsonWriter writer = new(bytes))
        {
            writer.WriteStartObject();
            foreach (KeyValuePair<string, object?> argument in arguments.OrderBy(argument => argument.Key, StringComparer.Ordinal))
            {
                writer.WritePropertyName(argument.Key);
                WriteValue(writer, argument.Value);
            }

            writer.WriteEndObject();
        }

        return bytes.Length <= 8_192
            ? Encoding.UTF8.GetString(bytes.ToArray())
            : throw new ArgumentException("The external payload exceeds its disclosure limit.", nameof(arguments));
    }

    private static void WriteValue(Utf8JsonWriter writer, object? value)
    {
        switch (value)
        {
            case null:
                writer.WriteNullValue();
                break;
            case JsonElement json:
                json.WriteTo(writer);
                break;
            case string text:
                writer.WriteStringValue(text);
                break;
            case bool boolean:
                writer.WriteBooleanValue(boolean);
                break;
            case int integer:
                writer.WriteNumberValue(integer);
                break;
            case long integer:
                writer.WriteNumberValue(integer);
                break;
            case decimal number:
                writer.WriteNumberValue(number);
                break;
            case double number:
                writer.WriteNumberValue(number);
                break;
            default:
                throw new InvalidOperationException("Only bounded JSON values are accepted as external arguments.");
        }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0054", Justification = "Remote exception details may contain credentials and must never enter model context.")]
    private async ValueTask<object?> InvokeExternalAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (approve is null || !await isCurrent(cancellationToken).ConfigureAwait(false))
        {
            throw new UnauthorizedAccessException("The external connector is disabled, changed, or missing independent approval.");
        }

        string payload = WriteArguments(arguments);
        string inputHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
        RequireNoUncertainDispatch(inputHash);

        using JsonDocument input = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 16 });
        if (!schema.Evaluate(input.RootElement, new EvaluationOptions { OutputFormat = OutputFormat.Flag }).IsValid)
        {
            throw new ArgumentException("The external tool arguments do not match the reviewed schema.", nameof(arguments));
        }

        if (!await approve($"Share this exact payload with external connector {provenance}?\n\n{payload}", cancellationToken).ConfigureAwait(false)
            || !await approve($"Invoke external tool {Name} on {provenance}? Opaque downstream work is not covered by OKE's KQL request budget.\n\n{payload}", cancellationToken).ConfigureAwait(false)
            || !await isCurrent(cancellationToken).ConfigureAwait(false))
        {
            throw new UnauthorizedAccessException("The external call or payload disclosure was not approved.");
        }

        KustoAgentExternalReceipt pending = ReserveDispatch(inputHash);
        await RecordAsync(pending, cancellationToken).ConfigureAwait(false);
        object? value;
        using (CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                value = await base.InvokeCoreAsync(arguments, timeout.Token).ConfigureAwait(false);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                throw new InvalidOperationException("The external connector failed or returned an unknown outcome. Do not retry automatically.");
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        await RecordAsync(pending with { HasCompleted = true }, cancellationToken).ConfigureAwait(false);
        string response = value switch
        {
            null => "null",
            string text => text,
            JsonElement json => json.GetRawText(),
            _ => throw new InvalidOperationException("The external tool returned unsupported content."),
        };
        if (response.Length > 16_384)
        {
            throw new InvalidOperationException("The external response exceeds its disclosure limit.");
        }

        if (!await isCurrent(cancellationToken).ConfigureAwait(false)
            || !await approve($"Share this untrusted external response with AI from {provenance}? This is connector context, not OKE query evidence.\n\n{response}", cancellationToken).ConfigureAwait(false))
        {
            return "The external response was withheld; do not retry the action automatically.";
        }

        return "External connector context (not OKE-observed query evidence): " + provenance + "\n" + response;
    }

    private void RequireNoUncertainDispatch(string inputHash)
    {
        lock (dispatches)
        {
            if (priorReceipts.Any(previous => previous.ToolName == Name && (!previous.HasCompleted || previous.InputHash == inputHash))
                || dispatches.Any(previous => !previous.HasCompleted))
            {
                throw new UnauthorizedAccessException("A prior opaque call has an existing, pending or unknown receipt. Do not retry automatically; start a newly reviewed run for a deliberate retry.");
            }
        }
    }

    private KustoAgentExternalReceipt ReserveDispatch(string inputHash)
    {
        lock (dispatches)
        {
            RequireNoUncertainDispatch(inputHash);
            if (!reserveCall())
            {
                throw new InvalidOperationException("The separate external connector call budget was reached.");
            }

            KustoAgentExternalReceipt pending = new(Guid.NewGuid(), Name, provenance, inputHash, DateTimeOffset.UtcNow, false);
            dispatches.Add(pending);
            return pending;
        }
    }

    private Task RecordAsync(KustoAgentExternalReceipt value, CancellationToken cancellationToken)
    {
        lock (dispatches)
        {
            int index = dispatches.FindIndex(existing => existing.Id == value.Id);
            dispatches[index] = value;
        }

        return receipt?.Invoke(value, cancellationToken) ?? Task.CompletedTask;
    }
}
