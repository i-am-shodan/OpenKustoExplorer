using System.Text.Json;
using Microsoft.Extensions.AI;

namespace OpenKustoExplorer.Agents;

/// <summary>
/// Applies current host approval, a shared budget, cancellation, and output limits to an SDK function.
/// </summary>
public sealed class KustoAgentToolGuard : DelegatingAIFunction
{
    private readonly KustoAgentToolScope scope;

    /// <summary>
    /// Initializes a new instance of the <see cref="KustoAgentToolGuard"/> class.
    /// </summary>
    /// <param name="innerFunction">The host-provided function to guard.</param>
    /// <param name="scope">The independently approved scope shared by this run's agents.</param>
    public KustoAgentToolGuard(AIFunction innerFunction, KustoAgentToolScope scope)
        : base(innerFunction)
    {
        ArgumentNullException.ThrowIfNull(scope);
        this.scope = scope;
    }

    /// <inheritdoc />
    public override object? GetService(Type serviceType, object? serviceKey = null)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        if (serviceKey is null && serviceType == typeof(ApprovalRequiredAIFunction))
        {
            return base.GetService(serviceType, serviceKey);
        }

        return serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;
    }

    /// <summary>Checks whether registration already guards this exact immutable run scope.</summary>
    /// <param name="candidate">The candidate shared run scope.</param>
    /// <returns>Whether this function already uses the same policy and budget.</returns>
    internal bool UsesScope(KustoAgentToolScope candidate) => ReferenceEquals(scope, candidate);

    /// <inheritdoc />
    protected override async ValueTask<object?> InvokeCoreAsync(
        AIFunctionArguments arguments,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        scope.Admit(Name);
        using IDisposable? work = scope.BeginWork?.Invoke(Name);
        using CancellationTokenSource linkedSource = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            scope.RevocationToken);
        linkedSource.Token.ThrowIfCancellationRequested();
        object? result = await InvokeWithSteeringAsync(arguments, linkedSource.Token).ConfigureAwait(false);
        linkedSource.Token.ThrowIfCancellationRequested();
        int outputLength = result switch
        {
            null => 0,
            string text => text.Length,
            JsonElement json => json.GetRawText().Length,
            _ => throw new InvalidOperationException("Agent tools must return bounded text or JSON."),
        };
        if (outputLength > scope.MaximumOutputCharacters)
        {
            throw new InvalidOperationException("The agent tool result exceeds the approved output limit.");
        }

        return result;
    }

    private async ValueTask<object?> InvokeWithSteeringAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
    {
        if (Name == "investigate" || scope.ReadSteering is null)
        {
            scope.ToolStarted?.Invoke(Name, arguments);
            return await base.InvokeCoreAsync(arguments, cancellationToken).ConfigureAwait(false);
        }

        string steering = await scope.ReadSteering(cancellationToken).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(steering))
        {
            return "This proposed action was not performed. The user sent new instructions; revise the next action.\nUser message:\n" + steering;
        }

        scope.ToolStarted?.Invoke(Name, arguments);
        object? result = await base.InvokeCoreAsync(arguments, cancellationToken).ConfigureAwait(false);
        steering = await scope.ReadSteering(cancellationToken).ConfigureAwait(false);
        return string.IsNullOrEmpty(steering)
            ? result
            : $"Tool result:\n{result}\n\nThe user sent new instructions after this action completed. Do not replay it.\nUser message:\n{steering}";
    }
}
