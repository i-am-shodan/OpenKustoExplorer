using System.Collections.Frozen;
using CommunityToolkit.Mvvm.ComponentModel;

namespace OpenKustoExplorer.Presentation.Workbench;

/// <summary>Represents a public conversation entry, including an inline action decision.</summary>
public sealed class KustoAgentChatMessageViewModel : ObservableObject
{
    private static readonly FrozenDictionary<string, (string Title, string Description)> Operations = new Dictionary<string, (string, string)>(StringComparer.Ordinal)
    {
        ["investigate"] = ("Delegating investigation", "An investigator is examining the goal with the available schemas, queries and evidence."),
        ["get_schema"] = ("Inspecting database schema", "Checking actual tables and column types before preparing a query."),
        ["get_targets"] = ("Checking investigation scope", "Reviewing the available databases and the currently approved UTC time window."),
        ["execute_query"] = ("Preparing a KQL query", "Validating the query and checking its scope and approval before execution."),
        ["read_evidence"] = ("Inspecting query results", "Reading retained query results to check findings against evidence from queries that actually ran."),
        ["process_evidence_cell"] = ("Examining a result value", "Inspecting a retained value or JSON field without running another query."),
        ["stage_dashboard"] = ("Preparing a dashboard draft", "Building a proposal from previewed queries. Nothing is published or scheduled by this step."),
        ["stage_graph"] = ("Preparing graph observations", "Mapping observed query rows into the working graph. The saved graph is unchanged."),
        ["use_context"] = ("Inspecting workspace context", "Reading the requested tab, result, conversation or graph context within its approved sharing scope."),
        ["ask_user"] = ("Clarifying the investigation", "Asking for the detail needed to choose the next step."),
        ["request_query_scope"] = ("Requesting table access", "Asking for approval to query an additional table with an exact event-time column."),
        ["request_time_window"] = ("Requesting a longer time range", "Asking for approval to search further back. Query and active-time budgets stay unchanged."),
        ["connect_cluster"] = ("Connecting database metadata", "Requesting access to a cluster's database catalogue. This does not execute queries or save a connection."),
        ["inspect_function"] = ("Inspecting a stored function", "Reading the actual function definition without executing it."),
        ["load_skill"] = ("Loading investigation guidance", "Reading a reviewed skill to guide the next steps. Skills do not grant permissions."),
        ["read_skill_resource"] = ("Reading skill reference material", "Loading a reviewed reference used by the investigator."),
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private bool isPending;
    private string outcome = string.Empty;
    private string text;

    /// <summary>Initializes a new instance of the <see cref="KustoAgentChatMessageViewModel"/> class.</summary>
    /// <param name="role">The user-visible speaker or activity label.</param>
    /// <param name="text">Public message content, never private model reasoning.</param>
    /// <param name="isPending">Whether this entry awaits an exact user decision.</param>
    public KustoAgentChatMessageViewModel(string role, string text, bool isPending = false)
    {
        Role = role;
        this.text = text;
        this.isPending = isPending;
    }

    /// <summary>Gets the user-visible speaker or activity label.</summary>
    public string Role { get; }

    /// <summary>Gets the retained public message content.</summary>
    public string Text
    {
        get
        {
            return text;
        }

        private set
        {
            if (SetProperty(ref text, value))
            {
                OnPropertyChanged(nameof(DisplayText));
                OnPropertyChanged(nameof(HasContext));
            }
        }
    }

    /// <summary>Gets a value indicating whether the message is from the user.</summary>
    public bool IsUser => Role == "You";

    /// <summary>Gets a value indicating whether this entry represents a guarded tool operation.</summary>
    public bool IsOperation => Role == "Tool";

    /// <summary>Gets a value indicating whether this entry is a plain public status update.</summary>
    public bool IsStatus => IsOperation || Role is "Status" or "Planning" or "Running" or "Review" or "Schema" or "Query" or "Evidence" or "Tools" or "Completed" or "Partial" or "Paused" or "Permissions";

    /// <summary>Gets a value indicating whether this entry is narrative Markdown rather than status or pending review text.</summary>
    public bool IsNarrative => !IsPending && !IsStatus;

    /// <summary>Gets a value indicating whether the entry has useful investigation context.</summary>
    public bool HasContext => IsOperation && Text.Contains('\n', StringComparison.Ordinal);

    /// <summary>Gets the conversation surface color, matching the existing Ask message bubbles.</summary>
    public string BackgroundHex => IsUser ? "#1F087A72" : "#14000000";

    /// <summary>Gets the concise human-readable speaker or operation title.</summary>
    public string Title => IsOperation
        ? DescribeOperation().Title
        : Role switch
        {
            "Planning" => "Planning the investigation",
            "Running" => "Investigation in progress",
            "Review" => "Reviewing the findings",
            "Schema" => "Schema inspected",
            "Query" => "Running an approved query",
            "Evidence" => "Query results retained",
            "Tools" => "Investigation tools ready",
            "Completed" => "Investigation complete",
            "Partial" => "Investigation incomplete",
            "Paused" => "Investigation paused",
            _ => Role,
        };

    /// <summary>Gets the Markdown body or the operation's public purpose.</summary>
    public string DisplayText
    {
        get
        {
            if (!IsOperation)
            {
                return Text;
            }

            string context = string.Join("\n", Text.Split('\n').Skip(1).Where(line => line.StartsWith("Goal:", StringComparison.Ordinal)
                || line.StartsWith("Clusters:", StringComparison.Ordinal) || line.StartsWith("Database:", StringComparison.Ordinal)
                || line.StartsWith("Task:", StringComparison.Ordinal) || line.StartsWith("Time range:", StringComparison.Ordinal)));
            return string.IsNullOrEmpty(context) ? DescribeOperation().Description : DescribeOperation().Description + "\n\n" + context;
        }
    }

    /// <summary>Gets the original operation name and explicitly bounded invocation context.</summary>
    public string Details => IsOperation ? Text : string.Empty;

    /// <summary>Gets a value indicating whether this entry requires a decision.</summary>
    public bool IsPending
    {
        get
        {
            return isPending;
        }

        private set
        {
            if (SetProperty(ref isPending, value))
            {
                OnPropertyChanged(nameof(IsUrlApproval));
                OnPropertyChanged(nameof(IsDetailedApproval));
                OnPropertyChanged(nameof(IsNarrative));
            }
        }
    }

    /// <summary>Gets a value indicating whether one exact URL is awaiting access approval.</summary>
    public bool IsUrlApproval => IsPending && Text.StartsWith("Please approve access to ", StringComparison.Ordinal);

    /// <summary>Gets a value indicating whether the full pending action needs a scrollable read-only review.</summary>
    public bool IsDetailedApproval => IsPending && !IsUrlApproval;

    /// <summary>Gets the recorded decision after an inline action completes.</summary>
    public string Outcome
    {
        get
        {
            return outcome;
        }

        private set
        {
            if (SetProperty(ref outcome, value))
            {
                OnPropertyChanged(nameof(HasOutcome));
                OnPropertyChanged(nameof(ShowInTranscript));
            }
        }
    }

    /// <summary>Gets a value indicating whether a real answer or action decision can be shown.</summary>
    public bool HasOutcome => !string.IsNullOrEmpty(Outcome);

    /// <summary>Gets a value indicating whether the entry belongs in history rather than the active pinned picker.</summary>
    public bool ShowInTranscript => Role != "Question" || HasOutcome;

    /// <summary>Completes a pending entry without removing it from the conversation.</summary>
    /// <param name="decision">The user-visible decision or cancellation status.</param>
    public void Complete(string decision)
    {
        Outcome = decision;
        IsPending = false;
    }

    /// <summary>Appends a bounded public narration fragment to the current response.</summary>
    /// <param name="delta">Public response text supplied by the provider.</param>
    public void Append(string delta)
    {
        if (Text.Length + delta.Length <= 65_536)
        {
            Text += delta;
        }
    }

    private (string Title, string Description) DescribeOperation()
    {
        int separator = Text.IndexOf('\n');
        string name = separator < 0 ? Text : Text[..separator];
        return Operations.TryGetValue(name, out (string Title, string Description) operation)
            ? operation
            : ("Using an extension tool", "Using a connected tool for this investigation within its approved scope.");
    }
}
