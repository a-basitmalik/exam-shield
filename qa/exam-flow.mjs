import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve } from 'node:path';

const require = createRequire(import.meta.url);
const { chromium } = require(process.env.EXAMSHIELD_PLAYWRIGHT ?? 'playwright');
const [privateLogins, questionPaper, evidenceDir] = process.argv.slice(2);
const base = new URL(process.env.EXAMSHIELD_QA_URL);
assert(['localhost', '127.0.0.1'].includes(base.hostname), 'Use only a disposable loopback instance');
const accounts = JSON.parse(await readFile(privateLogins, 'utf8'));
const browser = await chromium.launch({ executablePath: process.env.EXAMSHIELD_CHROME, headless: true,
  args: ['--use-fake-device-for-media-stream', '--use-fake-ui-for-media-stream', '--autoplay-policy=no-user-gesture-required'] });
const suffix = Date.now().toString(36);
const hallName = 'QA Law Hall ' + suffix;
const title = 'QA Law Midterm ' + suffix;
const subject = 'Introduction to Law ' + suffix;
const publicCode = 'LAW-QA-' + suffix;
const evidence = [];
const report = (expected, actual) => { evidence.push({ expected, actual, status: 'PASSED' }); console.log(actual); };
const exactButton = (page, name) => page.getByRole('button', { name, exact: true });
const visible = (page, content, timeout = 15000) => page.getByText(content, { exact: false }).first().waitFor({ state: 'visible', timeout });
const go = (page, path) => page.goto(new URL(path, base).href, { waitUntil: 'networkidle' });

async function loginStaff(role, path) {
  const page = await browser.newPage();
  const account = accounts.find(user => user.role === role);
  const response = await page.request.post(new URL('/api/staff/login', base).href, {
    headers: { 'X-ExamShield-Client': 'staff' }, data: { email: account.login, password: account.password }
  });
  assert.equal(response.status(), 200);
  assert.equal((await response.json()).home, path);
  assert.equal((await go(page, path)).status(), 200);
  return page;
}

async function loginStudent(roll) {
  const page = await browser.newPage();
  const account = accounts.find(user => user.login === roll);
  await page.addInitScript(() => {
    if (location.pathname !== '/candidate/' || !navigator.mediaDevices) return;
    const acquire = navigator.mediaDevices.getUserMedia.bind(navigator.mediaDevices);
    navigator.mediaDevices.getUserMedia = async constraints => {
      if (!constraints.audio) return acquire(constraints);
      const context = new AudioContext();
      const oscillator = context.createOscillator();
      const gain = context.createGain();
      const destination = context.createMediaStreamDestination();
      gain.gain.value = 0.015;
      oscillator.connect(gain).connect(destination);
      oscillator.start();
      await context.resume();
      return destination.stream;
    };
  });
  await go(page, '/candidate/');
  await page.locator('#num').fill(account.login);
  await page.locator('#pin').fill(account.password);
  await exactButton(page, 'Log in').click();
  await visible(page, 'Take a live photo of your face');
  await exactButton(page, 'Enable camera').click();
  await exactButton(page, 'Take photo').click();
  await exactButton(page, 'Use this photo').click();
  await exactButton(page, 'Check microphone').click();
  await visible(page, 'Active tests');
  return page;
}

async function requestStart(page, code) {
  const exam = page.locator('.test-card').filter({ hasText: title });
  await exactButton(exam, 'Select test').click();
  await page.getByLabel('Test code').fill(code);
  await exactButton(page, 'Request permission to start').click();
}

async function submit(page, orderedOption) {
  await visible(page, 'Instructions');
  await page.getByRole('button', { name: 'Next', exact: true }).click();
  await visible(page, 'Question 1');
  await page.locator('.choice input').nth(orderedOption).check();
  await visible(page, 'Saved to server');
  await page.getByRole('button', { name: 'Options', exact: true }).click();
  await exactButton(page, 'Go to submission page').click();
  await exactButton(page, 'Submit test').click();
  await page.locator('.scrim .btn-primary').click();
  await visible(page, 'Question 1 · Attempted');
  await exactButton(page, 'Done').click();
}

async function clearSwitch(page, title) {
  const control = page.locator('label.switch-row').filter({ hasText: title });
  if (await control.locator('input').isChecked()) await control.getByText(title, { exact: true }).click();
  assert.equal(await control.locator('input').isChecked(), false);
}

try {
  const [admin, examiner, invigilator] = await Promise.all([
    loginStaff('SuperAdmin', '/admin'), loginStaff('Examiner', '/examiner/subjects'), loginStaff('Invigilator', '/invigilator')
  ]);
  await go(examiner, '/admin/users');
  await visible(examiner, 'Access restricted');
  await go(admin, '/admin/subjects');
  await admin.getByLabel('Subject name').fill(subject);
  await exactButton(admin, 'Add subject').click();
  await admin.getByLabel('Examiner for ' + subject).selectOption({ label: 'QA Examiner' });
  await visible(admin, 'Examiner assigned.');
  await go(admin, '/admin/users');
  for (const roll of ['QA001', 'QA002']) {
    await exactButton(admin.getByRole('row').filter({ hasText: roll }), 'Edit').click();
    await admin.getByLabel(subject, { exact: true }).check();
    await exactButton(admin, 'Save changes').click();
    await admin.getByRole('row').filter({ hasText: roll }).getByText(subject).waitFor();
  }
  await go(admin, '/admin/seating');
  await admin.getByText('Create a hall', { exact: true }).click();
  await admin.locator('#hall-name').fill(hallName);
  await admin.locator('#hall-building').fill('QA Building');
  await admin.locator('#hall-capacity').fill('2');
  await exactButton(admin, 'Create hall').click();
  await visible(admin, 'R01-02');
  report('Three staff roles sign in; protected routes enforce role boundaries; two seats persist.', 'Staff sign-ins, examiner role restriction, and two hall seats verified.');

  await go(examiner, '/examiner/builder');
  const advance = () => examiner.locator('.builder-actions .button-primary').click();
  await examiner.locator('.builder-main input').nth(0).fill(title);
  await examiner.locator('.builder-main input').nth(1).fill(publicCode);
  await examiner.locator('.builder-main select').selectOption({ label: subject });
  await advance();
  await examiner.locator('#qfile').setInputFiles(resolve(questionPaper));
  await visible(examiner, '18 selected.');
  await advance();
  await clearSwitch(examiner, 'Full screen required');
  await advance();
  await examiner.locator('#builder-hall').selectOption({ label: hallName + ' (2 seats)' });
  await clearSwitch(examiner, 'Require the ExamShield app');
  await examiner.locator('.student-roster input').nth(0).check();
  await examiner.locator('.student-roster input').nth(1).check();
  await advance();
  await examiner.locator('#start-date').waitFor();
  await advance();
  await examiner.locator('.acknowledge-row input').check();
  await advance();
  await visible(examiner, 'Exam published.');

  await go(invigilator, '/invigilator');
  await invigilator.getByLabel('Examination').selectOption({ label: publicCode + ' · ' + title });
  await visible(invigilator, publicCode + ' · Live Monitor');
  const privateCode = (await invigilator.locator('#invigilator-access-code').innerText()).trim();
  assert(privateCode && privateCode !== publicCode);
  await invigilator.getByRole('button', { name: /^Open test now/ }).click();
  await visible(invigilator, 'Test opened');
  const [one, two] = await Promise.all([loginStudent('QA001'), loginStudent('QA002')]);
  assert(!(await one.locator('body').innerText()).includes(privateCode));
  await requestStart(one, publicCode);
  await visible(one, 'That code is not correct');
  await one.getByLabel('Test code').fill(privateCode);
  await exactButton(one, 'Request permission to start').click();
  await requestStart(two, privateCode);
  await visible(one, 'Waiting for the invigilator');
  await visible(two, 'Waiting for the invigilator');

  const row = roll => invigilator.getByRole('row').filter({ hasText: roll });
  const pending = roll => row(roll).getByText('Awaiting start').waitFor({ state: 'visible' });
  const approve = async roll => {
    await pending(roll);
    await row(roll).click();
    await exactButton(invigilator, 'Review check-in photo').click();
    await invigilator.waitForFunction(() => document.querySelector('.check-in-photo')?.naturalWidth > 0);
    await invigilator.getByLabel('I checked the candidate’s photo').check();
    await exactButton(invigilator, 'Approve start after check-in').click();
  };
  await approve('QA001');
  await pending('QA002');
  await row('QA002').click();
  await exactButton(invigilator, 'Decline start request').click();
  const reason = 'Adjust the camera before requesting again.';
  await invigilator.getByLabel('Reason shown to the student').fill(reason);
  await exactButton(invigilator, 'Confirm decline').click();
  await visible(two, 'Start request declined. ' + reason);
  await exactButton(two, 'Back to My tests').click();
  await requestStart(two, privateCode);
  await approve('QA002');
  report('The public reference stays visible; a separate private code is required; a rejection is sent and must be retried explicitly.', 'Two students completed check-in. The public reference was refused and the declined student retried and was approved.');
  await Promise.all([submit(one, 1), submit(two, 0)]);

  await go(examiner, '/examiner/results');
  await examiner.getByRole('row').filter({ hasText: 'QA001' }).waitFor();
  await exactButton(examiner, 'Release marked results').click();
  await visible(examiner, 'Results released');
  for (const [student, score] of [[one, 2], [two, 0]]) {
    await go(student, '/candidate/');
    const response = student.waitForResponse(r => r.url().endsWith('/result') && r.ok());
    await exactButton(student, 'View result').click();
    const grade = await (await response).json();
    assert.equal(grade.items.length, 18);
    assert.equal(grade.total, 60);
    assert.equal(grade.score, score);
    assert(grade.items.every(question => !('correctAnswer' in question) && !('explanation' in question)));
  }
  await go(admin, '/admin/submissions');
  for (const roll of ['QA001', 'QA002']) {
    const submitted = admin.getByRole('row').filter({ hasText: roll });
    await submitted.getByText('Submitted', { exact: true }).waitFor();
    await submitted.getByRole('link', { name: /^PDF/ }).waitFor();
  }
  report('Both receipts, independent marks and all 18 questions are recorded. Student results omit answer keys and admin can see the archived PDFs.', 'Confirmed two independent scores (2/60 and 0/60), both receipts and PDFs, and answer-key-free results.');
  if (evidenceDir) {
    await mkdir(evidenceDir, { recursive: true });
    await admin.screenshot({ path: resolve(evidenceDir, 'law-submissions-staging.png') });
  }
} catch (error) {
  let safe = error.message;
  for (const { password } of accounts) safe = safe.replaceAll(password, '[redacted]');
  evidence.push({ status: 'FAILED', actual: safe });
  console.error(safe);
  process.exitCode = 1;
} finally {
  if (evidenceDir) await writeFile(resolve(evidenceDir, 'law-staging-flow.json'), JSON.stringify({ exam: title, checks: evidence }, null, 2) + '\n');
  await browser.close();
}
