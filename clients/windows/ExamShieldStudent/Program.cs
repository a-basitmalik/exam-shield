using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Web.WebView2.WinForms;

namespace ExamShield.Student;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        using var mutex = new Mutex(true, "ExamShieldStudentSingleInstance", out var first);
        if (!first) return;
        var cfg = HostConfig.Load();
        if (cfg.Kiosk) ShellForm.RestoreSystem();   // repair after a crash that left the taskbar hidden or Task Manager off
        AppDomain.CurrentDomain.ProcessExit += (_, _) => { if (cfg.Kiosk) ShellForm.RestoreSystem(); };
        Application.Run(new ShellForm(cfg));
    }
}

internal sealed record HostConfig(Uri Url, bool Kiosk, string ExitCode, string SyncUser, string SyncPassword)
{
    public const string Version = "1.2";

    public static HostConfig Load()
    {
        var url = "https://examshield.nalexustechnologies.com/candidate/";
        var kiosk = true;
        var exit = "";
        var syncUser = "upload";            // the account that uploads saved work, signed in or not
        var syncPassword = "upload1234";
        var path = Path.Combine(AppContext.BaseDirectory, "examshield.json");
        if (File.Exists(path))
        {
            var json = JsonNode.Parse(File.ReadAllText(path));
            url = json?["url"]?.GetValue<string>() ?? url;
            kiosk = json?["kiosk"]?.GetValue<bool>() ?? kiosk;
            exit = json?["exitCode"]?.GetValue<string>() ?? "";
            syncUser = json?["syncUser"]?.GetValue<string>() ?? syncUser;
            syncPassword = json?["syncPassword"]?.GetValue<string>() ?? syncPassword;
        }
        url = Environment.GetEnvironmentVariable("EXAMSHIELD_URL") ?? url;
        if (Environment.GetEnvironmentVariable("EXAMSHIELD_KIOSK") is { } k) kiosk = k != "0";
        return new HostConfig(new Uri(url), kiosk, Environment.GetEnvironmentVariable("EXAMSHIELD_EXIT_CODE") ?? exit, syncUser, syncPassword);
    }
}

/// <summary>Defines the same window.webkit.messageHandlers surface the macOS app exposes, so candidate.js runs unchanged.</summary>
internal static class Bridge
{
    public const string Script = """
    (() => {
      const pending = new Map(); let seq = 0;
      chrome.webview.addEventListener('message', e => {
        const m = e.data; if (!m || m.id == null) return;
        const p = pending.get(m.id); if (!p) return; pending.delete(m.id);
        m.error ? p.reject(new Error(m.error)) : p.resolve(m.result);
      });
      const call = (name, body) => new Promise((resolve, reject) => {
        const id = ++seq; pending.set(id, { resolve, reject });
        chrome.webview.postMessage({ id, name, body });
      });
      const post = (name, body) => chrome.webview.postMessage({ name, body });
      window.webkit = { messageHandlers: {
        examshield: { postMessage: b => post('examshield', b) },
        examshieldLocal: { postMessage: b => call('examshieldLocal', b) },
        examshieldSpelling: { postMessage: b => call('examshieldSpelling', b) }
      } };
      if (KIOSK_ENABLED) {
        const root = () => document.documentElement;
        Object.defineProperty(Document.prototype, 'fullscreenElement', { get: () => root(), configurable: true });
        Object.defineProperty(Document.prototype, 'fullscreenEnabled', { get: () => true, configurable: true });
        Element.prototype.requestFullscreen = () => Promise.resolve();
        Document.prototype.exitFullscreen = () => Promise.resolve();
      }
      let last = null;
      const report = () => {
        const inTest = /^#\/test\//.test(location.hash);
        if (inTest !== last) { last = inTest; post('examshield', { inTest }); }
      };
      window.addEventListener('hashchange', report); setInterval(report, 500); report();
    })();
    """;
}

internal sealed class ShellForm : Form
{
    private readonly HostConfig config;
    private readonly WebView2 web = new() { Dock = DockStyle.Fill };
    private readonly LocalJournal journal;
    private readonly List<Form> covers = new();
    private KeyBlocker? keys;
    private readonly System.Windows.Forms.Timer presence = new() { Interval = 15_000 };
    private readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(8) };
    private bool inTest;
    private bool locked;
    private bool offlinePage;                 // showing the copy of the exam site saved on this computer
    private CoreWebView2Environment? environment;
    private bool exiting;
    private readonly System.Windows.Forms.Timer guard = new() { Interval = 400 };

    private const int WmSysCommand = 0x0112, ScMinimize = 0xF020, ScMaximize = 0xF030, ScRestore = 0xF120, ScMove = 0xF010, ScSize = 0xF000, ScClose = 0xF060;
    [DllImport("user32.dll")] private static extern nint FindWindow(string cls, string? title);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hwnd, int cmd);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();

    /// Puts the form back in front, full size, whenever anything minimises it or takes focus.
    private void Reclaim()
    {
        if (exiting || !locked) return;
        if (WindowState != FormWindowState.Normal) WindowState = FormWindowState.Normal;
        var screen = Screen.PrimaryScreen ?? Screen.AllScreens[0];
        if (Bounds != screen.Bounds) Bounds = screen.Bounds;
        if (!TopMost) TopMost = true;
        if (GetForegroundWindow() != Handle) { Activate(); SetForegroundWindow(Handle); }
        if (!web.Focused && web.CoreWebView2 is not null) web.Focus();
    }

    internal static void RestoreSystem() { HideTaskbar(false); SetTaskManager(true); }

    private static void HideTaskbar(bool hide)
    {
        foreach (var cls in new[] { "Shell_TrayWnd", "Shell_SecondaryTrayWnd" })
        { var h = FindWindow(cls, null); if (h != 0) ShowWindow(h, hide ? 0 : 5); }
    }

    /// Task Manager is disabled for the current user while the exam app is open (no administrator rights needed).
    private static void SetTaskManager(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Policies\System");
            if (enabled) key.DeleteValue("DisableTaskMgr", false); else key.SetValue("DisableTaskMgr", 1, RegistryValueKind.DWord);
        }
        catch { /* policy blocked: the key filter below still stops Ctrl+Shift+Esc */ }
    }

    /// Locks the computer to the exam (borderless, always on top, other screens black, shortcuts blocked) or releases it again.
    private void SetLocked(bool on)
    {
        if (!config.Kiosk || on == locked || exiting) return;
        locked = on;
        if (on)
        {
            var screen = Screen.PrimaryScreen ?? Screen.AllScreens[0];
            WindowState = FormWindowState.Normal;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            Bounds = screen.Bounds;
            foreach (var other in Screen.AllScreens.Where(x => !Equals(x, screen)))
            {
                var cover = new Form { FormBorderStyle = FormBorderStyle.None, BackColor = Color.Black, TopMost = true, ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Bounds = other.Bounds };
                cover.Show();
                covers.Add(cover);
            }
            keys = new KeyBlocker();
            HideTaskbar(true); SetTaskManager(false);
            guard.Start();
            Activate(); web.Focus();
        }
        else
        {
            guard.Stop();
            keys?.Dispose(); keys = null;
            foreach (var c in covers) c.Close();
            covers.Clear();
            HideTaskbar(false); SetTaskManager(true);
            TopMost = false;
            FormBorderStyle = FormBorderStyle.Sizable;
            ShowInTaskbar = true;
            WindowState = FormWindowState.Maximized;
            Activate();
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (locked && !exiting && m.Msg == WmSysCommand)
        {
            var cmd = m.WParam.ToInt32() & 0xFFF0;
            if (cmd is ScMinimize or ScMaximize or ScRestore or ScMove or ScSize || cmd == ScClose) return;
        }
        base.WndProc(ref m);
    }

    public ShellForm(HostConfig config)
    {
        this.config = config;
        journal = new LocalJournal(config.Url);
        Text = "ExamShield Student";
        try { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!); } catch { /* default icon */ }
        BackColor = Color.White;
        Controls.Add(web);
        // Before an exam the app is an ordinary window (minimise, maximise, close). SetLocked(true) takes over once a test opens.
        StartPosition = FormStartPosition.CenterScreen;
        WindowState = FormWindowState.Maximized;
        MinimumSize = new Size(900, 640);
        Deactivate += (_, _) => { if (locked && !exiting) { Activate(); BringToFront(); } };
        guard.Tick += (_, _) => Reclaim();
        Load += async (_, _) => await InitAsync();
        presence.Tick += async (_, _) => await SendPresenceAsync();
    }

    private bool IsCandidate(string? uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var u)) return false;
        return u.Scheme == config.Url.Scheme && u.Host == config.Url.Host && u.Port == config.Url.Port &&
               (u.AbsolutePath == "/candidate" || u.AbsolutePath == "/candidate/");
    }

    private async Task InitAsync()
    {
        var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ExamShield Student", "webview");
        var env = await CoreWebView2Environment.CreateAsync(userDataFolder: data);
        environment = env;
        await web.EnsureCoreWebView2Async(env);
        var core = web.CoreWebView2;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.Settings.IsSwipeNavigationEnabled = false;
        core.Settings.IsPinchZoomEnabled = false;
        core.Settings.UserAgent += $" ExamShieldStudent/{HostConfig.Version} (Windows)";
        await core.AddScriptToExecuteOnDocumentCreatedAsync(Bridge.Script.Replace("KIOSK_ENABLED", config.Kiosk ? "true" : "false"));
        core.NavigationStarting += (_, e) => { if (!IsCandidate(e.Uri) && e.Uri != "about:blank" && !e.Uri.StartsWith("data:")) e.Cancel = true; };
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.PermissionRequested += (_, e) =>
        {
            var media = e.PermissionKind is CoreWebView2PermissionKind.Camera or CoreWebView2PermissionKind.Microphone;
            e.State = media && IsCandidate(core.Source) ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
        };
        // Without a connection the saved copy of the exam site is served at its real address, so it keeps its storage and same-origin calls.
        var origin = config.Url.GetLeftPart(UriPartial.Authority);
        core.AddWebResourceRequestedFilter(origin + "/candidate*", CoreWebView2WebResourceContext.Document);
        core.WebResourceRequested += (_, e) =>
        {
            if (!offlinePage || !IsCandidate(e.Request.Uri) || environment is null) return;
            try
            {
                if (journal.Get("bundle")?.GetValue<string>() is not { Length: > 1000 } page) return;
                var body = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(page));
                e.Response = environment.CreateWebResourceResponse(body, 200, "OK", "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store");
            }
            catch (Exception) { /* fall through to the network error page */ }
        };
        core.NavigationCompleted += (_, e) =>
        {
            if (e.IsSuccess || e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled) return;
            if (!offlinePage && HasOfflineCopy()) { offlinePage = true; core.Navigate(config.Url.AbsoluteString()); return; }
            ShowOffline();
        };
        core.WebMessageReceived += OnMessage;
        core.Navigate(config.Url.AbsoluteString());
        presence.Start();
        _ = SendPresenceAsync();
        web.Focus();
    }

    private bool HasOfflineCopy()
    {
        try { return journal.List("bundle").Contains("bundle"); } catch (Exception) { return false; }
    }

    private void ShowOffline()
    {
        web.CoreWebView2.NavigateToString($"<body style='font-family:Segoe UI;display:grid;place-items:center;height:90vh;color:#333'><div style='text-align:center'><h2>Cannot reach the exam server</h2><p>Check the internet connection.</p><button onclick=\"location.href='{config.Url}'\" style='font-size:16px;padding:10px 20px'>Try again</button></div></body>");
    }

    private void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!IsCandidate(e.Source)) return;
        JsonNode? msg;
        try { msg = JsonNode.Parse(e.WebMessageAsJson); } catch { return; }
        var name = msg?["name"]?.GetValue<string>();
        var id = msg?["id"]?.GetValue<long?>();
        var body = msg?["body"];
        if (name == "examshield")
        {
            if (body?["inTest"] is JsonValue t && t.TryGetValue<bool>(out var flag)) { inTest = flag; SetLocked(flag); }
            if (body?["logout"] is JsonValue l && l.TryGetValue<bool>(out var lo) && lo) { inTest = false; Exit(); }
            if (body?["goOnline"] is JsonValue g && g.TryGetValue<bool>(out var online) && online && !inTest)
            {
                offlinePage = false;              // the saved copy reached the server again: load the live site
                web.CoreWebView2.Navigate(config.Url.AbsoluteString());
            }
            return;
        }
        if (id is null) return;
        object? result = null; string? error = null;
        try
        {
            if (name == "examshieldLocal") result = HandleLocal(body);
            else if (name == "examshieldSpelling") result = Array.Empty<string>();   // WebView2 underlines misspellings natively
            else error = "Unknown handler";
        }
        catch (Exception ex) { error = ex is IOException or System.Security.Cryptography.CryptographicException ? "Could not use the encrypted copy on this computer" : "Invalid local backup request"; }
        web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { id, result, error }));
    }

    private object? HandleLocal(JsonNode? body)
    {
        var op = body?["operation"]?.GetValue<string>() ?? throw new InvalidDataException();
        if (op == "assessment") return config.Kiosk ? "managed" : "standard";
        if (op == "device") return journal.WorkstationToken;
        if (op == "faceCount") throw new NotSupportedException();
        var name = body?["name"]?.GetValue<string>() ?? "";
        switch (op)
        {
            case "capabilities": return new JsonObject { ["vault"] = 1, ["offline"] = 1, ["platform"] = "Windows", ["version"] = HostConfig.Version, ["offlinePage"] = offlinePage };
            case "syncCredentials": return new JsonObject { ["username"] = config.SyncUser, ["password"] = config.SyncPassword };
            case "vaultList": return journal.List(body?["prefix"]?.GetValue<string>() ?? "");
            case "vaultGet": return journal.Get(name);
            case "vaultPut": journal.Put(name, body?["value"] ?? throw new InvalidDataException()); return true;
            case "vaultDelete": journal.Delete(name); return true;
        }
        var attempt = Guid.Parse(body?["attemptId"]?.GetValue<string>() ?? throw new InvalidDataException());
        switch (op)
        {
            case "read": return journal.Read(attempt);
            case "write": journal.Write(body?["snapshot"] ?? throw new InvalidDataException(), attempt); return true;
            case "clear": journal.Clear(attempt); return true;
            default: throw new InvalidDataException();
        }
    }

    private async Task SendPresenceAsync()
    {
        try
        {
            var request = new HttpRequestMessage(HttpMethod.Post, new Uri(config.Url, "/api/candidate/workstation"))
            { Content = JsonContent.Create(new { name = Environment.MachineName, platform = "Windows", version = HostConfig.Version }) };
            request.Headers.Add("X-ExamShield-Device", journal.WorkstationToken);
            using var _ = await http.SendAsync(request);
        }
        catch { /* offline: next tick */ }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.Alt | Keys.Shift | Keys.E)) { EmergencyExit(); return true; }
        if (locked && (keyData.HasFlag(Keys.Alt) || keyData == Keys.F5 || keyData == (Keys.Control | Keys.R) || keyData == Keys.F11 || keyData == Keys.BrowserBack)) return true;
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void EmergencyExit()
    {
        if (config.ExitCode.Length == 0) return;
        using var dialog = new Form { Text = "Invigilator exit", Width = 360, Height = 160, StartPosition = FormStartPosition.CenterScreen, TopMost = true, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false };
        var box = new TextBox { UseSystemPasswordChar = true, Left = 16, Top = 40, Width = 310 };
        var ok = new Button { Text = "Exit", Left = 160, Top = 78, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Cancel", Left = 250, Top = 78, DialogResult = DialogResult.Cancel };
        dialog.Controls.AddRange(new Control[] { new Label { Text = "Enter the exit code (saved answers stay on the server).", Left = 16, Top = 12, Width = 320 }, box, ok, cancel });
        dialog.AcceptButton = ok;
        if (dialog.ShowDialog() == DialogResult.OK && box.Text == config.ExitCode) { inTest = false; Exit(); }
    }

    private void Exit()
    {
        exiting = true;
        guard.Stop();
        if (config.Kiosk) { HideTaskbar(false); SetTaskManager(true); }
        keys?.Dispose(); keys = null;
        foreach (var c in covers) c.Close();
        Close();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (locked && !exiting) { e.Cancel = true; return; }      // no closing during an exam
        if (config.Kiosk) { HideTaskbar(false); SetTaskManager(true); }
        base.OnFormClosing(e);
    }
}

internal static class UriExt { public static string AbsoluteString(this Uri u) => u.AbsoluteUri; }
