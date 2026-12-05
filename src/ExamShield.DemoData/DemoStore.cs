using System.Text;
using ExamShield.Contracts;

namespace ExamShield.DemoData;

/// <summary>
/// Circuit/process-local deterministic Phase 1 store. Every operation is asynchronous so a
/// future HTTP/WebSocket implementation can replace it without changing consuming view models.
/// No operation in this type controls a real computer or persists to a production server.
/// </summary>
public sealed class DemoStore :
    IAuthenticationService,
    IUserService,
    IDeviceService,
    IHallService,
    IExamService,
    IQuestionBankService,
    IAttemptService,
    IIncidentService,
    INotificationService,
    IReportingService,
    IDemoScenarioService
{
    private readonly IClock _clock;
    private readonly object _sync = new();
    private List<User> _users = [];
    private List<Hall> _halls = [];
    private List<Device> _devices = [];
    private List<Exam> _exams = [];
    private List<Question> _questions = [];
    private List<Incident> _incidents = [];
    private List<Notification> _notifications = [];
    private readonly List<Announcement> _announcements = [];
    private readonly List<AuditEvent> _audit = [];
    private readonly Dictionary<Guid, CandidateAttempt> _attempts = [];

    public DemoStore(IClock clock)
    {
        _clock = clock;
        Seed();
    }

    public User? CurrentUser { get; private set; }
    public event Action? Changed;

    // The staff portal uses this identity for its remaining simulation-only views.
    public void SetStaffContext(User user) => CurrentUser = user;

    private void Seed()
    {
        lock (_sync)
        {
            _users = DemoSeed.Users().ToList();
            _halls = DemoSeed.Halls().ToList();
            _devices = DemoSeed.Devices(_clock.Now).ToList();
            _exams = DemoSeed.Exams(_clock.Now).ToList();
            _questions = DemoSeed.Questions().ToList();
            _incidents = DemoSeed.Incidents(_clock.Now).ToList();
            _notifications = DemoSeed.Notifications(_clock.Now).ToList();
            _announcements.Clear();
            _audit.Clear();
            _attempts.Clear();
            CurrentUser = null;
            AddAudit("Demo system", "Seeded", "Phase 1 state", "Restored deterministic demo fixtures.");
        }
    }

    private void AddAudit(string actor, string action, string target, string detail) =>
        _audit.Insert(0, new AuditEvent(Guid.NewGuid(), actor, action, target, _clock.Now, detail));

    private void RaiseChanged() => Changed?.Invoke();
    private static Task<T> Done<T>(T value) => Task.FromResult(value);

    public Task<DemoLoginResult> SignInAsync(string identity, string secret, Role role, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(identity) || string.IsNullOrWhiteSpace(secret))
            return Done(new DemoLoginResult(false, null, "Enter your demo email and password."));
        if (!string.Equals(secret, "demo123", StringComparison.Ordinal))
            return Done(new DemoLoginResult(false, null, "That demo password is not valid. Use demo123."));

        CurrentUser = _users.FirstOrDefault(user => user.Role == role && user.IsActive);
        if (CurrentUser is null)
            return Done(new DemoLoginResult(false, null, "No active demo account is available for that role."));
        AddAudit(CurrentUser.DisplayName, "Signed in", role.ToString(), "Mock authentication only; no security token was issued.");
        RaiseChanged();
        return Done(new DemoLoginResult(true, CurrentUser, null));
    }

    public Task SignOutAsync(CancellationToken cancellationToken = default)
    {
        if (CurrentUser is not null) AddAudit(CurrentUser.DisplayName, "Signed out", "Demo session", "Local circuit session ended.");
        CurrentUser = null;
        RaiseChanged();
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<User>> GetUsersAsync(Role? role = null, CancellationToken cancellationToken = default) =>
        Done<IReadOnlyList<User>>(_users.Where(user => role is null || user.Role == role).OrderBy(user => user.DisplayName).ToArray());

    public Task<User> SaveAsync(User user, CancellationToken cancellationToken = default)
    {
        var index = _users.FindIndex(item => item.Id == user.Id);
        if (index >= 0) _users[index] = user; else _users.Add(user);
        AddAudit(CurrentUser?.DisplayName ?? "Demo operator", index >= 0 ? "Updated user" : "Created user", user.DisplayName, $"Role: {user.Role}.");
        RaiseChanged();
        return Done(user);
    }

    public Task<bool> SetActiveAsync(Guid userId, bool active, CancellationToken cancellationToken = default)
    {
        var index = _users.FindIndex(item => item.Id == userId);
        if (index < 0) return Done(false);
        _users[index] = _users[index] with { IsActive = active };
        AddAudit(CurrentUser?.DisplayName ?? "Demo operator", active ? "Activated" : "Deactivated", _users[index].DisplayName, "Demo user state changed.");
        RaiseChanged();
        return Done(true);
    }

    public Task<IReadOnlyList<Device>> GetDevicesAsync(Guid? hallId = null, CancellationToken cancellationToken = default) =>
        Done<IReadOnlyList<Device>>(_devices.Where(device => hallId is null || device.HallId == hallId).OrderBy(device => device.Code).ToArray());

    public Task<Device?> GetDeviceAsync(Guid id, CancellationToken cancellationToken = default) =>
        Done(_devices.FirstOrDefault(device => device.Id == id));

    public Task<IReadOnlyList<DevicePreflightResult>> PreflightAsync(IReadOnlyCollection<Guid> deviceIds, CancellationToken cancellationToken = default)
    {
        var results = deviceIds.Select(id =>
        {
            var device = _devices.First(item => item.Id == id);
            var forcedFailure = device.Code is "PC-06" or "PC-18";
            var available = device.Status is DeviceStatus.Ready or DeviceStatus.Released;
            var checks = new List<ReadinessCheck>
            {
                new("Device online", device.Status != DeviceStatus.Offline, device.Status == DeviceStatus.Offline ? "No recent demo heartbeat." : "Recent demo heartbeat received."),
                new("Exam client", available, available ? "Mock client is ready." : $"Current state is {device.Status}."),
                new("Display policy", !forcedFailure, forcedFailure ? "Simulated second-display review required." : "Simulated display check passed.")
            };
            return new DevicePreflightResult(id, checks.All(check => check.Passed), checks);
        }).ToArray();
        AddAudit(CurrentUser?.DisplayName ?? "Demo operator", "Ran preflight", $"{deviceIds.Count} devices", $"{results.Count(result => !result.Passed)} simulated prerequisite failures.");
        RaiseChanged();
        return Done<IReadOnlyList<DevicePreflightResult>>(results);
    }

    public Task<IReadOnlyList<DeviceCommandReceipt>> ExecuteAsync(CommandKind command, IReadOnlyCollection<Guid> deviceIds, CancellationToken cancellationToken = default)
    {
        var commandId = Guid.NewGuid();
        var receipts = new List<DeviceCommandReceipt>();
        foreach (var id in deviceIds)
        {
            var index = _devices.FindIndex(device => device.Id == id);
            if (index < 0) continue;
            var device = _devices[index];
            var allowed = device.Status != DeviceStatus.Offline && !(command == CommandKind.PrepareAndLock && device.Status == DeviceStatus.Attention);
            var next = command switch
            {
                CommandKind.PrepareAndLock => DeviceStatus.Locked,
                CommandKind.Start => DeviceStatus.Running,
                CommandKind.End => DeviceStatus.Prepared,
                CommandKind.Release => DeviceStatus.Released,
                _ => device.Status
            };
            if (allowed) _devices[index] = device with { Status = next, LastSeen = _clock.Now };
            receipts.Add(new DeviceCommandReceipt(commandId, id, allowed, allowed ? $"Simulated {command} acknowledged." : "Demo command not acknowledged for this device.", _clock.Now));
        }
        AddAudit(CurrentUser?.DisplayName ?? "Demo operator", $"Simulated {command}", $"{deviceIds.Count} devices", $"{receipts.Count(receipt => receipt.Acknowledged)} acknowledged; no OS policy was enforced.");
        RaiseChanged();
        return Done<IReadOnlyList<DeviceCommandReceipt>>(receipts);
    }

    public Task<IReadOnlyList<Hall>> GetHallsAsync(CancellationToken cancellationToken = default) =>
        Done<IReadOnlyList<Hall>>(_halls.OrderBy(hall => hall.Name).ToArray());

    public Task<Hall> SaveAsync(Hall hall, CancellationToken cancellationToken = default)
    {
        if (hall.Capacity <= 0) throw new ArgumentOutOfRangeException(nameof(hall), "Capacity must be greater than zero.");
        var index = _halls.FindIndex(item => item.Id == hall.Id);
        if (index >= 0) _halls[index] = hall; else _halls.Add(hall);
        AddAudit(CurrentUser?.DisplayName ?? "Demo operator", index >= 0 ? "Updated hall" : "Added hall", hall.Name, $"Capacity {hall.Capacity}.");
        RaiseChanged();
        return Done(hall);
    }

    public Task<IReadOnlyList<Exam>> GetExamsAsync(CancellationToken cancellationToken = default) =>
        Done<IReadOnlyList<Exam>>(_exams.OrderBy(exam => exam.StartsAt).ToArray());

    public Task<Exam?> GetExamAsync(Guid id, CancellationToken cancellationToken = default) => Done(_exams.FirstOrDefault(exam => exam.Id == id));

    public Task<Exam> SaveAsync(Exam exam, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(exam.Title)) throw new ArgumentException("Exam title is required.", nameof(exam));
        if (exam.Duration <= TimeSpan.Zero) throw new ArgumentException("Duration must be greater than zero.", nameof(exam));
        var index = _exams.FindIndex(item => item.Id == exam.Id);
        if (index >= 0) _exams[index] = exam; else _exams.Add(exam);
        AddAudit(CurrentUser?.DisplayName ?? "Demo examiner", index >= 0 ? "Updated exam" : "Created exam", exam.Title, $"Status: {exam.Status}.");
        RaiseChanged();
        return Done(exam);
    }

    public Task<Exam> TransitionAsync(Guid examId, ExamStatus status, CancellationToken cancellationToken = default)
    {
        var index = _exams.FindIndex(exam => exam.Id == examId);
        if (index < 0) throw new KeyNotFoundException("Demo exam was not found.");
        _exams[index] = _exams[index] with { Status = status };
        AddAudit(CurrentUser?.DisplayName ?? "Demo operator", "Changed exam state", _exams[index].Title, $"Mock lifecycle transitioned to {status}.");
        RaiseChanged();
        return Done(_exams[index]);
    }

    public Task<IReadOnlyList<Question>> SearchAsync(string? query = null, QuestionType? type = null, CancellationToken cancellationToken = default)
    {
        var normalized = query?.Trim();
        var result = _questions.Where(question =>
                !question.IsArchived &&
                (type is null || question.Type == type) &&
                (string.IsNullOrEmpty(normalized) || question.Stem.Contains(normalized, StringComparison.OrdinalIgnoreCase) || question.Topic.Contains(normalized, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(question => question.Subject).ThenBy(question => question.Topic).ToArray();
        return Done<IReadOnlyList<Question>>(result);
    }

    public Task<Question> SaveAsync(Question question, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(question.Stem)) throw new ArgumentException("Question text is required.", nameof(question));
        if (question.Marks <= 0) throw new ArgumentException("Marks must be greater than zero.", nameof(question));
        if (question.Type is QuestionType.SingleChoice or QuestionType.MultipleChoice && question.Options.Count < 2)
            throw new ArgumentException("Choice questions require at least two options.", nameof(question));
        var index = _questions.FindIndex(item => item.Id == question.Id);
        if (index >= 0) _questions[index] = question; else _questions.Add(question);
        AddAudit(CurrentUser?.DisplayName ?? "Demo examiner", index >= 0 ? "Updated question" : "Created question", question.Topic, $"{question.Type}, {question.Marks} marks.");
        RaiseChanged();
        return Done(question);
    }

    public Task<Question> DuplicateAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var source = _questions.First(question => question.Id == id);
        var duplicate = source with { Id = Guid.NewGuid(), Stem = $"{source.Stem} (Copy)" };
        _questions.Add(duplicate);
        AddAudit(CurrentUser?.DisplayName ?? "Demo examiner", "Duplicated question", source.Topic, duplicate.Id.ToString());
        RaiseChanged();
        return Done(duplicate);
    }

    public Task<CandidateAttempt> GetOrCreateAsync(Guid examId, Guid candidateId, CancellationToken cancellationToken = default)
    {
        var attempt = _attempts.Values.FirstOrDefault(item => item.ExamId == examId && item.CandidateId == candidateId);
        if (attempt is null)
        {
            attempt = new CandidateAttempt(Guid.NewGuid(), examId, candidateId, AttemptStatus.InProgress, _clock.Now, null, []);
            _attempts.Add(attempt.Id, attempt);
        }
        return Done(attempt);
    }

    public Task<CandidateAttempt> SaveAnswerAsync(Guid attemptId, Answer answer, CancellationToken cancellationToken = default)
    {
        var attempt = _attempts[attemptId];
        var answers = attempt.Answers.Where(item => item.QuestionId != answer.QuestionId).Append(answer with { UpdatedAt = _clock.Now }).ToArray();
        attempt = attempt with { Answers = answers };
        _attempts[attemptId] = attempt;
        RaiseChanged();
        return Done(attempt);
    }

    public Task<SubmissionReceipt> SubmitAsync(Guid attemptId, bool automatic, CancellationToken cancellationToken = default)
    {
        var attempt = _attempts[attemptId] with { Status = automatic ? AttemptStatus.AutoSubmitted : AttemptStatus.Submitted, SubmittedAt = _clock.Now };
        _attempts[attemptId] = attempt;
        var receipt = new SubmissionReceipt(Guid.NewGuid(), attemptId, _clock.Now, attempt.Answers.Count, automatic ? "DEMO · Auto-submitted" : "DEMO · Submitted");
        AddAudit("Demo candidate", automatic ? "Auto-submitted" : "Submitted", attemptId.ToString(), $"{attempt.Answers.Count} local demo responses.");
        RaiseChanged();
        return Done(receipt);
    }

    public Task<IReadOnlyList<Incident>> GetAsync(Guid? sessionId = null, CancellationToken cancellationToken = default) =>
        Done<IReadOnlyList<Incident>>(_incidents.Where(item => sessionId is null || item.SessionId == sessionId).OrderByDescending(item => item.OccurredAt).ToArray());

    public Task<Incident> AddNoteAsync(Guid id, string note, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(note)) throw new ArgumentException("Enter a note before saving.", nameof(note));
        var index = _incidents.FindIndex(item => item.Id == id);
        _incidents[index] = _incidents[index] with { Note = note.Trim() };
        AddAudit(CurrentUser?.DisplayName ?? "Demo invigilator", "Added incident note", _incidents[index].Type, note.Trim());
        RaiseChanged();
        return Done(_incidents[index]);
    }

    public Task<Incident> SetStatusAsync(Guid id, string status, CancellationToken cancellationToken = default)
    {
        var index = _incidents.FindIndex(item => item.Id == id);
        _incidents[index] = _incidents[index] with { Status = status };
        AddAudit(CurrentUser?.DisplayName ?? "Demo invigilator", $"Incident {status}", _incidents[index].Type, "Status updated in the local demo store.");
        RaiseChanged();
        return Done(_incidents[index]);
    }

    public Task<IReadOnlyList<Notification>> GetAsync(CancellationToken cancellationToken = default) =>
        Done<IReadOnlyList<Notification>>(_notifications.OrderByDescending(item => item.At).ToArray());

    public Task<Announcement> PublishAsync(Announcement announcement, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(announcement.Title) || string.IsNullOrWhiteSpace(announcement.Body))
            throw new ArgumentException("Announcement title and body are required.");
        _announcements.Insert(0, announcement);
        AddAudit(CurrentUser?.DisplayName ?? "Demo operator", "Published announcement", announcement.Title, "Stored only in this demo session.");
        RaiseChanged();
        return Done(announcement);
    }

    public Task<IReadOnlyList<ReportPoint>> GetCompletionAsync(Guid? examId = null, CancellationToken cancellationToken = default) =>
        Done<IReadOnlyList<ReportPoint>>([
            new("Submitted", 31, "31 candidates"),
            new("In progress", 6, "6 candidates"),
            new("Attention", 2, "2 candidates"),
            new("Not started", 1, "1 candidate")
        ]);

    public Task<string> ExportCsvAsync(string report, CancellationToken cancellationToken = default)
    {
        var csv = new StringBuilder("category,value,detail\n");
        csv.AppendLine("Submitted,31,31 candidates");
        csv.AppendLine("In progress,6,6 candidates");
        csv.AppendLine("Attention,2,2 candidates");
        AddAudit(CurrentUser?.DisplayName ?? "Demo operator", "Exported report", report, "Generated a mock CSV from current demo state.");
        return Done(csv.ToString());
    }

    public Task ResetAsync(CancellationToken cancellationToken = default)
    {
        if (_clock is DemoClock demoClock) demoClock.Reset();
        Seed();
        RaiseChanged();
        return Task.CompletedTask;
    }

    public Task<DashboardSnapshot> GetDashboardAsync(CancellationToken cancellationToken = default)
    {
        var snapshot = new DashboardSnapshot(
            _devices.Count,
            _devices.Count(device => device.Status is DeviceStatus.Ready or DeviceStatus.Released),
            _devices.Count(device => device.Status == DeviceStatus.Attention),
            _devices.Count(device => device.Status == DeviceStatus.Offline),
            _devices.Count(device => device.Status is DeviceStatus.Locked or DeviceStatus.Running),
            _exams.Where(exam => exam.StartsAt.Date == _clock.Now.Date).ToArray(),
            _incidents.OrderByDescending(incident => incident.OccurredAt).Take(4).ToArray());
        return Done(snapshot);
    }

    public Task<IReadOnlyList<AuditEvent>> GetAuditAsync(CancellationToken cancellationToken = default) =>
        Done<IReadOnlyList<AuditEvent>>(_audit.ToArray());
}
