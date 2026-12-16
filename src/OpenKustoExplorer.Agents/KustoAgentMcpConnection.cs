using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenKustoExplorer.Application.Agents;

namespace OpenKustoExplorer.Agents;

/// <summary>
/// Owns one run's official MCP client, isolated HTTP transport or explicitly trusted local child process.
/// </summary>
public sealed class KustoAgentMcpConnection : IAsyncDisposable
{
    private readonly IAsyncDisposable? ownedTransport;
    private readonly Process? process;
    private readonly string? workingDirectory;
    private readonly CancellationTokenSource shutdown;
    private readonly Task stderr;
    private readonly Lock disposalGate = new();
    private Task? disposal;

    private KustoAgentMcpConnection(
        McpClient client,
        IAsyncDisposable? transport = null,
        Process? process = null,
        string? workingDirectory = null,
        CancellationTokenSource? processLifetime = null,
        Task? errors = null)
    {
        Client = client;
        ownedTransport = transport;
        this.process = process;
        this.workingDirectory = workingDirectory;
        shutdown = processLifetime ?? new CancellationTokenSource();
        stderr = errors ?? Task.CompletedTask;
    }

    /// <summary>Gets the host-only official client; only policy-wrapped functions may reach model sessions.</summary>
    public McpClient Client { get; }

    /// <summary>Connects to a host-approved HTTPS destination with dedicated connector credentials only.</summary>
    /// <param name="profile">The reviewed immutable remote definition.</param>
    /// <param name="network">The host/operator-owned exact endpoint and private-address policy.</param>
    /// <param name="resolveSecret">Resolves only this owner/server's dedicated secret references.</param>
    /// <param name="approvedPrivateAddresses">Separately approved exact private connector addresses.</param>
    /// <param name="cancellationToken">Cancels initialization.</param>
    /// <returns>The run-owned connection.</returns>
    public static async Task<KustoAgentMcpConnection> ConnectRemoteAsync(
        KustoAgentMcpProfile profile,
        KustoAgentNetworkPolicy network,
        Func<string, string?> resolveSecret,
        IEnumerable<IPAddress>? approvedPrivateAddresses = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(network);
        ArgumentNullException.ThrowIfNull(resolveSecret);
        if (profile.Transport != "http" || profile.Endpoint is null)
        {
            throw new UnauthorizedAccessException("Only the exact reviewed remote connector can use this transport.");
        }

        network.ValidateEndpoint(profile.Endpoint);
        string? bearer = profile.BearerTokenReference is string reference ? ResolveSecret(resolveSecret, reference) : null;
        HttpClient http = network.CreateClient(profile.Endpoint, approvedPrivateAddresses);
        if (bearer is not null)
        {
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        }

        HttpClientTransport transport = new(
            new HttpClientTransportOptions
            {
                Endpoint = profile.Endpoint,
                Name = profile.Id,
                TransportMode = HttpTransportMode.StreamableHttp,
                EnableStandaloneGetStream = false,
                MaxReconnectionAttempts = 0,
                ConnectionTimeout = TimeSpan.FromSeconds(10),
            },
            http,
            ownsHttpClient: true);
        try
        {
            McpClient client = await McpClient.CreateAsync(transport, CreateOptions(), cancellationToken: cancellationToken).ConfigureAwait(false);
            return new KustoAgentMcpConnection(client, transport);
        }
        catch
        {
            await transport.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Starts only an independently trusted installed executable, never a shell or package installer.</summary>
    /// <param name="profile">The exact reviewed stdio definition.</param>
    /// <param name="supportsLocalProcesses">The actual host capability; Web must always pass false.</param>
    /// <param name="approvedExecutableHash">The separately reviewed installed binary SHA-256 hash.</param>
    /// <param name="resolveSecret">Resolves dedicated allowlisted connector environment references.</param>
    /// <param name="cancellationToken">Cancels startup.</param>
    /// <returns>The run-owned official stream-protocol connection and captured child process.</returns>
    public static async Task<KustoAgentMcpConnection> ConnectStdioAsync(
        KustoAgentMcpProfile profile,
        bool supportsLocalProcesses,
        string approvedExecutableHash,
        Func<string, string?> resolveSecret,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(resolveSecret);
        if (!supportsLocalProcesses || profile.Transport != "stdio" || profile.Command is null
            || !Path.IsPathFullyQualified(profile.Command) || !File.Exists(profile.Command)
            || (OperatingSystem.IsWindows() && !string.Equals(Path.GetExtension(profile.Command), ".exe", StringComparison.OrdinalIgnoreCase)))
        {
            throw new UnauthorizedAccessException("This host requires an explicitly trusted installed executable; imported commands never run automatically.");
        }

        using FileStream executable = new(profile.Command, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (executable.Length > 128 * 1024 * 1024)
        {
            throw new UnauthorizedAccessException("The installed connector executable exceeds the review limit.");
        }

        string hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(executable, cancellationToken).ConfigureAwait(false));
        if (!string.Equals(hash, approvedExecutableHash, StringComparison.Ordinal))
        {
            throw new UnauthorizedAccessException("The installed connector changed and requires a new independent executable trust review.");
        }

        string directory = Path.Combine(Path.GetTempPath(), "OKE-AgentMcp", Guid.NewGuid().ToString("N"));
        Process child = new() { StartInfo = CreateStartInfo(profile, directory, resolveSecret) };
        Directory.CreateDirectory(directory);
        bool started = false;
        CancellationTokenSource lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task errors = Task.CompletedTask;
        try
        {
            started = child.Start();
            if (!started)
            {
                throw new InvalidOperationException("The trusted connector did not start.");
            }

            errors = DrainErrorsAsync(child, lifetime.Token);
            StreamClientTransport transport = new(child.StandardInput.BaseStream, new KustoAgentBoundedStream(child.StandardOutput.BaseStream, 2 * 1024 * 1024));
            McpClient client = await McpClient.CreateAsync(transport, CreateOptions(), cancellationToken: cancellationToken).ConfigureAwait(false);
            return new KustoAgentMcpConnection(client, process: child, workingDirectory: directory, processLifetime: lifetime, errors: errors);
        }
        catch
        {
            await lifetime.CancelAsync().ConfigureAwait(false);
            if (started)
            {
                StopProcess(child);
            }

            await errors.ConfigureAwait(false);
            lifetime.Dispose();
            child.Dispose();
            await DeleteWorkingDirectoryAsync(directory).ConfigureAwait(false);
            throw;
        }
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        lock (disposalGate)
        {
            disposal ??= DisposeCoreAsync();
            return new ValueTask(disposal);
        }
    }

    private static McpClientOptions CreateOptions() => new()
    {
        ClientInfo = new Implementation { Name = "OpenKustoExplorer", Version = "1" },
        Capabilities = new ClientCapabilities(),
        Handlers = new McpClientHandlers(),
        InitializationTimeout = TimeSpan.FromSeconds(10),
    };

    private static ProcessStartInfo CreateStartInfo(KustoAgentMcpProfile profile, string directory, Func<string, string?> resolveSecret)
    {
        ProcessStartInfo start = new(profile.Command!)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = directory,
        };
        start.Environment.Clear();
        foreach (KeyValuePair<string, string?> variable in StdioClientTransportOptions.GetDefaultEnvironmentVariables())
        {
            start.Environment[variable.Key] = variable.Value;
        }

        foreach (KeyValuePair<string, string> reference in profile.EnvironmentReferences)
        {
            start.Environment[reference.Key] = ResolveSecret(resolveSecret, reference.Value);
        }

        foreach (string argument in profile.Arguments)
        {
            start.ArgumentList.Add(argument);
        }

        return start;
    }

    private static async Task DrainErrorsAsync(Process child, CancellationToken cancellationToken)
    {
        try
        {
            using KustoAgentBoundedStream bounded = new(child.StandardError.BaseStream, 1024 * 1024);
            await bounded.CopyToAsync(Stream.Null, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            StopProcess(child);
        }
        catch (InvalidDataException)
        {
            StopProcess(child);
        }
    }

    private static string ResolveSecret(Func<string, string?> resolve, string reference) => resolve(reference)
        ?? throw new InvalidOperationException("A dedicated connector credential reference is not configured for this owner/server.");

    private static void StopProcess(Process child)
    {
        try
        {
            if (!child.HasExited)
            {
                child.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException) when (child.HasExited)
        {
            child.WaitForExit();
        }
    }

    // Windows can release a terminated child's working-directory handle shortly after the exit is observed.
    private static async Task DeleteWorkingDirectoryAsync(string directory)
    {
        for (int attempt = 1; attempt < 20; attempt++)
        {
            try
            {
                DeleteDirectoryIfPresent(directory);
                return;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(100)).ConfigureAwait(false);
            }
        }

        DeleteDirectoryIfPresent(directory);
    }

    private static void DeleteDirectoryIfPresent(string directory)
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, true);
        }
    }

    private async Task DisposeCoreAsync()
    {
        Task cancellation = shutdown.CancelAsync();
        try
        {
            await Task.WhenAll(cancellation, Client.DisposeAsync().AsTask()).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                Task transport = ownedTransport?.DisposeAsync().AsTask() ?? Task.CompletedTask;
                await Task.WhenAll(transport, StopChildAsync()).ConfigureAwait(false);
            }
            finally
            {
                shutdown.Dispose();
                if (workingDirectory is not null)
                {
                    await DeleteWorkingDirectoryAsync(workingDirectory).ConfigureAwait(false);
                }
            }
        }
    }

    private async Task StopChildAsync()
    {
        if (process is not null)
        {
            try
            {
                StopProcess(process);
                await Task.WhenAll(stderr, process.WaitForExitAsync(CancellationToken.None)).ConfigureAwait(false);
            }
            finally
            {
                process.Dispose();
            }
        }
    }
}
