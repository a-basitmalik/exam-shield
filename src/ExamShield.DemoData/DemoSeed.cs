using ExamShield.Contracts;

namespace ExamShield.DemoData;

public static class DemoSeed
{
    public static IReadOnlyList<Hall> Halls() =>
    [
        new(DemoIds.HallA, "Hall A", "Computing Block · Lab 1", 40),
        new(DemoIds.HallB, "Hall B", "Computing Block · Lab 2", 32),
        new(DemoIds.HallC, "Hall C", "Library Annex · Lab 3", 24)
    ];

    public static IReadOnlyList<User> Users()
    {
        var users = new List<User>
        {
            new(DemoIds.Admin, "Ayesha Rahman", "admin@examshield.demo", Role.SuperAdmin),
            new(DemoIds.Examiner, "Dr. Omar Shah", "examiner@examshield.demo", Role.Examiner),
            new(DemoIds.Invigilator, "Mariam Ali", "invigilator@examshield.demo", Role.Invigilator),
            new(DemoIds.Candidate, "Ali Khan", "student@examshield.demo", Role.Student, CandidateNumber: "024")
        };
        for (var index = 1; index <= 39; index++)
        {
            var number = index == 24 ? 40 : index;
            users.Add(new User(
                Guid.Parse($"10000000-0000-0000-0001-{number:000000000000}"),
                $"Demo Candidate {number:00}",
                $"candidate{number:00}@examshield.demo",
                Role.Student,
                CandidateNumber: number.ToString("000")));
        }
        return users;
    }

    public static IReadOnlyList<Device> Devices(DateTimeOffset now)
    {
        var devices = new List<Device>();
        for (var number = 1; number <= 40; number++)
        {
            var status = number switch
            {
                9 or 16 => DeviceStatus.Attention,
                22 or 33 => DeviceStatus.Offline,
                _ => DeviceStatus.Ready
            };
            devices.Add(new Device(
                Guid.Parse($"30000000-0000-0000-0000-{number:000000000000}"),
                $"PC-{number:00}",
                $"LAB-A-{number:00}",
                DemoIds.HallA,
                status,
                status == DeviceStatus.Offline ? now.AddMinutes(-43 - number) : now.AddSeconds(-number),
                "1.4.0-demo",
                "Windows 11 Education · simulated",
                number <= 28 ? $"Candidate {number:00}" : null,
                number <= 28 ? DemoIds.DataStructuresExam : null));
        }
        return devices;
    }

    public static IReadOnlyList<Exam> Exams(DateTimeOffset now) =>
    [
        new(DemoIds.DataStructuresExam, "DS-MID-26", "Data Structures — Midterm", "Computer Science", ExamStatus.Scheduled, now.AddMinutes(45), TimeSpan.FromMinutes(60), 40, DemoIds.Examiner, DemoIds.HallA, "Answer all questions. Calculators are not required."),
        new(DemoIds.AlgorithmsExam, "ALG-QZ-04", "Algorithms — Quiz 4", "Computer Science", ExamStatus.Draft, now.AddDays(2), TimeSpan.FromMinutes(30), 20, DemoIds.Examiner, DemoIds.HallB),
        new(Guid.Parse("40000000-0000-0000-0000-000000000003"), "DB-FIN-25", "Database Systems — Final", "Computer Science", ExamStatus.Completed, now.AddDays(-5), TimeSpan.FromMinutes(120), 100, DemoIds.Examiner, DemoIds.HallB),
        new(Guid.Parse("40000000-0000-0000-0000-000000000004"), "NET-MID-26", "Computer Networks — Midterm", "Computer Science", ExamStatus.Scheduled, now.AddHours(4), TimeSpan.FromMinutes(75), 50, DemoIds.Examiner, DemoIds.HallC)
    ];

    public static IReadOnlyList<Question> Questions()
    {
        QuestionOption Option(int q, int o, string text, bool correct = false) =>
            new(Guid.Parse($"70000000-0000-0000-{q:0000}-{o:000000000000}"), text, correct, o);
        return
        [
            new(Guid.Parse("60000000-0000-0000-0000-000000000001"), "Which data structure follows the FIFO principle?", QuestionType.SingleChoice, 2, "Data Structures", "Queues", "Foundation", [Option(1,1,"Stack"), Option(1,2,"Queue",true), Option(1,3,"Tree"), Option(1,4,"Graph")], "A queue removes items in first-in, first-out order."),
            new(Guid.Parse("60000000-0000-0000-0000-000000000002"), "Select every operation whose average complexity is O(1) for a hash table.", QuestionType.MultipleChoice, 3, "Data Structures", "Hashing", "Intermediate", [Option(2,1,"Insert",true), Option(2,2,"Lookup",true), Option(2,3,"Full sort"), Option(2,4,"Delete",true)]),
            new(Guid.Parse("60000000-0000-0000-0000-000000000003"), "Explain one practical use of a priority queue.", QuestionType.ShortAnswer, 5, "Data Structures", "Queues", "Intermediate", []),
            new(Guid.Parse("60000000-0000-0000-0000-000000000004"), "Compare adjacency lists and matrices for sparse graphs. Discuss time and space trade-offs.", QuestionType.Essay, 10, "Data Structures", "Graphs", "Advanced", []),
            new(Guid.Parse("60000000-0000-0000-0000-000000000005"), "A binary search tree always remains balanced after insertion.", QuestionType.TrueFalse, 2, "Data Structures", "Trees", "Foundation", [Option(5,1,"True"), Option(5,2,"False",true)])
        ];
    }

    public static IReadOnlyList<Incident> Incidents(DateTimeOffset now) =>
    [
        new(Guid.Parse("80000000-0000-0000-0000-000000000001"), DemoIds.Session, DemoIds.Candidate, Guid.Parse("30000000-0000-0000-0000-000000000024"), IncidentSeverity.Attention, "Restricted action", "Application-switch attempt generated by the demo scenario.", now.AddMinutes(-7), "Open"),
        new(Guid.Parse("80000000-0000-0000-0000-000000000002"), DemoIds.Session, null, Guid.Parse("30000000-0000-0000-0000-000000000022"), IncidentSeverity.Critical, "Connection", "PC-22 stopped reporting in the simulated monitor.", now.AddMinutes(-11), "Escalated"),
        new(Guid.Parse("80000000-0000-0000-0000-000000000003"), DemoIds.Session, null, Guid.Parse("30000000-0000-0000-0000-000000000009"), IncidentSeverity.Information, "Readiness", "Second-display check requires review in the mock preflight.", now.AddMinutes(-18), "Resolved")
    ];

    public static IReadOnlyList<Notification> Notifications(DateTimeOffset now) =>
    [
        new(Guid.Parse("90000000-0000-0000-0000-000000000001"), "Preflight due", "Data Structures — Midterm starts in 45 minutes.", IncidentSeverity.Attention, now.AddMinutes(-3), Route: "/admin/exam-control"),
        new(Guid.Parse("90000000-0000-0000-0000-000000000002"), "Two devices offline", "PC-22 and PC-33 need attention before assignment.", IncidentSeverity.Critical, now.AddMinutes(-8), Route: "/admin/devices"),
        new(Guid.Parse("90000000-0000-0000-0000-000000000003"), "Question bank updated", "Three questions were revised by Dr. Omar Shah.", IncidentSeverity.Information, now.AddHours(-1), Route: "/examiner/questions")
    ];
}
