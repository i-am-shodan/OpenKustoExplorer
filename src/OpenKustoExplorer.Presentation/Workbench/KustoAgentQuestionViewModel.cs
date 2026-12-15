using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace OpenKustoExplorer.Presentation.Workbench;

/// <summary>Owns one pending question's suggested answers, custom text and explicit one-use submission.</summary>
public sealed class KustoAgentQuestionViewModel : ObservableObject
{
    private readonly Action<string> answer;
    private string? selectedOption;
    private string customAnswer = string.Empty;
    private bool isPending = true;

    /// <summary>Initializes a new instance of the <see cref="KustoAgentQuestionViewModel"/> class.</summary>
    /// <param name="question">The exact question being asked.</param>
    /// <param name="options">At most three suggested answers, without a preselected value.</param>
    /// <param name="answer">Completes only the originating question with the explicitly submitted answer.</param>
    public KustoAgentQuestionViewModel(string question, IReadOnlyList<string> options, Action<string> answer)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(question);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(answer);
        Question = question;
        Options = Array.AsReadOnly(options.ToArray());
        this.answer = answer;
        SubmitCommand = new RelayCommand(Submit, CanSubmit);
    }

    /// <summary>Gets the exact public question.</summary>
    public string Question { get; }

    /// <summary>Gets the bounded suggested answers in their original order.</summary>
    public IReadOnlyList<string> Options { get; }

    /// <summary>Gets or sets the selected suggested answer; selection alone never resumes work.</summary>
    public string? SelectedOption
    {
        get
        {
            return selectedOption;
        }

        set
        {
            if (SetProperty(ref selectedOption, value))
            {
                if (value is not null)
                {
                    SetProperty(ref customAnswer, string.Empty, nameof(CustomAnswer));
                }

                SubmitCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>Gets or sets a custom answer, independently of the chat composer.</summary>
    public string CustomAnswer
    {
        get
        {
            return customAnswer;
        }

        set
        {
            if (SetProperty(ref customAnswer, value))
            {
                if (!string.IsNullOrWhiteSpace(value))
                {
                    SetProperty(ref selectedOption, null, nameof(SelectedOption));
                }

                SubmitCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>Gets a value indicating whether this exact question can still receive an answer.</summary>
    public bool IsPending { get => isPending; private set => SetProperty(ref isPending, value); }

    /// <summary>Gets the explicit single-use answer submission command.</summary>
    public IRelayCommand SubmitCommand { get; }

    /// <summary>Deactivates the picker when answered, canceled or superseded.</summary>
    public void Complete()
    {
        IsPending = false;
        SubmitCommand.NotifyCanExecuteChanged();
    }

    private bool CanSubmit() => IsPending && CustomAnswer.Length <= 4_096
        && (!string.IsNullOrWhiteSpace(CustomAnswer) || (SelectedOption is not null && Options.Contains(SelectedOption, StringComparer.Ordinal)));

    private void Submit()
    {
        if (!CanSubmit())
        {
            return;
        }

        string response = string.IsNullOrWhiteSpace(CustomAnswer) ? SelectedOption! : CustomAnswer.Trim();
        Complete();
        answer(response);
    }
}
