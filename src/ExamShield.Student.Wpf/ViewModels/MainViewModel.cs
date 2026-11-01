using System.Collections.ObjectModel;
using System.Windows.Threading;
using ExamShield.Contracts;

namespace ExamShield.Student.Wpf.ViewModels;

public sealed class MainViewModel : ObservableObject
{
    private readonly StudentAgentBridge _agentBridge;
    private readonly DispatcherTimer _timer;
    private StudentScreen _screen = StudentScreen.Readiness;
    private int _currentIndex;
    private readonly DemoCountdown _countdown = new(42 * 60 + 18);
    private string _candidateId = "024";
    private string _pin = string.Empty;
    private string _validationError = string.Empty;
    private string _saveState = "Mock server confirmed";
    private string _connectionState = "Online · demo";
    private bool _warningOpen;
    private bool _submitConfirmationOpen;
    private bool _helpOpen;
    private bool _isAutoSubmitted;
    private string _receiptId = "DEMO-PENDING";
    private string _readinessHeadline = "Checking local Device Agent…";
    private string _readinessDetail = "Waiting for bounded, local-only readiness evidence.";
    private string _readinessSource = "Unknown / disconnected";
    private string _readinessAgent = "Checking…";
    private bool _nativeRestrictedSessionVerified;
    private bool _canContinue;
    private bool _readinessBusy = true;
    private string _warningReason = "This editing action is disabled inside the exam application.";
    private string _warningEventReference = "No event reference";
    private readonly bool _requireVerified = string.Equals(Environment.GetEnvironmentVariable("EXAMSHIELD_REQUIRE_VERIFIED"), "1", StringComparison.Ordinal);

    public MainViewModel(StudentAgentBridge? agentBridge = null)
    {
        _agentBridge = agentBridge ?? new StudentAgentBridge();
        Questions = new ObservableCollection<StudentQuestion>(CreateQuestions());
        foreach (var question in Questions)
        {
            question.PropertyChanged += (_, _) => MarkSaved();
            foreach (var option in question.Options) option.PropertyChanged += (_, _) => MarkSaved();
        }

        ContinueCommand = new RelayCommand(_ => Screen = StudentScreen.SignIn, _ => CanContinue);
        RefreshReadinessCommand = new RelayCommand(_ => _ = RefreshReadinessAsync(), _ => !ReadinessBusy);
        SignInCommand = new RelayCommand(_ => SignIn());
        ShowInstructionsCommand = new RelayCommand(_ => Screen = StudentScreen.Instructions);
        AcknowledgeInstructionsCommand = new RelayCommand(_ => Screen = StudentScreen.Waiting);
        StartExamCommand = new RelayCommand(parameter => StartExam(parameter?.ToString() == "60"));
        NextCommand = new RelayCommand(_ => Move(1), _ => CurrentIndex < Questions.Count - 1);
        PreviousCommand = new RelayCommand(_ => Move(-1), _ => CurrentIndex > 0);
        GoToQuestionCommand = new RelayCommand(parameter => GoToQuestion(parameter as StudentQuestion));
        SelectOptionCommand = new RelayCommand(parameter => SelectOption(parameter as StudentOption));
        ToggleFlagCommand = new RelayCommand(_ => { CurrentQuestion.IsFlagged = !CurrentQuestion.IsFlagged; RefreshAttemptProperties(); });
        ClearAnswerCommand = new RelayCommand(_ => ClearAnswer());
        ShowWarningCommand = new RelayCommand(_ => WarningOpen = true);
        CloseWarningCommand = new RelayCommand(_ => WarningOpen = false);
        ShowRecoveryCommand = new RelayCommand(_ => ShowRecovery());
        ReconnectCommand = new RelayCommand(_ => Reconnect());
        ReviewCommand = new RelayCommand(_ => Screen = StudentScreen.Review);
        ResumeCommand = new RelayCommand(_ => Screen = StudentScreen.ActiveExam);
        AskSubmitCommand = new RelayCommand(_ => SubmitConfirmationOpen = true);
        CancelSubmitCommand = new RelayCommand(_ => SubmitConfirmationOpen = false);
        SubmitCommand = new RelayCommand(_ => Submit(false));
        ReturnToWelcomeCommand = new RelayCommand(_ => Reset());
        ToggleHelpCommand = new RelayCommand(_ => HelpOpen = !HelpOpen);
        FatalErrorCommand = new RelayCommand(_ => { HelpOpen = false; Screen = StudentScreen.FatalError; });
        RecoverFatalCommand = new RelayCommand(_ => Reset());

        _timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += TimerTick;
        _ = RefreshReadinessAsync();
    }

    public ObservableCollection<StudentQuestion> Questions { get; }
    public StudentScreen Screen { get => _screen; set { if (Set(ref _screen, value)) { Raise(nameof(IsExamContext)); Raise(nameof(IsActiveExam)); } } }
    public int CurrentIndex { get => _currentIndex; private set { if (Set(ref _currentIndex, value)) RefreshAttemptProperties(); } }
    public StudentQuestion CurrentQuestion => Questions[CurrentIndex];
    public string CandidateId { get => _candidateId; set => Set(ref _candidateId, value); }
    public string Pin { get => _pin; set => Set(ref _pin, value); }
    public string ValidationError { get => _validationError; private set => Set(ref _validationError, value); }
    public string TimerText => _countdown.Remaining.ToString(@"hh\:mm\:ss");
    public string SaveState { get => _saveState; private set => Set(ref _saveState, value); }
    public string ConnectionState { get => _connectionState; private set => Set(ref _connectionState, value); }
    public bool WarningOpen { get => _warningOpen; set => Set(ref _warningOpen, value); }
    public bool SubmitConfirmationOpen { get => _submitConfirmationOpen; set => Set(ref _submitConfirmationOpen, value); }
    public bool HelpOpen { get => _helpOpen; set => Set(ref _helpOpen, value); }
    public bool IsAutoSubmitted { get => _isAutoSubmitted; private set => Set(ref _isAutoSubmitted, value); }
    public string ReceiptId { get => _receiptId; private set => Set(ref _receiptId, value); }
    public string ReadinessHeadline { get => _readinessHeadline; private set => Set(ref _readinessHeadline, value); }
    public string ReadinessDetail { get => _readinessDetail; private set => Set(ref _readinessDetail, value); }
    public string ReadinessSource { get => _readinessSource; private set => Set(ref _readinessSource, value); }
    public string ReadinessAgent { get => _readinessAgent; private set => Set(ref _readinessAgent, value); }
    public bool NativeRestrictedSessionVerified { get => _nativeRestrictedSessionVerified; private set => Set(ref _nativeRestrictedSessionVerified, value); }
    public bool CanContinue { get => _canContinue; private set { if (Set(ref _canContinue, value)) { Raise(nameof(ContinueLabel)); ContinueCommand.RaiseCanExecuteChanged(); } } }
    public bool ReadinessBusy { get => _readinessBusy; private set { if (Set(ref _readinessBusy, value)) RefreshReadinessCommand.RaiseCanExecuteChanged(); } }
    public string ContinueLabel => NativeRestrictedSessionVerified ? "Continue to verified candidate sign-in  →" : "Continue in clearly labeled simulation mode  →";
    public string WarningReason { get => _warningReason; private set => Set(ref _warningReason, value); }
    public string WarningEventReference { get => _warningEventReference; private set => Set(ref _warningEventReference, value); }
    public bool IsExamContext => Screen is StudentScreen.ActiveExam or StudentScreen.ConnectivityRecovery or StudentScreen.Review;
    public bool IsActiveExam => Screen == StudentScreen.ActiveExam;
    public bool IsChoiceQuestion => CurrentQuestion.Options.Count > 0;
    public bool IsWrittenQuestion => !IsChoiceQuestion;
    public bool CanPrevious => CurrentIndex > 0;
    public bool CanNext => CurrentIndex < Questions.Count - 1;
    public int AnsweredCount => Questions.Count(question => question.IsAnswered);
    public int FlaggedCount => Questions.Count(question => question.IsFlagged);
    public int UnansweredCount => Questions.Count - AnsweredCount;
    public string FlagLabel => CurrentQuestion.IsFlagged ? "Remove flag" : "Flag for review";
    public string SubmissionTime => "01 Nov 2026 · 10:30 PKT";

    public RelayCommand ContinueCommand { get; }
    public RelayCommand RefreshReadinessCommand { get; }
    public RelayCommand SignInCommand { get; }
    public RelayCommand ShowInstructionsCommand { get; }
    public RelayCommand AcknowledgeInstructionsCommand { get; }
    public RelayCommand StartExamCommand { get; }
    public RelayCommand NextCommand { get; }
    public RelayCommand PreviousCommand { get; }
    public RelayCommand GoToQuestionCommand { get; }
    public RelayCommand SelectOptionCommand { get; }
    public RelayCommand ToggleFlagCommand { get; }
    public RelayCommand ClearAnswerCommand { get; }
    public RelayCommand ShowWarningCommand { get; }
    public RelayCommand CloseWarningCommand { get; }
    public RelayCommand ShowRecoveryCommand { get; }
    public RelayCommand ReconnectCommand { get; }
    public RelayCommand ReviewCommand { get; }
    public RelayCommand ResumeCommand { get; }
    public RelayCommand AskSubmitCommand { get; }
    public RelayCommand CancelSubmitCommand { get; }
    public RelayCommand SubmitCommand { get; }
    public RelayCommand ReturnToWelcomeCommand { get; }
    public RelayCommand ToggleHelpCommand { get; }
    public RelayCommand FatalErrorCommand { get; }
    public RelayCommand RecoverFatalCommand { get; }

    private void SignIn()
    {
        if (string.IsNullOrWhiteSpace(CandidateId) || string.IsNullOrWhiteSpace(Pin)) { ValidationError = "Enter candidate ID 024 and demo PIN 1234."; return; }
        if (CandidateId != "024" || Pin != "1234") { ValidationError = "Those demo credentials are not valid. Use 024 and 1234."; return; }
        ValidationError = string.Empty;
        Screen = StudentScreen.Instructions;
    }

    private void StartExam(bool sixtySecondDemo)
    {
        _countdown.Reset(sixtySecondDemo ? 60 : 42 * 60 + 18);
        Raise(nameof(TimerText));
        Screen = StudentScreen.ActiveExam;
        _timer.Start();
        if (NativeRestrictedSessionVerified) _ = _agentBridge.ReportStartedAsync();
    }

    private void TimerTick(object? sender, EventArgs e)
    {
        if (_countdown.IsExpired) { _timer.Stop(); Submit(true); return; }
        _countdown.Tick();
        Raise(nameof(TimerText));
        if (_countdown.RemainingSeconds is 600 or 300 or 60)
        {
            WarningOpen = true;
        }
        if (_countdown.IsExpired) { _timer.Stop(); Submit(true); }
    }

    private void Move(int delta)
    {
        var next = Math.Clamp(CurrentIndex + delta, 0, Questions.Count - 1);
        if (next != CurrentIndex) CurrentIndex = next;
    }

    private void GoToQuestion(StudentQuestion? question)
    {
        if (question is null) return;
        CurrentIndex = Questions.IndexOf(question);
        Screen = StudentScreen.ActiveExam;
    }

    private void SelectOption(StudentOption? option)
    {
        if (option is null) return;
        if (CurrentQuestion.Type == "Multiple select") option.IsSelected = !option.IsSelected;
        else
        {
            foreach (var item in CurrentQuestion.Options) item.IsSelected = ReferenceEquals(item, option);
        }
        MarkSaved();
    }

    private void ClearAnswer()
    {
        foreach (var option in CurrentQuestion.Options) option.IsSelected = false;
        CurrentQuestion.Response = string.Empty;
        MarkSaved();
    }

    private void MarkSaved()
    {
        if (ConnectionState.StartsWith("Offline", StringComparison.Ordinal)) SaveState = "Saved locally · sync pending";
        else SaveState = "Mock server confirmed";
        RefreshAttemptProperties();
    }

    private void ShowRecovery()
    {
        ConnectionState = "Offline · simulated";
        SaveState = "Saved locally · sync pending";
        Screen = StudentScreen.ConnectivityRecovery;
    }

    private void Reconnect()
    {
        ConnectionState = "Online · demo";
        SaveState = "Mock server confirmed";
        Screen = StudentScreen.ActiveExam;
    }

    private void Submit(bool automatic)
    {
        _timer.Stop();
        SubmitConfirmationOpen = false;
        IsAutoSubmitted = automatic;
        ReceiptId = automatic ? "DEMO-AUTO-024-1101" : "DEMO-SUB-024-1101";
        Screen = StudentScreen.SubmissionResult;
        if (NativeRestrictedSessionVerified) _ = _agentBridge.ReportStoppedAsync();
    }

    private void Reset()
    {
        _timer.Stop();
        foreach (var question in Questions) { question.Response = string.Empty; question.IsFlagged = false; foreach (var option in question.Options) option.IsSelected = false; }
        CurrentIndex = 0;
        CandidateId = "024"; Pin = string.Empty; ValidationError = string.Empty;
        ConnectionState = "Online · demo"; SaveState = "Mock server confirmed";
        WarningOpen = false; SubmitConfirmationOpen = false; HelpOpen = false;
        Screen = StudentScreen.Readiness;
        _ = RefreshReadinessAsync();
    }

    public void RecordRestrictedAction(string reason)
    {
        WarningReason = reason;
        WarningEventReference = $"APP-{DateTimeOffset.UtcNow:yyyyMMddHHmmss}-{Random.Shared.Next(1000, 9999)}";
        WarningOpen = true;
    }

    private async Task RefreshReadinessAsync()
    {
        ReadinessBusy = true;
        var status = await _agentBridge.InspectAsync();
        NativeRestrictedSessionVerified = status.RestrictedSessionVerified;
        ReadinessSource = status.Source;
        ReadinessAgent = status.AgentDetail;
        if (status.RestrictedSessionVerified)
        {
            ReadinessHeadline = status.Headline;
            ReadinessDetail = status.Detail;
            CanContinue = true;
        }
        else
        {
            ReadinessHeadline = _requireVerified ? "Verification required" : "Simulation Mode / Not Securely Locked";
            ReadinessDetail = status.Detail + (_requireVerified
                ? " This deployment requires verified evidence, so candidate sign-in remains disabled."
                : " This local Phase 1-compatible demo may continue, but it is not a secure exam.");
            CanContinue = !_requireVerified;
        }
        ReadinessBusy = false;
    }

    private void RefreshAttemptProperties()
    {
        Raise(nameof(CurrentQuestion)); Raise(nameof(IsChoiceQuestion)); Raise(nameof(IsWrittenQuestion)); Raise(nameof(CanPrevious)); Raise(nameof(CanNext));
        Raise(nameof(AnsweredCount)); Raise(nameof(FlaggedCount)); Raise(nameof(UnansweredCount)); Raise(nameof(FlagLabel));
        NextCommand.RaiseCanExecuteChanged(); PreviousCommand.RaiseCanExecuteChanged();
    }

    private static IEnumerable<StudentQuestion> CreateQuestions()
    {
        var questions = new List<StudentQuestion>
        {
            new() { Number = 1, Stem = "Which data structure follows the FIFO (First In, First Out) principle?", Type = "Single choice", Marks = 2, Options = [new(){Text="A. Stack"},new(){Text="B. Queue"},new(){Text="C. Tree"},new(){Text="D. Graph"}] },
            new() { Number = 2, Stem = "Select every operation whose average complexity is O(1) for a hash table.", Type = "Multiple select", Marks = 3, Options = [new(){Text="Insert"},new(){Text="Lookup"},new(){Text="Full sort"},new(){Text="Delete"}] },
            new() { Number = 3, Stem = "Explain one practical use of a priority queue.", Type = "Short answer", Marks = 5 },
            new() { Number = 4, Stem = "Compare adjacency lists and matrices for sparse graphs. Discuss time and space trade-offs.", Type = "Essay", Marks = 10 },
            new() { Number = 5, Stem = "A binary search tree always remains balanced after insertion.", Type = "True / False", Marks = 2, Options = [new(){Text="True"},new(){Text="False"}] },
            new() { Number = 6, Stem = "Describe how a stack can be used to evaluate expressions.", Type = "Short answer", Marks = 5 },
            new() { Number = 7, Stem = "Which traversal visits the root before its subtrees?", Type = "Single choice", Marks = 2, Options = [new(){Text="Preorder"},new(){Text="Inorder"},new(){Text="Postorder"},new(){Text="Level-only"}] },
            new() { Number = 8, Stem = "Discuss collision resolution strategies in hash tables.", Type = "Essay", Marks = 8 }
        };
        for (var number = 9; number <= 40; number++)
        {
            questions.Add(new StudentQuestion
            {
                Number = number,
                Stem = $"Practice item {number}: identify the most appropriate data-structure operation for the described scenario.",
                Type = "Single choice",
                Marks = 1,
                Options = [new(){Text="A. Insert"},new(){Text="B. Search"},new(){Text="C. Traverse"},new(){Text="D. Remove"}]
            });
        }
        return questions;
    }
}
