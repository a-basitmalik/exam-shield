namespace ExamShield.Student.Wpf.ViewModels;

public enum StudentScreen { Readiness, SignIn, Instructions, Waiting, ActiveExam, ConnectivityRecovery, Review, SubmissionResult, FatalError }

public sealed class StudentOption : ObservableObject
{
    private bool _isSelected;
    public required string Text { get; init; }
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }
}

public sealed class StudentQuestion : ObservableObject
{
    private string _response = string.Empty;
    private bool _isFlagged;
    public required int Number { get; init; }
    public required string Stem { get; init; }
    public required string Type { get; init; }
    public required int Marks { get; init; }
    public List<StudentOption> Options { get; init; } = [];
    public string Response { get => _response; set => Set(ref _response, value); }
    public bool IsFlagged { get => _isFlagged; set => Set(ref _isFlagged, value); }
    public bool IsAnswered => Options.Count > 0 ? Options.Any(option => option.IsSelected) : !string.IsNullOrWhiteSpace(Response);
}
