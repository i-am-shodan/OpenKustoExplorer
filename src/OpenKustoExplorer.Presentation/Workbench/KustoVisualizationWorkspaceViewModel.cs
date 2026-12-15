using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenKustoExplorer.Application.Assistance;
using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Application.Language;

namespace OpenKustoExplorer.Presentation.Workbench;

/// <summary>Owns visualization discovery, local chart selection and safe example loading.</summary>
public sealed class KustoVisualizationWorkspaceViewModel : ObservableObject
{
    private readonly Action<KustoVisualizationKind> render;
    private readonly Action<string, string> loadExample;
    private readonly Func<string, IReadOnlyList<KustoClassification>>? classify;
    private readonly Func<KustoResultTable, CancellationToken, Task<KustoCopilotReply>>? suggestVisualization;
    private readonly Action<KustoVisualization> applyVisualization;
    private readonly Dictionary<Guid, KustoVisualizationKind> documentChoices = [];
    private KustoVisualizationChoiceViewModel selectedChoice;
    private KustoResultTable? table;
    private KustoVisualizationViewModel? activeVisualization;
    private Guid? documentId;
    private bool isRunning;
    private bool isPickerVisible = true;
    private bool showExample;
    private string classifiedQuery = string.Empty;
    private IReadOnlyList<KustoClassification> exampleClassifications = [];
    private KustoVisualization? proposedVisualization;
    private KustoResultTable? proposedTable;
    private Guid? proposedDocument;
    private int requestVersion;
    private string suggestionText = string.Empty;

    /// <summary>Initializes a new instance of the <see cref="KustoVisualizationWorkspaceViewModel"/> class.</summary>
    /// <param name="render">Applies a chart to the current result without executing a query.</param>
    /// <param name="loadExample">Opens an editable example in a new document without execution.</param>
    /// <param name="classify">Optionally classifies the selected example without executing it.</param>
    /// <param name="suggestVisualization">Optionally requests a consented schema-only chart recommendation.</param>
    /// <param name="applyVisualization">Applies reviewed render roles to the same already-loaded result.</param>
    public KustoVisualizationWorkspaceViewModel(
        Action<KustoVisualizationKind> render,
        Action<string, string> loadExample,
        Func<string, IReadOnlyList<KustoClassification>>? classify = null,
        Func<KustoResultTable, CancellationToken, Task<KustoCopilotReply>>? suggestVisualization = null,
        Action<KustoVisualization>? applyVisualization = null)
    {
        ArgumentNullException.ThrowIfNull(render);
        ArgumentNullException.ThrowIfNull(loadExample);
        this.render = render;
        this.loadExample = loadExample;
        this.classify = classify;
        this.suggestVisualization = suggestVisualization;
        this.applyVisualization = applyVisualization ?? (instructions => render(instructions.Kind));
        Choices = KustoVisualizationChoiceViewModel.CreateAll(SelectKind);
        selectedChoice = Choices[0];
        selectedChoice.IsSelected = true;
        ApplyChartCommand = new RelayCommand(() => this.render(SelectedChoice.Kind), () => CanApplyChart);
        OpenExampleCommand = new RelayCommand(() => this.loadExample(SelectedChoice.Label + " example", SelectedChoice.ExampleQuery));
        ToggleExampleCommand = new RelayCommand(() => ShowExample = !ShowExample);
        ChangeVisualizationCommand = new RelayCommand(() => IsPickerVisible = true, () => activeVisualization is not null);
        SuggestChartCommand = new AsyncRelayCommand(SuggestChartAsync, () => table is { Rows.Count: > 0 } && documentId is not null && !isRunning && this.suggestVisualization is not null);
        ApplySuggestionCommand = new RelayCommand(ApplySuggestion, () => CanApplySuggestion);
        CancelSuggestionCommand = new RelayCommand(InvalidateSuggestion);
        RefreshCompatibility();
    }

    /// <summary>Gets every inline visualization, including those incompatible with the active result.</summary>
    public ReadOnlyCollection<KustoVisualizationChoiceViewModel> Choices { get; }

    /// <summary>Gets or sets the chart currently being browsed.</summary>
    public KustoVisualizationChoiceViewModel SelectedChoice
    {
        get
        {
            return selectedChoice;
        }

        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (!Choices.Contains(value))
            {
                return;
            }

            KustoVisualizationChoiceViewModel previous = selectedChoice;
            if (SetProperty(ref selectedChoice, value))
            {
                previous.IsSelected = false;
                value.IsSelected = true;
                if (documentId is Guid owner)
                {
                    documentChoices[owner] = value.Kind;
                }

                NotifySelection();
            }
        }
    }

    /// <summary>Gets a value indicating whether the chosen chart can be applied locally.</summary>
    public bool CanApplyChart => table is { Rows.Count: > 0 } && !isRunning && SelectedChoice.UnavailableReason is null;

    /// <summary>Gets the current compatibility message without replacing the active chart.</summary>
    public string CompatibilityText => SelectedChoice.UnavailableReason ?? (table is { Rows.Count: 0 } ? "The result contains no rows." : string.Empty);

    /// <summary>Gets the selected example query.</summary>
    public string ExampleQuery => SelectedChoice.ExampleQuery;

    /// <summary>Gets the cached semantic classifications for the selected example.</summary>
    public IReadOnlyList<KustoClassification> ExampleClassifications => exampleClassifications;

    /// <summary>Gets a value indicating whether the visualization picker is expanded.</summary>
    public bool IsPickerVisible
    {
        get
        {
            return isPickerVisible;
        }

        private set
        {
            if (SetProperty(ref isPickerVisible, value) && !value)
            {
                ShowExample = false;
            }
        }
    }

    /// <summary>Gets the reviewed chart proposal, if it still belongs to the active result.</summary>
    public KustoVisualization? ProposedVisualization => proposedVisualization;

    /// <summary>Gets the provider explanation or consent/compatibility error.</summary>
    public string SuggestionText
    {
        get => suggestionText;
        private set => SetProperty(ref suggestionText, value);
    }

    /// <summary>Gets the exact proposed chart and column roles for review.</summary>
    public string SuggestionDetails => proposedVisualization is { } proposal
        ? $"{KustoVisualizationCatalog.Find(proposal.Kind)?.Label} | X: {proposal.XColumn ?? "automatic"} | Y: {string.Join(", ", proposal.YColumns)} | Series: {string.Join(", ", proposal.SeriesColumns)}"
        : string.Empty;

    /// <summary>Gets a value indicating whether the proposal still targets the current result.</summary>
    public bool CanApplySuggestion => proposedVisualization is not null && !isRunning
        && documentId == proposedDocument && ReferenceEquals(table, proposedTable)
        && table is not null && KustoVisualizationRoleResolver.GetUnavailableReason(table.Columns, proposedVisualization) is null;

    /// <summary>Gets or sets a value indicating whether the example query is expanded.</summary>
    public bool ShowExample
    {
        get => showExample;
        set => SetProperty(ref showExample, value);
    }

    /// <summary>Gets the explicit command that applies the chosen chart to already-loaded data.</summary>
    public IRelayCommand ApplyChartCommand { get; }

    /// <summary>Gets the command that opens a new example tab without running it.</summary>
    public IRelayCommand OpenExampleCommand { get; }

    /// <summary>Gets the command that shows or hides example KQL.</summary>
    public IRelayCommand ToggleExampleCommand { get; }

    /// <summary>Gets the command that reopens the picker without changing the active visualization.</summary>
    public IRelayCommand ChangeVisualizationCommand { get; }

    /// <summary>Gets the command that requests a reviewable schema-only recommendation.</summary>
    public IAsyncRelayCommand SuggestChartCommand { get; }

    /// <summary>Gets the command that applies a reviewed recommendation without execution.</summary>
    public IRelayCommand ApplySuggestionCommand { get; }

    /// <summary>Gets the command that cancels and discards a chart recommendation.</summary>
    public IRelayCommand CancelSuggestionCommand { get; }

    /// <summary>Updates the owning document and its result without triggering execution or rendering.</summary>
    /// <param name="owner">The active document, if any.</param>
    /// <param name="result">The original active result table.</param>
    /// <param name="visualization">The already-rendered chart, if any.</param>
    /// <param name="running">Whether the active document is executing a query.</param>
    public void Update(Guid? owner, KustoResultTable? result, KustoVisualizationViewModel? visualization, bool running)
    {
        bool changedOwner = documentId != owner;
        bool changedResult = !ReferenceEquals(table, result);
        bool changedVisualization = !ReferenceEquals(activeVisualization, visualization);
        if (changedOwner || changedResult || running)
        {
            InvalidateSuggestion();
        }

        documentId = owner;
        table = result;
        activeVisualization = visualization;
        isRunning = running;
        if (changedOwner || changedResult || changedVisualization)
        {
            IsPickerVisible = visualization is null;
        }

        KustoVisualizationKind kind = visualization?.Kind ?? KustoVisualizationKind.TimeChart;
        if (visualization is null && owner is Guid identifier && documentChoices.TryGetValue(identifier, out KustoVisualizationKind retained))
        {
            kind = retained;
        }

        if (changedOwner || (changedVisualization && visualization is not null))
        {
            SelectedChoice = Choices.First(choice => choice.Kind == kind);
            ShowExample = false;
        }

        RefreshCompatibility();
        ChangeVisualizationCommand.NotifyCanExecuteChanged();
    }

    private async Task SuggestChartAsync(CancellationToken cancellationToken)
    {
        if (documentId is not Guid owner || table is not { Rows.Count: > 0 } source || suggestVisualization is null)
        {
            return;
        }

        int version = ++requestVersion;
        proposedVisualization = null;
        SuggestionText = "Requesting a chart suggestion...";
        NotifySuggestion();
        try
        {
            KustoCopilotReply reply = await suggestVisualization(source, cancellationToken);
            if (IsCurrentRequest(version, owner, source) && !cancellationToken.IsCancellationRequested)
            {
                AcceptSuggestion(reply, owner, source);
            }
        }
        catch (OperationCanceledException)
        {
            if (IsCurrentRequest(version, owner, source))
            {
                SuggestionText = "Chart suggestion canceled.";
            }
        }
        catch (Exception exception)
        {
            if (IsCurrentRequest(version, owner, source))
            {
                SuggestionText = exception.Message;
            }
        }
        finally
        {
            NotifySuggestion();
        }
    }

    private bool IsCurrentRequest(int version, Guid owner, KustoResultTable source) => version == requestVersion
        && documentId == owner && ReferenceEquals(table, source) && !isRunning;

    private void AcceptSuggestion(KustoCopilotReply reply, Guid owner, KustoResultTable source)
    {
        SuggestionText = reply.Message;
        if (reply.ProposedVisualization is not KustoVisualization proposal || reply.ProposedQuery is not null || reply.ProposedCypher is not null)
        {
            return;
        }

        string? reason = KustoVisualizationRoleResolver.GetUnavailableReason(source.Columns, proposal);
        if (reason is not null)
        {
            SuggestionText = reason;
            return;
        }

        proposedVisualization = proposal;
        proposedDocument = owner;
        proposedTable = source;
    }

    private void ApplySuggestion()
    {
        if (CanApplySuggestion && proposedVisualization is KustoVisualization proposal)
        {
            applyVisualization(proposal);
            proposedVisualization = null;
            NotifySuggestion();
        }
    }

    private void InvalidateSuggestion()
    {
        requestVersion++;
        SuggestChartCommand.Cancel();
        proposedVisualization = null;
        proposedTable = null;
        proposedDocument = null;
        SuggestionText = string.Empty;
        NotifySuggestion();
    }

    private void NotifySuggestion()
    {
        OnPropertyChanged(nameof(ProposedVisualization));
        OnPropertyChanged(nameof(SuggestionDetails));
        OnPropertyChanged(nameof(CanApplySuggestion));
        ApplySuggestionCommand.NotifyCanExecuteChanged();
    }

    private void SelectKind(KustoVisualizationKind kind) => SelectedChoice = Choices.First(choice => choice.Kind == kind);

    private void RefreshCompatibility()
    {
        foreach (KustoVisualizationChoiceViewModel choice in Choices)
        {
            choice.UpdateCompatibility(table);
        }

        NotifySelection();
    }

    private void NotifySelection()
    {
        if (!string.Equals(classifiedQuery, ExampleQuery, StringComparison.Ordinal))
        {
            classifiedQuery = ExampleQuery;
            exampleClassifications = classify?.Invoke(ExampleQuery) ?? [];
        }

        OnPropertyChanged(nameof(CanApplyChart));
        OnPropertyChanged(nameof(CompatibilityText));
        OnPropertyChanged(nameof(ExampleQuery));
        OnPropertyChanged(nameof(ExampleClassifications));
        ApplyChartCommand.NotifyCanExecuteChanged();
        SuggestChartCommand.NotifyCanExecuteChanged();
    }
}
