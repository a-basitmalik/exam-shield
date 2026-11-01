import { spawn } from "node:child_process";
import process from "node:process";

const baseUrl = process.env.EXAMSHIELD_URL ?? "http://127.0.0.1:5099";
const profile = `/private/tmp/examshield-navigation-${process.pid}`;
const port = 9241;
const chromePath = "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome";
const chrome = spawn(chromePath, [
  "--headless=new",
  "--disable-gpu",
  "--force-device-scale-factor=1",
  "--window-size=1440,1000",
  `--remote-debugging-port=${port}`,
  `--user-data-dir=${profile}`,
  "about:blank"
], { stdio: "ignore" });

const sleep = milliseconds => new Promise(resolve => setTimeout(resolve, milliseconds));

async function retry(action, attempts = 50) {
  let lastError;
  for (let attempt = 0; attempt < attempts; attempt++) {
    try { return await action(); }
    catch (error) { lastError = error; await sleep(120); }
  }
  throw lastError;
}

const version = await retry(async () => {
  const response = await fetch(`http://127.0.0.1:${port}/json/version`);
  if (!response.ok) throw new Error("Chrome debugging endpoint is not ready.");
  return response.json();
});

const socket = new WebSocket(version.webSocketDebuggerUrl);
await new Promise((resolve, reject) => {
  socket.addEventListener("open", resolve, { once: true });
  socket.addEventListener("error", reject, { once: true });
});

let messageId = 0;
const pending = new Map();
socket.addEventListener("message", event => {
  const message = JSON.parse(event.data);
  if (!message.id || !pending.has(message.id)) return;
  const promise = pending.get(message.id);
  pending.delete(message.id);
  if (message.error) promise.reject(new Error(message.error.message));
  else promise.resolve(message.result);
});

function browserCall(method, params = {}) {
  const id = ++messageId;
  return new Promise((resolve, reject) => {
    pending.set(id, { resolve, reject });
    socket.send(JSON.stringify({ id, method, params }));
  });
}

const target = await browserCall("Target.createTarget", { url: "about:blank" });
const attached = await browserCall("Target.attachToTarget", { targetId: target.targetId, flatten: true });
const sessionId = attached.sessionId;
let sessionMessageId = 1000;
const sessionPending = new Map();
const browserErrors = [];

socket.addEventListener("message", event => {
  const message = JSON.parse(event.data);
  if (message.sessionId !== sessionId) return;
  if (message.method === "Runtime.exceptionThrown") {
    browserErrors.push(message.params.exceptionDetails.text);
  }
  if (!message.id || !sessionPending.has(message.id)) return;
  const promise = sessionPending.get(message.id);
  sessionPending.delete(message.id);
  if (message.error) promise.reject(new Error(message.error.message));
  else promise.resolve(message.result);
});

function call(method, params = {}) {
  const id = ++sessionMessageId;
  return new Promise((resolve, reject) => {
    sessionPending.set(id, { resolve, reject });
    socket.send(JSON.stringify({ id, method, params, sessionId }));
  });
}

async function evaluate(expression) {
  const result = await call("Runtime.evaluate", { expression, awaitPromise: true, returnByValue: true });
  if (result.exceptionDetails) throw new Error(result.exceptionDetails.text);
  return result.result.value;
}

async function navigate(path) {
  await call("Page.navigate", { url: `${baseUrl}${path}` });
  await sleep(900);
}

async function clickText(text) {
  const clicked = await evaluate(`(() => {
    const target = [...document.querySelectorAll('button,a')]
      .find(element => element.textContent.trim().includes(${JSON.stringify(text)}));
    if (!target) return false;
    target.click();
    return true;
  })()`);
  if (!clicked) throw new Error(`Control not found: ${text}`);
  await sleep(500);
}

async function currentState() {
  return evaluate(`({
    path: location.pathname,
    title: document.querySelector('h1')?.textContent?.trim() ?? '',
    active: document.querySelector('.nav-link.active > span:last-child')?.textContent?.trim() ?? '',
    errorVisible: getComputedStyle(document.querySelector('#blazor-error-ui')).display !== 'none'
  })`);
}

const roles = [
  {
    selector: "Admin",
    routes: [
      ["Dashboard", "/admin", "Good morning, Ayesha"],
      ["Devices", "/admin/devices", "Device Management"],
      ["Control Center", "/admin/exam-control", "Exam Control Center"],
      ["Halls", "/admin/halls", "Examination Halls"],
      ["Examinations", "/admin/exams", "Examinations"],
      ["Users & Roles", "/admin/users", "Users & Roles"],
      ["Security Policies", "/admin/policies", "Security Policies"],
      ["Live Monitoring", "/admin/monitor", "Live Monitoring"],
      ["Reports", "/admin/reports", "Reports & Analytics"],
      ["Notices", "/admin/notices", "Notifications & Announcements"],
      ["Settings & Audit", "/admin/settings", "Settings & Audit Log"]
    ]
  },
  {
    selector: "Examiner",
    routes: [
      ["Dashboard", "/examiner", "Good morning, Dr. Omar"],
      ["Question Bank", "/examiner/questions", "Question Bank"],
      ["Question Editor", "/examiner/question-editor", "Question Editor"],
      ["Exam Builder", "/examiner/builder", "Build an Examination"],
      ["Exam Preview", "/examiner/preview", "Exam Preview"],
      ["Scheduling", "/examiner/schedule", "Scheduling"],
      ["Student Assignment", "/examiner/assignments", "Student Assignment"],
      ["Marking", "/examiner/marking", "Marking & Grading"],
      ["Results", "/examiner/results", "Results & Analysis"],
      ["Instructions", "/examiner/notices", "Notices & Instructions"]
    ]
  },
  {
    selector: "Invigilator",
    routes: [
      ["Live Hall", "/invigilator", "Hall A · Live Monitor"],
      ["Candidate Detail", "/invigilator/candidate", "Candidate 24"],
      ["Incident Center", "/invigilator/incidents", "Incident Center"],
      ["Exam Timeline", "/invigilator/timeline", "Exam Timeline"],
      ["Announcements", "/invigilator/announcements", "Announcements & Warnings"],
      ["Assistance", "/invigilator/assistance", "Assistance Requests"],
      ["Session Report", "/invigilator/report", "Session Report"]
    ]
  }
];

const failures = [];
try {
  await call("Page.enable");
  await call("Runtime.enable");

  for (const role of roles) {
    await navigate("/login");
    if (role.selector !== "Admin") await clickText(role.selector);
    await clickText("Sign in");

    for (let pass = 1; pass <= 3; pass++) {
      for (const [label, path, title] of role.routes) {
        await clickText(label);
        const state = await currentState();
        const ok = state.path === path && state.title === title && state.active === label && !state.errorVisible;
        if (!ok) failures.push({ role: role.selector, pass, label, expected: { path, title }, actual: state });
      }
    }
  }

  console.log(JSON.stringify({ checks: roles.reduce((sum, role) => sum + role.routes.length * 3, 0), failures, browserErrors }, null, 2));
  if (failures.length || browserErrors.length) process.exitCode = 1;
} finally {
  socket.close();
  chrome.kill("SIGTERM");
}
