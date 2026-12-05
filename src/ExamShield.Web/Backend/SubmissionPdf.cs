using System.Text.Json;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Writer;

namespace ExamShield.Web.Backend;

public sealed class SubmissionPdf(IConfiguration configuration)
{
    private readonly Lazy<byte[]> _font = new(() =>
    {
        var candidates = new[]
        {
            configuration["ExamShield:PdfFont"], "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf",
            "/System/Library/Fonts/Supplemental/Arial.ttf", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "arial.ttf")
        };
        var file = candidates.FirstOrDefault(File.Exists)
            ?? throw new InvalidOperationException("Configure ExamShield:PdfFont with a Unicode TrueType font.");
        return File.ReadAllBytes(file);
    });

    public byte[] Render(ExamRepository.ArchivedSubmission snapshot)
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddTrueTypeFont(_font.Value);
        PdfPageBuilder page = null!;
        var y = 0d;
        var number = 0;
        void NewPage()
        {
            page = builder.AddPage(PageSize.A4);
            page.AddText("ExamShield  /  Submission record", 12, new PdfPoint(48, 799), font);
            page.DrawLine(new PdfPoint(48, 785), new PdfPoint(547, 785), 0.5);
            page.AddText(snapshot.Receipt + "  |  Page " + ++number, 9, new PdfPoint(48, 32), font);
            y = 755;
        }

        void Line(string value, int size)
        {
            if (y <= 60) NewPage();
            if (value.Length > 0)
            {
                try { page.AddText(value, size, new PdfPoint(48, y), font); }
                catch (ArgumentException)
                {
                    // Preserve every code point in the archival JSON, and represent
                    // characters missing from the configured PDF font explicitly.
                    var escaped = string.Concat(value.EnumerateRunes().Select(r => r.IsAscii ? r.ToString() : $"[U+{r.Value:X}]"));
                    foreach (var part in escaped.Chunk(70))
                    {
                        if (y <= 60) NewPage();
                        page.AddText(new string(part), size, new PdfPoint(48, y), font);
                        y -= size * 1.48;
                    }
                    return;
                }
            }
            y -= size * 1.48;
        }

        void Paragraph(string value, int size)
        {
            foreach (var raw in value.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                var line = "";
                foreach (var word in raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                {
                    foreach (var part in word.EnumerateRunes().Chunk(32).Select(chunk => string.Concat(chunk.Select(r => r.ToString()))))
                    {
                        var next = line.Length == 0 ? part : line + " " + part;
                        if (line.Length > 0 && Width(next, size) > 489) { Line(line, size); line = part; }
                        else line = next;
                    }
                }
                Line(line, size);
            }
        }

        double Width(string value, int size)
        {
            try
            {
                var letters = page.MeasureText(value, size, new PdfPoint(0, 0), font);
                return letters.Count == 0 ? 0 : letters.Max(l => l.EndBaseLine.X);
            }
            catch (ArgumentException) { return value.Length * size; }
        }

        NewPage();
        Paragraph(snapshot.Exam, 18);
        Paragraph("Exam code: " + snapshot.ExamCode, 11);
        Paragraph("Student: " + snapshot.Candidate, 11);
        Paragraph("Roll number: " + snapshot.RollNumber, 11);
        var submitted = DateTimeOffset.FromUnixTimeMilliseconds(snapshot.SubmittedMs).ToOffset(TimeSpan.FromHours(5));
        Paragraph($"Submitted: {submitted:dd MMM yyyy HH:mm:ss} PKT" + (snapshot.Automatic ? " (automatic)" : ""), 11);
        Paragraph($"{snapshot.Answers.Count(a => a.Answer.Length > 0)} of {snapshot.Answers.Count} questions attempted", 11);
        y -= 15;
        foreach (var answer in snapshot.Answers)
        {
            if (y < 135) NewPage();
            Paragraph($"Question {answer.Number}" + (answer.Bookmarked ? " (bookmarked)" : ""), 12);
            Paragraph(answer.Question, 10);
            Paragraph(answer.Answer.Length == 0 ? "Unanswered" : answer.Answer, 11);
            y -= 14;
        }
        return builder.Build();
    }
}

public sealed class SubmissionPdfWorker(ExamRepository repo, SubmissionPdf renderer, ILogger<SubmissionPdfWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(4));
        do
        {
            try
            {
                await repo.BackfillSubmissionArchivesAsync();
                foreach (var entry in await repo.GetPendingPdfsAsync())
                {
                    try
                    {
                        var snapshot = JsonSerializer.Deserialize<ExamRepository.ArchivedSubmission>(entry.SnapshotJson, ExamRepository.Json)!;
                        await repo.StorePdfAsync(entry.Id, renderer.Render(snapshot));
                    }
                    catch (Exception ex) { log.LogError(ex, "Unable to generate submission PDF {ArchiveId}", entry.Id); }
                }
            }
            catch (Exception ex) { log.LogError(ex, "Submission archive maintenance failed"); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
