namespace ExamShield.Contracts;

public enum Role { SuperAdmin, Examiner, Invigilator, Student }
public enum DeviceStatus { Ready, Attention, Offline, Prepared, Locked, Running, Released }
public enum ExamStatus { Draft, Scheduled, Prepared, Ready, Running, Completed, Released, Cancelled }
public enum QuestionType { SingleChoice, MultipleChoice, TrueFalse, ShortAnswer, Essay, Numeric }
public enum AttemptStatus { NotStarted, Waiting, InProgress, Review, Submitted, AutoSubmitted, SyncPending }
public enum AnswerSaveState { Unsaved, SavedLocally, SyncPending, MockServerConfirmed, Failed }
public enum IncidentSeverity { Information, Attention, Critical }
public enum CommandKind { Preflight, PrepareAndLock, Start, End, Release }

public sealed record User(
    Guid Id,
    string DisplayName,
    string Email,
    Role Role,
    bool IsActive = true,
    string? CandidateNumber = null);

public sealed record Permission(string Key, string Label, string Description);
public sealed record Institution(Guid Id, string Name, string ShortName, string TimeZone, string? LogoPath = null);
public sealed record Hall(Guid Id, string Name, string Building, int Capacity, bool IsArchived = false);

public sealed record Device(
    Guid Id,
    string Code,
    string Name,
    Guid HallId,
    DeviceStatus Status,
    DateTimeOffset LastSeen,
    string AgentVersion,
    string OperatingSystem,
    string? CandidateName = null,
    Guid? AssignedExamId = null);

public sealed record ReadinessCheck(string Label, bool Passed, string Detail);
public sealed record DevicePreflightResult(Guid DeviceId, bool Passed, IReadOnlyList<ReadinessCheck> Checks);
public sealed record DeviceCommand(Guid Id, CommandKind Kind, IReadOnlyList<Guid> DeviceIds, DateTimeOffset RequestedAt, Guid RequestedBy);
public sealed record DeviceCommandReceipt(Guid CommandId, Guid DeviceId, bool Acknowledged, string Message, DateTimeOffset At);

public sealed record Exam(
    Guid Id,
    string Code,
    string Title,
    string Subject,
    ExamStatus Status,
    DateTimeOffset StartsAt,
    TimeSpan Duration,
    int TotalMarks,
    Guid OwnerId,
    Guid? HallId = null,
    string Instructions = "Read every question carefully.");

public sealed record QuestionOption(Guid Id, string Text, bool IsCorrect, int Order);
public sealed record Question(
    Guid Id,
    string Stem,
    QuestionType Type,
    int Marks,
    string Subject,
    string Topic,
    string Difficulty,
    IReadOnlyList<QuestionOption> Options,
    string? Explanation = null,
    bool IsArchived = false,
    IReadOnlyList<string>? AcceptedAnswers = null,
    decimal? Tolerance = null);

public sealed record ExamQuestion(Guid ExamId, Guid QuestionId, int Order, int Marks);
public sealed record CandidateAssignment(Guid ExamId, Guid CandidateId, Guid? DeviceId, Guid HallId, bool IsCheckedIn = false);
public sealed record Answer(Guid QuestionId, IReadOnlyList<Guid> SelectedOptionIds, string? Text, AnswerSaveState SaveState, DateTimeOffset UpdatedAt, bool IsFlagged = false);
public sealed record CandidateAttempt(Guid Id, Guid ExamId, Guid CandidateId, AttemptStatus Status, DateTimeOffset? StartedAt, DateTimeOffset? SubmittedAt, IReadOnlyList<Answer> Answers);
public sealed record ExamSession(Guid Id, Guid ExamId, Guid HallId, ExamStatus Status, DateTimeOffset? StartedAt, DateTimeOffset? OfficialDeadline, int ConnectedCandidates);

public sealed record SecurityPolicy(
    Guid Id,
    string Name,
    bool RestrictClipboard,
    bool RestrictApplicationSwitching,
    bool CheckSecondDisplay,
    string NetworkAccess,
    IncidentSeverity DefaultSeverity,
    string RecoveryBehaviour,
    bool IsDefault = false);

public sealed record Incident(
    Guid Id,
    Guid SessionId,
    Guid? CandidateId,
    Guid? DeviceId,
    IncidentSeverity Severity,
    string Type,
    string Summary,
    DateTimeOffset OccurredAt,
    string Status,
    string? Note = null,
    bool IsSimulated = true);

public sealed record Notification(Guid Id, string Title, string Body, IncidentSeverity Severity, DateTimeOffset At, bool IsRead = false, string? Route = null);
public sealed record Announcement(Guid Id, string Title, string Body, DateTimeOffset PublishedAt, Guid AuthorId, Guid? ExamId = null, bool IsPublished = true);
public sealed record AuditEvent(Guid Id, string Actor, string Action, string Target, DateTimeOffset At, string Detail, bool IsSimulation = true);
public sealed record Result(Guid AttemptId, decimal Score, decimal Total, string Grade, bool IsReleased);
public sealed record SubmissionReceipt(Guid Id, Guid AttemptId, DateTimeOffset SubmittedAt, int ResponseCount, string Status, bool IsDemo = true);

public sealed record DashboardSnapshot(
    int TotalDevices,
    int ReadyDevices,
    int AttentionDevices,
    int OfflineDevices,
    int LockedDevices,
    IReadOnlyList<Exam> TodaysExams,
    IReadOnlyList<Incident> RecentIncidents);

public sealed record ReportPoint(string Label, decimal Value, string Detail);
public sealed record DemoLoginResult(bool Succeeded, User? User, string? Error);
