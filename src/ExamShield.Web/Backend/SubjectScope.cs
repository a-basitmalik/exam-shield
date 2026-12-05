using ExamShield.Contracts;

namespace ExamShield.Web.Backend;

/// The subjects the signed-in examiner or invigilator works on, and the one they have chosen to view.
/// Staff with no subjects assigned (and administrators) see every subject.
public sealed class SubjectScope
{
    public IReadOnlyList<string> Allowed { get; private set; } = [];
    public string Selected { get; private set; } = "";
    public bool Restricted { get; private set; }
    public bool Loaded { get; private set; }

    public void Load(IReadOnlyList<string> subjects, bool restricted)
    {
        Allowed = subjects; Restricted = restricted; Loaded = true;
        if (Selected.Length > 0 && !subjects.Contains(Selected, StringComparer.OrdinalIgnoreCase)) Selected = "";
    }

    public void Select(string? subject) => Selected = subject?.Trim() ?? "";

    public bool Matches(string? subject)
    {
        subject = (subject ?? "").Trim();
        if (Selected.Length > 0) return subject.Equals(Selected, StringComparison.OrdinalIgnoreCase);
        return !Restricted || Allowed.Contains(subject, StringComparer.OrdinalIgnoreCase);
    }

    public List<Exam> Apply(IEnumerable<Exam> exams) => exams.Where(e => Matches(e.Subject)).ToList();
}
