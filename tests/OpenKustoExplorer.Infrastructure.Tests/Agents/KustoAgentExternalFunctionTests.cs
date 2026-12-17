using System.Text.Json;
using Microsoft.Extensions.AI;
using OpenKustoExplorer.Agents;
using OpenKustoExplorer.Application.Agents;

namespace OpenKustoExplorer.Infrastructure.Tests.Agents;

/// <summary>Verifies external schema, revocation and three independent disclosure/execution gates.</summary>
public sealed class KustoAgentExternalFunctionTests
{
    /// <summary>Verifies each disclosure/execution decision is required and only an actual admitted call is counted.</summary>
    /// <returns>A task that completes after the separately reviewed response is returned.</returns>
    [Fact]
    public async Task ExternalCallRequiresPayloadExecutionAndResponseApproval()
    {
        List<string> approvals = [];
        int calls = 0;
        AIFunction inner = AIFunctionFactory.Create(
            (string indicator) =>
            {
                calls++;
                return "External claim about " + indicator;
            },
            name: "external_lookup");
        KustoAgentExternalFunction function = new(
            inner,
            "reviewed-server/config/schema",
            _ => Task.FromResult(true),
            (details, _) =>
            {
                approvals.Add(details);
                return Task.FromResult(true);
            });

        object? result = await function.InvokeAsync(new AIFunctionArguments { ["indicator"] = "synthetic" });

        Assert.Equal(1, calls);
        Assert.Equal(3, approvals.Count);
        Assert.Contains("Share this exact payload", approvals[0], StringComparison.Ordinal);
        Assert.Contains("Invoke external tool", approvals[1], StringComparison.Ordinal);
        Assert.Contains("Share this untrusted external response", approvals[2], StringComparison.Ordinal);
        Assert.Contains("not OKE-observed", result?.ToString(), StringComparison.Ordinal);
    }

    /// <summary>Verifies denied/stale grants and invalid input never invoke the underlying connector.</summary>
    /// <returns>A task that completes after all nonadmitted calls are checked.</returns>
    [Fact]
    public async Task RevocationAndSchemaMismatchStopBeforeConnectorAccess()
    {
        int calls = 0;
        AIFunction inner = AIFunctionFactory.Create(
            (string indicator) =>
            {
                calls++;
                return indicator;
            },
            name: "external_lookup");
        KustoAgentExternalFunction stale = new(inner, "server", _ => Task.FromResult(false), (_, _) => Task.FromResult(true));
        KustoAgentExternalFunction denied = new(inner, "server", _ => Task.FromResult(true), (_, _) => Task.FromResult(false));
        KustoAgentExternalFunction invalid = new(inner, "server", _ => Task.FromResult(true), (_, _) => Task.FromResult(true));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => stale.InvokeAsync(new AIFunctionArguments { ["indicator"] = "synthetic" }).AsTask());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => denied.InvokeAsync(new AIFunctionArguments { ["indicator"] = "synthetic" }).AsTask());
        await Assert.ThrowsAsync<ArgumentException>(() => invalid.InvokeAsync(new AIFunctionArguments { ["indicator"] = 42 }).AsTask());
        Assert.Equal(0, calls);
    }

    /// <summary>Verifies field names and example values cannot be mistaken for schema evaluation keywords.</summary>
    /// <param name="field">An ordinary JSON field name that is also a schema keyword.</param>
    /// <returns>A task that completes after standard schema validation and actual invocation.</returns>
    [Theory]
    [InlineData("pattern")]
    [InlineData("patternProperties")]
    [InlineData("$ref")]
    public async Task SchemaKeywordFieldNamesAreOrdinaryPayloadData(string field)
    {
        using JsonDocument document = JsonDocument.Parse($$$"""{"type":"object","properties":{"{{{field}}}":{"type":"string"}},"required":["{{{field}}}"],"examples":[{"pattern":"ordinary text","$ref":"ordinary value"}]}""");
        AIFunction inner = new SchemaFunction(AIFunctionFactory.Create(() => "Synthetic reference.", name: "lookup"), document.RootElement.Clone());
        KustoAgentExternalFunction function = new(inner, "reviewed-schema", _ => Task.FromResult(true), (_, _) => Task.FromResult(true));

        object? result = await function.InvokeAsync(new AIFunctionArguments { [field] = "synthetic" });

        Assert.Contains("Synthetic reference", result?.ToString(), StringComparison.Ordinal);
        await Assert.ThrowsAsync<ArgumentException>(() => function.InvokeAsync(new AIFunctionArguments { [field] = 12 }).AsTask());
    }

    /// <summary>Verifies actual nested schema references and regex evaluation remain fail-closed.</summary>
    /// <param name="schema">The unbounded schema construct.</param>
    [Theory]
    [InlineData("""{"type":"object","properties":{"value":{"pattern":".*"}}}""")]
    [InlineData("""{"type":"object","properties":{"value":{"$ref":"https://private.example/schema"}}}""")]
    [InlineData("""{"anyOf":[{"$dynamicRef":"#remote"}]}""")]
    [InlineData("""{"$defs":{"pattern":{"patternProperties":{".*":{}}}}}""")]
    public void ActualReferenceAndRegexSchemasAreRejected(string schema)
    {
        using JsonDocument document = JsonDocument.Parse(schema);
        AIFunction inner = new SchemaFunction(AIFunctionFactory.Create(() => "unused", name: "lookup"), document.RootElement.Clone());

        Assert.Throws<InvalidOperationException>(() => new KustoAgentExternalFunction(inner, "schema", _ => Task.FromResult(true)));
    }

    /// <summary>Verifies opaque dispatch is recorded before invocation and cannot be automatically repeated after restore.</summary>
    /// <returns>A task that completes after receipt ordering and replay denial.</returns>
    [Fact]
    public async Task OpaqueDispatchRequiresAReceiptAndResumeCannotReplayIt()
    {
        List<KustoAgentExternalReceipt> receipts = [];
        int calls = 0;
        AIFunction inner = AIFunctionFactory.Create(
            (string indicator) =>
            {
                Assert.False(Assert.Single(receipts).HasCompleted);
                calls++;
                return indicator;
            },
            name: "external_lookup");
        KustoAgentExternalFunction function = new(
            inner,
            "server/config/schema",
            _ => Task.FromResult(true),
            (_, _) => Task.FromResult(true),
            receipt: (receipt, _) =>
            {
                receipts.Clear();
                receipts.Add(receipt);
                return Task.CompletedTask;
            });
        await function.InvokeAsync(new AIFunctionArguments { ["indicator"] = "synthetic" });
        KustoAgentExternalReceipt completed = Assert.Single(receipts);
        Assert.True(completed.HasCompleted);
        KustoAgentExternalFunction resumed = new(inner, "server/config/schema", _ => Task.FromResult(true), (_, _) => Task.FromResult(true), priorReceipts: [completed with { HasCompleted = false }]);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => resumed.InvokeAsync(new AIFunctionArguments { ["indicator"] = "changed-input" }).AsTask());

        Assert.Equal(1, calls);
        Assert.Equal(64, completed.InputHash.Length);
    }

    /// <summary>Verifies an opaque transport failure cannot be retried with changed arguments during the same run.</summary>
    /// <returns>A task that completes after sanitized failure and pre-dispatch retry denial.</returns>
    [Fact]
    public async Task UnknownCurrentRunOutcomeBlocksFurtherDispatch()
    {
        int calls = 0;
        AIFunction inner = AIFunctionFactory.Create(
            (string indicator) =>
            {
                calls++;
                throw new IOException("Synthetic remote credential must not enter context: " + indicator);
            },
            name: "lookup");
        List<KustoAgentExternalReceipt> receipts = [];
        KustoAgentExternalFunction function = new(
            inner,
            "server/config/schema",
            _ => Task.FromResult(true),
            (_, _) => Task.FromResult(true),
            receipt: (value, _) =>
            {
                receipts.Add(value);
                return Task.CompletedTask;
            });

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => InvokeAsync(function, "first"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => InvokeAsync(function, "changed"));

        Assert.Equal(1, calls);
        Assert.Null(error.InnerException);
        Assert.DoesNotContain("credential", error.Message, StringComparison.Ordinal);
        Assert.False(Assert.Single(receipts).HasCompleted);
    }

    /// <summary>Verifies concurrent requests cannot bypass a pending opaque dispatch.</summary>
    /// <returns>A task that completes after the admitted invocation and the rejected concurrent attempt.</returns>
    [Fact]
    public async Task ConcurrentCallCannotPassPendingDispatch()
    {
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource finish = new(TaskCreationOptions.RunContinuationsAsynchronously);
        AIFunction inner = AIFunctionFactory.Create(
            async (string indicator, CancellationToken cancellationToken) =>
            {
                started.TrySetResult();
                await finish.Task.WaitAsync(cancellationToken);
                return indicator;
            },
            name: "lookup");
        KustoAgentExternalFunction function = new(inner, "server", _ => Task.FromResult(true), (_, _) => Task.FromResult(true));
        Task<object?> first = InvokeAsync(function, "first");
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(60));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => InvokeAsync(function, "second"));
        }
        finally
        {
            finish.TrySetResult();
            await first;
        }
    }

    /// <summary>Verifies denying each independent decision stops at the correct boundary.</summary>
    /// <param name="deniedDecision">The one-based payload, execution or response decision to deny.</param>
    /// <returns>A task that completes after the expected dispatch and disclosure boundary.</returns>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task EachDisclosureDecisionIsIndependent(int deniedDecision)
    {
        int decisions = 0;
        int calls = 0;
        AIFunction inner = AIFunctionFactory.Create(
            () =>
            {
                calls++;
                return "Sensitive synthetic external response.";
            },
            name: "lookup");
        KustoAgentExternalFunction function = new(inner, "server", _ => Task.FromResult(true), (_, _) => Task.FromResult(++decisions != deniedDecision));

        if (deniedDecision < 3)
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => function.InvokeAsync(new AIFunctionArguments()).AsTask());
            Assert.Equal(0, calls);
        }
        else
        {
            string result = Assert.IsType<string>(await function.InvokeAsync(new AIFunctionArguments()));
            Assert.Contains("withheld", result, StringComparison.Ordinal);
            Assert.DoesNotContain("Sensitive", result, StringComparison.Ordinal);
            Assert.Equal(1, calls);
        }

        Assert.Equal(deniedDecision, decisions);
    }

    private static async Task<object?> InvokeAsync(AIFunction function, string indicator)
        => await function.InvokeAsync(new AIFunctionArguments { ["indicator"] = indicator });

    private sealed class SchemaFunction(AIFunction function, JsonElement definition) : DelegatingAIFunction(function)
    {
        public override JsonElement JsonSchema => definition;
    }
}
