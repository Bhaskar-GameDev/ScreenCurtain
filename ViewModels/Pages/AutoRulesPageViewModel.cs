using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using ScreenCurtain.Models;
using ScreenCurtain.Services;

namespace ScreenCurtain.ViewModels.Pages;

/// <summary>
/// The "Auto Rules" page: programs and window-title keywords that drop the curtain by
/// themselves, the idle timer and the share reminder.
/// </summary>
public sealed class AutoRulesPageViewModel : PageViewModel
{
    private string _newProgramText = "";
    private string _newKeywordText = "";
    private string? _selectedRunningProgram;
    private string _programMessage = "";
    private string _keywordMessage = "";
    private string _foregroundText = "Window in front: unknown";
    private string _matchText = "Matching rule: none";
    private bool _listening;

    public AutoRulesPageViewModel(AppServices services)
        : base(services, "Auto Rules", "\uE945")
    {
        ProgramRules = new ObservableCollection<AutoRuleItemViewModel>();
        KeywordRules = new ObservableCollection<AutoRuleItemViewModel>();
        RunningPrograms = new ObservableCollection<string>();

        Suggestions = new ObservableCollection<RuleSuggestionViewModel>
        {
            new(this, AutoRuleKind.TitleKeyword, "WhatsApp", "Any window with \"WhatsApp\" in its title: the WhatsApp app and WhatsApp Web."),
            new(this, AutoRuleKind.TitleKeyword, "Gmail", "Any window with \"Gmail\" in its title."),
            new(this, AutoRuleKind.TitleKeyword, "Incognito", "Private windows of Google Chrome."),
            new(this, AutoRuleKind.TitleKeyword, "InPrivate", "Private windows of Microsoft Edge."),
            new(this, AutoRuleKind.TitleKeyword, "Bank", "Any window with \"Bank\" in its title, such as online banking pages.")
        };

        AddProgramCommand = new RelayCommand(AddProgram);
        AddKeywordCommand = new RelayCommand(AddKeyword);
        RefreshRunningCommand = new RelayCommand(RefreshRunningPrograms);

        // The settings store already exists while pages are constructed, so the lists can be filled now.
        RebuildRules();
    }

    // ------------------------------------------------------------------ lists

    public ObservableCollection<AutoRuleItemViewModel> ProgramRules { get; }

    public ObservableCollection<AutoRuleItemViewModel> KeywordRules { get; }

    /// <summary>Programs that have a window open right now (for the "pick a running program" box).</summary>
    public ObservableCollection<string> RunningPrograms { get; }

    public ObservableCollection<RuleSuggestionViewModel> Suggestions { get; }

    public bool HasNoProgramRules => ProgramRules.Count == 0;

    public bool HasNoKeywordRules => KeywordRules.Count == 0;

    public ICommand AddProgramCommand { get; }

    public ICommand AddKeywordCommand { get; }

    public ICommand RefreshRunningCommand { get; }

    // ------------------------------------------------------------------ switches and numbers

    /// <summary>Master switch of the automatic rules.</summary>
    public bool AutoRulesEnabled
    {
        get => Settings.AutoRules.Enabled;
        set
        {
            // An unchanged value must not be applied again: every Commit makes the whole app
            // re-apply the rules (and would drop or lift the curtain for no reason).
            if (Settings.AutoRules.Enabled == value)
            {
                return;
            }

            Settings.AutoRules.Enabled = value;
            Commit(SettingsSection.AutoRules);
            UpdateStatus();
        }
    }

    public bool LiftWhenLeaving
    {
        get => Settings.AutoRules.LiftWhenLeaving;
        set
        {
            if (Settings.AutoRules.LiftWhenLeaving == value)
            {
                return; // unchanged: do not make everything re-apply the rules
            }

            Settings.AutoRules.LiftWhenLeaving = value;
            Commit(SettingsSection.AutoRules);
        }
    }

    /// <summary>Seconds to wait before the curtain lifts again (slider, steps of half a second).</summary>
    public double LiftDelaySeconds
    {
        get => Settings.AutoRules.LiftDelaySeconds;
        set
        {
            if (double.IsNaN(value))
            {
                return;
            }

            double rounded = Math.Clamp(Math.Round(value * 2, MidpointRounding.AwayFromZero) / 2, 0, 60);
            if (Math.Abs(rounded - Settings.AutoRules.LiftDelaySeconds) < 0.001)
            {
                return;
            }

            Settings.AutoRules.LiftDelaySeconds = rounded;
            Commit(SettingsSection.AutoRules);
            OnPropertyChanged(nameof(LiftDelayText));
        }
    }

    public string LiftDelayText
    {
        get
        {
            double seconds = Settings.AutoRules.LiftDelaySeconds;
            if (seconds < 0.25)
            {
                return "Lift right away";
            }

            return Math.Abs(seconds - 1) < 0.001 ? "Wait 1 second" : $"Wait {seconds:0.#} seconds";
        }
    }

    public bool IdleEnabled
    {
        get => Settings.Idle.Enabled;
        set
        {
            if (Settings.Idle.Enabled == value)
            {
                return; // unchanged: leave the idle timer alone
            }

            Settings.Idle.Enabled = value;
            Commit(SettingsSection.Idle);
        }
    }

    /// <summary>Minutes without keyboard or mouse before the idle curtain drops (slider, whole minutes).</summary>
    public double IdleMinutes
    {
        get => Settings.Idle.Minutes;
        set
        {
            if (double.IsNaN(value))
            {
                return;
            }

            double rounded = Math.Clamp(Math.Round(value, MidpointRounding.AwayFromZero), 1, 600);
            if (Math.Abs(rounded - Settings.Idle.Minutes) < 0.001)
            {
                return;
            }

            Settings.Idle.Minutes = rounded;
            Commit(SettingsSection.Idle);
            OnPropertyChanged(nameof(IdleMinutesText));
        }
    }

    public string IdleMinutesText
    {
        get
        {
            double minutes = Settings.Idle.Minutes;
            return Math.Abs(minutes - 1) < 0.001 ? "After 1 minute" : $"After {minutes:0.#} minutes";
        }
    }

    public bool ShareReminderEnabled
    {
        get => Settings.ShareReminder.Enabled;
        set
        {
            if (Settings.ShareReminder.Enabled == value)
            {
                return; // unchanged: leave the reminder alone
            }

            Settings.ShareReminder.Enabled = value;
            Commit(SettingsSection.ShareReminder);
        }
    }

    /// <summary>True while the master "Armed" switch is off: the page then shows a warning.</summary>
    public bool IsDisarmed
    {
        get
        {
            try
            {
                return !Services.Engine.IsArmed;
            }
            catch (Exception)
            {
                return !Settings.Armed;
            }
        }
    }

    // ------------------------------------------------------------------ the "add" rows

    /// <summary>Text typed into the "program name" box.</summary>
    public string NewProgramText
    {
        get => _newProgramText;
        set
        {
            if (SetProperty(ref _newProgramText, value ?? ""))
            {
                ProgramMessage = "";
            }
        }
    }

    /// <summary>Program picked from the list of running programs: its name is copied into the text box.</summary>
    public string? SelectedRunningProgram
    {
        get => _selectedRunningProgram;
        set
        {
            if (SetProperty(ref _selectedRunningProgram, value) && !string.IsNullOrWhiteSpace(value))
            {
                NewProgramText = value;
            }
        }
    }

    public string NewKeywordText
    {
        get => _newKeywordText;
        set
        {
            if (SetProperty(ref _newKeywordText, value ?? ""))
            {
                KeywordMessage = "";
            }
        }
    }

    /// <summary>Short hint under the program "add" row, e.g. "Already in the list". Empty = hidden.</summary>
    public string ProgramMessage
    {
        get => _programMessage;
        private set => SetProperty(ref _programMessage, value);
    }

    public string KeywordMessage
    {
        get => _keywordMessage;
        private set => SetProperty(ref _keywordMessage, value);
    }

    // ------------------------------------------------------------------ status lines

    public string ForegroundText
    {
        get => _foregroundText;
        private set => SetProperty(ref _foregroundText, value);
    }

    public string MatchText
    {
        get => _matchText;
        private set => SetProperty(ref _matchText, value);
    }

    // ------------------------------------------------------------------ page life cycle

    protected override void OnActivated()
    {
        RebuildRules();
        RefreshRunningPrograms();
        StartListening();
        UpdateStatus();
        OnPropertyChanged(string.Empty);
    }

    protected override void OnDeactivated()
    {
        StopListening();
    }

    protected override void OnSettingsChangedElsewhere(SettingsSection section)
    {
        // A profile or a reset can replace the whole rule list.
        if (section == SettingsSection.All || section == SettingsSection.AutoRules)
        {
            RebuildRules();
        }

        base.OnSettingsChangedElsewhere(section);

        if (IsActive)
        {
            UpdateStatus();
        }
    }

    /// <summary>The status lines are only kept up to date while the page is on screen.</summary>
    private void StartListening()
    {
        if (_listening)
        {
            return;
        }

        try
        {
            Services.AutoRules.Changed += OnAutoRulesChanged;
            Services.Engine.StateChanged += OnEngineStateChanged;
            _listening = true;
        }
        catch (Exception ex)
        {
            Log.Error("Auto Rules page: could not start watching the rule status.", ex);
        }
    }

    private void StopListening()
    {
        if (!_listening)
        {
            return;
        }

        _listening = false;
        try
        {
            Services.AutoRules.Changed -= OnAutoRulesChanged;
            Services.Engine.StateChanged -= OnEngineStateChanged;
        }
        catch (Exception ex)
        {
            Log.Error("Auto Rules page: could not stop watching the rule status.", ex);
        }
    }

    private void OnAutoRulesChanged(object? sender, EventArgs e) => UpdateStatus();

    private void OnEngineStateChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(IsDisarmed));
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        try
        {
            ForegroundWindowInfo? foreground = Services.AutoRules.Foreground;
            AutoRule? match = Services.AutoRules.ActiveMatch;

            if (foreground is null)
            {
                // Say why nothing is being watched, when we know the reason.
                string reason = !Settings.AutoRules.Enabled ? " (automatic rules are switched off)"
                    : IsDisarmed ? " (ScreenCurtain is disarmed)"
                    : "";
                ForegroundText = "Window in front: unknown" + reason;
            }
            else
            {
                string program = string.IsNullOrWhiteSpace(foreground.ProgramName) ? "unknown program" : foreground.ProgramName;
                ForegroundText = string.IsNullOrWhiteSpace(foreground.Title)
                    ? $"Window in front: {program}"
                    : $"Window in front: {program} - {foreground.Title}";
            }

            if (match is null)
            {
                MatchText = "Matching rule: none";
            }
            else
            {
                string kind = match.Kind == AutoRuleKind.Program ? "program" : "title keyword";
                MatchText = $"Matching rule: {kind} \"{match.Pattern}\"";
            }
        }
        catch (Exception ex)
        {
            Log.Error("Auto Rules page: could not read the rule status.", ex);
            ForegroundText = "Window in front: unknown";
            MatchText = "Matching rule: none";
        }
    }

    // ------------------------------------------------------------------ building the lists

    /// <summary>Fills both lists again from the saved settings.</summary>
    private void RebuildRules()
    {
        try
        {
            ProgramRules.Clear();
            KeywordRules.Clear();

            foreach (AutoRule rule in Settings.AutoRules.Rules.ToList())
            {
                if (rule is null)
                {
                    continue;
                }

                var item = new AutoRuleItemViewModel(this, rule);
                if (rule.Kind == AutoRuleKind.Program)
                {
                    ProgramRules.Add(item);
                }
                else
                {
                    KeywordRules.Add(item);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error("Auto Rules page: could not list the rules.", ex);
        }

        AfterListChanged();
    }

    private void AfterListChanged()
    {
        OnPropertyChanged(nameof(HasNoProgramRules));
        OnPropertyChanged(nameof(HasNoKeywordRules));

        foreach (RuleSuggestionViewModel suggestion in Suggestions)
        {
            suggestion.IsMissing = !RuleExists(suggestion.Kind, suggestion.Pattern);
        }
    }

    private void RefreshRunningPrograms()
    {
        try
        {
            IReadOnlyList<string> names = Services.AutoRules.GetRunningProgramNames();

            List<string> sorted = names
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Select(n => n.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();

            RunningPrograms.Clear();
            foreach (string name in sorted)
            {
                RunningPrograms.Add(name);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Auto Rules page: could not list the running programs.", ex);
        }

        // Clearing the list also clears the selection in the box.
        _selectedRunningProgram = null;
        OnPropertyChanged(nameof(SelectedRunningProgram));
    }

    // ------------------------------------------------------------------ adding, changing, removing

    /// <summary>
    /// Tidies up what the user typed. For programs, "C:\Apps\WhatsApp.exe" becomes "WhatsApp",
    /// because rules compare against the program name without folder and without ".exe".
    /// </summary>
    internal static string CleanPattern(AutoRuleKind kind, string? text)
    {
        string cleaned = (text ?? "").Trim();

        if (kind == AutoRuleKind.Program)
        {
            cleaned = cleaned.Trim('"').Trim();

            int slash = cleaned.LastIndexOfAny(new[] { '\\', '/' });
            if (slash >= 0)
            {
                cleaned = cleaned.Substring(slash + 1);
            }

            if (cleaned.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                cleaned = cleaned.Substring(0, cleaned.Length - 4);
            }

            cleaned = cleaned.Trim();
        }

        return cleaned;
    }

    private bool RuleExists(AutoRuleKind kind, string pattern)
    {
        try
        {
            return Settings.AutoRules.Rules.Any(r =>
                r is not null &&
                r.Kind == kind &&
                string.Equals((r.Pattern ?? "").Trim(), pattern, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Adds a rule and returns null, or returns the reason why it was not added.</summary>
    private string? TryAddRule(AutoRuleKind kind, string? text)
    {
        string pattern = CleanPattern(kind, text);
        if (pattern.Length == 0)
        {
            return kind == AutoRuleKind.Program
                ? "Type a program name or pick a running program first."
                : "Type a word or phrase first.";
        }

        if (RuleExists(kind, pattern))
        {
            return $"\"{pattern}\" is already in the list.";
        }

        try
        {
            var rule = new AutoRule { Kind = kind, Pattern = pattern, Enabled = true };
            Settings.AutoRules.Rules.Add(rule);

            var item = new AutoRuleItemViewModel(this, rule);
            if (kind == AutoRuleKind.Program)
            {
                ProgramRules.Add(item);
            }
            else
            {
                KeywordRules.Add(item);
            }

            Services.Settings.NotifyChanged(SettingsSection.AutoRules, this);
            AfterListChanged();
            return null;
        }
        catch (Exception ex)
        {
            Log.Error("Auto Rules page: could not add the rule.", ex);
            return "The rule could not be added.";
        }
    }

    private void AddProgram()
    {
        // Use what was typed; if the box is empty, use the program picked from the list.
        string text = string.IsNullOrWhiteSpace(NewProgramText) ? (SelectedRunningProgram ?? "") : NewProgramText;

        string? problem = TryAddRule(AutoRuleKind.Program, text);
        if (problem is null)
        {
            NewProgramText = "";
            _selectedRunningProgram = null;
            OnPropertyChanged(nameof(SelectedRunningProgram));
        }

        ProgramMessage = problem ?? "";
    }

    private void AddKeyword()
    {
        string? problem = TryAddRule(AutoRuleKind.TitleKeyword, NewKeywordText);
        if (problem is null)
        {
            NewKeywordText = "";
        }

        KeywordMessage = problem ?? "";
    }

    /// <summary>Called by a suggestion button: adds its rule unless it is already there.</summary>
    internal void AddSuggestion(RuleSuggestionViewModel suggestion)
    {
        string? problem = TryAddRule(suggestion.Kind, suggestion.Pattern);

        if (suggestion.Kind == AutoRuleKind.Program)
        {
            ProgramMessage = problem ?? "";
        }
        else
        {
            KeywordMessage = problem ?? "";
        }
    }

    /// <summary>Called by a row after its text or its switch changed: copies the row into the saved rule.</summary>
    internal void WriteRule(AutoRuleItemViewModel item)
    {
        try
        {
            AutoRule? rule = Settings.AutoRules.Rules.FirstOrDefault(r => r is not null && r.Id == item.Id);
            if (rule is null)
            {
                // The saved list was replaced behind our back (profile, reset): show what is really there.
                RebuildRules();
                return;
            }

            rule.Pattern = item.Pattern;
            rule.Enabled = item.Enabled;
            Services.Settings.NotifyChanged(SettingsSection.AutoRules, this);
            AfterListChanged();
        }
        catch (Exception ex)
        {
            Log.Error("Auto Rules page: could not change the rule.", ex);
        }
    }

    /// <summary>Called by the remove button of a row.</summary>
    internal void RemoveRule(AutoRuleItemViewModel item)
    {
        try
        {
            Settings.AutoRules.Rules.RemoveAll(r => r is null || r.Id == item.Id);
            ProgramRules.Remove(item);
            KeywordRules.Remove(item);
            Services.Settings.NotifyChanged(SettingsSection.AutoRules, this);
            AfterListChanged();
        }
        catch (Exception ex)
        {
            Log.Error("Auto Rules page: could not remove the rule.", ex);
        }
    }
}
