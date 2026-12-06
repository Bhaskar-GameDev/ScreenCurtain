using System.Windows.Input;
using ScreenCurtain.Models;

namespace ScreenCurtain.ViewModels.Pages;

/// <summary>
/// One row in the program list or the keyword list of the Auto Rules page.
/// It shows a copy of the rule and writes every change straight back to the settings
/// (through the page, which finds the saved rule again by its id).
/// </summary>
public sealed class AutoRuleItemViewModel : ObservableObject
{
    private readonly AutoRulesPageViewModel _owner;
    private string _pattern;
    private bool _enabled;

    public AutoRuleItemViewModel(AutoRulesPageViewModel owner, AutoRule rule)
    {
        _owner = owner;
        Id = rule.Id;
        Kind = rule.Kind;
        _pattern = rule.Pattern ?? "";
        _enabled = rule.Enabled;
        RemoveCommand = new RelayCommand(() => _owner.RemoveRule(this));
    }

    /// <summary>Id of the saved rule this row belongs to.</summary>
    public string Id { get; }

    public AutoRuleKind Kind { get; }

    /// <summary>The program name or the title keyword. An empty text is refused (the old text comes back).</summary>
    public string Pattern
    {
        get => _pattern;
        set
        {
            string cleaned = AutoRulesPageViewModel.CleanPattern(Kind, value);

            // An empty rule would be meaningless, so keep the previous text in that case.
            if (cleaned.Length > 0 && cleaned != _pattern)
            {
                _pattern = cleaned;
                _owner.WriteRule(this);
            }

            OnPropertyChanged();
        }
    }

    /// <summary>The on/off switch of this one rule.</summary>
    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (_enabled == value)
            {
                return;
            }

            _enabled = value;
            _owner.WriteRule(this);
            OnPropertyChanged();
        }
    }

    public ICommand RemoveCommand { get; }
}

/// <summary>A one-click suggestion button on the Auto Rules page, for example "Gmail".</summary>
public sealed class RuleSuggestionViewModel : ObservableObject
{
    private bool _isMissing = true;

    public RuleSuggestionViewModel(AutoRulesPageViewModel owner, AutoRuleKind kind, string pattern, string hint)
    {
        Kind = kind;
        Pattern = pattern;
        Hint = hint;
        AddCommand = new RelayCommand(() => owner.AddSuggestion(this));
    }

    public AutoRuleKind Kind { get; }

    public string Pattern { get; }

    /// <summary>Text on the button.</summary>
    public string Label => "+ " + Pattern;

    /// <summary>Tooltip: what the rule will react to.</summary>
    public string Hint { get; }

    /// <summary>False once the rule is in the list (the button is then greyed out).</summary>
    public bool IsMissing
    {
        get => _isMissing;
        set => SetProperty(ref _isMissing, value);
    }

    public ICommand AddCommand { get; }
}
