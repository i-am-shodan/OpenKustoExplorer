using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenKustoExplorer.Application.Agents;

namespace OpenKustoExplorer.Presentation.Workbench;

/// <summary>Owns explicitly retained history selection/load/delete and fresh-session resume commands.</summary>
public sealed class KustoAgentHistoryViewModel : ObservableObject, IDisposable
{
    private readonly IKustoAgentHistory? service;
    private readonly Func<KustoAgentRunCheckpoint, CancellationToken, Task> resume;
    private readonly Func<string, CancellationToken, Task<bool>> approve;
    private readonly Func<bool> canResume;
    private KustoAgentRunSummary? selected;
    private KustoAgentRunCheckpoint? loaded;
    private bool isBusy;
    private string errorText = string.Empty;

    /// <summary>Initializes a new instance of the <see cref="KustoAgentHistoryViewModel"/> class.</summary>
    /// <param name="service">The current host-resolved owner's bounded history.</param>
    /// <param name="resume">Starts fresh roles after separate server-side recovery approval.</param>
    /// <param name="approve">Shows exact user deletion review.</param>
    /// <param name="canResume">Checks the parent workspace's current action/approval lifetime.</param>
    public KustoAgentHistoryViewModel(IKustoAgentHistory? service, Func<KustoAgentRunCheckpoint, CancellationToken, Task> resume, Func<string, CancellationToken, Task<bool>> approve, Func<bool>? canResume = null)
    {
        this.service = service;
        this.resume = resume;
        this.approve = approve;
        this.canResume = canResume ?? (() => true);
        RefreshCommand = new AsyncRelayCommand(RefreshAsync, () => IsAvailable && !IsBusy);
        LoadCommand = new AsyncRelayCommand(token => ManageAsync("load", token), () => Selected is not null && !IsBusy && this.canResume());
        DeleteCommand = new AsyncRelayCommand(token => ManageAsync("delete", token), () => Selected is not null && !IsBusy && this.canResume());
        ResumeCommand = new AsyncRelayCommand(token => ManageAsync("resume", token), () => loaded is not null && !IsBusy && loaded.RemainingActiveTime > TimeSpan.Zero && this.canResume());
    }

    /// <summary>Gets a value indicating whether this host provides opt-in owner history.</summary>
    public bool IsAvailable => service is not null;

    /// <summary>Gets the newest bounded owner run summaries.</summary>
    public ObservableCollection<KustoAgentRunSummary> Runs { get; } = [];

    /// <summary>Gets or sets the selected summary; selection alone loads or executes nothing.</summary>
    public KustoAgentRunSummary? Selected
    {
        get
        {
            return selected;
        }

        set
        {
            if (SetProperty(ref selected, value))
            {
                loaded = null;
                OnPropertyChanged(nameof(Preview));
                NotifyCommands();
            }
        }
    }

    /// <summary>Gets the public report and scope/budget preview, not hidden SDK reasoning.</summary>
    public string Preview => loaded is null
        ? string.Empty
        : $"{loaded.Request.Goal}\n{loaded.Request.ProviderKind}/{loaded.Request.Model}\n"
          + $"UTC {loaded.Request.Grant.StartUtc:O} to {loaded.Request.Grant.EndUtc:O}; remaining active time {loaded.RemainingActiveTime}; query reservations {loaded.QueryReservations}.\n\n"
          + loaded.Result.Report;

    /// <summary>Gets a value indicating whether a history action is active.</summary>
    public bool IsBusy { get => isBusy; private set => SetProperty(ref isBusy, value); }

    /// <summary>Gets the credential-free history action error.</summary>
    public string ErrorText { get => errorText; private set => SetProperty(ref errorText, value); }

    /// <summary>Gets the summary refresh command.</summary>
    public IAsyncRelayCommand RefreshCommand { get; }

    /// <summary>Gets the retained-evidence preview command; no execution occurs.</summary>
    public IAsyncRelayCommand LoadCommand { get; }

    /// <summary>Gets the explicitly reviewed deletion command.</summary>
    public IAsyncRelayCommand DeleteCommand { get; }

    /// <summary>Gets the explicit fresh-session resume command; the host revalidates original scope and budgets.</summary>
    public IAsyncRelayCommand ResumeCommand { get; }

    /// <summary>Rechecks command availability after a parent run/approval state change.</summary>
    public void NotifyAvailabilityChanged() => NotifyCommands();

    /// <inheritdoc />
    public void Dispose()
    {
        RefreshCommand.Cancel();
        LoadCommand.Cancel();
        DeleteCommand.Cancel();
        ResumeCommand.Cancel();
    }

    private async Task RefreshAsync(CancellationToken cancellationToken)
    {
        IsBusy = true;
        NotifyCommands();
        try
        {
            await ReloadAsync(cancellationToken);
        }
        catch (Exception)
        {
            ErrorText = "Retained run summaries could not be loaded for this owner.";
        }
        finally
        {
            IsBusy = false;
            NotifyCommands();
        }
    }

    private async Task ManageAsync(string action, CancellationToken cancellationToken)
    {
        KustoAgentRunSummary? item = Selected;
        if (item is null || service is null)
        {
            return;
        }

        IsBusy = true;
        ErrorText = string.Empty;
        NotifyCommands();
        try
        {
            switch (action)
            {
                case "load":
                    loaded = await service.LoadAsync(item.RunId, cancellationToken);
                    OnPropertyChanged(nameof(Preview));
                    break;
                case "delete":
                    if (await approve("Delete retained Agent evidence and checkpoints for '" + item.Goal + "'? Active runs cannot be deleted.", cancellationToken))
                    {
                        await service.DeleteAsync(item.RunId, cancellationToken);
                        loaded = null;
                        await ReloadAsync(cancellationToken);
                        OnPropertyChanged(nameof(Preview));
                    }

                    break;
                case "resume" when loaded is not null:
                    await resume(loaded, cancellationToken);
                    break;
                default:
                    break;
            }
        }
        catch (Exception)
        {
            ErrorText = "The retained run is unavailable, active, changed, canceled or exhausted. No prior action was automatically replayed.";
        }
        finally
        {
            IsBusy = false;
            NotifyCommands();
        }
    }

    private async Task ReloadAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<KustoAgentRunSummary> summaries = await service!.GetAsync(cancellationToken);
        Runs.Clear();
        foreach (KustoAgentRunSummary summary in summaries)
        {
            Runs.Add(summary);
        }
    }

    private void NotifyCommands()
    {
        RefreshCommand.NotifyCanExecuteChanged();
        LoadCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
        ResumeCommand.NotifyCanExecuteChanged();
    }
}
