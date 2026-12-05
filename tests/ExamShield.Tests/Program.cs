using ExamShield.Contracts;
using ExamShield.DemoData;
using ExamShield.Web.Components.Shared;
using Microsoft.AspNetCore.Components;

var suite = new ExamShieldTestSuite();
return await suite.RunAsync();

internal sealed class ExamShieldTestSuite
{
    private int _passed;
    private int _failed;

    public async Task<int> RunAsync()
    {
        await Run("seeded device counts are exact", SeededDeviceCounts);
        await Run("demo login validates role and secret", LoginValidation);
        await Run("20-device preflight has two deterministic failures", PreflightFlow);
        await Run("prepare and release persist state", DeviceCommandFlow);
        await Run("question validation and save update the bank", QuestionFlow);
        await Run("incident note and status update audit state", IncidentFlow);
        await Run("attempt answers persist and submit a DEMO receipt", AttemptFlow);
        await Run("60-second countdown expires deterministically", CountdownFlow);
        await Run("connected staff routes replace the mock navigation", RouteInventory);
        await Run("Liquid Obsidian components compile into web assembly", ComponentInventory);

        Console.WriteLine();
        Console.WriteLine($"ExamShield tests: {_passed} passed, {_failed} failed.");
        return _failed == 0 ? 0 : 1;
    }

    private async Task Run(string name, Func<Task> test)
    {
        try { await test(); _passed++; Console.WriteLine($"PASS  {name}"); }
        catch (Exception error) { _failed++; Console.WriteLine($"FAIL  {name}\n      {error.Message}"); }
    }

    private static DemoStore NewStore() => new(new DemoClock());

    private static async Task SeededDeviceCounts()
    {
        var devices = await NewStore().GetDevicesAsync(DemoIds.HallA);
        Equal(40, devices.Count, "total");
        Equal(36, devices.Count(device => device.Status == DeviceStatus.Ready), "ready");
        Equal(2, devices.Count(device => device.Status == DeviceStatus.Attention), "attention");
        Equal(2, devices.Count(device => device.Status == DeviceStatus.Offline), "offline");
    }

    private static async Task LoginValidation()
    {
        var store = NewStore();
        var failed = await store.SignInAsync("admin@examshield.demo", "wrong", Role.SuperAdmin);
        True(!failed.Succeeded, "invalid password must fail");
        var passed = await store.SignInAsync("admin@examshield.demo", "demo123", Role.SuperAdmin);
        True(passed.Succeeded && passed.User?.Role == Role.SuperAdmin, "admin login must set role");
    }

    private static async Task PreflightFlow()
    {
        var store = NewStore();
        var ready = (await store.GetDevicesAsync(DemoIds.HallA)).Where(device => device.Status == DeviceStatus.Ready).Take(20).Select(device => device.Id).ToArray();
        var results = await store.PreflightAsync(ready);
        Equal(20, results.Count, "preflight count");
        Equal(2, results.Count(result => !result.Passed), "failed prerequisites");
    }

    private static async Task DeviceCommandFlow()
    {
        var store = NewStore();
        var ids = (await store.GetDevicesAsync(DemoIds.HallA)).Where(device => device.Status == DeviceStatus.Ready).Take(4).Select(device => device.Id).ToArray();
        var prepared = await store.ExecuteAsync(CommandKind.PrepareAndLock, ids);
        Equal(4, prepared.Count(receipt => receipt.Acknowledged), "prepare receipts");
        Equal(4, (await store.GetDevicesAsync()).Count(device => ids.Contains(device.Id) && device.Status == DeviceStatus.Locked), "locked state");
        await store.ExecuteAsync(CommandKind.Release, ids);
        Equal(4, (await store.GetDevicesAsync()).Count(device => ids.Contains(device.Id) && device.Status == DeviceStatus.Released), "released state");
    }

    private static async Task QuestionFlow()
    {
        var store = NewStore();
        var before = (await store.SearchAsync()).Count;
        var threw = false;
        try { await store.SaveAsync(new Question(Guid.NewGuid(), "", QuestionType.Essay, 0, "CS", "Test", "Foundation", [])); }
        catch (ArgumentException) { threw = true; }
        True(threw, "blank question must fail validation");
        await store.SaveAsync(new Question(Guid.NewGuid(), "Explain a queue.", QuestionType.ShortAnswer, 3, "CS", "Queues", "Foundation", []));
        Equal(before + 1, (await store.SearchAsync()).Count, "saved bank count");
    }

    private static async Task IncidentFlow()
    {
        var store = NewStore();
        var incident = (await store.GetAsync(DemoIds.Session)).First();
        incident = await store.AddNoteAsync(incident.Id, "Candidate was reminded of the demo boundary.");
        Equal("Candidate was reminded of the demo boundary.", incident.Note, "incident note");
        incident = await store.SetStatusAsync(incident.Id, "Resolved");
        Equal("Resolved", incident.Status, "incident status");
        True((await store.GetAuditAsync()).Any(entry => entry.Action.Contains("Incident", StringComparison.OrdinalIgnoreCase)), "audit event");
    }

    private static async Task AttemptFlow()
    {
        var store = NewStore();
        var attempt = await store.GetOrCreateAsync(DemoIds.DataStructuresExam, DemoIds.Candidate);
        attempt = await store.SaveAnswerAsync(attempt.Id, new Answer(Guid.Parse("60000000-0000-0000-0000-000000000001"), [], "Queue", AnswerSaveState.MockServerConfirmed, DateTimeOffset.MinValue));
        Equal(1, attempt.Answers.Count, "answer count");
        var receipt = await store.SubmitAsync(attempt.Id, false);
        True(receipt.IsDemo && receipt.Status.Contains("DEMO", StringComparison.Ordinal), "demo receipt label");
    }

    private static Task CountdownFlow()
    {
        var timer = new DemoCountdown(60);
        for (var tick = 0; tick < 59; tick++) True(!timer.Tick(), $"must not expire on tick {tick + 1}");
        True(timer.Tick(), "must expire on tick 60");
        Equal(0, timer.RemainingSeconds, "remaining seconds");
        return Task.CompletedTask;
    }

    private static Task RouteInventory()
    {
        var routes = typeof(GlassCard).Assembly.GetTypes().SelectMany(type => type.GetCustomAttributes(typeof(RouteAttribute), false).Cast<RouteAttribute>()).Select(attribute => attribute.Template).ToArray();
        foreach (var required in new[] { "/admin/seating", "/admin/submissions", "/admin/users", "/examiner/builder", "/examiner/schedule", "/examiner/submissions", "/examiner/marking", "/examiner/results", "/examiner/import", "/invigilator/incidents", "/invigilator/seating", "/invigilator/submissions" })
            True(routes.Contains(required), $"missing {required}");
        foreach (var removed in new[] { "/admin/pilot", "/admin/policies", "/examiner/security-profile", "/invigilator/pilot-health" })
            True(!routes.Contains(removed), $"mock route still exposed: {removed}");
        return Task.CompletedTask;
    }

    private static Task ComponentInventory()
    {
        var assembly = typeof(GlassCard).Assembly;
        foreach (var name in new[] { "AppIcon", "GlassCard", "GlassButton", "GlassModal", "ToastHost", "StatusBadge", "StatTile" }) True(assembly.GetTypes().Any(type => type.Name == name), $"missing component {name}");
        return Task.CompletedTask;
    }

    private static void Equal<T>(T expected, T actual, string label)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new InvalidOperationException($"{label}: expected {expected}, received {actual}.");
    }
    private static void True(bool value, string label)
    {
        if (!value) throw new InvalidOperationException(label);
    }
}
