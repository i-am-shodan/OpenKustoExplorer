using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using OpenKustoExplorer.Agents;
using OpenKustoExplorer.Application.Agents;

namespace OpenKustoExplorer.Infrastructure.Tests.Agents;

/// <summary>
/// Exercises the installed agent SDK without credentials, live providers, or custom orchestration.
/// </summary>
public sealed class KustoAgentFrameworkTests
{
    /// <summary>
    /// Verifies SDK delegation keeps specialist contexts isolated and preserves the shared tool guard.
    /// </summary>
    /// <returns>A task that completes after investigation and independent review finish.</returns>
    [Fact]
    public async Task CoordinatorDelegatesToIsolatedInvestigatorAndReviewer()
    {
        int evidenceReads = 0;
        AIFunction evidenceTool = AIFunctionFactory.Create(
            () =>
            {
                evidenceReads++;
                return "Evidence E1: synthetic observation";
            },
            name: "read_evidence");
        using KustoAgentToolScope scope = new(["read_evidence", "investigate", "review"]);
        using ScriptedChatClient investigatorClient = new((messages, _, call) => call == 1
            ? ToolReply(new FunctionCallContent("evidence-call", "read_evidence", new Dictionary<string, object?>()))
            : Reply("Finding supported by evidence E1."));
        using ScriptedChatClient reviewerClient = new((messages, _, _) =>
        {
            Assert.Contains("Finding supported by evidence E1.", messages[^1].Text, StringComparison.Ordinal);
            Assert.DoesNotContain(messages, message => message.Text.Contains("investigator-only", StringComparison.Ordinal));
            return Reply("Review: E1 supports the bounded finding, not exhaustive coverage.");
        });
        ChatClientAgent investigator = KustoAgentFactory.CreateChatAgent(
            investigatorClient,
            name: "Investigator",
            instructions: "investigator-only: use approved evidence and state limitations.",
            scope,
            tools: [evidenceTool]);
        ChatClientAgent reviewer = KustoAgentFactory.CreateChatAgent(
            reviewerClient,
            name: "Reviewer",
            instructions: "Review evidence independently; do not infer complete coverage.",
            scope);
        AIFunction investigate = investigator.AsAIFunction(new AIFunctionFactoryOptions { Name = "investigate" });
        AIFunction review = reviewer.AsAIFunction(new AIFunctionFactoryOptions { Name = "review" });
        using ScriptedChatClient coordinatorClient = new((messages, _, call) => call switch
        {
            1 => ToolReply(CreateDelegation(investigate, "Investigate the synthetic observation.")),
            2 => ToolReply(CreateDelegation(review, "Finding supported by evidence E1.")),
            _ => Reply("Reviewed proposal; execution and publication require their own approval."),
        });
        ChatClientAgent coordinator = KustoAgentFactory.CreateChatAgent(
            coordinatorClient,
            name: "Coordinator",
            instructions: "Delegate investigation and independent review; do not execute proposals.",
            scope,
            tools: [investigate, review]);

        AgentResponse result = await coordinator.RunAsync("Investigate the synthetic observation.");

        Assert.Contains("Reviewed proposal", result.Text, StringComparison.Ordinal);
        Assert.Equal(1, evidenceReads);
        Assert.Equal(3, scope.ToolCallCount);
        Assert.Equal(2, investigatorClient.CallCount);
        Assert.Equal(1, reviewerClient.CallCount);
        Assert.Equal(3, coordinatorClient.CallCount);
    }

    /// <summary>
    /// Verifies candidate tools are not exposed to a model merely because they were registered.
    /// </summary>
    /// <returns>A task that completes after the model sees only approved functions.</returns>
    [Fact]
    public async Task FactoryAdvertisesOnlyApprovedGuardedFunctions()
    {
        AIFunction approved = AIFunctionFactory.Create(() => "data", name: "read_evidence");
        AIFunction denied = AIFunctionFactory.Create(() => "secret", name: "read_other_workspace");
        using KustoAgentToolScope scope = new([approved.Name]);
        using ScriptedChatClient client = new((_, options, _) =>
        {
            AITool advertised = Assert.Single(options!.Tools!);
            Assert.Equal(approved.Name, advertised.Name);
            Assert.IsType<KustoAgentToolGuard>(advertised);
            return Reply("No unauthorized metadata was advertised.");
        });
        ChatClientAgent agent = KustoAgentFactory.CreateChatAgent(
            client,
            "Investigator",
            "Use approved evidence only.",
            scope,
            [approved, denied]);

        await agent.RunAsync("Inspect evidence.");

        Assert.Equal(0, scope.ToolCallCount);
    }

    /// <summary>
    /// Verifies duplicate names cannot replace a function selected by the host.
    /// </summary>
    [Fact]
    public void FactoryRejectsToolNameCollisions()
    {
        AIFunction first = AIFunctionFactory.Create(() => "first", name: "read_evidence");
        AIFunction second = AIFunctionFactory.Create(() => "second", name: "read_evidence");
        using KustoAgentToolScope scope = new([first.Name]);
        using ScriptedChatClient client = new((_, _, _) => Reply("unused"));

        Assert.Throws<ArgumentException>(() => KustoAgentFactory.CreateChatAgent(
            client,
            "Investigator",
            "Use approved evidence only.",
            scope,
            [first, second]));
    }

    /// <summary>
    /// Verifies the SDK pauses before a manually approved tool despite a matching run allowlist.
    /// </summary>
    /// <returns>A task that completes when the SDK returns without executing the tool.</returns>
    [Fact]
    public async Task FactoryDoesNotBypassRequiredManualApproval()
    {
        int executions = 0;
        AIFunction inner = AIFunctionFactory.Create(
            () =>
            {
                executions++;
                return "private evidence";
            },
            name: "read_evidence");
        using KustoAgentToolScope scope = new([inner.Name]);
        using ScriptedChatClient client = new((_, _, call) => call == 1
            ? ToolReply(new FunctionCallContent("manual-call", inner.Name, new Dictionary<string, object?>()))
            : Reply("This must require approval before continuing."));
        ChatClientAgent agent = KustoAgentFactory.CreateChatAgent(
            client,
            "Investigator",
            "Use only explicitly approved evidence.",
            scope,
            [new ApprovalRequiredAIFunction(inner)]);

        AgentResponse response = await agent.RunAsync("Inspect evidence.");

        Assert.Equal(0, executions);
        Assert.Equal(0, scope.ToolCallCount);
        Assert.Equal(1, client.CallCount);
        Assert.NotEmpty(response.Messages);
    }

    /// <summary>
    /// Verifies SDK session JSON can restore an independent conversation after a completed turn.
    /// </summary>
    /// <returns>A task that completes after a fresh agent continues the restored session.</returns>
    [Fact]
    public async Task SessionCheckpointRoundTripsIntoFreshAgent()
    {
        using ScriptedChatClient firstClient = new((_, _, _) => Reply("Observation E1 is retained."));
        ChatClientAgent firstAgent = new(firstClient, name: "Investigator");
        AgentSession original = await firstAgent.CreateSessionAsync();
        await firstAgent.RunAsync("Inspect the synthetic observation.", original);

        JsonElement checkpoint = await firstAgent.SerializeSessionAsync(original);
        using JsonDocument transported = JsonDocument.Parse(checkpoint.GetRawText());
        using ScriptedChatClient resumedClient = new((messages, _, _) =>
        {
            Assert.Contains(messages, message => message.Text == "Inspect the synthetic observation.");
            Assert.Contains(messages, message => message.Text == "Observation E1 is retained.");
            return Reply("Continued from retained evidence, without rerunning its query.");
        });
        ChatClientAgent resumedAgent = new(resumedClient, name: "Investigator");
        AgentSession resumed = await resumedAgent.DeserializeSessionAsync(transported.RootElement);

        AgentResponse result = await resumedAgent.RunAsync("Review the retained observation.", resumed);

        Assert.Contains("without rerunning", result.Text, StringComparison.Ordinal);
        Assert.Equal(1, firstClient.CallCount);
        Assert.Equal(1, resumedClient.CallCount);
    }

    /// <summary>
    /// Verifies cancellation reaches the model transport rather than only stopping output consumption.
    /// </summary>
    /// <returns>A task that completes after the provider observes cancellation.</returns>
    [Fact]
    public async Task CancellationReachesActiveProvider()
    {
        using CancellationTokenSource cancellationSource = new();
        using ScriptedChatClient client = new((_, _, _) =>
        {
            cancellationSource.Cancel();
            return Reply("This response must not be returned.");
        });
        ChatClientAgent agent = new(client, name: "Investigator");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => agent.RunAsync("Inspect evidence.", cancellationToken: cancellationSource.Token));

        Assert.True(client.CancellationObserved);
    }

    /// <summary>
    /// Verifies standard skill instructions and resources are exposed without a script capability.
    /// </summary>
    /// <returns>A task that completes after the real SDK skill context is inspected.</returns>
    [Fact]
    public async Task ReviewedSkillsExposeOnlyGuardedReadTools()
    {
        using KustoAgentToolScope scope = new(["load_skill", "read_skill_resource", "run_skill_script"]);
        AgentInlineSkill skill = new("payload-inspection", "Inspect JSON payloads.", "Use bounded JSON inspection.");
        using KustoAgentSkillsProvider skills = new(new AgentSkillsProvider(skill), scope);
        using ScriptedChatClient client = new((_, options, _) =>
        {
            Assert.DoesNotContain(options!.Tools!, tool => tool.Name == "run_skill_script");
            Assert.Equal(2, options.Tools!.Count);
            Assert.All(options.Tools, tool => Assert.IsType<KustoAgentToolGuard>(tool));
            return Reply("Only reviewed skill resources are available.");
        });
        ChatClientAgent agent = KustoAgentFactory.CreateChatAgent(
            client,
            "Investigator",
            "Use reviewed skills only.",
            scope,
            contextProvider: skills);

        await agent.RunAsync("Inspect JSON payloads.");

        Assert.Equal(0, scope.ToolCallCount);
    }

    /// <summary>
    /// Verifies enabling a skill source does not disclose its catalogue without run approval.
    /// </summary>
    /// <returns>A task that completes after the unapproved skill source is withheld.</returns>
    [Fact]
    public async Task UnapprovedSkillsDoNotDiscloseTheirMetadata()
    {
        using KustoAgentToolScope scope = new([]);
        AgentInlineSkill skill = new("private-skill", "Sensitive catalogue metadata.", "Private instructions.");
        using KustoAgentSkillsProvider skills = new(new AgentSkillsProvider(skill), scope);
        using ScriptedChatClient client = new((messages, options, _) =>
        {
            Assert.DoesNotContain(messages, message => message.Text.Contains("Sensitive catalogue", StringComparison.Ordinal));
            Assert.Empty(options!.Tools!);
            return Reply("No private skill metadata was shared.");
        });
        ChatClientAgent agent = KustoAgentFactory.CreateChatAgent(
            client,
            "Investigator",
            "Use approved context only.",
            scope,
            contextProvider: skills);

        await agent.RunAsync("Inspect evidence.");
    }

    /// <summary>
    /// Verifies the actual standard file loader can supply reviewed instructions through guarded tools.
    /// </summary>
    /// <returns>A task that completes after the file skill is loaded by the SDK.</returns>
    [Fact]
    public async Task StandardSkillPackageLoadsThroughTheGuard()
    {
        string root = Path.Combine(Path.GetTempPath(), $"OKE-AgentSkills-{Guid.NewGuid():N}");
        string skillPath = Path.Combine(root, "payload-inspection");
        Directory.CreateDirectory(skillPath);
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(skillPath, "SKILL.md"),
                "---\nname: payload-inspection\ndescription: Inspect retained JSON payloads.\n---\nInspect the full retained JSON cell, not its preview.\n");
            using KustoAgentToolScope scope = new(["load_skill", "read_skill_resource"]);
            AgentSkillsProvider inner = new(root, options: new AgentSkillsProviderOptions
            {
                DisableLoadSkillApproval = true,
                DisableReadSkillResourceApproval = true,
            });
            using KustoAgentSkillsProvider skills = new(inner, scope);
            using ScriptedChatClient client = new((messages, _, call) =>
            {
                if (call == 1)
                {
                    FunctionCallContent load = new("load-skill", "load_skill", new Dictionary<string, object?> { ["skillName"] = "payload-inspection" });
                    return ToolReply(load);
                }

                Assert.Contains(
                    messages.SelectMany(message => message.Contents).OfType<FunctionResultContent>(),
                    result => result.Result?.ToString()?.Contains("full retained JSON cell", StringComparison.Ordinal) == true);
                return Reply("The standard skill instructions were loaded.");
            });
            ChatClientAgent agent = KustoAgentFactory.CreateChatAgent(
                client, "Investigator", "Use reviewed skills.", scope, contextProvider: skills);

            await agent.RunAsync("Inspect the payload.");

            Assert.Equal(1, scope.ToolCallCount);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    /// <summary>
    /// Verifies a catalogue cannot overflow the approved context before the model is called.
    /// </summary>
    /// <returns>A task that completes after the catalogue is rejected.</returns>
    [Fact]
    public async Task OversizedSkillCatalogueIsWithheld()
    {
        using KustoAgentToolScope scope = new(["load_skill"], maximumOutputCharacters: 8);
        AgentInlineSkill skill = new("payload-inspection", "Inspect payloads.", "Bounded instructions.");
        using KustoAgentSkillsProvider skills = new(new AgentSkillsProvider(skill), scope);
        using ScriptedChatClient client = new((_, _, _) => Reply("unused"));
        ChatClientAgent agent = KustoAgentFactory.CreateChatAgent(
            client, "Investigator", "Use reviewed skills.", scope, contextProvider: skills);

        await Assert.ThrowsAsync<InvalidOperationException>(() => agent.RunAsync("Inspect evidence."));

        Assert.Equal(0, client.CallCount);
    }

    /// <summary>Verifies standard reviewed packages freeze through SDK parsing and expose only lazy read tools.</summary>
    /// <returns>A task that completes after a nested KQL resource is loaded without a model call.</returns>
    [Fact]
    public async Task ReviewedPortableSkillPreparesWithoutStartingAModelSession()
    {
        KustoAgentSkillPackage package = new("inspect-payload", new Dictionary<string, string>
        {
            ["SKILL.md"] = "---\nname: inspect-payload\ndescription: Inspect retained JSON payloads.\n---\nUse full retained values and bounded tools.\n",
            ["references/example.kql"] = "Events | take 1",
        });
        using KustoAgentSkillSource source = new([package]);
        using KustoAgentToolScope scope = new(["load_skill", "read_skill_resource"]);
        using KustoAgentSkillsProvider provider = new(
            new AgentSkillsProvider(
                source,
                options: new AgentSkillsProviderOptions
                {
                    DisableLoadSkillApproval = true,
                    DisableReadSkillResourceApproval = true,
                },
                ownsSource: false),
            scope);
        using ScriptedChatClient client = new((_, _, _) => Reply("No model call should occur."));
        ChatClientAgent role = KustoAgentFactory.CreateChatAgent(client, "Investigator", "Approved skills only.", scope);

        AIContext prepared = await provider.PrepareAsync(role);
        AIFunction resource = Assert.Single(prepared.Tools!.OfType<AIFunction>(), tool => tool.Name == "read_skill_resource");
        object? loaded = await resource.InvokeAsync(new AIFunctionArguments { ["skillName"] = "inspect-payload", ["resourceName"] = "references/example.kql" });

        Assert.Contains("Events | take 1", loaded?.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(prepared.Tools!, tool => tool.Name == "run_skill_script");
        Assert.Equal(0, client.CallCount);
    }

    private static FunctionCallContent CreateDelegation(AIFunction function, string input)
    {
        string parameterName = function.JsonSchema.GetProperty("properties").EnumerateObject().Single().Name;
        return new FunctionCallContent(
            $"{function.Name}-call",
            function.Name,
            new Dictionary<string, object?> { [parameterName] = input });
    }

    private static ChatResponse ToolReply(FunctionCallContent call)
    {
        return new ChatResponse(new ChatMessage(ChatRole.Assistant, [call]));
    }

    private static ChatResponse Reply(string text)
    {
        return new ChatResponse(new ChatMessage(ChatRole.Assistant, text));
    }

    /// <summary>Provides deterministic SDK responses without credentials or network access.</summary>
    /// <param name="respond">The scripted per-request response.</param>
    internal sealed class ScriptedChatClient(
        Func<IReadOnlyList<ChatMessage>, ChatOptions?, int, ChatResponse> respond) : IChatClient
    {
        /// <summary>Gets the number of provider requests.</summary>
        public int CallCount { get; private set; }

        /// <summary>Gets a value indicating whether the transport observed cancellation.</summary>
        public bool CancellationObserved { get; private set; }

        /// <inheritdoc />
        public void Dispose()
        {
        }

        /// <inheritdoc />
        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ChatResponse response = respond(messages.ToArray(), options, ++CallCount);
            CancellationObserved = cancellationToken.IsCancellationRequested;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(response);
        }

        /// <inheritdoc />
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            ChatResponse response = await GetResponseAsync(messages, options, cancellationToken);
            foreach (ChatMessage message in response.Messages)
            {
                yield return new ChatResponseUpdate(message.Role, message.Contents);
            }
        }

        /// <inheritdoc />
        public object? GetService(Type serviceType, object? serviceKey = null)
        {
            return serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;
        }
    }
}
