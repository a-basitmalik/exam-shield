using System.Security.Cryptography;
using System.Text.Json;
using ExamShield.Contracts;
using ExamShield.Web.Backend;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

if (args.Length != 1 || OperatingSystem.IsWindows())
    throw new ArgumentException("Pass a new private staging directory on macOS or Linux.");

var directory = Path.GetFullPath(args[0]);
if (Directory.Exists(directory) || File.Exists(directory))
    throw new InvalidOperationException("Choose a new directory. The QA initializer cannot reuse an existing database.");

Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
var connection = new SqliteConnectionStringBuilder { DataSource = Path.Combine(directory, "examshield.db") };
var factory = new QaDbFactory(new DbContextOptionsBuilder<ExamDbContext>().UseSqlite(connection.ToString()).Options);
await using (var db = factory.CreateDbContext())
{
    await db.Database.EnsureCreatedAsync();
    await SchemaUpgrade.RunAsync(db);
}

var repo = new ExamRepository(factory, TimeProvider.System);
var accounts = new[]
{
    (Role.SuperAdmin, "QA Administrator", "admin@examshield.test", (string?)null),
    (Role.Examiner, "QA Examiner", "examiner@examshield.test", null),
    (Role.Invigilator, "QA Invigilator", "invigilator@examshield.test", null),
    (Role.Student, "QA Student One", "student-one@examshield.test", "QA001"),
    (Role.Student, "QA Student Two", "student-two@examshield.test", "QA002")
};
var logins = new List<QaLogin>();
foreach (var (role, name, email, roll) in accounts)
{
    var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
    var account = await repo.CreateUserAsync(new User(Guid.NewGuid(), name, email, role, CandidateNumber: roll), password);
    logins.Add(new QaLogin(account.Role.ToString(), account.DisplayName, account.CandidateNumber ?? account.Email, password));
}

await using var credentials = new FileStream(Path.Combine(directory, "logins.json"), new FileStreamOptions
{
    Mode = FileMode.CreateNew,
    Access = FileAccess.Write,
    UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
});
await JsonSerializer.SerializeAsync(credentials, logins, ExamRepository.Json);
Console.WriteLine("Created three staff and two student accounts. Credentials are in the private staging directory.");

sealed record QaLogin(string Role, string Name, string Login, string Password);
sealed class QaDbFactory(DbContextOptions<ExamDbContext> options) : IDbContextFactory<ExamDbContext>
{
    public ExamDbContext CreateDbContext() => new(options);
}
