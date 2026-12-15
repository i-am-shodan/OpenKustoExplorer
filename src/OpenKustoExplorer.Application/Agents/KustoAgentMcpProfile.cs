using System.Collections.Frozen;
using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OpenKustoExplorer.Application.Agents;

/// <summary>
/// Captures a bounded secret-free MCP definition; importing it grants neither startup trust nor run permission.
/// </summary>
public sealed class KustoAgentMcpProfile
{
    private KustoAgentMcpProfile(JsonElement definition, bool allowStdio)
    {
        Id = Text(definition, "id", 80);
        if (Id.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('-' or '_')))
        {
            throw new ArgumentException("Use an ASCII connector identifier without path characters.", nameof(definition));
        }

        Name = Text(definition, "name", 120);
        (Transport, Endpoint, Command) = ReadTransport(definition, allowStdio);
        ValidateFields(definition);
        Arguments = Strings(definition, "arguments", 32, 1_024);
        Tools = Strings(definition, "tools", 32, 128);
        Resources = Strings(definition, "resources", 32, 2_048);
        BearerTokenReference = definition.TryGetProperty("bearerTokenReference", out JsonElement token) ? SecretReference(token.GetString()) : null;
        EnvironmentReferences = ReadEnvironment(definition);
        DefinitionJson = definition.GetRawText();
        ContentHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(DefinitionJson)));
    }

    /// <summary>Gets the immutable profile identifier.</summary>
    public string Id { get; }

    /// <summary>Gets the analyst-facing connector name.</summary>
    public string Name { get; }

    /// <summary>Gets the exact http or stdio transport identifier.</summary>
    public string Transport { get; }

    /// <summary>Gets the remote destination, still subject to host/operator connection policy.</summary>
    public Uri? Endpoint { get; }

    /// <summary>Gets the installed command path, still subject to independent executable trust.</summary>
    public string? Command { get; }

    /// <summary>Gets the exact non-shell argument list.</summary>
    public IReadOnlyList<string> Arguments { get; }

    /// <summary>Gets exact original server tool names requested for review, not an automatic grant.</summary>
    public IReadOnlyList<string> Tools { get; }

    /// <summary>Gets exact requested MCP resource identifiers; returned URLs are never followed automatically.</summary>
    public IReadOnlyList<string> Resources { get; }

    /// <summary>Gets the optional host secret reference, never a token value.</summary>
    public string? BearerTokenReference { get; }

    /// <summary>Gets the allowlisted process environment names and dedicated host secret references.</summary>
    public IReadOnlyDictionary<string, string> EnvironmentReferences { get; }

    /// <summary>Gets the secret-free configuration excluding enablement, trust, owner, and run grants.</summary>
    public string DefinitionJson { get; }

    /// <summary>Gets the immutable definition hash invalidating grants when configuration changes.</summary>
    public string ContentHash { get; }

    /// <summary>Imports one definition without enabling or starting it.</summary>
    /// <param name="json">A bounded secret-free OKE MCP definition.</param>
    /// <param name="allowStdio">Whether the actual host supports independently trusted local executables.</param>
    /// <returns>The captured immutable profile.</returns>
    public static KustoAgentMcpProfile Parse(string json, bool allowStdio = false)
    {
        ArgumentNullException.ThrowIfNull(json);
        if (json.Length > 32_768)
        {
            throw new ArgumentException("The MCP profile exceeds its size limit.", nameof(json));
        }

        using JsonDocument document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8 });
        return new KustoAgentMcpProfile(document.RootElement, allowStdio);
    }

    private static string SecretReference(string? value) => value is { Length: > 8 and <= 128 }
        && value.StartsWith("OKE_MCP_", StringComparison.Ordinal)
        && value.All(character => char.IsAsciiLetterOrDigit(character) || character == '_')
            ? value
            : throw new ArgumentException("Connector secrets must use dedicated OKE_MCP_ host references, not values or ADX/provider credentials.", nameof(value));

    private static ReadOnlyCollection<string> Strings(JsonElement definition, string name, int count, int length)
    {
        string[] values = definition.TryGetProperty(name, out JsonElement array)
            ? array.EnumerateArray().Take(count + 1).Select(item => item.GetString() ?? string.Empty).ToArray()
            : [];
        if (values.Length > count || values.Distinct(StringComparer.Ordinal).Count() != values.Length || values.Any(value => value.Length > length || value.Length == 0))
        {
            throw new ArgumentException("The profile list is invalid or exceeds its bounds.", nameof(definition));
        }

        return Array.AsReadOnly(values);
    }

    private static FrozenDictionary<string, string> ReadEnvironment(JsonElement definition)
    {
        Dictionary<string, string> environment = new(StringComparer.Ordinal);
        if (definition.TryGetProperty("environmentReferences", out JsonElement references))
        {
            foreach (JsonProperty reference in references.EnumerateObject().Take(17))
            {
                if (environment.Count >= 16 || reference.Name.Length is 0 or > 80 || reference.Name.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '_'))
                {
                    throw new ArgumentException("The process environment references are invalid.", nameof(definition));
                }

                environment.Add(reference.Name, SecretReference(reference.Value.GetString()));
            }
        }

        return environment.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private static (string Transport, Uri? Endpoint, string? Command) ReadTransport(JsonElement definition, bool allowStdio)
    {
        string transport = Text(definition, "transport", 16);
        if (transport is not ("http" or "stdio") || (transport == "stdio" && !allowStdio))
        {
            throw new ArgumentException("This host does not permit the requested MCP transport.", nameof(definition));
        }

        if (transport == "stdio")
        {
            if (definition.TryGetProperty("endpoint", out _) || definition.TryGetProperty("bearerTokenReference", out _))
            {
                throw new ArgumentException("Stdio MCP profiles cannot configure HTTP destinations or bearer credentials.", nameof(definition));
            }

            return (transport, null, Text(definition, "command", 2_048));
        }

        Uri endpoint = new(Text(definition, "endpoint", 2_048), UriKind.Absolute);
        if (endpoint.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(endpoint.UserInfo)
            || !string.IsNullOrEmpty(endpoint.Query) || !string.IsNullOrEmpty(endpoint.Fragment)
            || definition.TryGetProperty("command", out _) || definition.TryGetProperty("environmentReferences", out _))
        {
            throw new ArgumentException("Remote MCP requires HTTPS without credential URLs or process configuration.", nameof(definition));
        }

        return (transport, endpoint, null);
    }

    private static void ValidateFields(JsonElement definition)
    {
        string[] allowedProperties = ["id", "name", "transport", "endpoint", "command", "arguments", "environmentReferences", "bearerTokenReference", "tools", "resources"];
        string[] names = definition.EnumerateObject().Select(property => property.Name).ToArray();
        if (names.Distinct(StringComparer.Ordinal).Count() != names.Length || names.Any(name => !allowedProperties.Contains(name, StringComparer.Ordinal)))
        {
            throw new ArgumentException("Unsupported MCP fields, literal secrets, or imported trust grants are not accepted.", nameof(definition));
        }
    }

    private static string Text(JsonElement definition, string name, int maximum)
    {
        string value = definition.GetProperty(name).GetString() ?? string.Empty;
        return !string.IsNullOrWhiteSpace(value) && value.Length <= maximum
            ? value
            : throw new ArgumentException("A required MCP profile field is missing or too large.", nameof(definition));
    }
}
