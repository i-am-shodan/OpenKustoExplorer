namespace OpenKustoExplorer.Kusto.Gateway.V1;

/// <summary>
/// Defines the version-one same-origin Kusto gateway surface.
/// </summary>
public static class KustoGatewayRoutes
{
    /// <summary>
    /// Gets the request header carrying the antiforgery token.
    /// </summary>
    public const string AntiforgeryHeaderName = "X-CSRF-TOKEN";

    /// <summary>
    /// Gets the form field carrying the antiforgery token.
    /// </summary>
    public const string AntiforgeryFormFieldName = "__RequestVerificationToken";

    /// <summary>
    /// Gets the largest accepted gateway request body in bytes.
    /// </summary>
    public const int MaximumRequestByteCount = 1_048_576;

    /// <summary>
    /// Gets the largest accepted gateway response body in bytes.
    /// </summary>
    public const int MaximumResponseByteCount = 67_108_864;

    /// <summary>
    /// Gets the largest accepted Localhost import body in bytes.
    /// </summary>
    public const int MaximumLocalImportByteCount = 67_108_864;

    /// <summary>
    /// Gets the largest accepted recorded-investigation operation in bytes.
    /// </summary>
    public const int MaximumRecordingRequestByteCount = 67_108_864;

    /// <summary>
    /// Gets the maximum number of prior Copilot turns accepted from browser-local history.
    /// </summary>
    public const int MaximumCopilotHistoryTurnCount = 10;

    /// <summary>
    /// Gets the maximum character count accepted for one Copilot context field.
    /// </summary>
    public const int MaximumCopilotContextCharacterCount = 262_144;

    /// <summary>
    /// Gets the maximum character count accepted for explicitly shared local data.
    /// </summary>
    public const int MaximumCopilotSharedDataCharacterCount = 65_536;

    /// <summary>
    /// Gets the Copilot completion endpoint.
    /// </summary>
    public const string Copilot = "api/v1/copilot";

    /// <summary>
    /// Gets the configured Copilot model endpoint.
    /// </summary>
    public const string CopilotModels = "api/v1/copilot/models";

    /// <summary>
    /// Gets the database catalog endpoint.
    /// </summary>
    public const string Databases = "api/v1/kusto/databases";

    /// <summary>
    /// Gets the streaming graph export endpoint.
    /// </summary>
    public const string Graph = "api/v1/kusto/graph";

    /// <summary>
    /// Gets the owner-scoped Localhost/ADX federation endpoint.
    /// </summary>
    public const string FederatedQuery = "api/v1/kusto/federated-query";

    /// <summary>
    /// Gets the authenticated user's Localhost database catalog endpoint.
    /// </summary>
    public const string LocalCatalog = "api/v1/localhost/catalog";

    /// <summary>
    /// Gets the Localhost database creation endpoint.
    /// </summary>
    public const string LocalDatabase = "api/v1/localhost/database";

    /// <summary>
    /// Gets the direct Localhost stream import endpoint.
    /// </summary>
    public const string LocalImport = "api/v1/localhost/import";

    /// <summary>
    /// Gets the Localhost KQL query endpoint.
    /// </summary>
    public const string LocalQuery = "api/v1/localhost/query";

    /// <summary>
    /// Gets the owner-scoped recorded-investigation catalog endpoint.
    /// </summary>
    public const string RecordingCatalog = "api/v1/localhost/recordings/catalog";

    /// <summary>
    /// Gets the owner-scoped recorded-investigation interests endpoint.
    /// </summary>
    public const string RecordingInterests = "api/v1/localhost/recordings/interests";

    /// <summary>
    /// Gets the owner-scoped recorded-investigation mutation endpoint.
    /// </summary>
    public const string RecordingMutations = "api/v1/localhost/recordings/mutations";

    /// <summary>
    /// Gets the owner-scoped recorded-investigation aggregate endpoint.
    /// </summary>
    public const string RecordingSession = "api/v1/localhost/recordings/session";

    /// <summary>
    /// Gets the Localhost table deletion endpoint.
    /// </summary>
    public const string LocalTable = "api/v1/localhost/table";

    /// <summary>
    /// Gets the operation cancellation route prefix.
    /// </summary>
    public const string Operations = "api/v1/kusto/operations";

    /// <summary>
    /// Gets the query endpoint.
    /// </summary>
    public const string Query = "api/v1/kusto/query";

    /// <summary>
    /// Gets the bounded typed sharded-query endpoint.
    /// </summary>
    public const string ShardedQuery = "api/v1/kusto/sharded-query";

    /// <summary>
    /// Gets the database schema endpoint.
    /// </summary>
    public const string Schema = "api/v1/kusto/schema";

    /// <summary>
    /// Gets the authenticated gateway session endpoint.
    /// </summary>
    public const string Session = "api/v1/kusto/session";

    /// <summary>
    /// Gets the top-level Web sign-out endpoint.
    /// </summary>
    public const string SignOut = "auth/signout";

    /// <summary>
    /// Gets the current wire-protocol version.
    /// </summary>
    public const int Version = 1;

    private const string BrowserEntryPath = "app/index.html";

    /// <summary>
    /// Gets the same-origin gateway base URI from the browser entry-page URI.
    /// </summary>
    /// <param name="browserPageUri">The absolute URI of <c>app/index.html</c>.</param>
    /// <returns>The host URI ending at the application path base.</returns>
    public static Uri GetApplicationBaseUri(Uri browserPageUri)
    {
        ArgumentNullException.ThrowIfNull(browserPageUri);
        if (!browserPageUri.IsAbsoluteUri
            || !browserPageUri.AbsolutePath.EndsWith(BrowserEntryPath, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"The browser page URI must end with '{BrowserEntryPath}'.",
                nameof(browserPageUri));
        }

        string basePath = browserPageUri.AbsolutePath[..^BrowserEntryPath.Length];
        UriBuilder builder = new(browserPageUri)
        {
            Path = basePath,
            Query = string.Empty,
            Fragment = string.Empty,
        };
        return builder.Uri;
    }
}
