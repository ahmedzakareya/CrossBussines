// Hospital load test - LOCAL ONLY, READS ONLY.
//
//   node tools/hospital-load/load.mjs --user cairo.staff --password-file <file> [--users 10] [--seconds 60] [--base https://localhost:7183]
//
// What it does: signs in once per virtual user, then each user opens the busy hospital screens in turn (GET only: no
// form is posted, no patient record is opened) for the given time, and reports per screen the requests, failures and
// the 50th/95th/max response time. It refuses any address other than localhost/127.0.0.1, and refuses a database
// server whose name is the production one.
//
// What it writes: the app writes its own rows while it serves the screens (sign-in log, presence, page logs). The tool
// measures them instead of guessing: it counts the rows of every table of the local CrossBuyDB2 before and after an
// idle period of the same length (what the background services write anyway), then before and after the load, and
// reports the tables whose growth is the load's own. It writes nothing itself. Cleanup: see README.md.
import { spawnSync } from 'node:child_process';
import { readFileSync, writeFileSync } from 'node:fs';

const arg = (k, d) => { const i = process.argv.indexOf('--' + k); return i > 0 ? process.argv[i + 1] : d; };
const BASE = arg('base', 'https://localhost:7183').replace(/\/$/, '');
const USER = arg('user'); const PWFILE = arg('password-file');
const USERS = Math.max(1, Math.min(50, +arg('users', 10))); const SECONDS = Math.max(10, Math.min(600, +arg('seconds', 60)));
const OUT = arg('out', 'load-report.json'); const IDLE = process.argv.includes('--no-idle') ? 0 : SECONDS;
const SCREENS = (arg('screens', '') || [
  '/Hospital', '/Hospital/Dashboard', '/Hospital/Emergency', '/Hospital/Nursing', '/Hospital/Appointments',
  '/Hospital/Bills', '/Hospital/Wards/Downtime', '/Hospital/Quality/DigitalMaturity', '/Hospital/FrontDesk/Board',
].join(',')).split(',').filter(Boolean);

const host = new URL(BASE).hostname;
if (!['localhost', '127.0.0.1'].includes(host)) { console.error('Refused: the load test runs against localhost only.'); process.exit(2); }
if (!USER || !PWFILE) { console.error('Give --user and --password-file (a file with a "password: ..." line).'); process.exit(2); }
process.env.NODE_TLS_REJECT_UNAUTHORIZED = '0'; process.removeAllListeners('warning');   // localhost's development certificate; the host is checked above
const PW = readFileSync(PWFILE, 'utf8').split(/\r?\n/).find(l => /^password:/.test(l))?.replace(/^password:\s*/, '').trim();
if (!PW) { console.error('No "password:" line in the password file.'); process.exit(2); }

// --- the local database: row counts per table ---------------------------------------------------------------------
function counts() {
  const q = "SET NOCOUNT ON; IF @@SERVERNAME LIKE '%vmi3405503%' THROW 51999,'This is PRODUCTION. Stop.',1; "
    + "SELECT s.name + '.' + t.name, SUM(p.rows) FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id "
    + "JOIN sys.partitions p ON p.object_id = t.object_id AND p.index_id IN (0,1) GROUP BY s.name, t.name";
  const r = spawnSync('sqlcmd', ['-S', 'localhost', '-d', 'CrossBuyDB2', '-E', '-C', '-I', '-b', '-h', '-1', '-W', '-s', '|', '-Q', q], { encoding: 'utf8' });
  if (r.status !== 0) { console.error('Refused or failed reading the local database (output withheld).'); process.exit(3); }
  const m = {}; for (const l of r.stdout.split(/\r?\n/)) { const [n, c] = l.split('|'); if (n && c && /^\d+$/.test(c.trim())) m[n.trim()] = +c; }
  return m;
}
const diff = (a, b) => Object.fromEntries(Object.keys(b).filter(k => b[k] !== (a[k] ?? 0)).map(k => [k, b[k] - (a[k] ?? 0)]));
const sleep = ms => new Promise(r => setTimeout(r, ms));

// --- one signed-in user ---------------------------------------------------------------------------------------------
async function session() {
  const jar = new Map();
  const keep = res => { for (const c of res.headers.getSetCookie?.() ?? []) { const [kv] = c.split(';'); const i = kv.indexOf('='); jar.set(kv.slice(0, i), kv.slice(i + 1)); } };
  const cookie = () => [...jar].map(([k, v]) => k + '=' + v).join('; ');
  const get = async (path) => { const res = await fetch(BASE + path, { headers: { cookie: cookie() }, redirect: 'manual' }); keep(res); return res; };
  const login = await get('/Account/Login'); const html = await login.text();
  const token = html.match(/name="__RequestVerificationToken"[^>]*value="([^"]+)"/)?.[1];
  const body = new URLSearchParams({ UserName: USER, Password: PW, __RequestVerificationToken: token ?? '' });
  const res = await fetch(BASE + '/Account/Login', { method: 'POST', body, headers: { cookie: cookie(), 'content-type': 'application/x-www-form-urlencoded' }, redirect: 'manual' });
  keep(res);
  // the sign-in answers JSON { success, redirectUrl }; a failure counts toward the sign-in throttle, so stop at the first
  const ok = res.status === 200 && (await res.json().catch(() => ({}))).success === true;
  if (!ok) throw new Error('sign-in failed (status ' + res.status + '): stopped before trying again');
  return { get };
}

const pct = (a, p) => a.length ? a[Math.min(a.length - 1, Math.floor(a.length * p))] : null;
(async () => {
  const report = { base: BASE, users: USERS, seconds: SECONDS, screens: SCREENS, startedAt: new Date().toISOString() };
  // 1. what the app writes with nobody using it (background services), over the same time
  if (IDLE) { const a = counts(); await sleep(IDLE * 1000); report.idle = diff(a, counts()); }
  // 2. sign in, then load
  const before = counts();
  const sessions = []; for (let i = 0; i < USERS; i++) sessions.push(await session());
  const stats = Object.fromEntries(SCREENS.map(s => [s, { ms: [], fail: 0, codes: {} }]));
  const end = Date.now() + SECONDS * 1000;
  await Promise.all(sessions.map(async (s, u) => {
    for (let i = u; Date.now() < end; i++) {
      const path = SCREENS[i % SCREENS.length], st = stats[path], t0 = performance.now();
      try { const res = await s.get(path); await res.arrayBuffer(); const ms = performance.now() - t0; st.codes[res.status] = (st.codes[res.status] ?? 0) + 1; if (res.status === 200) st.ms.push(ms); else st.fail++; }
      catch { st.fail++; st.codes.error = (st.codes.error ?? 0) + 1; }
    }
  }));
  report.load = diff(before, counts());
  report.screensResult = Object.fromEntries(Object.entries(stats).map(([k, v]) => { const a = v.ms.sort((x, y) => x - y); return [k, { ok: a.length, fail: v.fail, codes: v.codes, p50: Math.round(pct(a, .5)), p95: Math.round(pct(a, .95)), max: Math.round(a.at(-1) ?? 0) }]; }));
  const total = Object.values(report.screensResult).reduce((n, r) => n + r.ok + r.fail, 0);
  report.requests = total; report.perSecond = +(total / SECONDS).toFixed(1);
  // the load's own rows: grown during the load beyond what the idle period grew
  report.written = Object.fromEntries(Object.entries(report.load).map(([k, v]) => [k, v - (report.idle?.[k] ?? 0)]).filter(([, v]) => v !== 0));
  report.finishedAt = new Date().toISOString();
  writeFileSync(OUT, JSON.stringify(report, null, 2));
  console.log(JSON.stringify({ requests: report.requests, perSecond: report.perSecond, screens: report.screensResult, idle: report.idle, written: report.written }, null, 1));
})().catch(e => { console.error(String(e.message || e)); process.exit(1); });
