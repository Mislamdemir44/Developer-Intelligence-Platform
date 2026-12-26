// Takes screenshots of every main screen of the running system (START.cmd first) into docs/screenshots/.
// Used for the presentation. Admin = local demo account; the employee view uses a temporary demo login that is deleted afterwards.
const path = require('path');
const fs = require('fs');
const crypto = require('crypto');

const root = path.resolve(__dirname, '..');
const { chromium } = require(path.join(root, '.tools', 'shots', 'node_modules', 'playwright-core'));
const API = 'http://localhost:5080/api';
const WEB = 'http://localhost:5173';
const out = path.join(root, 'docs', 'screenshots');
fs.mkdirSync(out, { recursive: true });

const log = (m) => console.log(`${new Date().toLocaleTimeString('tr-TR')} ${m}`);

async function call(method, url, token, body) {
  const res = await fetch(API + url, {
    method,
    headers: { 'Content-Type': 'application/json', ...(token ? { Authorization: `Bearer ${token}` } : {}) },
    body: body ? JSON.stringify(body) : undefined,
  });
  const text = await res.text();
  if (!res.ok) throw new Error(`${method} ${url} -> ${res.status} ${text.slice(0, 200)}`);
  return text ? JSON.parse(text) : null;
}

function findBrowser() {
  const candidates = [
    'C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe',
    'C:\\Program Files (x86)\\Google\\Chrome\\Application\\chrome.exe',
    'C:\\Program Files (x86)\\Microsoft\\Edge\\Application\\msedge.exe',
    'C:\\Program Files\\Microsoft\\Edge\\Application\\msedge.exe',
  ];
  return candidates.find((p) => fs.existsSync(p));
}

async function shoot(ctx, name, url, opts = {}) {
  const page = await ctx.newPage();
  try {
    await page.goto(url, { waitUntil: 'networkidle', timeout: 60000 });
    await page.waitForTimeout(1500);
    if (opts.scrollTo) {
      await page.getByText(opts.scrollTo, { exact: false }).first().scrollIntoViewIfNeeded();
      await page.waitForTimeout(800);
    }
    if (opts.openCode) {
      await page.locator('button.code-link').first().click();
      await page.waitForTimeout(2500);
    }
    await page.screenshot({ path: path.join(out, `${name}.png`) });
    log(`OK   ${name}`);
  } catch (e) {
    log(`FAIL ${name}: ${e.message}`);
  } finally {
    await page.close();
  }
}

(async () => {
  const exe = findBrowser();
  if (!exe) throw new Error('Chrome veya Edge bulunamadı.');
  const admin = await call('POST', '/auth/login', null, { email: 'admin@dip.local', password: 'Admin123!' });
  const browser = await chromium.launch({ executablePath: exe, headless: true });

  const newCtx = async (token) => {
    const ctx = await browser.newContext({ viewport: { width: 1600, height: 900 }, deviceScaleFactor: 1.25, locale: 'tr-TR' });
    await ctx.addInitScript(([t]) => {
      localStorage.setItem('dip.token', t);
      localStorage.setItem('dip.theme', 'light');
    }, [token]);
    return ctx;
  };

  // --- manager / admin screens
  const a = await newCtx(admin.token);
  await shoot(a, '01-dashboard', `${WEB}/`);
  await shoot(a, '02-dashboard-heatmap', `${WEB}/`, { scrollTo: 'Yetkinlik ısı haritası' });
  await shoot(a, '03-employees', `${WEB}/employees`);
  await shoot(a, '04-report-summary', `${WEB}/employees/1`);
  await shoot(a, '05-report-skills', `${WEB}/employees/1?tab=skills`);
  await shoot(a, '06-report-skills-detail', `${WEB}/employees/1?tab=skills`, { scrollTo: 'Alan bazında puanlar' });
  await shoot(a, '07-report-evidence', `${WEB}/employees/1?tab=evidence`);
  await shoot(a, '08-code-viewer', `${WEB}/employees/1?tab=evidence`, { openCode: true });
  await shoot(a, '09-report-ai', `${WEB}/employees/1?tab=ai`);
  await shoot(a, '10-report-plan', `${WEB}/employees/1?tab=plan`);
  await shoot(a, '11-report-activity', `${WEB}/employees/1?tab=activity`);
  await shoot(a, '12-repositories', `${WEB}/repositories`);
  await shoot(a, '13-insights', `${WEB}/repositories/2/insights`);
  await shoot(a, '14-insights-hotspots', `${WEB}/repositories/2/insights`, { scrollTo: 'Sıcak noktalar' });
  await shoot(a, '15-benchmarks', `${WEB}/benchmarks`);
  await shoot(a, '16-rules', `${WEB}/rules`);
  await shoot(a, '17-settings', `${WEB}/settings`);
  await shoot(a, '18-audit', `${WEB}/audit`);
  await shoot(a, '19-swagger', 'http://localhost:5080/swagger/index.html');
  await a.close();

  // --- employee view through a temporary login linked to the demo employee "Mert Aydın"
  let tempUserId = null;
  try {
    const employees = await call('GET', '/employees', admin.token);
    const mert = employees.find((e) => e.fullName === 'Mert Aydın') ?? employees.find((e) => e.position !== 'Dış katkıcı (anonim)' && e.id !== 1);
    const email = `sunum-demo-${Date.now()}@dip.local`;
    const pw1 = 'Aa1!' + crypto.randomBytes(12).toString('base64url');
    const pw2 = 'Bb2!' + crypto.randomBytes(12).toString('base64url');
    const created = await call('POST', '/users', admin.token, { email, password: pw1, role: 'Employee', employeeId: mert.id });
    tempUserId = created.id ?? created.Id;
    const first = await call('POST', '/auth/login', null, { email, password: pw1 });
    const changed = await call('POST', '/auth/change-password', first.token, { currentPassword: pw1, newPassword: pw2 });
    const e = await newCtx(changed.token);
    await shoot(e, '20-employee-opinions', `${WEB}/employees/${mert.id}`);
    await shoot(e, '21-employee-mistakes', `${WEB}/employees/${mert.id}?tab=mistakes`);
    await shoot(e, '22-employee-code', `${WEB}/employees/${mert.id}?tab=mistakes`, { openCode: true });
    await shoot(e, '23-employee-advice', `${WEB}/employees/${mert.id}?tab=advice`);
    await shoot(e, '24-employee-account', `${WEB}/account`);
    await e.close();
  } catch (err) {
    log(`FAIL employee view: ${err.message}`);
  } finally {
    if (tempUserId) {
      try { await call('DELETE', `/users/${tempUserId}`, admin.token); log('geçici sunum hesabı silindi'); }
      catch (err) { log(`FAIL geçici hesap silinemedi: ${err.message}`); }
    } else {
      // created but id unknown: remove any leftover temporary demo accounts
      try {
        const users = await call('GET', '/users', admin.token);
        for (const u of users.filter((x) => String(x.email).startsWith('sunum-demo-'))) await call('DELETE', `/users/${u.id}`, admin.token);
      } catch { /* ignore */ }
    }
  }

  await browser.close();
  log('done');
})().catch((e) => { log(`FAIL ${e.message}`); process.exit(1); });
