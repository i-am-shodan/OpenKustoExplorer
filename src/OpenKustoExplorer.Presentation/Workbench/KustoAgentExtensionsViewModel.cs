using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenKustoExplorer.Application.Agents;

namespace OpenKustoExplorer.Presentation.Workbench;

/// <summary>Owns user-only extension import/review/enablement and distinct immutable per-run selections.</summary>
public sealed class KustoAgentExtensionsViewModel : ObservableObject, IDisposable
{
    private readonly IKustoAgentExtensionService? service;
    private readonly Func<string, CancellationToken, Task<bool>> approve;
    private KustoAgentExtensionItemViewModel? selected;
    private string definitionText = string.Empty;
    private string reviewText = string.Empty;
    private string errorText = string.Empty;
    private bool isBusy;
    private int viewIndex;
    private string packageName = "custom-skill";

    /// <summary>Initializes a new instance of the <see cref="KustoAgentExtensionsViewModel"/> class.</summary>
    /// <param name="service">The host/owner extension service, or null when unavailable.</param>
    /// <param name="approve">Shows separate exact-content user reviews; never model approval.</param>
    public KustoAgentExtensionsViewModel(IKustoAgentExtensionService? service, Func<string, CancellationToken, Task<bool>> approve)
    {
        this.service = service;
        this.approve = approve;
        RefreshCommand = new AsyncRelayCommand(RefreshAsync, () => IsAvailable && !IsBusy);
        ImportCommand = new AsyncRelayCommand(token => ManageAsync("import", token), () => IsAvailable && !IsBusy && !string.IsNullOrWhiteSpace(DefinitionText));
        TrustCommand = new AsyncRelayCommand(token => ManageAsync("trust", token), CanManage);
        InspectCommand = new AsyncRelayCommand(token => ManageAsync("inspect", token), CanManage);
        ToggleEnabledCommand = new AsyncRelayCommand(token => ManageAsync("enable", token), CanManage);
        RemoveCommand = new AsyncRelayCommand(token => ManageAsync("remove", token), CanManage);
        ExportCommand = new AsyncRelayCommand(token => ManageAsync("export", token), CanManage);
    }

    /// <summary>Gets a value indicating whether extension management is available.</summary>
    public bool IsAvailable => service is not null;

    /// <summary>Gets a value indicating whether locally installed executable startup is supported.</summary>
    public bool SupportsLocalProcesses => service?.SupportsLocalProcesses == true;

    /// <summary>Gets the separate MCP and Skills views.</summary>
    public IReadOnlyList<string> Views { get; } = ["MCP Servers", "Skills"];

    /// <summary>Gets or sets the current extension view.</summary>
    public int ViewIndex
    {
        get
        {
            return viewIndex;
        }

        set
        {
            if (SetProperty(ref viewIndex, value))
            {
                OnPropertyChanged(nameof(IsSkillView));
                RebuildVisible();
            }
        }
    }

    /// <summary>Gets all owner metadata and separate run selections.</summary>
    public ObservableCollection<KustoAgentExtensionItemViewModel> Items { get; } = [];

    /// <summary>Gets a value indicating whether portable skill import is the current view.</summary>
    public bool IsSkillView => ViewIndex == 1;

    /// <summary>Gets or sets the explicit standard package name matching its SKILL.md frontmatter.</summary>
    public string PackageName { get => packageName; set => SetProperty(ref packageName, value); }

    /// <summary>Gets the currently displayed extension kind.</summary>
    public ObservableCollection<KustoAgentExtensionItemViewModel> VisibleItems { get; } = [];

    /// <summary>Gets or sets the selected management item, without selecting it for a run.</summary>
    public KustoAgentExtensionItemViewModel? Selected
    {
        get
        {
            return selected;
        }

        set
        {
            if (SetProperty(ref selected, value))
            {
                ReviewText = value?.Info.Detail ?? string.Empty;
                OnPropertyChanged(nameof(HasSelection));
                NotifyCommands();
            }
        }
    }

    /// <summary>Gets a value indicating whether an extension is selected for management.</summary>
    public bool HasSelection => Selected is not null;

    /// <summary>Gets or sets explicit portable profile/package JSON for import or export.</summary>
    public string DefinitionText
    {
        get
        {
            return definitionText;
        }

        set
        {
            if (SetProperty(ref definitionText, value))
            {
                ImportCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>Gets bounded credential-free capability review text.</summary>
    public string ReviewText { get => reviewText; private set => SetProperty(ref reviewText, value); }

    /// <summary>Gets the sanitized management error.</summary>
    public string ErrorText { get => errorText; private set => SetProperty(ref errorText, value); }

    /// <summary>Gets a value indicating whether a user management action is in progress.</summary>
    public bool IsBusy { get => isBusy; private set => SetProperty(ref isBusy, value); }

    /// <summary>Gets the owner-catalogue refresh command.</summary>
    public IAsyncRelayCommand RefreshCommand { get; }

    /// <summary>Gets the disabled-definition import command.</summary>
    public IAsyncRelayCommand ImportCommand { get; }

    /// <summary>Gets the exact-definition/startup trust command.</summary>
    public IAsyncRelayCommand TrustCommand { get; }

    /// <summary>Gets the trusted capability-inspection command.</summary>
    public IAsyncRelayCommand InspectCommand { get; }

    /// <summary>Gets the independent enable/revoke command.</summary>
    public IAsyncRelayCommand ToggleEnabledCommand { get; }

    /// <summary>Gets the explicit remove/revoke command.</summary>
    public IAsyncRelayCommand RemoveCommand { get; }

    /// <summary>Gets the portable secret/trust-free export command.</summary>
    public IAsyncRelayCommand ExportCommand { get; }

    /// <summary>Captures selected enabled exact versions without changing owner enablement.</summary>
    /// <returns>The immutable per-run definition pins.</returns>
    public IReadOnlyList<KustoAgentExtensionSelection> CaptureSelections() => Items.Where(item => item.IsSelectedForRun && item.Info.IsEnabled)
        .Select(item => new KustoAgentExtensionSelection(item.Info.Id, item.Info.ContentHash)).ToArray();

    /// <summary>Captures all already trusted, reviewed and enabled definitions for a conversation.</summary>
    /// <param name="cancellationToken">Cancels owner metadata retrieval.</param>
    /// <returns>Exact definition pins without importing or granting new extension trust.</returns>
    public async Task<IReadOnlyList<KustoAgentExtensionSelection>> CaptureEnabledAsync(CancellationToken cancellationToken)
    {
        if (service is null)
        {
            return [];
        }

        IReadOnlyList<KustoAgentExtensionInfo> definitions = await service.GetAsync(cancellationToken);
        return definitions.Where(item => item.IsTrusted && item.IsReviewed && item.IsEnabled)
            .Take(16)
            .Select(item => new KustoAgentExtensionSelection(item.Id, item.ContentHash))
            .ToArray();
    }

    /// <summary>Imports only the exact user-selected bounded ZIP or single SKILL.md bytes.</summary>
    /// <param name="fileName">The selected file name, used only for the ZIP-versus-text format.</param>
    /// <param name="content">The selected bounded bytes, never an arbitrary filesystem path.</param>
    /// <param name="cancellationToken">Cancels disabled import.</param>
    /// <returns>A task that completes after import and catalogue reload.</returns>
    public async Task ImportSkillFileAsync(string fileName, ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default)
    {
        if (IsBusy || service is null)
        {
            return;
        }

        IsBusy = true;
        NotifyCommands();
        try
        {
            if (content.Length > 1024 * 1024)
            {
                throw new InvalidDataException("The selected skill file exceeds its import limit.");
            }

            KustoAgentSkillPackage package = fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                ? KustoAgentSkillPackage.ReadZip(PackageName, content)
                : new KustoAgentSkillPackage(PackageName, new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["SKILL.md"] = new System.Text.UTF8Encoding(false, true).GetString(content.Span),
                });
            await service.ImportSkillAsync(package, cancellationToken);
            ErrorText = string.Empty;
            await ReloadAsync(cancellationToken);
        }
        catch (Exception)
        {
            ReportImportFailure();
        }
        finally
        {
            IsBusy = false;
            NotifyCommands();
        }
    }

    /// <summary>Reports a bounded credential-free selected-file failure.</summary>
    public void ReportImportFailure() => ErrorText = "The selected skill could not be imported. Check its name, UTF-8 text, safe paths and package limits.";

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (IAsyncRelayCommand command in Commands())
        {
            command.Cancel();
        }
    }

    private static string DescribeTrust(KustoAgentExtensionInfo item) => item.Id.StartsWith("mcp/", StringComparison.Ordinal)
        ? "Trust this exact connector definition? A local stdio executable is third-party code running with your user permissions, not a sandbox; this does not grant data or invocation permission.\n\n"
        : "Trust this exact instruction/resource package? It cannot grant permissions or run scripts.\n\n";

    private bool CanManage() => IsAvailable && !IsBusy && Selected is not null;

    private async Task RefreshAsync(CancellationToken cancellationToken)
    {
        IsBusy = true;
        ErrorText = string.Empty;
        NotifyCommands();
        try
        {
            await ReloadAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            ErrorText = "Extension metadata refresh canceled.";
        }
        catch (Exception)
        {
            ErrorText = "Extension metadata could not be read. Check the current owner, host policy and storage.";
        }
        finally
        {
            IsBusy = false;
            NotifyCommands();
        }
    }

    private async Task ManageAsync(string action, CancellationToken cancellationToken)
    {
        KustoAgentExtensionInfo? item = Selected?.Info;
        IsBusy = true;
        ErrorText = string.Empty;
        NotifyCommands();
        try
        {
            await ApplyAsync(action, item, cancellationToken);
            await ReloadAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            ErrorText = "Extension action canceled.";
        }
        catch (Exception)
        {
            ErrorText = "The extension action was not applied. Review current hashes, host policy, capability limits and required trust.";
        }
        finally
        {
            IsBusy = false;
            NotifyCommands();
        }
    }

    private async Task ApplyAsync(string action, KustoAgentExtensionInfo? item, CancellationToken cancellationToken)
    {
        if (action == "import")
        {
            await service!.ImportAsync(ViewIndex == 1 ? "skill" : "mcp", DefinitionText, cancellationToken);
            return;
        }

        if (item is null)
        {
            return;
        }

        switch (action)
        {
            case "trust":
                string startup = DescribeTrust(item);
                if (await approve(startup + item.ContentHash + "\n" + item.Detail, cancellationToken))
                {
                    await service!.TrustAsync(item.Id, item.ContentHash, cancellationToken);
                }

                break;
            case "inspect":
                if (await approve("Inspect trusted capabilities now? A stdio connector starts its separately trusted installed executable. No server tool is invoked.\n\n" + item.Detail, cancellationToken))
                {
                    ReviewText = await service!.InspectAsync(item.Id, item.ContentHash, cancellationToken);
                }

                break;
            case "enable":
                if (!item.IsEnabled && !await approve("Enable this exact reviewed extension? For a connector, confirm the selected tools have been independently reviewed as read-only. Annotations do not prove server behavior; every call still requires separate consent.\n\n" + item.Detail, cancellationToken))
                {
                    return;
                }

                await service!.SetEnabledAsync(item.Id, item.ContentHash, !item.IsEnabled, cancellationToken);
                break;
            case "remove":
                if (await approve("Remove and revoke " + item.Name + "?", cancellationToken))
                {
                    await service!.RemoveAsync(item.Id, item.ContentHash, cancellationToken);
                }

                break;
            case "export":
                DefinitionText = await service!.ExportAsync(item.Id, cancellationToken);
                break;
            default:
                throw new InvalidOperationException("The management action is not supported.");
        }
    }

    private async Task ReloadAsync(CancellationToken cancellationToken)
    {
        string? previous = Selected?.Info.Id;
        IReadOnlyList<KustoAgentExtensionSelection> selectedForRun = CaptureSelections();
        IReadOnlyList<KustoAgentExtensionInfo> loaded = await service!.GetAsync(cancellationToken);
        Items.Clear();
        foreach (KustoAgentExtensionInfo info in loaded)
        {
            Items.Add(new KustoAgentExtensionItemViewModel(info)
            {
                IsSelectedForRun = selectedForRun.Any(selection => selection.Id == info.Id && selection.ContentHash == info.ContentHash && info.IsEnabled),
            });
        }

        RebuildVisible();
        Selected = VisibleItems.FirstOrDefault(item => item.Info.Id == previous);
    }

    private void RebuildVisible()
    {
        VisibleItems.Clear();
        foreach (KustoAgentExtensionItemViewModel item in Items.Where(item => item.IsSkill == (ViewIndex == 1)))
        {
            VisibleItems.Add(item);
        }

        Selected = null;
    }

    private IAsyncRelayCommand[] Commands() => [RefreshCommand, ImportCommand, TrustCommand, InspectCommand, ToggleEnabledCommand, RemoveCommand, ExportCommand];

    private void NotifyCommands()
    {
        foreach (IAsyncRelayCommand command in Commands())
        {
            command.NotifyCanExecuteChanged();
        }
    }
}
