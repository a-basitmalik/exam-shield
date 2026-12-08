using Microsoft.EntityFrameworkCore;

namespace ExamShield.Web.Backend;

/// <summary>
/// Persistent store for examinations, the candidate roster, attempts, responses and
/// invigilation events. SQLite file under App_Data; times are Unix milliseconds (UTC).
/// </summary>
public sealed class ExamDbContext(DbContextOptions<ExamDbContext> options) : DbContext(options)
{
    public DbSet<CandidateRow> Candidates => Set<CandidateRow>();
    public DbSet<ExamRow> Exams => Set<ExamRow>();
    public DbSet<QuestionRow> Questions => Set<QuestionRow>();
    public DbSet<ExamQuestionRow> ExamQuestions => Set<ExamQuestionRow>();
    public DbSet<AssignmentRow> Assignments => Set<AssignmentRow>();
    public DbSet<AttemptRow> Attempts => Set<AttemptRow>();
    public DbSet<ResponseRow> Responses => Set<ResponseRow>();
    public DbSet<SnapshotRow> Snapshots => Set<SnapshotRow>();
    public DbSet<EventRow> Events => Set<EventRow>();
    public DbSet<MessageRow> Messages => Set<MessageRow>();
    public DbSet<HallRow> Halls => Set<HallRow>();
    public DbSet<SeatRow> Seats => Set<SeatRow>();
    public DbSet<DeviceRow> Devices => Set<DeviceRow>();
    public DbSet<DeviceEnrollmentRow> DeviceEnrollments => Set<DeviceEnrollmentRow>();
    public DbSet<StaffRow> Staff => Set<StaffRow>();
    public DbSet<SubjectRow> Subjects => Set<SubjectRow>();
    public DbSet<ExamExemptionRow> ExamExemptions => Set<ExamExemptionRow>();
    public DbSet<ExamInvigilatorRow> ExamInvigilators => Set<ExamInvigilatorRow>();
    public DbSet<AuditRow> Audit => Set<AuditRow>();
    public DbSet<IdentityCheckRow> IdentityChecks => Set<IdentityCheckRow>();
    public DbSet<SubmissionArchiveRow> SubmissionArchives => Set<SubmissionArchiveRow>();
    public DbSet<DraftRecoveryRow> DraftRecoveries => Set<DraftRecoveryRow>();
    public DbSet<SyncAccountRow> SyncAccounts => Set<SyncAccountRow>();
    public DbSet<SyncPendingRow> SyncPending => Set<SyncPendingRow>();
    public DbSet<SettingRow> Settings => Set<SettingRow>();
    public DbSet<AttendanceRow> Attendance => Set<AttendanceRow>();
    public DbSet<EvidenceRow> Evidence => Set<EvidenceRow>();
    public DbSet<GroupRow> Groups => Set<GroupRow>();
    public DbSet<GroupMemberRow> GroupMembers => Set<GroupMemberRow>();
    public DbSet<GroupInvigilatorRow> GroupInvigilators => Set<GroupInvigilatorRow>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<CandidateRow>().HasIndex(x => x.Number).IsUnique();
        b.Entity<ExamQuestionRow>().HasKey(x => new { x.ExamId, x.QuestionId });
        b.Entity<ExamExemptionRow>().HasKey(x => new { x.ExamId, x.CandidateId });
        b.Entity<SubjectRow>().HasIndex(x => x.Name).IsUnique();
        b.Entity<ExamInvigilatorRow>().HasKey(x => new { x.ExamId, x.StaffId });
        b.Entity<AssignmentRow>().HasKey(x => new { x.ExamId, x.CandidateId });
        b.Entity<AttemptRow>().HasIndex(x => new { x.ExamId, x.CandidateId }).IsUnique();
        b.Entity<ResponseRow>().HasKey(x => new { x.AttemptId, x.QuestionId });
        b.Entity<SnapshotRow>().HasIndex(x => new { x.AttemptId, x.QuestionId });
        b.Entity<EventRow>().HasIndex(x => x.ExamId);
        b.Entity<MessageRow>().HasIndex(x => x.ExamId);
        b.Entity<SeatRow>().HasIndex(x => x.HallId);
        b.Entity<DeviceRow>().HasIndex(x => x.DeviceKey).IsUnique();
        b.Entity<StaffRow>().HasIndex(x => x.Email).IsUnique();
        b.Entity<AuditRow>().HasIndex(x => x.AtMs);
        b.Entity<IdentityCheckRow>().HasIndex(x => x.SessionId).IsUnique();
        b.Entity<SubmissionArchiveRow>().HasIndex(x => new { x.AttemptId, x.Revision }).IsUnique();
        b.Entity<DraftRecoveryRow>().HasIndex(x => new { x.AttemptId, x.Digest }).IsUnique();
        b.Entity<SyncPendingRow>().HasKey(x => new { x.ExamId, x.CandidateId });
        b.Entity<SyncPendingRow>().HasIndex(x => x.DeviceId);
        b.Entity<AttendanceRow>().HasKey(x => new { x.ExamId, x.CandidateId });
        b.Entity<EvidenceRow>().HasIndex(x => x.CandidateId);
        b.Entity<GroupMemberRow>().HasKey(x => new { x.GroupId, x.CandidateId });
        b.Entity<GroupInvigilatorRow>().HasKey(x => new { x.GroupId, x.StaffId });
    }
}

public sealed class DeviceEnrollmentRow
{
    [System.ComponentModel.DataAnnotations.Key]
    public string Digest { get; set; } = "";
    public long ExpiresMs { get; set; }
}

public sealed class SubmissionArchiveRow
{
    public Guid Id { get; set; }
    public Guid AttemptId { get; set; }
    public int Revision { get; set; }
    public string SnapshotJson { get; set; } = "";
    public byte[]? Pdf { get; set; }
}

public sealed class DraftRecoveryRow
{
    public Guid Id { get; set; }
    public Guid AttemptId { get; set; }
    public string Digest { get; set; } = "";
    public long ReceivedMs { get; set; }
    public string ResponsesJson { get; set; } = "";
}

public sealed class CandidateRow
{
    public Guid Id { get; set; }
    public string Number { get; set; } = "";
    public string Name { get; set; } = "";
    public string Email { get; set; } = "";
    public string PinHash { get; set; } = "";
    public string SecurityStamp { get; set; } = "";
    public bool Active { get; set; } = true;
    public string Subjects { get; set; } = "";       // subjects the student is enrolled in, separated by ;
    public long LastSeenMs { get; set; }
    public string? ActiveSessionId { get; set; }      // the only session allowed to use the account (one computer at a time)
    public string? ActiveDevice { get; set; }         // digest of that computer or browser
    public string ActiveDeviceLabel { get; set; } = "";
    public long ActiveSeenMs { get; set; }
}

public sealed class ExamRow
{
    public Guid Id { get; set; }
    public string Code { get; set; } = "";
    public string Title { get; set; } = "";
    public string Subject { get; set; } = "";
    public int Status { get; set; }
    public long StartsAtMs { get; set; }
    public int DurationMinutes { get; set; }
    public int TotalMarks { get; set; }
    public Guid OwnerId { get; set; }
    public Guid? HallId { get; set; }
    public string Instructions { get; set; } = "";
    public string? AccessCode { get; set; }
    public bool AllowFlagging { get; set; } = true;
    public bool AllowBackNavigation { get; set; } = true;
    public bool RequireFullscreen { get; set; } = true;
    public bool BlockClipboard { get; set; } = true;
    public bool RequireApp { get; set; }            // only on approved computers running the ExamShield app
    public long? ClosedAtMs { get; set; }
    public bool RequireAttendance { get; set; }     // only students marked present can start
    public long? AccessOpenedMs { get; set; }       // the invigilator pressed Start exam: everyone present gets access
}

public sealed class QuestionRow
{
    public Guid Id { get; set; }
    public string Stem { get; set; } = "";
    public int Type { get; set; }
    public int Marks { get; set; }
    public string Subject { get; set; } = "";
    public string Topic { get; set; } = "";
    public string Difficulty { get; set; } = "";
    public string OptionsJson { get; set; } = "[]";
    public string? Explanation { get; set; }
    public bool Archived { get; set; }
    public string AcceptedAnswersJson { get; set; } = "[]";
    public double? Tolerance { get; set; }
    public long CreatedMs { get; set; }
}

public sealed class ExamQuestionRow
{
    public Guid ExamId { get; set; }
    public Guid QuestionId { get; set; }
    public int Order { get; set; }
}

public sealed class AssignmentRow
{
    public Guid ExamId { get; set; }
    public Guid CandidateId { get; set; }
    public int ExtraMinutes { get; set; }
    public Guid? SeatId { get; set; }
    public bool Manual { get; set; }                 // added by hand to an exam of a subject they are not enrolled in
}

public sealed class ExamExemptionRow
{
    public Guid ExamId { get; set; }
    public Guid CandidateId { get; set; }
}

public sealed class AttemptRow
{
    public Guid Id { get; set; }
    public Guid ExamId { get; set; }
    public Guid CandidateId { get; set; }
    public int Status { get; set; }
    public long StartedMs { get; set; }
    public long? SubmittedMs { get; set; }
    public long LastSeenMs { get; set; }
    public double? AutoScore { get; set; }
    public double? Score { get; set; }
    public bool FullyMarked { get; set; }
    public bool ResultsReleased { get; set; }
    public string? ReceiptCode { get; set; }
    public int SubmitCount { get; set; }
    public string? SessionId { get; set; }          // the login session the test is tied to
    public bool NeedsApproval { get; set; }         // locked until an invigilator lets the candidate continue
    public Guid? DeviceId { get; set; }             // exam computer the test was last worked on
}

public sealed class ResponseRow
{
    public Guid AttemptId { get; set; }
    public Guid QuestionId { get; set; }
    public string SelectedJson { get; set; } = "[]";
    public string? Text { get; set; }
    public bool Flagged { get; set; }
    public long UpdatedMs { get; set; }
    public long ClientVersion { get; set; }
    public double? Awarded { get; set; }
    public string? MarkerNote { get; set; }
    public string? Annotations { get; set; }        // JSON [{line, kind, text}] line-by-line feedback
}

public sealed class SnapshotRow
{
    public Guid Id { get; set; }
    public Guid AttemptId { get; set; }
    public Guid QuestionId { get; set; }
    public string Text { get; set; } = "";
    public long AtMs { get; set; }
}

public sealed class EventRow
{
    public Guid Id { get; set; }
    public Guid ExamId { get; set; }
    public Guid? AttemptId { get; set; }
    public Guid? CandidateId { get; set; }
    public int Severity { get; set; }
    public string Type { get; set; } = "";
    public string Summary { get; set; } = "";
    public long AtMs { get; set; }
    public string Status { get; set; } = "Open";
    public string? Note { get; set; }
}

public sealed class MessageRow
{
    public Guid Id { get; set; }
    public Guid ExamId { get; set; }
    public Guid? CandidateId { get; set; }
    public string Body { get; set; } = "";
    public string Author { get; set; } = "";
    public long AtMs { get; set; }
}


public sealed class HallRow
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string Building { get; set; } = "";
    public bool Archived { get; set; }
    public long CreatedMs { get; set; }
}

public sealed class SeatRow
{
    public Guid Id { get; set; }
    public Guid HallId { get; set; }
    public string Label { get; set; } = "";
    public int Row { get; set; }
    public int Number { get; set; }
    public Guid? DeviceId { get; set; }
}

/// An exam computer: registered automatically when the ExamShield app connects,
/// then approved, named and linked to a seat by an administrator.
public sealed class DeviceRow
{
    public Guid Id { get; set; }
    public string DeviceKey { get; set; } = "";
    public string Name { get; set; } = "";
    public string Hostname { get; set; } = "";
    public string Platform { get; set; } = "";
    public string AppVersion { get; set; } = "";
    public string Status { get; set; } = "Pending";
    public long FirstSeenMs { get; set; }
    public long LastSeenMs { get; set; }
    public string LastIp { get; set; } = "";
    public Guid? LastCandidateId { get; set; }
    public Guid? LastAttemptId { get; set; }
}

public sealed class StaffRow
{
    public Guid Id { get; set; }
    public string Email { get; set; } = "";
    public string Name { get; set; } = "";
    public int Role { get; set; }
    public string PasswordHash { get; set; } = "";
    public string SecurityStamp { get; set; } = "";
    public bool Active { get; set; } = true;
    public long CreatedMs { get; set; }
    public long? LastLoginMs { get; set; }
    public string Subjects { get; set; } = "";       // subjects this staff member works on, separated by ;
    public bool AlsoInvigilator { get; set; }        // an examiner who also invigilates
    public long LastSeenMs { get; set; }
}

public sealed class ExamInvigilatorRow
{
    public Guid ExamId { get; set; }
    public Guid StaffId { get; set; }
}

public sealed class AuditRow
{
    public Guid Id { get; set; }
    public long AtMs { get; set; }
    public string Actor { get; set; } = "";
    public string Action { get; set; } = "";
    public string Target { get; set; } = "";
    public string Detail { get; set; } = "";
}

/// <summary>
/// Evidence that the candidate completed the pre-test identity ceremony for one
/// authenticated session. The ID image and voice are deliberately not retained:
/// only a digest and signal measurements are stored.
/// </summary>
public sealed class IdentityCheckRow
{
    public Guid Id { get; set; }
    public Guid CandidateId { get; set; }
    public string SessionId { get; set; } = "";
    public string CardSha256 { get; set; } = "";
    public int CardBytes { get; set; }
    public byte[]? Photo { get; set; }
    public double VoicePeak { get; set; }
    public int VoiceDurationMs { get; set; }
    public long VerifiedMs { get; set; }
}
