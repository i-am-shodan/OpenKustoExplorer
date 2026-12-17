using System.Text.Json;
using Microsoft.Extensions.AI;
using OpenKustoExplorer.Agents;

namespace OpenKustoExplorer.Infrastructure.Tests.Agents;

/// <summary>
/// Verifies host approval and bounds are enforced before an SDK function can access data.
/// </summary>
public sealed class KustoAgentToolGuardTests
{
    /// <summary>
    /// Verifies guarded functions preserve SDK metadata without exposing an unguarded service.
    /// </summary>
    /// <returns>A task that completes after the approved function executes.</returns>
    [Fact]
    public async Task ApprovedFunctionPreservesMetadataAndReturnsBoundedResult()
    {
        AIFunction inner = AIFunctionFactory.Create(() => "synthetic evidence", name: "read_evidence");
        using KustoAgentToolScope scope = new([inner.Name]);
        KustoAgentToolGuard guarded = new(inner, scope);

        object? result = await guarded.InvokeAsync(new AIFunctionArguments());

        Assert.Equal("synthetic evidence", Assert.IsType<JsonElement>(result).GetString());
        Assert.Equal(inner.Name, guarded.Name);
        Assert.Equal(inner.JsonSchema.GetRawText(), guarded.JsonSchema.GetRawText());
        Assert.Same(guarded, guarded.GetService(typeof(AIFunction)));
        Assert.Equal(1, scope.ToolCallCount);
    }

    /// <summary>
    /// Verifies the policy wrapper does not hide an SDK requirement for explicit tool approval.
    /// </summary>
    [Fact]
    public void RequiredSdkApprovalRemainsDiscoverable()
    {
        AIFunction inner = AIFunctionFactory.Create(() => "data", name: "read_evidence");
        ApprovalRequiredAIFunction approvalRequired = new(inner);
        using KustoAgentToolScope scope = new([inner.Name]);
        KustoAgentToolGuard guarded = new(approvalRequired, scope);

        Assert.Same(approvalRequired, guarded.GetService(typeof(ApprovalRequiredAIFunction)));
        Assert.Same(guarded, guarded.GetService(typeof(AIFunction)));
        Assert.Null(guarded.GetService(typeof(AIFunction), "unrelated-service"));
    }

    /// <summary>
    /// Verifies an unapproved function never executes or consumes the execution budget.
    /// </summary>
    /// <returns>A task that completes after the denial is verified.</returns>
    [Fact]
    public async Task UnapprovedFunctionCannotExecute()
    {
        bool invoked = false;
        AIFunction inner = AIFunctionFactory.Create(
            () =>
            {
                invoked = true;
                return "private data";
            },
            name: "read_evidence");
        using KustoAgentToolScope scope = new([]);
        KustoAgentToolGuard guarded = new(inner, scope);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => guarded.InvokeAsync(new AIFunctionArguments()).AsTask());

        Assert.False(invoked);
        Assert.Equal(0, scope.ToolCallCount);
    }

    /// <summary>
    /// Verifies mutating the original tool list cannot expand a running grant.
    /// </summary>
    /// <returns>A task that completes after the frozen allowlist is checked.</returns>
    [Fact]
    public async Task ApprovedNamesAreCapturedRatherThanBorrowed()
    {
        List<string> names = [];
        using KustoAgentToolScope scope = new(names);
        AIFunction inner = AIFunctionFactory.Create(() => "data", name: "read_evidence");
        names.Add(inner.Name);
        KustoAgentToolGuard guarded = new(inner, scope);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => guarded.InvokeAsync(new AIFunctionArguments()).AsTask());
    }

    /// <summary>
    /// Verifies all specialists share the same atomically enforced invocation budget.
    /// </summary>
    /// <returns>A task that completes after concurrent calls finish.</returns>
    [Fact]
    public async Task ConcurrentCallsCannotExceedSharedBudget()
    {
        int executions = 0;
        AIFunction inner = AIFunctionFactory.Create(
            () =>
            {
                Interlocked.Increment(ref executions);
                return "data";
            },
            name: "read_evidence");
        using KustoAgentToolScope scope = new([inner.Name], maximumToolCalls: 3);
        KustoAgentToolGuard guarded = new(inner, scope);

        bool[] outcomes = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(async () =>
        {
            try
            {
                await guarded.InvokeAsync(new AIFunctionArguments());
                return true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        })));

        Assert.Equal(3, outcomes.Count(succeeded => succeeded));
        Assert.Equal(3, executions);
        Assert.Equal(3, scope.ToolCallCount);
    }

    /// <summary>
    /// Verifies host revocation prevents subsequent use of a previously approved tool.
    /// </summary>
    /// <returns>A task that completes after revocation is enforced.</returns>
    [Fact]
    public async Task RevokedScopeCannotExecuteAgain()
    {
        AIFunction inner = AIFunctionFactory.Create(() => "data", name: "read_evidence");
        using KustoAgentToolScope scope = new([inner.Name]);
        KustoAgentToolGuard guarded = new(inner, scope);
        await scope.RevokeAsync();

        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => guarded.InvokeAsync(new AIFunctionArguments()).AsTask());

        Assert.Equal(0, scope.ToolCallCount);
    }

    /// <summary>
    /// Verifies revocation cancels an active function rather than only blocking the next call.
    /// </summary>
    /// <returns>A task that completes after the in-flight function observes cancellation.</returns>
    [Fact]
    public async Task RevocationCancelsAnActiveInvocation()
    {
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        AIFunction inner = AIFunctionFactory.Create(
            async (CancellationToken cancellationToken) =>
            {
                started.SetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return "unreachable";
            },
            name: "read_evidence");
        using KustoAgentToolScope scope = new([inner.Name]);
        KustoAgentToolGuard guarded = new(inner, scope);
        Task<object?> invocation = guarded.InvokeAsync(new AIFunctionArguments()).AsTask();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(60));

        await scope.RevokeAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => invocation);
    }

    /// <summary>
    /// Verifies a large tool response is withheld instead of entering model context.
    /// </summary>
    /// <returns>A task that completes after the oversized output is rejected.</returns>
    [Fact]
    public async Task OversizedResultIsNotReturned()
    {
        AIFunction inner = AIFunctionFactory.Create(() => "too much data", name: "read_evidence");
        using KustoAgentToolScope scope = new([inner.Name], maximumOutputCharacters: 4);
        KustoAgentToolGuard guarded = new(inner, scope);

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => guarded.InvokeAsync(new AIFunctionArguments()).AsTask());

        Assert.Contains("output limit", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("too much data", error.Message, StringComparison.Ordinal);
    }
}
