using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenKustoExplorer.Application.Agents;
using OpenKustoExplorer.Application.Connections;
using OpenKustoExplorer.Application.Dashboards;
using OpenKustoExplorer.Graph;
using OpenKustoExplorer.Presentation.Workbench;

namespace OpenKustoExplorer.Desktop.Controls;

/// <summary>
/// Hosts the shared bounded Agent workflow and its local artifact review interactions.
/// </summary>
public sealed partial class KustoAgentRunView : UserControl
{
    private KustoAgentRunViewModel? observed;

    /// <summary>
    /// Initializes a new instance of the <see cref="KustoAgentRunView"/> class.
    /// </summary>
    public KustoAgentRunView()
    {
        AvaloniaXamlLoader.Load(this);
        this.FindControl<TextBox>("AgentComposer")?.AddHandler(InputElement.KeyDownEvent, OnComposerKeyDown, RoutingStrategies.Tunnel);
        DataContextChanged += OnAgentChanged;
        AttachedToVisualTree += (_, _) => ObserveAgent();
        DetachedFromVisualTree += (_, _) => StopObserving();
    }

    private void OnAgentChanged(object? sender, EventArgs eventArguments) => ObserveAgent();

    private void ObserveAgent()
    {
        StopObserving();
        observed = DataContext as KustoAgentRunViewModel;
        if (observed is not null)
        {
            observed.Messages.CollectionChanged += OnMessagesChanged;
            observed.PropertyChanged += OnAgentPropertyChanged;
        }
    }

    private void StopObserving()
    {
        if (observed is not null)
        {
            observed.Messages.CollectionChanged -= OnMessagesChanged;
            observed.PropertyChanged -= OnAgentPropertyChanged;
            observed = null;
        }
    }

    private void OnMessagesChanged(object? sender, NotifyCollectionChangedEventArgs eventArguments)
    {
        ScrollViewer? transcript = this.FindControl<ScrollViewer>("AgentTranscript");
        if (transcript is not null && transcript.Offset.Y + transcript.Viewport.Height >= transcript.Extent.Height - 48)
        {
            Dispatcher.UIThread.Post(transcript.ScrollToEnd, DispatcherPriority.Background);
        }
    }

    private void OnAgentPropertyChanged(object? sender, PropertyChangedEventArgs eventArguments)
    {
        if (eventArguments.PropertyName == nameof(KustoAgentRunViewModel.HasPendingApproval) && observed?.HasPendingApproval == true)
        {
            CollapseSettings();
            ScrollToEnd();
        }

        if (eventArguments.PropertyName == nameof(KustoAgentRunViewModel.HasPendingQuestion) && observed?.HasPendingQuestion == true)
        {
            CollapseSettings();
            ScrollToEnd();
        }

        if (eventArguments.PropertyName == nameof(KustoAgentRunViewModel.HasPendingQuestion) && observed?.HasPendingQuestion == false)
        {
            this.FindControl<TextBox>("AgentComposer")?.Focus();
        }
    }

    private void ScrollToEnd() => Dispatcher.UIThread.Post(() => this.FindControl<ScrollViewer>("AgentTranscript")?.ScrollToEnd(), DispatcherPriority.Background);

    private void CollapseSettings()
    {
        if (this.FindControl<Expander>("AgentSettingsPanel") is Expander settings)
        {
            settings.IsExpanded = false;
        }
    }

    private void OnJumpToActionClick(object? sender, RoutedEventArgs eventArguments) => ScrollToEnd();

    private void OnApproveClick(object? sender, RoutedEventArgs eventArguments)
    {
        if (sender is Control { DataContext: KustoAgentChatMessageViewModel { IsPending: true } } && DataContext is KustoAgentRunViewModel agent)
        {
            agent.ApproveCommand.Execute(null);
        }
    }

    private void OnDenyClick(object? sender, RoutedEventArgs eventArguments)
    {
        if (sender is Control { DataContext: KustoAgentChatMessageViewModel { IsPending: true } } && DataContext is KustoAgentRunViewModel agent)
        {
            agent.DenyCommand.Execute(null);
        }
    }

    private void OnComposerKeyDown(object? sender, KeyEventArgs eventArguments)
    {
        if (eventArguments.Key == Key.Enter && !eventArguments.KeyModifiers.HasFlag(KeyModifiers.Shift)
            && DataContext is KustoAgentRunViewModel agent && agent.SendCommand.CanExecute(null))
        {
            eventArguments.Handled = true;
            agent.SendCommand.Execute(null);
        }
    }

    private async void OnSaveConnectionClick(object? sender, RoutedEventArgs eventArguments)
    {
        if (DataContext is KustoAgentRunViewModel agent
            && sender is Control { DataContext: KustoClusterConnection connection }
            && agent.SaveConnectionCommand.CanExecute(connection))
        {
            await agent.SaveConnectionCommand.ExecuteAsync(connection);
        }
    }

    private void OnApplyQueryClick(object? sender, RoutedEventArgs eventArguments) => ApplyQuery(sender, append: false);

    private void OnAppendQueryClick(object? sender, RoutedEventArgs eventArguments) => ApplyQuery(sender, append: true);

    private void ApplyQuery(object? sender, bool append)
    {
        if (DataContext is KustoAgentRunViewModel agent && sender is Control { DataContext: KustoAgentQueryProposal proposal })
        {
            if (append)
            {
                agent.AppendQueryCommand.Execute(proposal);
            }
            else
            {
                agent.ApplyQueryCommand.Execute(proposal);
            }
        }
    }

    private void OnOpenQueryClick(object? sender, RoutedEventArgs eventArguments)
    {
        if (DataContext is KustoAgentRunViewModel agent && sender is Control { DataContext: KustoAgentQueryProposal proposal })
        {
            agent.OpenQueryCommand.Execute(proposal);
        }
    }

    private async void OnPublishGraphClick(object? sender, RoutedEventArgs eventArguments)
    {
        if (DataContext is KustoAgentRunViewModel agent
            && sender is Control { DataContext: GraphImportBatch draft }
            && agent.PublishGraphCommand.CanExecute(draft))
        {
            await agent.PublishGraphCommand.ExecuteAsync(draft);
        }
    }

    private async void OnPublishDashboardClick(object? sender, RoutedEventArgs eventArguments)
    {
        if (DataContext is KustoAgentRunViewModel agent
            && sender is Control { DataContext: KustoDashboard dashboard }
            && agent.PublishDashboardCommand.CanExecute(dashboard))
        {
            await agent.PublishDashboardCommand.ExecuteAsync(dashboard);
        }
    }
}
