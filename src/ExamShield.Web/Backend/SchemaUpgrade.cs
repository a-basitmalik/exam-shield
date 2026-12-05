using Microsoft.EntityFrameworkCore;

namespace ExamShield.Web.Backend;

/// Adds columns introduced after a database was first created, without touching data.
public static class SchemaUpgrade
{
    private static readonly (string Table, string Column, string Definition)[] Columns =
    [
        ("Attempts", "SessionId", "TEXT NULL"),
        ("Attempts", "NeedsApproval", "INTEGER NOT NULL DEFAULT 0"),
        ("Attempts", "DeviceId", "TEXT NULL"),
        ("Assignments", "SeatId", "TEXT NULL"),
        ("Assignments", "Manual", "INTEGER NOT NULL DEFAULT 0"),
        ("Responses", "Annotations", "TEXT NULL"),
        ("Candidates", "Subjects", "TEXT NOT NULL DEFAULT ''"),
        ("Staff", "Subjects", "TEXT NOT NULL DEFAULT ''"),
        ("Staff", "AlsoInvigilator", "INTEGER NOT NULL DEFAULT 0"),
        ("Staff", "LastSeenMs", "INTEGER NOT NULL DEFAULT 0"),
        ("Candidates", "LastSeenMs", "INTEGER NOT NULL DEFAULT 0"),
        ("Exams", "RequireApp", "INTEGER NOT NULL DEFAULT 0"),
        ("Exams", "ClosedAtMs", "INTEGER NULL"),
        ("Candidates", "SecurityStamp", "TEXT NOT NULL DEFAULT ''"),
        ("IdentityChecks", "Photo", "BLOB NULL"),
    ];

    // Tables added after the first release (same shape EF Core creates for a new database).
    private static readonly string[] Tables =
    [
        """CREATE TABLE IF NOT EXISTS "ExamExemptions" ("ExamId" TEXT NOT NULL, "CandidateId" TEXT NOT NULL, CONSTRAINT "PK_ExamExemptions" PRIMARY KEY ("ExamId", "CandidateId"))""",
        """CREATE TABLE IF NOT EXISTS "Subjects" ("Id" TEXT NOT NULL CONSTRAINT "PK_Subjects" PRIMARY KEY, "Name" TEXT NOT NULL, "ExaminerId" TEXT NULL, "CreatedMs" INTEGER NOT NULL)""",
        """CREATE UNIQUE INDEX IF NOT EXISTS "IX_Subjects_Name" ON "Subjects" ("Name")""",
        """CREATE TABLE IF NOT EXISTS "ExamInvigilators" ("ExamId" TEXT NOT NULL, "StaffId" TEXT NOT NULL, CONSTRAINT "PK_ExamInvigilators" PRIMARY KEY ("ExamId", "StaffId"))""",
        """CREATE TABLE IF NOT EXISTS "Halls" ("Id" TEXT NOT NULL CONSTRAINT "PK_Halls" PRIMARY KEY, "Name" TEXT NOT NULL, "Building" TEXT NOT NULL, "Archived" INTEGER NOT NULL, "CreatedMs" INTEGER NOT NULL)""",
        """CREATE TABLE IF NOT EXISTS "Seats" ("Id" TEXT NOT NULL CONSTRAINT "PK_Seats" PRIMARY KEY, "HallId" TEXT NOT NULL, "Label" TEXT NOT NULL, "Row" INTEGER NOT NULL, "Number" INTEGER NOT NULL, "DeviceId" TEXT NULL)""",
        """CREATE INDEX IF NOT EXISTS "IX_Seats_HallId" ON "Seats" ("HallId")""",
        """CREATE TABLE IF NOT EXISTS "Devices" ("Id" TEXT NOT NULL CONSTRAINT "PK_Devices" PRIMARY KEY, "DeviceKey" TEXT NOT NULL, "Name" TEXT NOT NULL, "Hostname" TEXT NOT NULL, "Platform" TEXT NOT NULL, "AppVersion" TEXT NOT NULL, "Status" TEXT NOT NULL, "FirstSeenMs" INTEGER NOT NULL, "LastSeenMs" INTEGER NOT NULL, "LastIp" TEXT NOT NULL, "LastCandidateId" TEXT NULL, "LastAttemptId" TEXT NULL)""",
        """CREATE UNIQUE INDEX IF NOT EXISTS "IX_Devices_DeviceKey" ON "Devices" ("DeviceKey")""",
        """CREATE TABLE IF NOT EXISTS "DeviceEnrollments" ("Digest" TEXT NOT NULL PRIMARY KEY, "ExpiresMs" INTEGER NOT NULL)""",
        """CREATE TABLE IF NOT EXISTS "Staff" ("Id" TEXT NOT NULL CONSTRAINT "PK_Staff" PRIMARY KEY, "Email" TEXT NOT NULL, "Name" TEXT NOT NULL, "Role" INTEGER NOT NULL, "PasswordHash" TEXT NOT NULL, "SecurityStamp" TEXT NOT NULL, "Active" INTEGER NOT NULL, "CreatedMs" INTEGER NOT NULL, "LastLoginMs" INTEGER NULL)""",
        """CREATE UNIQUE INDEX IF NOT EXISTS "IX_Staff_Email" ON "Staff" ("Email")""",
        """CREATE TABLE IF NOT EXISTS "Audit" ("Id" TEXT NOT NULL CONSTRAINT "PK_Audit" PRIMARY KEY, "AtMs" INTEGER NOT NULL, "Actor" TEXT NOT NULL, "Action" TEXT NOT NULL, "Target" TEXT NOT NULL, "Detail" TEXT NOT NULL)""",
        """CREATE INDEX IF NOT EXISTS "IX_Audit_AtMs" ON "Audit" ("AtMs")""",
        """CREATE TABLE IF NOT EXISTS "IdentityChecks" ("Id" TEXT NOT NULL CONSTRAINT "PK_IdentityChecks" PRIMARY KEY, "CandidateId" TEXT NOT NULL, "SessionId" TEXT NOT NULL, "CardSha256" TEXT NOT NULL, "CardBytes" INTEGER NOT NULL, "VoicePeak" REAL NOT NULL, "VoiceDurationMs" INTEGER NOT NULL, "VerifiedMs" INTEGER NOT NULL)""",
        """CREATE UNIQUE INDEX IF NOT EXISTS "IX_IdentityChecks_SessionId" ON "IdentityChecks" ("SessionId")""",
        """CREATE TABLE IF NOT EXISTS "SubmissionArchives" ("Id" TEXT NOT NULL PRIMARY KEY, "AttemptId" TEXT NOT NULL, "Revision" INTEGER NOT NULL, "SnapshotJson" TEXT NOT NULL, "Pdf" BLOB NULL)""",
        """CREATE UNIQUE INDEX IF NOT EXISTS "IX_SubmissionArchives_AttemptId_Revision" ON "SubmissionArchives" ("AttemptId", "Revision")""",
        """CREATE TABLE IF NOT EXISTS "DraftRecoveries" ("Id" TEXT NOT NULL PRIMARY KEY, "AttemptId" TEXT NOT NULL, "Digest" TEXT NOT NULL, "ReceivedMs" INTEGER NOT NULL, "ResponsesJson" TEXT NOT NULL)""",
        """CREATE UNIQUE INDEX IF NOT EXISTS "IX_DraftRecoveries_AttemptId_Digest" ON "DraftRecoveries" ("AttemptId", "Digest")""",
    ];

    public static async Task RunAsync(ExamDbContext db)
    {
        var conn = db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync();
        foreach (var sql in Tables)
        {
            await using var create = conn.CreateCommand();
            create.CommandText = sql;
            await create.ExecuteNonQueryAsync();
        }
        foreach (var (table, column, definition) in Columns)
        {
            await using var check = conn.CreateCommand();
            check.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = '{column}'";
            if (Convert.ToInt64(await check.ExecuteScalarAsync()) > 0) continue;
            await using var alter = conn.CreateCommand();
            alter.CommandText = $"ALTER TABLE \"{table}\" ADD COLUMN \"{column}\" {definition}";
            await alter.ExecuteNonQueryAsync();
        }
    }
}
