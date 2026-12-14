using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using OpenKustoExplorer.Presentation.Workbench;

namespace OpenKustoExplorer.Desktop.Controls;

/// <summary>Hosts a pending question's choices and custom answer in the pinned conversation footer.</summary>
public sealed partial class KustoAgentQuestionView : UserControl
{
    /// <summary>Initializes a new instance of the <see cref="KustoAgentQuestionView"/> class.</summary>
    public KustoAgentQuestionView()
    {
        AvaloniaXamlLoader.Load(this);
        AddHandler(InputElement.KeyDownEvent, OnAnswerKeyDown, RoutingStrategies.Tunnel);
        AttachedToVisualTree += OnQuestionAttached;
    }

    private void OnQuestionAttached(object? sender, VisualTreeAttachmentEventArgs eventArguments) =>
        Dispatcher.UIThread.Post(FocusAnswer, DispatcherPriority.Background);

    private void FocusAnswer()
    {
        if (IsEffectivelyVisible && DataContext is KustoAgentQuestionViewModel { IsPending: true })
        {
            this.FindControl<TextBox>("CustomQuestionAnswer")?.Focus();
        }
    }

    private void OnAnswerKeyDown(object? sender, KeyEventArgs eventArguments)
    {
        if (eventArguments.Key == Key.Enter && !eventArguments.KeyModifiers.HasFlag(KeyModifiers.Shift)
            && DataContext is KustoAgentQuestionViewModel question && question.SubmitCommand.CanExecute(null))
        {
            eventArguments.Handled = true;
            question.SubmitCommand.Execute(null);
        }
    }
}
