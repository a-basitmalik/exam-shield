// ExamShield Student hosts the candidate site and keeps an on-disk exam draft.
// Apple assessment sessions require a signed build with the approved entitlement.
// Local kiosk mode is a separate test option. Build with clients/macos/build.sh.

import AppKit
import WebKit
import AutomaticAssessmentConfiguration
import Vision

let examURL = URL(string: Bundle.main.object(forInfoDictionaryKey: "ExamShieldURL") as? String
                  ?? "https://examshield.nalexustechnologies.com/candidate/")!
let allowedHost = examURL.host ?? ""
let kiosk = Bundle.main.object(forInfoDictionaryKey: "ExamShieldKiosk") as? Bool ?? false
let exitCode = Bundle.main.object(forInfoDictionaryKey: "ExamShieldExitCode") as? String
let managedAssessment = Bundle.main.object(forInfoDictionaryKey: "ExamShieldManagedAssessment") as? Bool ?? false
/// The service account the app uses to upload saved work, signed in or not.
let syncUser = Bundle.main.object(forInfoDictionaryKey: "ExamShieldSyncUser") as? String ?? "upload"
let syncPassword = Bundle.main.object(forInfoDictionaryKey: "ExamShieldSyncPassword") as? String ?? "upload1234"
let appVersion = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "1.4"

/// Reports whether a test is open and bridges fullscreen in local kiosk mode.
let bridgeScript = """
(() => {
  const root = () => document.documentElement;
  if (KIOSK_ENABLED) {
    Object.defineProperty(Document.prototype, 'fullscreenElement', { get: () => root(), configurable: true });
    Object.defineProperty(Document.prototype, 'fullscreenEnabled', { get: () => true, configurable: true });
    Element.prototype.requestFullscreen = function () { return Promise.resolve(); };
    Document.prototype.exitFullscreen = function () { return Promise.resolve(); };
  }
  let last = null;
  const report = () => {
    const inTest = /^#\\/test\\//.test(location.hash);
    if (inTest !== last) { last = inTest; window.webkit.messageHandlers.examshield.postMessage({ inTest }); }
  };
  window.addEventListener('hashchange', report);
  setInterval(report, 500);
  report();
})();
"""

final class AppDelegate: NSObject, NSApplicationDelegate, WKNavigationDelegate, WKScriptMessageHandler, WKScriptMessageHandlerWithReply, WKUIDelegate, AEAssessmentSessionDelegate {
    var window: NSWindow!
    var web: WKWebView!
    var covers: [NSWindow] = []
    var quitButton: NSButton!
    private var journal: LocalJournal?
    private var presenceTimer: Timer?
    private var assessment: AEAssessmentSession?
    private var assessmentReply: ((Any?, String?) -> Void)?
    var inTest = false { didSet { quitButton.isHidden = inTest } }

    func applicationDidFinishLaunching(_ note: Notification) {
        let screen = NSScreen.main ?? NSScreen.screens[0]
        journal = try? LocalJournal(origin: examURL)

        let config = WKWebViewConfiguration()
        config.websiteDataStore = .default()
        let controller = WKUserContentController()
        let script = bridgeScript.replacingOccurrences(of: "KIOSK_ENABLED", with: kiosk ? "true" : "false")
        controller.addUserScript(WKUserScript(source: script, injectionTime: .atDocumentStart, forMainFrameOnly: true))
        controller.add(self, name: "examshield")
        controller.addScriptMessageHandler(self, contentWorld: .page, name: "examshieldSpelling")
        controller.addScriptMessageHandler(self, contentWorld: .page, name: "examshieldLocal")
        config.userContentController = controller
        config.preferences.isElementFullscreenEnabled = !kiosk

        web = WKWebView(frame: screen.frame, configuration: config)
        web.navigationDelegate = self
        web.uiDelegate = self
        web.allowsBackForwardNavigationGestures = false
        web.allowsMagnification = false
        web.customUserAgent = (web.value(forKey: "userAgent") as? String ?? "") + " ExamShieldStudent/\(appVersion)"

        if kiosk {
            window = KioskWindow(contentRect: screen.frame, styleMask: [.borderless], backing: .buffered, defer: false, screen: screen)
            window.level = .mainMenu + 1
            window.collectionBehavior = [.canJoinAllSpaces, .fullScreenPrimary, .stationary, .ignoresCycle]
            window.isMovable = false
        } else {
            let size = NSSize(width: min(1200, screen.visibleFrame.width - 40), height: min(850, screen.visibleFrame.height - 40))
            window = NSWindow(contentRect: NSRect(origin: .zero, size: size), styleMask: [.titled, .closable, .miniaturizable, .resizable], backing: .buffered, defer: false)
            window.title = "ExamShield Student"
            window.center()
        }
        window.backgroundColor = .white
        window.contentView = web

        quitButton = NSButton(title: "Quit ExamShield", target: self, action: #selector(quitPressed))
        quitButton.bezelStyle = .rounded
        quitButton.frame = NSRect(x: screen.frame.width - 170, y: 14, width: 150, height: 30)
        quitButton.autoresizingMask = [.minXMargin, .maxYMargin]
        if kiosk { web.addSubview(quitButton) }

        // Black out every other display.
        for other in NSScreen.screens where kiosk && other != screen {
            let cover = KioskWindow(contentRect: other.frame, styleMask: [.borderless], backing: .buffered, defer: false, screen: other)
            cover.level = .mainMenu + 1
            cover.backgroundColor = .black
            cover.collectionBehavior = [.canJoinAllSpaces, .stationary, .ignoresCycle]
            cover.orderFrontRegardless()
            covers.append(cover)
        }

        if kiosk { lock() }
        window.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
        web.load(URLRequest(url: examURL))
        sendPresence()
        presenceTimer = Timer.scheduledTimer(withTimeInterval: 15, repeats: true) { [weak self] _ in self?.sendPresence() }

        guard kiosk else { return }
        // If anything steals focus (a notification, a dialog), take it straight back.
        NotificationCenter.default.addObserver(forName: NSApplication.didResignActiveNotification, object: nil, queue: .main) { [weak self] _ in
            NSApp.activate(ignoringOtherApps: true)
            self?.window.makeKeyAndOrderFront(nil)
        }
        NSWorkspace.shared.notificationCenter.addObserver(forName: NSWorkspace.didActivateApplicationNotification, object: nil, queue: .main) { [weak self] n in
            guard let app = n.userInfo?[NSWorkspace.applicationUserInfoKey] as? NSRunningApplication, app != NSRunningApplication.current else { return }
            NSApp.activate(ignoringOtherApps: true)
            self?.window.makeKeyAndOrderFront(nil)
        }
        NSEvent.addLocalMonitorForEvents(matching: .keyDown) { [weak self] e in self?.filterKey(e) ?? e }
    }

    /// Kiosk mode: what the operating system allows while the app is in front.
    func lock() {
        NSApp.presentationOptions = [.hideDock, .hideMenuBar, .disableProcessSwitching, .disableForceQuit,
                                     .disableSessionTermination, .disableHideApplication, .disableAppleMenu,
                                     .disableMenuBarTransparency]
    }

    func filterKey(_ e: NSEvent) -> NSEvent? {
        let flags = e.modifierFlags.intersection(.deviceIndependentFlagsMask)
        let key = e.charactersIgnoringModifiers?.lowercased() ?? ""
        if flags == [.control, .option, .command] && key == "e" { emergencyExit(); return nil }
        if flags.contains(.command) {
            // Allow editing shortcuts inside the answer boxes; block window / app shortcuts.
            if ["c", "v", "x", "a", "z", "b", "i", "u"].contains(key) { return e }
            if key == "q" { if !inTest { NSApp.terminate(nil) }; return nil }
            return nil
        }
        return e
    }

    @objc func quitPressed() { if !inTest { NSApp.terminate(nil) } }

    func emergencyExit() {
        guard let exitCode else { return }
        let alert = NSAlert()
        alert.messageText = "Invigilator exit"
        alert.informativeText = "Enter the exit code to close ExamShield. The student's saved answers stay on the server."
        let field = NSSecureTextField(frame: NSRect(x: 0, y: 0, width: 240, height: 24))
        alert.accessoryView = field
        alert.addButton(withTitle: "Exit")
        alert.addButton(withTitle: "Cancel")
        alert.window.level = .screenSaver
        alert.window.initialFirstResponder = field
        if alert.runModal() == .alertFirstButtonReturn && field.stringValue == exitCode {
            inTest = false
            NSApp.terminate(nil)
        }
    }

    func applicationShouldTerminate(_ sender: NSApplication) -> NSApplication.TerminateReply { kiosk && inTest ? .terminateCancel : .terminateNow }
    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool { !kiosk }

    // Page -> app: is a test open?
    func userContentController(_ c: WKUserContentController, didReceive message: WKScriptMessage) {
        guard message.frameInfo.isMainFrame, isCandidateURL(message.frameInfo.request.url),
              let body = message.body as? [String: Any] else { return }
        if let t = body["inTest"] as? Bool {
            inTest = t
            if !t && assessment?.isActive == true { assessment?.end() }
        }
        if body["logout"] as? Bool == true {           // Log out closes the app
            inTest = false
            NSApp.terminate(nil)
        }
        if body["goOnline"] as? Bool == true && !inTest {  // the offline copy found the server again
            offlineShown = false
            web.load(URLRequest(url: examURL, cachePolicy: .reloadIgnoringLocalCacheData))
        }
    }

    func userContentController(_ c: WKUserContentController, didReceive message: WKScriptMessage, replyHandler: @escaping (Any?, String?) -> Void) {
        guard message.frameInfo.isMainFrame, isCandidateURL(message.frameInfo.request.url) else {
            replyHandler(nil, "Unavailable for this origin")
            return
        }
        if message.name == "examshieldLocal" {
            handleJournal(message.body, replyHandler)
            return
        }
        guard let word = message.body as? String, !word.isEmpty, word.utf16.count <= 64 else {
            replyHandler([], nil)
            return
        }
        let checker = NSSpellChecker.shared
        guard checker.checkSpelling(of: word, startingAt: 0).location != NSNotFound else {
            replyHandler([], nil)
            return
        }
        let range = NSRange(location: 0, length: word.utf16.count)
        let suggestions = checker.guesses(forWordRange: range, in: word, language: nil, inSpellDocumentWithTag: 0) ?? []
        replyHandler(Array(suggestions.prefix(3)), nil)
    }

    private func handleJournal(_ body: Any, _ reply: @escaping (Any?, String?) -> Void) {
        guard let request = body as? [String: Any], let operation = request["operation"] as? String else {
            reply(nil, "Invalid local backup request")
            return
        }
        if operation == "assessment" {
            startAssessment(reply)
            return
        }
        if operation == "faceCount" {
            guard let photo = request["photo"] as? String, photo.hasPrefix("data:image/jpeg;base64,"),
                  photo.count <= 2_700_000, let bytes = Data(base64Encoded: String(photo.dropFirst(23))) else {
                reply(nil, "Could not read the captured photo."); return
            }
            DispatchQueue.global(qos: .userInitiated).async {
                do {
                    let faces = VNDetectFaceRectanglesRequest()
                    try VNImageRequestHandler(data: bytes, options: [:]).perform([faces])
                    let count = faces.results?.count ?? 0
                    DispatchQueue.main.async { reply(count, nil) }
                } catch {
                    DispatchQueue.main.async { reply(nil, "Could not check for a face.") }
                }
            }
            return
        }
        guard let journal else { reply(nil, "Local backup directory is unavailable"); return }
        if operation == "device" { reply(journal.workstationToken, nil); return }
        if let result = handleVault(journal, operation, request, reply) { _ = result; return }
        guard let raw = request["attemptId"] as? String, let id = UUID(uuidString: raw) else {
            reply(nil, "Invalid attempt")
            return
        }
        do {
            switch operation {
            case "read": reply(try journal.read(id) ?? NSNull(), nil)
            case "write":
                guard let snapshot = request["snapshot"] as? [String: Any] else { reply(nil, "Invalid backup"); return }
                try journal.write(snapshot, for: id)
                reply(true, nil)
            case "clear": try journal.clear(id); reply(true, nil)
            default: reply(nil, "Unknown backup operation")
            }
        } catch { reply(nil, "Could not access the local JSON copy") }
    }

    /// Encrypted storage for the page: offline tests, answers waiting to upload and the offline copy of the site.
    private func handleVault(_ journal: LocalJournal, _ operation: String, _ request: [String: Any], _ reply: @escaping (Any?, String?) -> Void) -> Bool? {
        let name = request["name"] as? String ?? ""
        do {
            switch operation {
            case "capabilities":
                reply(["vault": 1, "offline": 1, "platform": "macOS", "version": appVersion, "offlinePage": offlineShown], nil)
            case "syncCredentials":
                reply(["username": syncUser, "password": syncPassword], nil)
            case "vaultList":
                reply(journal.list(request["prefix"] as? String ?? ""), nil)
            case "vaultGet":
                reply(try journal.get(name) ?? NSNull(), nil)
            case "vaultPut":
                guard let value = request["value"] else { reply(nil, "Nothing to save"); return true }
                try journal.put(name, value)
                reply(true, nil)
            case "vaultDelete":
                try journal.delete(name)
                reply(true, nil)
            default:
                return nil
            }
        } catch { reply(nil, "Could not use the encrypted copy on this computer") }
        return true
    }

    private func startAssessment(_ reply: @escaping (Any?, String?) -> Void) {
        guard managedAssessment else { reply("standard", nil); return }
        if assessment?.isActive == true { reply("managed", nil); return }
        guard assessmentReply == nil else { reply(nil, "Assessment is already starting"); return }
        let session = AEAssessmentSession(configuration: AEAssessmentConfiguration())
        assessmentReply = reply
        session.delegate = self
        assessment = session
        session.begin()
    }

    func assessmentSessionDidBegin(_ session: AEAssessmentSession) {
        assessmentReply?("managed", nil)
        assessmentReply = nil
    }

    func assessmentSession(_ session: AEAssessmentSession, failedToBeginWithError error: Error) {
        assessmentReply?(nil, "macOS could not start the required managed assessment session")
        assessmentReply = nil
        assessment = nil
    }

    func assessmentSession(_ session: AEAssessmentSession, wasInterruptedWithError error: Error) {
        web.evaluateJavaScript("window.dispatchEvent(new Event('examshield-assessment-interrupted'))")
        session.end()
    }

    func assessmentSessionDidEnd(_ session: AEAssessmentSession) {
        assessment = nil
    }

    private func sendPresence() {
        guard let journal, let endpoint = URL(string: "/api/candidate/workstation", relativeTo: examURL) else { return }
        var request = URLRequest(url: endpoint, timeoutInterval: 8)
        request.httpMethod = "POST"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.setValue(journal.workstationToken, forHTTPHeaderField: "X-ExamShield-Device")
        let hostname = (Host.current().localizedName ?? "Mac workstation").split(whereSeparator: \.isWhitespace).joined(separator: " ")
        let name = String(hostname.prefix(100))
        let version = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "1.2"
        request.httpBody = try? JSONSerialization.data(withJSONObject: ["name": name, "platform": "macOS", "version": version])
        URLSession.shared.dataTask(with: request) { _, _, _ in }.resume()
    }

    private func isCandidateURL(_ url: URL?) -> Bool {
        guard let url else { return false }
        return url.scheme == examURL.scheme && url.host == allowedHost && url.port == examURL.port &&
            (url.path == "/candidate" || url.path == "/candidate/")
    }

    // Only the exam site may load; everything else (links, pop-ups) is refused.
    func webView(_ webView: WKWebView, decidePolicyFor action: WKNavigationAction, decisionHandler: @escaping (WKNavigationActionPolicy) -> Void) {
        decisionHandler(isCandidateURL(action.request.url) || action.request.url?.absoluteString == "about:blank" ? .allow : .cancel)
    }
    func webView(_ webView: WKWebView, requestMediaCapturePermissionFor origin: WKSecurityOrigin,
                 initiatedByFrame frame: WKFrameInfo, type: WKMediaCaptureType,
                 decisionHandler: @escaping (WKPermissionDecision) -> Void) {
        decisionHandler(frame.isMainFrame && isCandidateURL(frame.request.url) &&
                        origin.host == allowedHost && origin.protocol == examURL.scheme ? .prompt : .deny)
    }
    func webView(_ webView: WKWebView, createWebViewWith c: WKWebViewConfiguration, for a: WKNavigationAction, windowFeatures w: WKWindowFeatures) -> WKWebView? { nil }
    func webView(_ webView: WKWebView, didFailProvisionalNavigation n: WKNavigation!, withError error: Error) { showOffline(error) }
    func webView(_ webView: WKWebView, didFail n: WKNavigation!, withError error: Error) { showOffline(error) }
    private var offlineShown = false
    func showOffline(_ error: Error) {
        if (error as NSError).code == NSURLErrorCancelled { return }
        // Run the copy of the exam site saved on this Mac: students sign in and work offline, and saved work uploads when the server is back.
        if !offlineShown, let journal, let page = (try? journal.get("bundle")) as? String, page.count > 1000 {
            offlineShown = true
            web.loadHTMLString(page, baseURL: examURL)
            return
        }
        let html = "<body style='font-family:-apple-system;display:grid;place-items:center;height:90vh;color:#333'><div style='text-align:center'><h2>Cannot reach the exam server</h2><p>Check the internet connection.</p><button onclick=\"location.href='\(examURL.absoluteString)'\" style='font-size:16px;padding:10px 20px'>Try again</button></div></body>"
        web.loadHTMLString(html, baseURL: examURL)
    }
    // The page's own confirm/alert dialogs.
    func webView(_ webView: WKWebView, runJavaScriptAlertPanelWithMessage m: String, initiatedByFrame f: WKFrameInfo, completionHandler: @escaping () -> Void) {
        let a = NSAlert(); a.messageText = m; a.window.level = .screenSaver; a.runModal(); completionHandler()
    }
    func webView(_ webView: WKWebView, runJavaScriptConfirmPanelWithMessage m: String, initiatedByFrame f: WKFrameInfo, completionHandler: @escaping (Bool) -> Void) {
        let a = NSAlert(); a.messageText = m; a.addButton(withTitle: "OK"); a.addButton(withTitle: "Cancel"); a.window.level = .screenSaver
        completionHandler(a.runModal() == .alertFirstButtonReturn)
    }
}

/// A borderless window that can still take keyboard focus and cannot be minimised.
final class KioskWindow: NSWindow {
    override var canBecomeKey: Bool { true }
    override var canBecomeMain: Bool { true }
    override func miniaturize(_ sender: Any?) {}
    override func performMiniaturize(_ sender: Any?) {}
    override func performClose(_ sender: Any?) {}
}

@main
struct ExamShieldStudent {
    static func main() {
        let app = NSApplication.shared
        let delegate = AppDelegate()
        app.delegate = delegate
        app.setActivationPolicy(.regular)
        withExtendedLifetime(delegate) { app.run() }
    }
}
