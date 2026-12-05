import { spawn } from "node:child_process";
import { randomBytes } from "node:crypto";
import { readFileSync, writeFileSync } from "node:fs";
import process from "node:process";

const baseUrl = process.env.EXAMSHIELD_URL ?? "http://127.0.0.1:5099";
const profile = `/private/tmp/examshield-navigation-${process.pid}`;
const chromePath = "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome";
const checkInSmoke = process.env.EXAMSHIELD_CHECKIN_SMOKE === "1";
const quietMicSmoke = process.env.EXAMSHIELD_QUIET_MIC_SMOKE === "1";
const operationsSmoke = process.env.EXAMSHIELD_OPERATIONS_SMOKE === "1";
const resultsSmoke = process.env.EXAMSHIELD_RESULTS_SMOKE === "1";
if ((checkInSmoke || operationsSmoke) && !["localhost", "127.0.0.1"].includes(new URL(baseUrl).hostname))
  throw new Error("Write-enabled smoke tests require an isolated local server.");
const chrome = spawn(chromePath, [
  "--headless=new",
  "--disable-gpu",
  "--force-device-scale-factor=1",
  "--window-size=1440,1000",
  "--remote-debugging-port=0",
  `--user-data-dir=${profile}`,
  ...(checkInSmoke ? ["--autoplay-policy=no-user-gesture-required", "--use-fake-device-for-media-stream", "--use-fake-ui-for-media-stream"] : []),
  "about:blank"
], { stdio: "ignore" });

const sleep = milliseconds => new Promise(resolve => setTimeout(resolve, milliseconds));

async function retry(action, attempts = 150) {
  let lastError;
  for (let attempt = 0; attempt < attempts; attempt++) {
    try { return await action(); }
    catch (error) { lastError = error; await sleep(120); }
  }
  throw lastError;
}

const version = await retry(async () => {
  const port = Number(readFileSync(profile + "/DevToolsActivePort", "utf8").split("\n")[0]);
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
  const result = await call("Runtime.evaluate", { expression, awaitPromise: true, returnByValue: true, userGesture: true });
  if (result.exceptionDetails) throw new Error(result.exceptionDetails.exception?.description ?? result.exceptionDetails.text);
  return result.result.value;
}

async function navigate(path) {
  await call("Page.navigate", { url: `${baseUrl}${path}` });
  await sleep(900);
}

async function clickText(text) {
  const clicked = await evaluate(`(() => {
    const wanted = ${JSON.stringify(text)};
    const target = [...document.querySelectorAll('.sidebar a')].find(element => element.textContent.trim() === wanted)
      ?? [...document.querySelectorAll('button,a')].find(element => element.textContent.trim().includes(wanted));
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
    title: document.querySelector('h1, .mk-crumb small')?.textContent?.trim() ?? '',
    active: document.querySelector('.nav-link.active > span:last-child')?.textContent?.trim() ?? '',
    errorVisible: getComputedStyle(document.querySelector('#blazor-error-ui')).display !== 'none'
  })`);
}

async function waitText(expected) {
  await retry(async () => {
    const actual = await evaluate('document.body.innerText');
    if (!actual.toLowerCase().includes(expected.toLowerCase()))
      throw new Error("Did not find " + expected + ". Current screen: " + actual.slice(0, 500));
  }, 80);
}

async function changeControl(selector, value) {
  await evaluate(`(() => {
    const control = document.querySelector(${JSON.stringify(selector)});
    control.value = ${JSON.stringify(value)};
    control.dispatchEvent(new Event("change", { bubbles: true }));
  })()`);
  await sleep(150);
}

async function checkOperations(role) {
  const suffix = String(process.pid);
  const hall = "QA Hall " + suffix;
  await navigate(role === "Invigilator" ? '/invigilator/submissions' : '/' + role.toLowerCase());
  const pdfAvailable = await evaluate(`(async () => {
    const link = document.querySelector('.record-link[href$="/pdf"]');
    if (!link) return false;
    const response = await fetch(link.href);
    return response.ok && (await response.text()).startsWith('%PDF');
  })()`);
  if (!pdfAvailable && process.env.EXAMSHIELD_EXPECT_ARCHIVE === '1') throw new Error(role + ' could not open the demo submission PDF.');
  if (role === "Admin" && process.env.EXAMSHIELD_SMOKE_PREVIEW) {
    const screenshot = await call('Page.captureScreenshot', { format: 'png' });
    writeFileSync(process.env.EXAMSHIELD_SMOKE_PREVIEW, Buffer.from(screenshot.data, 'base64'));
  }
  if (role === "Admin") {
    await navigate("/admin/seating");
    await evaluate('document.querySelectorAll("details")[0].open = true');
    const stationNames = [`examshield-qa-${suffix}-1`, `examshield-qa-${suffix}-2`];
    for (const name of stationNames) {
      await clickText('Generate enrollment code');
      const code = await evaluate('document.querySelector("output").textContent.trim()');
      const token = randomBytes(32).toString('hex');
      const statuses = await evaluate(`(async () => {
        const send = enrollmentCode => fetch('/api/candidate/workstation', { method: 'POST', headers: {
          'Content-Type': 'application/json', 'X-ExamShield-Device': ${JSON.stringify(token)} },
          body: JSON.stringify({ name: ${JSON.stringify(name)}, platform: 'Linux QA', version: '1.3', enrollmentCode }) });
        return [(await send()).status, (await send(${JSON.stringify(code)})).status];
      })()`);
      if (String(statuses) !== '403,200') throw new Error('Unexpected enrollment status ' + statuses);
    }
    await evaluate('document.querySelectorAll("details")[1].open = true');
    await changeControl('#hall-name', hall);
    await changeControl('#hall-building', 'QA building');
    await changeControl('#hall-capacity', '2');
    await clickText('Create hall');
    await waitText(hall);
    const device = await evaluate(`[...document.querySelector('select[aria-label="Computer for R01-01"]').options]
      .find(option => option.text === ${JSON.stringify(stationNames[0])}).value`);
    await changeControl('select[aria-label="Computer for R01-01"]', device);
    const second = await evaluate(`[...document.querySelector('select[aria-label="Computer for R01-02"]').options]
      .find(option => option.text === ${JSON.stringify(stationNames[1])}).value`);
    await changeControl('select[aria-label="Computer for R01-02"]', second);
    await retry(async () => {
      if (!(await evaluate(`document.querySelector('.seat-card').innerText.includes(${JSON.stringify(stationNames[0])})`)))
        throw new Error('The workstation was not linked to the first seat.');
    }, 40);

    await navigate("/admin/users");
    await browserCall("Browser.setDownloadBehavior", { behavior: "allow", downloadPath: profile });
    await clickText('Create account');
    await changeControl('#account-name', 'QA Student ' + suffix);
    await changeControl('#account-email', 'qa-' + suffix + '@examshield.demo');
    await changeControl('#account-roll', 'QA-' + suffix);
    await clickText('Generate login');
    await waitText('Download the login workbook');
    await clickText('Download login Excel');
    await retry(() => {
      const file = readFileSync(profile + '/ExamShield account login.xlsx');
      if (file.subarray(0, 2).toString() !== 'PK') throw new Error('Invalid workbook download.');
    }, 50);
    await clickText('Done');
    await evaluate(`[...document.querySelectorAll('tr')].find(r => r.innerText.includes('QA-${suffix}')).querySelector('button').click()`);
    await waitText('Edit account');
    await changeControl('#account-name', 'QA Updated ' + suffix);
    await clickText('Save changes');
    await waitText('Account updated.');
    console.log('Admin saved a hall, linked a real test workstation and downloaded a newly generated account workbook.');
  }
  if (role === "Examiner") {
    await navigate("/examiner/builder");
    const advance = () => evaluate('document.querySelector(".builder-actions .button-primary").click()');
    const title = 'QA Published Test ' + suffix;
    await changeControl('.builder-main input', title);
    await advance();
    await waitText('Upload a PDF or Word file');
    const { root } = await call("DOM.getDocument");
    const template = new URL('../src/ExamShield.Web/wwwroot/templates/examshield-question-template.pdf', import.meta.url).pathname;
    const upload = async () => {
      const { nodeId } = await call("DOM.querySelector", { nodeId: root.nodeId, selector: '#qfile' });
      await call("DOM.setFileInputFiles", { nodeId, files: [template] });
    };
    await upload();
    await waitText('7 selected.');
    await evaluate('document.querySelector("#qfile").value = ""');
    await upload();
    await waitText('7 selected. 0 added to the bank.');
    await advance();
    await waitText('Duration (minutes)');
    await advance();
    await waitText('Require the assigned workstation');
    if (!(await evaluate('document.querySelector(".builder-main .switch-row input").checked'))) throw new Error('The assigned-workstation rule should be on by default.');
    const hallId = await evaluate(`[...document.querySelector('#builder-hall').options]
      .find(option => option.text.startsWith(${JSON.stringify(hall)})).value`);
    await changeControl('#builder-hall', hallId);
    const selected = count => retry(async () => {
      if (await evaluate('document.querySelector(".assignment-summary strong").textContent') !== String(count))
        throw new Error('The staff portal did not confirm the selected student count.');
    }, 40);
    await retry(async () => {
      if (await evaluate('document.querySelector(".student-roster input").disabled'))
        throw new Error('The hall capacity did not become available.');
    }, 40);
    await evaluate('document.querySelectorAll(".student-roster input")[0].click()');
    await selected(1);
    await evaluate('document.querySelectorAll(".student-roster input")[1].click()');
    await selected(2);
    await retry(async () => {
      if (!(await evaluate('document.querySelectorAll(".student-roster input")[2].disabled')))
        throw new Error('Candidate selection exceeded the two-seat capacity.');
    }, 40);
    await advance();
    await retry(async () => {
      if (!(await evaluate('document.querySelector("#start-date")?.type === "date" && document.querySelector("#start-time")?.type === "time"')))
        throw new Error('Native schedule pickers were missing. ' + await evaluate('JSON.stringify({step:document.querySelector(".builder-stepper .current")?.innerText, error:document.querySelector(".builder-main .form-error")?.innerText, controls:document.querySelector(".builder-actions")?.innerHTML})'));
    }, 40);
    await advance();
    await waitText('I have reviewed the questions');
    await evaluate('document.querySelector(".acknowledge-row input").click()');
    await sleep(200);
    await advance();
    await waitText('Exam published.');
    await waitText(title);
    await evaluate(`[...document.querySelectorAll('tr')].find(r => r.innerText.includes(${JSON.stringify(title)})).querySelector('button').click()`);
    await waitText('Edit scheduled exam');
    await changeControl('#edit-exam-title', title + ' Updated');
    await clickText('Save schedule');
    await waitText('Exam schedule saved.');
    await evaluate(`[...document.querySelectorAll('tr')].find(r => r.innerText.includes(${JSON.stringify(title + ' Updated')})).querySelectorAll('button')[1].click()`);
    await waitText('Confirm cancellation');
    await clickText('Confirm cancellation');
    await waitText('Exam cancelled.');
    console.log('Examiner reused an uploaded PDF, selected two named students, confirmed capacity and published to the schedule.');
  }
}

const roles = [
  {
    selector: "Admin",
    routes: [
      ["Submissions", "/admin", "Submissions"],
      ["Seating and computers", "/admin/seating", "Seating and computers"],
      ["Accounts", "/admin/users", "Accounts"],
      ["Live monitoring", "/admin/monitor", "Live Monitor"],
      ["Incident center", "/admin/incidents", "Incident center"]
    ]
  },
  {
    selector: "Examiner",
    routes: [
      ["Submissions", "/examiner", "Submissions"],
      ["Question bank", "/examiner/questions", "Question Bank"],
      ["Question editor", "/examiner/question-editor", "Question Editor"],
      ["Exam builder", "/examiner/builder", "Build an Examination"],
      ["Exam schedule", "/examiner/schedule", "Exam schedule"],
      ["Seating and computers", "/examiner/seating", "Seating and computers"],
      ["Marking", "/examiner/marking", "Marking workspace"],
      ["Results", "/examiner/results", "Marking and Results"],
      ["Import questions", "/examiner/import", "Import"]
    ]
  },
  {
    selector: "Invigilator",
    routes: [
      ["Live hall", "/invigilator", "Live Monitor"],
      ["Seating and computers", "/invigilator/seating", "Seating and computers"],
      ["Incident center", "/invigilator/incidents", "Incident center"],
      ["Submissions", "/invigilator/submissions", "Submissions"]
    ]
  }
];

const failures = [];
try {
  await call("Page.enable");
  await call("Runtime.enable");

  const selectedRoles = checkInSmoke ? [roles[2]]
    : roles.filter(role => !process.env.EXAMSHIELD_SMOKE_ROLE || role.selector.toLowerCase() === process.env.EXAMSHIELD_SMOKE_ROLE.toLowerCase());
  for (const role of selectedRoles) {
    await navigate("/login");
    await sleep(2000);   // the sign-in page is redrawn once the live connection starts
    const roleName = role.selector.toLowerCase();
    const identity = roleName + "@examshield.demo";
    const password = process.env["EXAMSHIELD_SMOKE_" + roleName.toUpperCase() + "_PASSWORD"] ?? "demo123";
    await evaluate(`(() => {
      document.querySelector("#identity").value = ${JSON.stringify(identity)};
      document.querySelector("#password").value = ${JSON.stringify(password)};
      document.querySelector("#staff-sign-in").requestSubmit();
    })()`);
    await retry(async () => {
      if (!(await evaluate('Boolean(document.querySelector(".sidebar"))'))) throw new Error("Staff workspace did not load for " + role.selector);
    });

    for (let pass = 1; pass <= Number(process.env.EXAMSHIELD_SMOKE_PASSES ?? 1); pass++) {
      for (const [label, path, title] of role.routes) {
        await clickText(label);
        const matches = state => state.path === path && state.title.includes(title) && state.active === label && !state.errorVisible;
        let state = await currentState();
        for (let wait = 0; wait < 40 && !matches(state); wait++) { await sleep(150); state = await currentState(); }
        const ok = matches(state);
        if (!ok) failures.push({ role: role.selector, pass, label, expected: { path, title }, actual: state });
      }
    }
    if (operationsSmoke) await checkOperations(role.selector);
  }

  if (checkInSmoke) {
    const candidate = process.env.EXAMSHIELD_SMOKE_CANDIDATE ?? "024";
    // Chrome's fake camera supplies a video stream. Provide a generated audio
    // stream for this local test so it can run on Macs with no audio device.
    await call("Page.addScriptToEvaluateOnNewDocument", { source: `
      if (location.pathname === "/candidate/") {
        const acquire = navigator.mediaDevices.getUserMedia.bind(navigator.mediaDevices);
        let micAttempt = 0;
        navigator.mediaDevices.getUserMedia = async constraints => {
          if (!constraints.audio) return acquire(constraints);
          const context = new AudioContext();
          const oscillator = context.createOscillator();
          const gain = context.createGain();
          gain.gain.value = ${quietMicSmoke ? 0 : 0.25};
          const destination = context.createMediaStreamDestination();
          oscillator.connect(gain).connect(destination);
          oscillator.start();
          await context.resume();
          if (${quietMicSmoke}) {
            const now = context.currentTime;
            const bursts = micAttempt++ === 0 ? [[0.5, 0.58, 0.05]]
              : [[0.5, 0.68, 0.0032], [2, 2.18, 0.0032], [4.5, 4.9, 0.0032]];
            for (const [start, end, volume] of bursts) {
              gain.gain.setValueAtTime(volume, now + start);
              gain.gain.setValueAtTime(0, now + end);
            }
          }
          return destination.stream;
        };
      }` });
    const enter = (selector, value) => evaluate(`document.querySelector(${JSON.stringify(selector)}).value = ${JSON.stringify(value)}`);
    const selectCandidate = async label => retry(async () => {
      await evaluate(`[...document.querySelectorAll('tr')].find(row => row.cells[0]?.textContent.trim() === ${JSON.stringify(candidate)})?.click()`);
      if (!(await evaluate(`[...document.querySelectorAll("button")].some(button => button.textContent.includes(${JSON.stringify(label)}))`)))
        throw new Error("The invigilator has not loaded the selected candidate's " + label + " action.");
    }, 80);
    await navigate("/admin/users");
    await waitText("Access restricted");
    await navigate("/candidate/");
    await waitText("Log in to your test");
    await enter("#num", candidate);
    await enter("#pin", "1234");
    await clickText("Log in");
    await waitText("Take a live photo of your face");
    await clickText("Enable camera");
    await waitText("Take photo");
    await clickText("Take photo");
    await clickText("Use this photo");
    await clickText("Check microphone");
    if (quietMicSmoke) {
      await waitText("The microphone picked up too little sound");
      await clickText("Check microphone");
    }
    await waitText("Active tests");
    if (quietMicSmoke) console.log("A brief loud burst was rejected. Quiet audio with long pauses passed the microphone check.");
    await clickText("Select test");
    await enter('[aria-label="Test code"]', "WRONG");
    await clickText("Request permission to start");
    await waitText("That code is not correct");
    await enter('[aria-label="Test code"]', "ds-mid-26");
    await clickText("Request permission to start");
    await waitText("Waiting for the invigilator");

    await navigate("/invigilator");
    await waitText("Awaiting start");
    await selectCandidate("Review check-in photo");
    await clickText("Review check-in photo");
    await retry(async () => {
      if (!(await evaluate('document.querySelector(".check-in-photo")?.naturalWidth > 0'))) throw new Error('Invigilator did not receive the check-in photo.');
    }, 40);
    await evaluate('document.querySelector(".glass-modal input[type=checkbox]").click()');
    await sleep(150);
    await clickText("Approve start after check-in");
    await waitText("Start approved");
    await navigate("/candidate/");
    await waitText("Active tests");
    await clickText("Select test");
    await enter('[aria-label="Test code"]', "DS-MID-26");
    await clickText("Request permission to start");
    await waitText("This test runs in full screen");
    await clickText("Enter full screen and start");
    await waitText("Instructions");
    await evaluate('document.querySelector("[aria-label=Next]").click()');
    await waitText("Question 1");
    await evaluate('document.querySelector(".choice input").click()');
    await clickText("Bookmark");
    await waitText("Bookmarked");
    if (!(await evaluate('document.querySelectorAll(".question-stem").length === 1 && /^\\d{2}:\\d{2}:\\d{2}$/.test(document.querySelector(".timer .t").textContent)')))
      throw new Error("Expected one question and an HH:MM:SS timer.");
    await evaluate(`document.querySelector('.cells button[aria-label^="Question 12"]').click()`);
    await waitText("Question 12");
    await call("Network.enable");
    await call("Network.emulateNetworkConditions", { offline: true, latency: 0, downloadThroughput: 0, uploadThroughput: 0 });
    await evaluate(`(() => {
      const answer = document.querySelector(".ed-area");
      answer.focus();
      document.execCommand("bold");
      document.execCommand("insertText", false, "Practice response √");
      if (!answer.querySelector("b, strong")) throw new Error("Bold formatting did not apply.");
    })()`);
    await waitText("Offline");
    if (!(await evaluate('Object.keys(localStorage).some(k => k.startsWith("es:q:") && localStorage[k].includes("Practice response"))')))
      throw new Error("The offline answer was missing from the browser recovery queue.");
    await call("Network.emulateNetworkConditions", { offline: false, latency: 0, downloadThroughput: -1, uploadThroughput: -1 });
    await waitText("Saved to server");
    await evaluate('document.querySelector("[aria-label=Options]").click()');
    await clickText("Go to submission page");
    await waitText("Unattempted question".toLowerCase());
    await clickText("Submit test");
    await evaluate('document.querySelector(".scrim .btn-primary").click()');
    await waitText("questions attempted");
    await waitText("Question 1 · Attempted · Bookmarked");
    await waitText("Question 12 · Attempted");
    await clickText("Done");
    await navigate("/invigilator/submissions");
    const pdf = await retry(async () => {
      const href = await evaluate(`[...document.querySelectorAll('tr')].find(row => row.cells[0]?.textContent.trim() === ${JSON.stringify(candidate)})?.querySelector('.record-link[href$="/pdf"]')?.href`);
      if (!href) throw new Error("The submission archive has not been generated.");
      return href;
    }, 100);
    if (!(await evaluate(`fetch(${JSON.stringify(pdf)}).then(async r => r.ok && (await r.text()).startsWith("%PDF"))`)))
      throw new Error("The invigilator could not download the submitted PDF.");
    if (resultsSmoke) {
      await navigate('/login');
      await enter('#identity', 'examiner@examshield.demo');
      await enter('#password', 'demo123');
      await clickText('Sign in');
      await waitText('Examiner workspace');
      await navigate('/examiner/results');
      await evaluate(`[...document.querySelectorAll('tr')].find(row => row.cells[0]?.textContent.trim() === ${JSON.stringify(candidate)})?.click()`);
      await waitText('Practice response');
      for (const [question, mark, note] of [[1, '0.75', 'Partial credit for Q1'], [12, '7.25', 'Good worked response']]) {
        const section = `([...document.querySelectorAll('section:has(h3):has(input[type=number])')].find(s => s.querySelector('h3')?.textContent.trim().startsWith('Question ${question} ·')))`;
        await evaluate(`(() => {
          const [points, comment] = ${section}.querySelectorAll('input');
          points.value = ${JSON.stringify(mark)};
          comment.value = ${JSON.stringify(note)};
          points.dispatchEvent(new Event('change', { bubbles: true }));
          comment.dispatchEvent(new Event('change', { bubbles: true }));
        })()`);
        await sleep(200);
        await evaluate(`${section}.querySelector('button').click()`);
        await waitText('Mark saved');
      }
      await clickText('Release marked results');
      await waitText('Results released');
      await navigate('/candidate/');
      await waitText('Released results');
      await clickText('View result');
      await waitText('Question-by-question marks');
      await waitText('Good worked response');
      await waitText('Partial credit for Q1');
      if (!(await evaluate('document.querySelectorAll(".result-item").length === 12 && document.querySelector(".result-total .pct").textContent.endsWith("%")')))
        throw new Error('The student result is missing scores or percentage.');
      console.log('The examiner adjusted an objective mark, graded an essay and released all marks, percentage and comments to the student.');
    } else {
    await navigate("/candidate/");
    await waitText("Request to reopen");
    await clickText("Request to reopen");
    await waitText("Your request was sent to the invigilator");
    await navigate("/invigilator");
    await selectCandidate("Approve reopen request");
    await clickText("Approve reopen request");
    await waitText("Test reopened");
    await navigate("/candidate/");
    await waitText("Continue test");
    console.log("Candidate browser check passed through check-in, code, approval, bookmark, submission receipt, and staff-approved reopening.");
    }
  }

  console.log(JSON.stringify({ checks: selectedRoles.reduce((sum, role) => sum + role.routes.length * Number(process.env.EXAMSHIELD_SMOKE_PASSES ?? 1), 0), failures, browserErrors }, null, 2));
  if (failures.length || browserErrors.length) process.exitCode = 1;
} finally {
  socket.close();
  chrome.kill("SIGTERM");
}
