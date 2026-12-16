using System.Text.Json;
using Microsoft.Extensions.AI;
using OpenKustoExplorer.Application.Agents;
using OpenKustoExplorer.Application.Connections;
using OpenKustoExplorer.Application.Language;
using OpenKustoExplorer.Domain.Schema;
using OpenKustoExplorer.Kusto.Language;

namespace OpenKustoExplorer.Agents;

/// <summary>Owns requested deliverables, non-executing query authoring and verified completion receipts.</summary>
internal sealed class KustoAgentGoalWorkspace
{
    private readonly Lock sync = new();
    private readonly KustoAgentRunTools tools;
    private readonly Func<KustoDataSourceTarget, CancellationToken, Task<KustoDatabaseSchema>> loadSchema;
    private readonly Func<int, KustoDataSourceTarget> getTarget;
    private readonly Func<CancellationToken, Task>? checkpoint;
    private readonly KustoLanguageService languageService = new();
    private readonly List<KustoAgentTask> tasks = [];
    private readonly List<KustoAgentQueryProposal> queries = [];

    /// <summary>Initializes a new instance of the <see cref="KustoAgentGoalWorkspace"/> class.</summary>
    /// <param name="tools">The run's verified execution and staging receipts.</param>
    /// <param name="loadSchema">The host-owned metadata reader.</param>
    /// <param name="getTarget">Resolves exact approved metadata targets.</param>
    /// <param name="checkpoint">Persists approved goal state at tool boundaries.</param>
    /// <param name="restored">The retained goal state, without private provider history.</param>
    internal KustoAgentGoalWorkspace(
        KustoAgentRunTools tools,
        Func<KustoDataSourceTarget, CancellationToken, Task<KustoDatabaseSchema>> loadSchema,
        Func<int, KustoDataSourceTarget> getTarget,
        Func<CancellationToken, Task>? checkpoint,
        KustoAgentRunResult? restored)
    {
        this.tools = tools;
        this.loadSchema = loadSchema;
        this.getTarget = getTarget;
        this.checkpoint = checkpoint;
        tasks.AddRange(restored?.Tasks ?? []);
        queries.AddRange(restored?.Queries ?? []);
    }

    /// <summary>Gets a snapshot of the requested deliverables.</summary>
    internal IReadOnlyList<KustoAgentTask> Tasks
    {
        get
        {
            lock (sync)
            {
                return tasks.ToArray();
            }
        }
    }

    /// <summary>Gets a snapshot of complete locally validated query drafts.</summary>
    internal IReadOnlyList<KustoAgentQueryProposal> Queries
    {
        get
        {
            lock (sync)
            {
                return queries.ToArray();
            }
        }
    }

    /// <summary>Gets a value indicating whether every requested output has a verified receipt.</summary>
    internal bool IsComplete => Tasks.Count > 0 && Tasks.All(task => task.ArtifactId is not null);

    /// <summary>Gets a value indicating whether the goal requests observations, never execution permission.</summary>
    internal bool RequiresExecution => Tasks.Any(task => task.RequiresExecution || task.Kind is KustoAgentTaskKind.Findings or KustoAgentTaskKind.Dashboard or KustoAgentTaskKind.Graph);

    /// <summary>Creates guarded-host candidates for planning, authoring and completion.</summary>
    /// <returns>The bounded goal tools.</returns>
    internal IReadOnlyList<AIFunction> CreateTools() =>
    [
        AIFunctionFactory.Create(this.SetPlanAsync, name: "set_plan", description: "Define requested deliverables before work. JSON array [{id,description,kind,requiresExecution:false}]; kind is Query, Answer, Findings, Dashboard or Graph. Use Query for writing/fixing KQL, not Findings. Include every requested output; a report cannot replace a query/dashboard. Set requiresExecution only when the user requested real execution or empirical verification. A plan grants no permissions."),
        AIFunctionFactory.Create(this.ProposeQueryAsync, name: "propose_query", description: "Locally validate and retain complete KQL for targetIndex, with title. Does not execute or apply it. Invalid drafts return diagnostics for repair. Optional evidenceId must identify an exact successful execute_query preview; omit for authoring. Returns the proposal ID needed by complete_task."),
        AIFunctionFactory.Create(this.CompleteTaskAsync, name: "complete_task", description: "Verify a deliverable against its actual artifactId: Query proposal ID, Dashboard ID, Graph proposal ID, or successful query evidence ID for Findings. Answer uses artifactId='answer' only for an explanation without new observations. Every requested output must be completed; missing outputs remain partial."),
        AIFunctionFactory.Create(this.ReadGoal, name: "read_goal", description: "Read current requested deliverables and query proposal IDs. Pass queryId and offset to read an exact bounded page of a retained draft without execution."),
    ];

    private async Task<string> SetPlanAsync(string definition, CancellationToken cancellationToken)
    {
        if (definition.Length > 16_384)
        {
            throw new ArgumentException("The goal plan exceeds its limit.", nameof(definition));
        }

        using JsonDocument document = JsonDocument.Parse(definition, new JsonDocumentOptions { MaxDepth = 4 });
        KustoAgentTask[] proposed = document.RootElement.EnumerateArray().Take(13).Select(item => new KustoAgentTask(
            item.GetProperty("id").GetString() ?? string.Empty,
            item.GetProperty("description").GetString() ?? string.Empty,
            Enum.Parse<KustoAgentTaskKind>(item.GetProperty("kind").GetString() ?? string.Empty, ignoreCase: true),
            item.TryGetProperty("requiresExecution", out JsonElement required) && required.GetBoolean())).ToArray();
        _ = new KustoAgentRunResult(Guid.NewGuid(), "Goal plan.", [], tasks: proposed);
        if (proposed.Length == 0)
        {
            throw new ArgumentException("Define at least one requested deliverable.", nameof(definition));
        }

        lock (sync)
        {
            KustoAgentTask[] merged = proposed.Select(task => tasks.FirstOrDefault(prior =>
                prior.Id == task.Id && prior.Description == task.Description && prior.Kind == task.Kind && prior.RequiresExecution == task.RequiresExecution) ?? task).ToArray();
            tasks.Clear();
            tasks.AddRange(merged);
        }

        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return ReadGoal();
    }

    private async Task<string> ProposeQueryAsync(int targetIndex, string title, string query, CancellationToken cancellationToken, string evidenceId = "")
    {
        if (!Tasks.Any(task => task.Kind == KustoAgentTaskKind.Query))
        {
            throw new InvalidOperationException("Include the requested Query deliverable in set_plan before proposing it.");
        }

        KustoDataSourceTarget target = getTarget(targetIndex);
        _ = new KustoAgentQueryProposal(Guid.NewGuid(), target, title, query);
        KustoDatabaseSchema schema = await loadSchema(target, cancellationToken).ConfigureAwait(false);
        if (schema.DatabaseName != target.DatabaseName)
        {
            throw new InvalidOperationException("The loaded schema does not match the proposal target.");
        }

        List<KustoDatabaseSchema> knownSchemas = [];
        foreach (KustoDataSourceTarget referenced in languageService.GetReferencedDataSources(query).Distinct())
        {
            if (!tools.EffectiveGrant.Allows(referenced))
            {
                throw new UnauthorizedAccessException("The proposal references a target outside the approved metadata scope. Request metadata access before validating it.");
            }

            knownSchemas.Add(await loadSchema(referenced, cancellationToken).ConfigureAwait(false));
        }

        string? diagnostics = KustoQueryProposalValidation.Validate(languageService, query, schema, knownSchemas, cancellationToken);
        if (diagnostics is not null)
        {
            return "Query proposal was not retained: local validation failed. Repair the complete KQL with propose_query; no query ran.\n" + diagnostics;
        }

        Guid? previewId = null;
        if (!string.IsNullOrEmpty(evidenceId))
        {
            KustoAgentQueryEvidence preview = tools.Evidence.Single(item => item.Id == Guid.Parse(evidenceId));
            if (preview.Outcome != KustoAgentQueryOutcome.Completed || preview.Result is null || preview.Error is not null || !preview.Target.Equals(target)
                || preview.QueryText != KustoAgentQueryPolicy.Prepare(query, target, schema, tools.EffectiveGrant))
            {
                throw new InvalidOperationException("The preview receipt does not match this exact successful query and target.");
            }

            previewId = preview.Id;
        }

        KustoAgentQueryProposal proposal = new(Guid.NewGuid(), target, title, query, previewId);
        lock (sync)
        {
            if (queries.Count >= 8)
            {
                throw new InvalidOperationException("The run's query proposal limit was reached.");
            }

            queries.Add(proposal);
        }

        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return $"Query proposal {proposal.Id:D}: {proposal.ValidationSummary} Target: {proposal.Target}. Use this ID to complete the Query task. Application remains an explicit user action.";
    }

    private async Task<string> CompleteTaskAsync(string taskId, string artifactId, CancellationToken cancellationToken)
    {
        KustoAgentTask task = Tasks.Single(task => task.Id == taskId);
        bool valid = task.Kind switch
        {
            KustoAgentTaskKind.Query => Queries.Any(query => query.Id.ToString("D") == artifactId && (!task.RequiresExecution || query.EvidenceId is not null)),
            KustoAgentTaskKind.Dashboard => tools.Dashboards.Any(dashboard => dashboard.Id.ToString("D") == artifactId),
            KustoAgentTaskKind.Graph => tools.GraphProposals.Any(graph => graph.Id.ToString("D") == artifactId),
            KustoAgentTaskKind.Findings => IsSuccessfulEvidence(artifactId),
            KustoAgentTaskKind.Answer => task.RequiresExecution ? IsSuccessfulEvidence(artifactId) : artifactId == "answer",
            _ => false,
        };
        if (!valid)
        {
            throw new InvalidOperationException("The required deliverable has no matching successful artifact or evidence receipt. Produce it before completing the task.");
        }

        lock (sync)
        {
            int index = tasks.FindIndex(item => item.Id == task.Id && item == task);
            if (index < 0)
            {
                throw new InvalidOperationException("The goal changed before this task could be completed.");
            }

            tasks[index] = task with { ArtifactId = artifactId };
        }

        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return ReadGoal();
    }

    private bool IsSuccessfulEvidence(string id) => tools.Evidence.Any(item => item.Id.ToString("D") == id
        && item.Outcome == KustoAgentQueryOutcome.Completed && item.Result is not null && item.Error is null);

    private string ReadGoal(string queryId = "", int offset = 0) => new KustoAgentRunResult(
        Guid.NewGuid(), "Current requested deliverables.", [], queries: Queries, tasks: Tasks).DescribeGoal(queryId, offset);

    private Task SaveAsync(CancellationToken cancellationToken) => checkpoint?.Invoke(cancellationToken) ?? Task.CompletedTask;
}
