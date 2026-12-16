namespace OpenKustoExplorer.Application.Execution;

/// <summary>
/// Binds a generated membership marker to a remote result or a Localhost expression supplying scalar values.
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

    /// <summary>Initializes a new instance of the <see cref="KustoFederatedMembershipBinding"/> class for a Localhost source.</summary>
    /// <param name="placeholder">The generated membership marker.</param>
    /// <param name="localQueryText">The local-only query whose first column supplies membership values.</param>
    /// <param name="leftExpression">The scalar expression tested for membership.</param>
    public KustoFederatedMembershipBinding(string placeholder, string localQueryText, string leftExpression)
        : this(placeholder, 0, leftExpression)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(localQueryText);
        LocalQueryText = localQueryText;
    }

    /// <summary>Gets the local scalar expression tested for membership.</summary>
    public string LeftExpression { get; }

    /// <summary>Gets the marker in rewritten local KQL.</summary>
    public string Placeholder { get; }

    /// <summary>Gets the local membership source query, or <see langword="null"/> for a remote result.</summary>
    public string? LocalQueryText { get; }

    /// <summary>Gets the zero-based source remote leg when <see cref="LocalQueryText"/> is null.</summary>
    public int RemoteLegIndex { get; }
}
