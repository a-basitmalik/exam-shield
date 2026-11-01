import { spawn } from "node:child_process";
import { mkdirSync, rmSync, writeFileSync } from "node:fs";
import process from "node:process";

const baseUrl = process.env.EXAMSHIELD_URL ?? "http://127.0.0.1:5099";
const output = new URL("../screenshots/generated/", import.meta.url);
const profile = "/private/tmp/examshield-capture-profile";
const port = 9237;
const chromePath = "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome";
const viewportWidth = Number(process.env.EXAMSHIELD_WIDTH ?? 1440);
const viewportHeight = Number(process.env.EXAMSHIELD_HEIGHT ?? 1000);
const capturePrefix = process.env.EXAMSHIELD_CAPTURE_PREFIX ?? "";

mkdirSync(output, { recursive: true });
rmSync(profile, { recursive: true, force: true });

const chrome = spawn(chromePath, [
  "--headless=new",
  "--disable-gpu",
  "--hide-scrollbars",
  "--force-device-scale-factor=1",
  `--window-size=${viewportWidth},${viewportHeight}`,
  `--remote-debugging-port=${port}`,
  `--user-data-dir=${profile}`,
  "about:blank"
], { stdio: "ignore" });

const sleep = milliseconds => new Promise(resolve => setTimeout(resolve, milliseconds));

async function retry(action, attempts = 40) {
  let lastError;
  for (let attempt = 0; attempt < attempts; attempt++) {
    try { return await action(); }
    catch (error) { lastError = error; await sleep(150); }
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
  const { resolve, reject } = pending.get(message.id);
  pending.delete(message.id);
  if (message.error) reject(new Error(message.error.message)); else resolve(message.result);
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

socket.addEventListener("message", event => {
  const message = JSON.parse(event.data);
  if (message.sessionId !== sessionId || !message.id || !sessionPending.has(message.id)) return;
  const { resolve, reject } = sessionPending.get(message.id);
  sessionPending.delete(message.id);
  if (message.error) reject(new Error(message.error.message)); else resolve(message.result);
});

function call(method, params = {}) {
  const id = ++sessionMessageId;
  return new Promise((resolve, reject) => {
    sessionPending.set(id, { resolve, reject });
    socket.send(JSON.stringify({ id, method, params, sessionId }));
  });
}

async function navigate(path) {
  await call("Page.navigate", { url: `${baseUrl}${path}` });
  await sleep(1300);
}

async function evaluate(expression) {
  const result = await call("Runtime.evaluate", { expression, awaitPromise: true, returnByValue: true });
  if (result.exceptionDetails) throw new Error(result.exceptionDetails.text);
  return result.result.value;
}

async function clickText(text) {
  const clicked = await evaluate(`(() => { const target = [...document.querySelectorAll('button,a')].find(element => element.textContent.trim().includes(${JSON.stringify(text)})); if (!target) return false; target.click(); return true; })()`);
  if (!clicked) throw new Error(`Could not find control containing: ${text}`);
  await sleep(1100);
}

async function capture(name) {
  const result = await call("Page.captureScreenshot", { format: "png", fromSurface: true, captureBeyondViewport: false });
  writeFileSync(new URL(`${capturePrefix}${name}.png`, output), Buffer.from(result.data, "base64"));
}

async function signIn(role) {
  await navigate("/login");
  if (role !== "Admin") await clickText(role);
  await clickText("Sign in");
  await sleep(900);
}

try {
  await call("Page.enable");
  await call("Runtime.enable");

  await navigate("/login");
  await capture("login");

  await signIn("Admin");
  await capture("admin-dashboard");
  await clickText("Devices");
  await capture("device-management");
  await clickText("Select first 20 ready");
  await clickText("Run mock preflight");
  await capture("preflight-warning");

  await signIn("Examiner");
  await clickText("Exam Builder");
  await capture("examiner-builder");

  await signIn("Invigilator");
  await capture("invigilator-monitor");

  await navigate("/style-showcase");
  await capture("style-showcase");

  console.log("Captured 7 ExamShield web screenshots.");
} finally {
  socket.close();
  chrome.kill("SIGTERM");
}
