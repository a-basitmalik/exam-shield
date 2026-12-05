using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ExamShield.Contracts;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace ExamShield.Web.Backend;

/// <summary>
/// Reads questions from a Word (.docx), PDF or plain-text file written in the ExamShield
/// question format:
///
///   Q1 [MCQ] (2 marks) Which data structure follows the FIFO principle?
///   A) Stack
///   *B) Queue                      &lt;- a star (or bold text in Word) marks the right answer
///   Explanation: A queue removes items first-in, first-out.     (optional)
///   Topic: Queues                                               (optional)
///
/// Types: [MCQ] one answer, [MULTI] several answers, [TF] true/false (Answer: True|False),
/// [NUMERIC] (Answer: 15, optional Tolerance: 0.5), [SHORT] (optional Answer: a; b),
/// [ESSAY]. Lines that are not options or fields continue the question text.
/// </summary>
public static partial class QuestionImporter
{
    public sealed record Line(string Text, bool IsListItem = false, bool AllBold = false);
    public sealed record Item(int Number, Question? Question, IReadOnlyList<string> Errors, string Preview);
    public sealed record Result(IReadOnlyList<Item> Items, IReadOnlyList<string> FileErrors)
    {
        public int Valid => Items.Count(i => i.Question is not null);
    }

    [GeneratedRegex(@"^\s*Q(?:uestion)?\s*(\d+)\s*[.):-]?\s*\[\s*([A-Za-z/ -]+?)\s*\]\s*(?:\(\s*(\d+(?:[.,]\d+)?)\s*(?:marks?|points?|pts?|m|p)?\s*\))?\s*(.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex Header();
    [GeneratedRegex(@"^\s*(\*|✓|✔)?\s*\(?([A-Ha-h])\s*[).:]\s*(.+?)\s*(\(correct\)|\*|✓|✔)?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex Option();
    [GeneratedRegex(@"^\s*(Answer|Answers|Correct|Tolerance|Explanation|Mark scheme|Topic|Subject|Difficulty)\s*:\s*(.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex Field();

    public static async Task<Result> ReadAsync(Stream file, string fileName, string subject)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer);
        buffer.Position = 0;
        try
        {
            var lines = ext switch
            {
                ".docx" => ReadDocx(buffer),
                ".pdf" => ReadPdf(buffer),
                ".txt" or ".md" => Encoding.UTF8.GetString(buffer.ToArray()).Split('\n').Select(l => new Line(l.TrimEnd('\r'))).ToList(),
                _ => throw new InvalidDataException("Upload a .docx, .pdf or .txt file."),
            };
            return Parse(lines, subject);
        }
        catch (InvalidDataException ex) { return new Result([], [ex.Message]); }
        catch (Exception ex) { return new Result([], [$"The file could not be read ({ex.GetType().Name}). Save it again as .docx or .pdf and retry."]); }
    }

    // ------------------------------------------------------------------ file readers
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    public static List<Line> ReadDocx(Stream stream)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        var entry = zip.GetEntry("word/document.xml") ?? throw new InvalidDataException("This is not a Word document.");
        using var s = entry.Open();
        var doc = XDocument.Load(s);
        var lines = new List<Line>();
        foreach (var p in doc.Descendants(W + "p"))
        {
            var sb = new StringBuilder();
            var runs = 0; var boldRuns = 0;
            foreach (var r in p.Descendants(W + "r"))
            {
                var text = new StringBuilder();
                foreach (var el in r.Elements())
                {
                    if (el.Name == W + "t") text.Append(el.Value);
                    else if (el.Name == W + "tab") text.Append('\t');
                    else if (el.Name == W + "br" || el.Name == W + "cr") text.Append('\n');
                }
                if (text.ToString().Trim().Length == 0) { sb.Append(text); continue; }
                runs++;
                var bold = r.Element(W + "rPr")?.Element(W + "b");
                if (bold is not null && (string?)bold.Attribute(W + "val") is null or "1" or "true") boldRuns++;
                sb.Append(text);
            }
            var pPr = p.Element(W + "pPr");
            var style = (string?)pPr?.Element(W + "pStyle")?.Attribute(W + "val") ?? "";
            var isList = pPr?.Element(W + "numPr") is not null || style.Contains("List", StringComparison.OrdinalIgnoreCase);
            foreach (var part in sb.ToString().Split('\n'))
                lines.Add(new Line(part, isList, runs > 0 && runs == boldRuns));
        }
        return lines;
    }

    public static List<Line> ReadPdf(Stream stream)
    {
        using var pdf = PdfDocument.Open(stream);
        var lines = new List<Line>();
        // The ExamShield fillable PDF keeps what was typed in form boxes. When any box is filled, only the boxes are read
        // (the page text is just instructions and samples).
        if (pdf.TryGetForm(out var form) && form is not null)
        {
            static int Order(string n) => n.StartsWith("mcq", StringComparison.OrdinalIgnoreCase) ? 0 : n.StartsWith("short", StringComparison.OrdinalIgnoreCase) ? 1 : n.StartsWith("long", StringComparison.OrdinalIgnoreCase) ? 2 : 3;
            var boxes = Enumerable.Range(1, pdf.NumberOfPages).SelectMany(n => form.GetFieldsForPage(n)).OfType<UglyToad.PdfPig.AcroForms.Fields.AcroTextField>()
                .Select(f => (Name: f.Information.PartialName ?? "", Text: f.Value ?? ""))
                .Where(f => !string.IsNullOrWhiteSpace(f.Text)).OrderBy(f => Order(f.Name)).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList();
            if (boxes.Count > 0)
            {
                foreach (var box in boxes)
                {
                    lines.AddRange(box.Text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').Select(l => new Line(l)));
                    lines.Add(new Line(""));
                }
                return lines;
            }
            var allFields = Enumerable.Range(1, pdf.NumberOfPages).SelectMany(n => form.GetFieldsForPage(n)).OfType<UglyToad.PdfPig.AcroForms.Fields.AcroTextField>().ToList();
            if (allFields.Any(f => (f.Information.PartialName ?? "").StartsWith("mcq", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("This ExamShield form is empty. Type your questions into the grey boxes, save the PDF (do not print it to a new PDF), then upload it again.");
        }
        foreach (var page in pdf.GetPages())
            lines.AddRange(ContentOrderTextExtractor.GetText(page).Split('\n').Select(l => new Line(l.TrimEnd('\r'))));
        if (lines.All(l => string.IsNullOrWhiteSpace(l.Text)))
            throw new InvalidDataException("This PDF has no text layer (it may be a scan). Export it from Word or type the questions.");
        return lines;
    }

    // ------------------------------------------------------------------ parser
    private sealed class Draft
    {
        public int Number; public string Kind = ""; public decimal? Marks; public StringBuilder Stem = new();
        public List<(string Letter, string Text, bool Correct)> Options = [];
        public List<string> Answers = []; public decimal? Tolerance; public string? Explanation; public string? Topic; public string? Subject; public string? Difficulty;
        public List<string> Errors = [];
        public bool InExplanation;
    }

    public static Result Parse(IReadOnlyList<Line> lines, string subject)
    {
        var drafts = new List<Draft>();
        Draft? cur = null;
        var before = new StringBuilder();
        foreach (var raw in lines)
        {
            var text = raw.Text.Replace(' ', ' ').Replace('\t', ' ').Trim();
            if (text.Length == 0) { if (cur is not null) cur.InExplanation = false; continue; }
            var h = Header().Match(text);
            if (h.Success)
            {
                cur = new Draft { Number = int.Parse(h.Groups[1].Value), Kind = h.Groups[2].Value.Trim().ToUpperInvariant() };
                if (h.Groups[3].Success) cur.Marks = decimal.Parse(h.Groups[3].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
                if (h.Groups[4].Value.Trim().Length > 0) cur.Stem.Append(h.Groups[4].Value.Trim());
                drafts.Add(cur);
                continue;
            }
            if (cur is null) { before.AppendLine(text); continue; }
            var f = Field().Match(text);
            if (f.Success)
            {
                var name = f.Groups[1].Value.ToLowerInvariant(); var value = f.Groups[2].Value.Trim();
                cur.InExplanation = false;
                switch (name)
                {
                    case "answer" or "answers" or "correct": cur.Answers.AddRange(value.Split([';', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)); break;
                    case "tolerance":
                        if (decimal.TryParse(value.TrimStart('±', '+').Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var tol)) cur.Tolerance = Math.Abs(tol);
                        else cur.Errors.Add($"Tolerance \"{value}\" is not a number.");
                        break;
                    case "explanation" or "mark scheme": cur.Explanation = value; cur.InExplanation = true; break;
                    case "topic": cur.Topic = value; break;
                    case "subject": cur.Subject = value; break;
                    case "difficulty": cur.Difficulty = value; break;
                }
                continue;
            }
            var o = Option().Match(text);
            var isChoice = cur.Kind is "MCQ" or "SINGLE" or "MULTI" or "MULTIPLE" or "MR" or "MRQ" or "TF" or "TRUE/FALSE" or "TRUEFALSE" or "TRUE-FALSE";
            if (isChoice && o.Success && !cur.InExplanation)
            {
                var correct = o.Groups[1].Success || o.Groups[4].Success || raw.AllBold;
                cur.Options.Add((o.Groups[2].Value.ToUpperInvariant(), o.Groups[3].Value.Trim(), correct));
                continue;
            }
            if (isChoice && raw.IsListItem && !cur.InExplanation)
            {
                // Word auto-numbered list ("A." added by Word, not typed): each item is an option.
                var t = text.TrimStart('*', '✓', '✔').Trim();
                cur.Options.Add((((char)('A' + cur.Options.Count)).ToString(), t, text.StartsWith('*') || text.StartsWith('✓') || raw.AllBold));
                continue;
            }
            if (cur.InExplanation) { cur.Explanation += "\n" + text; continue; }
            if (cur.Stem.Length > 0) cur.Stem.Append('\n');
            cur.Stem.Append(text);
        }

        var fileErrors = new List<string>();
        if (drafts.Count == 0)
            fileErrors.Add("No questions were found. Each question must start with a line like:  Q1 [MCQ] (2 marks) Your question text");
        var items = drafts.Select(d => Build(d, subject)).ToList();
        foreach (var dup in items.GroupBy(i => i.Number).Where(g => g.Count() > 1))
            fileErrors.Add($"Question number {dup.Key} appears {dup.Count()} times (each will be imported).");
        return new Result(items, fileErrors);
    }

    private static Item Build(Draft d, string defaultSubject)
    {
        var errors = d.Errors;
        var stem = d.Stem.ToString().Trim();
        if (stem.Length == 0) errors.Add("The question text is missing.");
        var marks = d.Marks ?? 1;
        if (d.Marks is null) errors.Add("Marks are missing: add (2 marks) after the type.");
        if (marks <= 0 || marks != Math.Floor(marks)) errors.Add("Marks must be a whole number of at least 1.");
        QuestionType? type = d.Kind switch
        {
            "MCQ" or "SINGLE" or "SC" => QuestionType.SingleChoice,
            "MULTI" or "MULTIPLE" or "MR" or "MRQ" => QuestionType.MultipleChoice,
            "TF" or "TRUE/FALSE" or "TRUEFALSE" or "TRUE-FALSE" => QuestionType.TrueFalse,
            "NUMERIC" or "NUMBER" or "NUM" => QuestionType.Numeric,
            "SHORT" or "TEXT" or "SA" => QuestionType.ShortAnswer,
            "ESSAY" or "LONG" => QuestionType.Essay,
            _ => null,
        };
        if (type is null) { errors.Add($"Unknown type [{d.Kind}]. Use MCQ, MULTI, TF, NUMERIC, SHORT or ESSAY."); return new Item(d.Number, null, errors, stem); }

        var options = new List<QuestionOption>();
        var accepted = new List<string>();
        switch (type)
        {
            case QuestionType.SingleChoice or QuestionType.MultipleChoice:
                if (d.Options.Count < 2) errors.Add("Add at least two options (A) ..., B) ...).");
                // "Answer: B" is also accepted instead of a star.
                var keyed = d.Answers.SelectMany(a => a.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).Select(a => a.Trim('(', ')', '.').ToUpperInvariant()).ToHashSet();
                options = d.Options.Select((o, i) => new QuestionOption(Guid.NewGuid(), o.Text, o.Correct || keyed.Contains(o.Letter), i + 1)).ToList();
                var nCorrect = options.Count(o => o.IsCorrect);
                if (nCorrect == 0) errors.Add("Mark the correct option with * in front of it (or make it bold in Word, or add Answer: B).");
                if (type == QuestionType.SingleChoice && nCorrect > 1) errors.Add("[MCQ] has one correct option; use [MULTI] for several.");
                break;
            case QuestionType.TrueFalse:
                var truth = d.Answers.FirstOrDefault()?.ToLowerInvariant();
                var starred = d.Options.FirstOrDefault(o => o.Correct).Text?.ToLowerInvariant();
                var value = truth ?? starred;
                if (value is not ("true" or "false" or "t" or "f")) errors.Add("Add Answer: True or Answer: False.");
                var isTrue = value is "true" or "t";
                options = [new(Guid.NewGuid(), "True", isTrue, 1), new(Guid.NewGuid(), "False", !isTrue, 2)];
                break;
            case QuestionType.Numeric:
                foreach (var a in d.Answers)
                {
                    var (num, tol) = SplitPlusMinus(a);
                    if (decimal.TryParse(num.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) accepted.Add(v.ToString(CultureInfo.InvariantCulture));
                    else errors.Add($"Answer \"{a}\" is not a number.");
                    if (tol is not null) d.Tolerance ??= tol;
                }
                if (accepted.Count == 0) errors.Add("Add the correct value, e.g. Answer: 15");
                break;
            case QuestionType.ShortAnswer:
                accepted = d.Answers;      // empty = marked by hand
                break;
        }
        if (errors.Count > 0) return new Item(d.Number, null, errors, stem);
        var q = new Question(Guid.NewGuid(), stem, type.Value, (int)marks, d.Subject ?? defaultSubject, d.Topic ?? "Imported", d.Difficulty ?? "Intermediate",
            options, d.Explanation?.Trim(), false, accepted, type == QuestionType.Numeric ? d.Tolerance ?? 0 : null);
        return new Item(d.Number, q, [], stem);
    }

    private static (string Number, decimal? Tolerance) SplitPlusMinus(string s)
    {
        var parts = s.Split(['±', '~'], 2, StringSplitOptions.TrimEntries);
        if (parts.Length == 2 && decimal.TryParse(parts[1].Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var t)) return (parts[0], Math.Abs(t));
        return (s.Trim(), null);
    }
}
