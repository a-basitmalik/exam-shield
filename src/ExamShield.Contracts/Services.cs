namespace ExamShield.Contracts;

public interface IClock { DateTimeOffset Now { get; } }

public interface IAuthenticationService
{
    Task<DemoLoginResult> SignInAsync(string identity, string secret, Role role, CancellationToken cancellationToken = default);
    Task SignOutAsync(CancellationToken cancellationToken = default);
}

public interface IUserService
{
    Task<IReadOnlyList<User>> GetUsersAsync(Role? role = null, CancellationToken cancellationToken = default);
    Task<User> SaveAsync(User user, CancellationToken cancellationToken = default);
    Task<bool> SetActiveAsync(Guid userId, bool active, CancellationToken cancellationToken = default);
}

public interface IDeviceService
{
    Task<IReadOnlyList<Device>> GetDevicesAsync(Guid? hallId = null, CancellationToken cancellationToken = default);
    Task<Device?> GetDeviceAsync(Guid id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DevicePreflightResult>> PreflightAsync(IReadOnlyCollection<Guid> deviceIds, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DeviceCommandReceipt>> ExecuteAsync(CommandKind command, IReadOnlyCollection<Guid> deviceIds, CancellationToken cancellationToken = default);
}

public interface IHallService
{
    Task<IReadOnlyList<Hall>> GetHallsAsync(CancellationToken cancellationToken = default);
    Task<Hall> SaveAsync(Hall hall, CancellationToken cancellationToken = default);
}

public interface IExamService
{
    Task<IReadOnlyList<Exam>> GetExamsAsync(CancellationToken cancellationToken = default);
    Task<Exam?> GetExamAsync(Guid id, CancellationToken cancellationToken = default);
    Task<Exam> SaveAsync(Exam exam, CancellationToken cancellationToken = default);
    Task<Exam> TransitionAsync(Guid examId, ExamStatus status, CancellationToken cancellationToken = default);
}

public interface IQuestionBankService
{
    Task<IReadOnlyList<Question>> SearchAsync(string? query = null, QuestionType? type = null, CancellationToken cancellationToken = default);
    Task<Question> SaveAsync(Question question, CancellationToken cancellationToken = default);
    Task<Question> DuplicateAsync(Guid id, CancellationToken cancellationToken = default);
}

public interface IAttemptService
{
    Task<CandidateAttempt> GetOrCreateAsync(Guid examId, Guid candidateId, CancellationToken cancellationToken = default);
    Task<CandidateAttempt> SaveAnswerAsync(Guid attemptId, Answer answer, CancellationToken cancellationToken = default);
    Task<SubmissionReceipt> SubmitAsync(Guid attemptId, bool automatic, CancellationToken cancellationToken = default);
}

public interface IIncidentService
{
    Task<IReadOnlyList<Incident>> GetAsync(Guid? sessionId = null, CancellationToken cancellationToken = default);
    Task<Incident> AddNoteAsync(Guid id, string note, CancellationToken cancellationToken = default);
    Task<Incident> SetStatusAsync(Guid id, string status, CancellationToken cancellationToken = default);
}

public interface INotificationService
{
    Task<IReadOnlyList<Notification>> GetAsync(CancellationToken cancellationToken = default);
    Task<Announcement> PublishAsync(Announcement announcement, CancellationToken cancellationToken = default);
}

public interface IReportingService
{
    Task<IReadOnlyList<ReportPoint>> GetCompletionAsync(Guid? examId = null, CancellationToken cancellationToken = default);
    Task<string> ExportCsvAsync(string report, CancellationToken cancellationToken = default);
}

public interface IDemoScenarioService
{
    Task ResetAsync(CancellationToken cancellationToken = default);
    Task<DashboardSnapshot> GetDashboardAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AuditEvent>> GetAuditAsync(CancellationToken cancellationToken = default);
}
