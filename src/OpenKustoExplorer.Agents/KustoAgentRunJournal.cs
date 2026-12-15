using System.Text;
using System.Text.Json;
using OpenKustoExplorer.Application.Agents;
using OpenKustoExplorer.Portable.Assistance;

namespace OpenKustoExplorer.Agents;

/// <summary>Persists bounded opt-in owner checkpoints and protects active runs against concurrent resume/deletion.</summary>
public sealed class KustoAgentRunJournal : IKustoAgentHistory, IDisposable
{
    private const long MaximumStoredBytes = 128L * 1024 * 1024;
    private readonly string root;
    private readonly SemaphoreSlim gate = new(1, 1);

    /// <summary>Initializes a new instance of the <see cref="KustoAgentRunJournal"/> class.</summary>
    /// <param name="root">The host-resolved owner directory, never browser/model supplied.</param>
    public KustoAgentRunJournal(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        this.root = Path.GetFullPath(root);
    }

    /// <summary>Acquires an exclusive lifetime lock; it does not create background execution.</summary>
    /// <param name="runId">The exact owner-scoped run.</param>
    /// <returns>The caller-owned exclusive interactive-run lease.</returns>
    public IDisposable Acquire(Guid runId)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(runId, Guid.Empty);
        Directory.CreateDirectory(root);
        return new FileStream(Path.Combine(root, runId.ToString("N") + ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<KustoAgentRunSummary>> GetAsync(CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(root))
        {
            return [];
        }

        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            List<KustoAgentRunSummary> summaries = [];
            foreach (FileInfo file in Directory.EnumerateFiles(root, "*.summary.json").Select(path => new FileInfo(path)).OrderByDescending(file => file.LastWriteTimeUtc).Take(20))
            {
                string? json = await new KustoAgentFileStore(file.FullName, 16_384).LoadAsync(cancellationToken).ConfigureAwait(false);
                if (json is not null)
                {
                    summaries.Add(ReadSummary(json));
                }
            }

            return summaries.AsReadOnly();
        }
        finally
        {
            gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<KustoAgentRunCheckpoint?> LoadAsync(Guid runId, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(runId, Guid.Empty);
        string? json = await new KustoAgentFileStore(CheckpointPath(runId), 72 * 1024 * 1024).LoadAsync(cancellationToken).ConfigureAwait(false);
        if (json is null)
        {
            return null;
        }

        KustoAgentRunCheckpoint checkpoint = KustoAgentCheckpointJson.Read(Encoding.UTF8.GetBytes(json));
        if (checkpoint.Request.RunId != runId)
        {
            throw new InvalidDataException("The retained owner checkpoint identity does not match its storage key.");
        }

        KustoAgentQueryEvidence[] reconciled = checkpoint.Result.Evidence.Select(item => item.Outcome == KustoAgentQueryOutcome.Pending
            ? item with { Outcome = KustoAgentQueryOutcome.Unknown, Error = "Prior dispatch outcome is unknown. Inspect independently; this query must not be replayed automatically." }
            : item).ToArray();
        KustoAgentRunResult result = new(
            checkpoint.Result.RunId,
            checkpoint.Result.Report,
            reconciled,
            checkpoint.Result.Dashboards,
            checkpoint.Result.IsPartial || reconciled.Any(item => item.Outcome == KustoAgentQueryOutcome.Unknown),
            checkpoint.Result.Connections,
            checkpoint.Result.Research,
            checkpoint.Result.ExternalReceipts,
            checkpoint.Result.GraphProposals,
            checkpoint.Result.Queries,
            checkpoint.Result.Tasks);
        return checkpoint with { Result = result };
    }

    /// <summary>Atomically writes one approved checkpoint and a bounded summary without executing tools.</summary>
    /// <param name="checkpoint">The opted-in approved state and original remaining budgets.</param>
    /// <param name="cancellationToken">Cancels before atomic replacement.</param>
    /// <returns>A task that completes after durable checkpoint/summary writes.</returns>
    public async Task SaveAsync(KustoAgentRunCheckpoint checkpoint, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);
        if (!checkpoint.Request.KeepHistory)
        {
            throw new UnauthorizedAccessException("Sensitive run retention was not independently approved.");
        }

        byte[] payload = KustoAgentCheckpointJson.Write(checkpoint);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(root);
            Prune(checkpoint.Request.RunId, payload.Length);
            await new KustoAgentFileStore(CheckpointPath(checkpoint.Request.RunId), 72 * 1024 * 1024).SaveAsync(Encoding.UTF8.GetString(payload), cancellationToken).ConfigureAwait(false);
            await new KustoAgentFileStore(SummaryPath(checkpoint.Request.RunId), 16_384).SaveAsync(WriteSummary(checkpoint), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task DeleteAsync(Guid runId, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(runId, Guid.Empty);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using IDisposable lease = Acquire(runId);
            File.Delete(CheckpointPath(runId));
            File.Delete(SummaryPath(runId));
        }
        finally
        {
            gate.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose() => gate.Dispose();

    private static string WriteSummary(KustoAgentRunCheckpoint checkpoint)
    {
        using MemoryStream bytes = new();
        using (Utf8JsonWriter writer = new(bytes))
        {
            writer.WriteStartObject();
            writer.WriteString("runId", checkpoint.Request.RunId);
            writer.WriteString("goal", checkpoint.Request.Goal.Length <= 256 ? checkpoint.Request.Goal : checkpoint.Request.Goal[..256]);
            writer.WriteString("phase", checkpoint.Phase);
            writer.WriteString("updatedUtc", checkpoint.UpdatedAtUtc);
            writer.WriteNumber("queries", checkpoint.QueryReservations);
            writer.WriteNumber("remainingSeconds", checkpoint.RemainingActiveTime.TotalSeconds);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    private static KustoAgentRunSummary ReadSummary(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 4 });
        JsonElement data = document.RootElement;
        return new KustoAgentRunSummary(
            data.GetProperty("runId").GetGuid(),
            data.GetProperty("goal").GetString()!,
            data.GetProperty("phase").GetString()!,
            data.GetProperty("updatedUtc").GetDateTimeOffset(),
            data.GetProperty("queries").GetInt32(),
            TimeSpan.FromSeconds(data.GetProperty("remainingSeconds").GetDouble()));
    }

    private string CheckpointPath(Guid runId) => Path.Combine(root, runId.ToString("N") + ".checkpoint.json");

    private string SummaryPath(Guid runId) => Path.Combine(root, runId.ToString("N") + ".summary.json");

    private void Prune(Guid current, int incomingBytes)
    {
        FileInfo[] files = Directory.EnumerateFiles(root, "*.checkpoint.json").Select(path => new FileInfo(path)).OrderBy(file => file.LastWriteTimeUtc).ToArray();
        string destination = CheckpointPath(current);
        long total = files.Where(file => file.FullName != destination).Sum(file => file.Length) + incomingBytes;
        int count = files.Count(file => file.FullName != destination) + 1;
        foreach (FileInfo file in files.Where(file => file.FullName != destination))
        {
            if (total <= MaximumStoredBytes && count <= 20)
            {
                break;
            }

            string key = file.Name[..^".checkpoint.json".Length];
            if (!Guid.TryParseExact(key, "N", out Guid runId))
            {
                throw new InvalidDataException("The owner run store contains an unexpected key.");
            }

            long length = file.Length;
            if (TryPrune(file, runId))
            {
                total -= length;
                count--;
            }
        }

        if (total > MaximumStoredBytes || count > 20)
        {
            throw new InvalidOperationException("The retained run budget is full; delete an inactive run before continuing.");
        }
    }

    private bool TryPrune(FileInfo file, Guid runId)
    {
        try
        {
            using IDisposable lease = Acquire(runId);
            file.Delete();
            File.Delete(SummaryPath(runId));
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }
}
