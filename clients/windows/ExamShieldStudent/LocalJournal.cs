using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ExamShield.Student;

/// <summary>
/// Encrypted on-disk store for the Student app: the offline copy of the exam site, each student's downloaded
/// tests and every answer saved on this computer. Entries are AES-256-GCM sealed with a key that Windows DPAPI
/// protects for this user on this computer, so the files cannot be read outside the app or on another machine.
/// The entry name is bound into each seal, so files cannot be swapped. Same format as the macOS app.
/// </summary>
internal sealed partial class LocalJournal
{
    private const int MaxBytes = 24_000_000;
    private static readonly byte[] Magic = "ESV1"u8.ToArray();
    private readonly string directory;
    private readonly string vault;
    private readonly byte[] key;
    public string WorkstationToken { get; }

    [GeneratedRegex("^[a-z0-9][a-z0-9._-]{0,119}$")]
    private static partial Regex NamePattern();

    public LocalJournal(Uri origin, string? root = null)
    {
        var support = root ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var site = $"{origin.Host}-{origin.Port}";
        directory = Path.Combine(support, "ExamShield Student", site);
        vault = Path.Combine(directory, "vault");
        Directory.CreateDirectory(vault);
        var keyFile = Path.Combine(directory, "workstation.key");
        string? saved = File.Exists(keyFile) ? File.ReadAllText(keyFile, Encoding.UTF8).Trim() : null;
        if (saved is { Length: 64 } && saved.All(Uri.IsHexDigit)) WorkstationToken = saved.ToLowerInvariant();
        else
        {
            WorkstationToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
            File.WriteAllText(keyFile, WorkstationToken, Encoding.UTF8);
        }
        var entropy = Encoding.UTF8.GetBytes("ExamShield Student vault v1:" + site);
        var secretFile = Path.Combine(directory, "vault.key");
        byte[]? secret = null;
        if (File.Exists(secretFile))
        {
            try { secret = ProtectedData.Unprotect(File.ReadAllBytes(secretFile), entropy, DataProtectionScope.CurrentUser); }
            catch (CryptographicException) { secret = null; }          // copied from another user or computer
        }
        if (secret is not { Length: 32 })
        {
            secret = RandomNumberGenerator.GetBytes(32);
            File.WriteAllBytes(secretFile, ProtectedData.Protect(secret, entropy, DataProtectionScope.CurrentUser));
        }
        key = HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 32, "ExamShield Student vault v1"u8.ToArray(), Encoding.UTF8.GetBytes(site));
        MigrateLegacyJournal();
    }

    public static bool ValidName(string? name) => name is not null && NamePattern().IsMatch(name);
    private string PathFor(string name) => Path.Combine(vault, name + ".bin");

    public void Put(string name, JsonNode? value)
    {
        if (!ValidName(name)) throw new InvalidDataException();
        var plain = Encoding.UTF8.GetBytes(new JsonObject { ["v"] = value?.DeepClone() }.ToJsonString());
        if (plain.Length > MaxBytes) throw new IOException("Too large");
        var nonce = RandomNumberGenerator.GetBytes(12);
        var cipher = new byte[plain.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(key, 16)) aes.Encrypt(nonce, plain, cipher, tag, Encoding.UTF8.GetBytes(name));
        WriteAtomically(PathFor(name), [.. Magic, .. nonce, .. cipher, .. tag]);
    }

    public JsonNode? Get(string name)
    {
        if (!ValidName(name)) throw new InvalidDataException();
        var path = PathFor(name);
        if (!File.Exists(path)) return null;
        if (new FileInfo(path).Length > MaxBytes + 64) throw new IOException("Corrupt");
        var data = File.ReadAllBytes(path);
        if (data.Length < 4 + 12 + 16 || !data.AsSpan(0, 4).SequenceEqual(Magic)) throw new IOException("Corrupt");
        var nonce = data.AsSpan(4, 12);
        var cipher = data.AsSpan(16, data.Length - 32);
        var tag = data.AsSpan(data.Length - 16);
        var plain = new byte[cipher.Length];
        using (var aes = new AesGcm(key, 16)) aes.Decrypt(nonce, cipher, tag, plain, Encoding.UTF8.GetBytes(name));
        return JsonNode.Parse(plain)?["v"]?.DeepClone();
    }

    public void Delete(string name)
    {
        if (!ValidName(name)) throw new InvalidDataException();
        if (File.Exists(PathFor(name))) File.Delete(PathFor(name));
    }

    public List<string> List(string prefix) => Directory.EnumerateFiles(vault, "*.bin")
        .Select(p => Path.GetFileNameWithoutExtension(p)).Where(n => n.StartsWith(prefix, StringComparison.Ordinal)).Order().ToList();

    private void WriteAtomically(string target, byte[] bytes)
    {
        var temporary = Path.Combine(vault, $".tmp-{Guid.NewGuid():N}");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(true);
            }
            File.Move(temporary, target, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    // ------------------------------------------------------------------ per-attempt answer copy (encrypted)
    private static string NameFor(Guid attempt) => $"attempt-{attempt:D}";
    public void Write(JsonNode snapshot, Guid attempt) => Put(NameFor(attempt), snapshot);
    public JsonNode? Read(Guid attempt) => Get(NameFor(attempt));
    public void Clear(Guid attempt) => Delete(NameFor(attempt));

    /// Earlier versions kept answers as plain JSON; seal them and remove the plain copy.
    private void MigrateLegacyJournal()
    {
        foreach (var file in Directory.EnumerateFiles(directory, "attempt-*.json"))
        {
            try
            {
                if (Guid.TryParse(Path.GetFileNameWithoutExtension(file)[8..], out var id) && new FileInfo(file).Length <= MaxBytes &&
                    JsonNode.Parse(File.ReadAllText(file, Encoding.UTF8)) is { } json)
                    Write(json, id);
                File.Delete(file);
            }
            catch (Exception) { /* leave an unreadable legacy file alone */ }
        }
    }
}
