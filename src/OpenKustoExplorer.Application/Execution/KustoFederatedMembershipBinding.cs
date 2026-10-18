namespace OpenKustoExplorer.Application.Execution;

/// <summary>
/// Binds one generated tabular membership marker to the remote leg that supplies its scalar values.
/// </summary>
public sealed class KustoFederatedMembershipBinding
{
    /// <summary>
    /// Initializes a new instance of the <see cref="KustoFederatedMembershipBinding"/> class.
    /// </summary>
    /// <param name="placeholder">The collision-resistant marker in rewritten local KQL.</param>
    /// <param name="remoteLegIndex">The zero-based remote leg whose first column supplies membership values.</param>
    /// <param name="leftExpression">The local scalar expression tested for membership.</param>
    public KustoFederatedMembershipBinding(
        string placeholder,
        int remoteLegIndex,
        string leftExpression)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(placeholder);
        ArgumentOutOfRangeException.ThrowIfNegative(remoteLegIndex);
        ArgumentException.ThrowIfNullOrWhiteSpace(leftExpression);
        Placeholder = placeholder;
        RemoteLegIndex = remoteLegIndex;
        LeftExpression = leftExpression;
    }

    /// <summary>Gets the local scalar expression tested for membership.</summary>
    public string LeftExpression { get; }

    /// <summary>Gets the marker in rewritten local KQL.</summary>
    public string Placeholder { get; }

    /// <summary>Gets the zero-based source remote leg.</summary>
    public int RemoteLegIndex { get; }
}
