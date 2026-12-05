import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
import { mkdir, writeFile } from 'node:fs/promises';
import { join } from 'node:path';

const require = createRequire(import.meta.url);
const { chromium } = require(process.env.EXAMSHIELD_PLAYWRIGHT ?? 'playwright');
const base = new URL(process.env.EXAMSHIELD_QA_URL ?? 'https://examshield.nalexustechnologies.com');
const evidence = process.argv[2];
const browser = await chromium.launch({ executablePath: process.env.EXAMSHIELD_CHROME, headless: true });
const checks = [];

try {
  for (const width of [390, 1440]) {
    const page = await browser.newPage({ viewport: { width, height: 950 } });
    let intercepted = 0;
    await page.route('**/api/staff/login', route => {
      intercepted++;
      return route.fulfill({ status: 401, json: { error: 'The email or password is incorrect.' } });
    });
    await page.goto(new URL('/login', base).href);
    const alert = page.locator('#staff-sign-in [role=alert]');
    await alert.waitFor({ state: 'attached' });
    assert.equal(await alert.isVisible(), false, 'blank alert occupies no space');
    if (evidence && width === 1440) {
      await mkdir(evidence, { recursive: true });
      await page.screenshot({ path: join(evidence, 'login-alert-after.png') });
    }
    await page.getByLabel('Email').fill('placeholder@example.test');
    await page.getByLabel('Password').fill('test-input-only');
    await page.getByRole('button', { name: 'Sign in', exact: true }).click();
    await alert.waitFor({ state: 'visible' });
    assert.equal(await alert.textContent(), 'The email or password is incorrect.');
    assert.equal(intercepted, 1);
    checks.push({ width, expected: 'Blank alert hidden; invalid sign-in message visible.', actual: 'Both conditions verified in Chromium.', status: 'FIXED — VERIFIED' });
    await page.close();
  }
  if (evidence) await writeFile(join(evidence, 'login-alert.json'), JSON.stringify({ url: new URL('/login', base).href, checks }, null, 2) + '\n');
  console.log(`Verified the sign-in alert at ${checks.length} viewport widths.`);
} finally {
  await browser.close();
}
