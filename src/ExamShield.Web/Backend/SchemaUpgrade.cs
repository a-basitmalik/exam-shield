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
        ("Exams", "RequireApp", "INTEGER NOT NULL DEFAULT 0"),
    ];

    // Tables added after the first release (same shape EF Core creates for a new database).
    private static readonly string[] Tables =
    [
        """CREATE TABLE IF NOT EXISTS "Halls" ("Id" TEXT NOT NULL CONSTRAINT "PK_Halls" PRIMARY KEY, "Name" TEXT NOT NULL, "Building" TEXT NOT NULL, "Archived" INTEGER NOT NULL, "CreatedMs" INTEGER NOT NULL)""",
        """CREATE TABLE IF NOT EXISTS "Seats" ("Id" TEXT NOT NULL CONSTRAINT "PK_Seats" PRIMARY KEY, "HallId" TEXT NOT NULL, "Label" TEXT NOT NULL, "Row" INTEGER NOT NULL, "Number" INTEGER NOT NULL, "DeviceId" TEXT NULL)""",
        """CREATE INDEX IF NOT EXISTS "IX_Seats_HallId" ON "Seats" ("HallId")""",
        """CREATE TABLE IF NOT EXISTS "Devices" ("Id" TEXT NOT NULL CONSTRAINT "PK_Devices" PRIMARY KEY, "DeviceKey" TEXT NOT NULL, "Name" TEXT NOT NULL, "Hostname" TEXT NOT NULL, "Platform" TEXT NOT NULL, "AppVersion" TEXT NOT NULL, "Status" TEXT NOT NULL, "FirstSeenMs" INTEGER NOT NULL, "LastSeenMs" INTEGER NOT NULL, "LastIp" TEXT NOT NULL, "LastCandidateId" TEXT NULL, "LastAttemptId" TEXT NULL)""",
        """CREATE UNIQUE INDEX IF NOT EXISTS "IX_Devices_DeviceKey" ON "Devices" ("DeviceKey")""",
        """CREATE TABLE IF NOT EXISTS "Staff" ("Id" TEXT NOT NULL CONSTRAINT "PK_Staff" PRIMARY KEY, "Email" TEXT NOT NULL, "Name" TEXT NOT NULL, "Role" INTEGER NOT NULL, "PasswordHash" TEXT NOT NULL, "SecurityStamp" TEXT NOT NULL, "Active" INTEGER NOT NULL, "CreatedMs" INTEGER NOT NULL, "LastLoginMs" INTEGER NULL)""",
        """CREATE UNIQUE INDEX IF NOT EXISTS "IX_Staff_Email" ON "Staff" ("Email")""",
        """CREATE TABLE IF NOT EXISTS "Audit" ("Id" TEXT NOT NULL CONSTRAINT "PK_Audit" PRIMARY KEY, "AtMs" INTEGER NOT NULL, "Actor" TEXT NOT NULL, "Action" TEXT NOT NULL, "Target" TEXT NOT NULL, "Detail" TEXT NOT NULL)""",
        """CREATE INDEX IF NOT EXISTS "IX_Audit_AtMs" ON "Audit" ("AtMs")""",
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
