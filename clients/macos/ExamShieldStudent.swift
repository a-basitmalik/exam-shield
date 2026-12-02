// ExamShield Student — a locked-down exam app for macOS.
//
// Opens the ExamShield candidate site in a borderless window that covers every
// display, and puts macOS in kiosk mode: no Dock, no menu bar, no Cmd+Tab app
// switching, no Force Quit, no hiding or minimising, no log out or shut down.
// While a test is open the app cannot be quit; it can be quit from My tests once
// the test is submitted (or submitted automatically when the time is up). Log out closes it.
// An invigilator can end the app in an emergency with Ctrl+Option+Cmd+E and the exit code.
//
// Build: swiftc -O -o ExamShieldStudent ExamShieldStudent.swift -framework AppKit -framework WebKit

import AppKit
import WebKit

let examURL = URL(string: Bundle.main.object(forInfoDictionaryKey: "ExamShieldURL") as? String
                  ?? "https://examshield.nalexustechnologies.com/candidate/")!
let allowedHost = examURL.host ?? ""
let exitCode = Bundle.main.object(forInfoDictionaryKey: "ExamShieldExitCode") as? String ?? "SHIELD-EXIT"

/// Runs inside the page. The app window is already full screen and locked, so the
/// page's own full-screen checks are told "yes, full screen", and the app is told
/// whether a test is open (locked) or not.
let bridgeScript = """
(() => {
  const root = () => document.documentElement;
  Object.defineProperty(Document.prototype, 'fullscreenElement', { get: () => root(), configurable: true });
  Object.defineProperty(Document.prototype, 'fullscreenEnabled', { get: () => true, configurable: true });
  Element.prototype.requestFullscreen = function () { return Promise.resolve(); };
  Document.prototype.exitFullscreen = function () { return Promise.resolve(); };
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

final class AppDelegate: NSObject, NSApplicationDelegate, WKNavigationDelegate, WKScriptMessageHandler, WKUIDelegate {
    var window: NSWindow!
    var web: WKWebView!
    var covers: [NSWindow] = []
    var quitButton: NSButton!
    var inTest = false { didSet { quitButton.isHidden = inTest } }

    func applicationDidFinishLaunching(_ note: Notification) {
        let screen = NSScreen.main ?? NSScreen.screens[0]

        let config = WKWebViewConfiguration()
        config.websiteDataStore = .default()
        let controller = WKUserContentController()
        controller.addUserScript(WKUserScript(source: bridgeScript, injectionTime: .atDocumentStart, forMainFrameOnly: true))
        controller.add(self, name: "examshield")
        config.userContentController = controller
        config.preferences.isElementFullscreenEnabled = false

        web = WKWebView(frame: screen.frame, configuration: config)
        web.navigationDelegate = self
        web.uiDelegate = self
        web.allowsBackForwardNavigationGestures = false
        web.allowsMagnification = false
        web.customUserAgent = (web.value(forKey: "userAgent") as? String ?? "") + " ExamShieldStudent/1.0"

        window = KioskWindow(contentRect: screen.frame, styleMask: [.borderless], backing: .buffered, defer: false, screen: screen)
        window.level = .mainMenu + 1
        window.collectionBehavior = [.canJoinAllSpaces, .fullScreenPrimary, .stationary, .ignoresCycle]
        window.isMovable = false
        window.backgroundColor = .white
        window.contentView = web

        quitButton = NSButton(title: "Quit ExamShield", target: self, action: #selector(quitPressed))
        quitButton.bezelStyle = .rounded
        quitButton.frame = NSRect(x: screen.frame.width - 170, y: 14, width: 150, height: 30)
        quitButton.autoresizingMask = [.minXMargin, .maxYMargin]
        web.addSubview(quitButton)

        // Black out every other display.
        for other in NSScreen.screens where other != screen {
            let cover = KioskWindow(contentRect: other.frame, styleMask: [.borderless], backing: .buffered, defer: false, screen: other)
            cover.level = .mainMenu + 1
            cover.backgroundColor = .black
            cover.collectionBehavior = [.canJoinAllSpaces, .stationary, .ignoresCycle]
            cover.orderFrontRegardless()
            covers.append(cover)
        }

        lock()
        window.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
        web.load(URLRequest(url: examURL))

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

    func applicationShouldTerminate(_ sender: NSApplication) -> NSApplication.TerminateReply { inTest ? .terminateCancel : .terminateNow }

    // Page -> app: is a test open?
    func userContentController(_ c: WKUserContentController, didReceive message: WKScriptMessage) {
        guard let body = message.body as? [String: Any] else { return }
        if let t = body["inTest"] as? Bool { inTest = t }
        if body["logout"] as? Bool == true {           // Log out closes the app
            inTest = false
            NSApp.terminate(nil)
        }
    }

    // Only the exam site may load; everything else (links, pop-ups) is refused.
    func webView(_ webView: WKWebView, decidePolicyFor action: WKNavigationAction, decisionHandler: @escaping (WKNavigationActionPolicy) -> Void) {
        decisionHandler(action.request.url?.host == allowedHost || action.request.url?.scheme == "about" ? .allow : .cancel)
    }
    func webView(_ webView: WKWebView, createWebViewWith c: WKWebViewConfiguration, for a: WKNavigationAction, windowFeatures w: WKWindowFeatures) -> WKWebView? { nil }
    func webView(_ webView: WKWebView, didFailProvisionalNavigation n: WKNavigation!, withError error: Error) { showOffline(error) }
    func webView(_ webView: WKWebView, didFail n: WKNavigation!, withError error: Error) { showOffline(error) }
    func showOffline(_ error: Error) {
        if (error as NSError).code == NSURLErrorCancelled { return }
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

let app = NSApplication.shared
let delegate = AppDelegate()
app.delegate = delegate
app.setActivationPolicy(.regular)
app.run()
