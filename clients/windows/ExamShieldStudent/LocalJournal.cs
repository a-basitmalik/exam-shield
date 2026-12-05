using System.Security.Cryptography;
using System.Text;

namespace ExamShield.Student;

/// <summary>On-disk copy of each attempt (power / internet loss) and the stable workstation token.</summary>
internal sealed class LocalJournal
{
    private const int MaxBytes = 12_000_000;
    private readonly string directory;
    public string WorkstationToken { get; }

    public LocalJournal(Uri origin, string? root = null)
    {
        var support = root ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var site = $"{origin.Host}-{origin.Port}";
        directory = Path.Combine(support, "ExamShield Student", site);
        Directory.CreateDirectory(directory);
        var keyFile = Path.Combine(directory, "workstation.key");
        string? saved = File.Exists(keyFile) ? File.ReadAllText(keyFile, Encoding.UTF8).Trim() : null;
        if (saved is { Length: 64 } && saved.All(Uri.IsHexDigit)) WorkstationToken = saved.ToLowerInvariant();
        else
        {
            WorkstationToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
            File.WriteAllText(keyFile, WorkstationToken, Encoding.UTF8);
        }
    }

    private string FileFor(Guid attempt) => Path.Combine(directory, $"attempt-{attempt:D}.json");

    public void Write(string json, Guid attempt)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        if (bytes.Length > MaxBytes) throw new IOException("Backup too large");
        var temporary = Path.Combine(directory, $".draft-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(true);
            }
            File.Move(temporary, FileFor(attempt), overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public string? Read(Guid attempt)
    {
        var path = FileFor(attempt);
        if (!File.Exists(path)) return null;
        if (new FileInfo(path).Length > MaxBytes) throw new IOException("Backup is corrupt");
        return File.ReadAllText(path, Encoding.UTF8);
    }

    public void Clear(Guid attempt)
    {
        var path = FileFor(attempt);
        if (File.Exists(path)) File.Delete(path);
    }
}
