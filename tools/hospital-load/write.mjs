// Hospital load test, round 2 - LOCAL ONLY, WITH WRITES.
//   node write.mjs --user cairo.staff --password-file <file> [--users 5] [--seconds 60] [--once]
// Each virtual user is one doctor's desk (user N -> practitioner N) and repeats one outpatient journey: register a
// patient (English name starts LOADTEST, so every row it makes is findable), walk in to that doctor, open the visit,
// save the note with vitals and a CBC order, sign it, collect (scan override "LOADTEST"), receive and result the lab
// order, add a line to the visit's bill and take 1 by card. Per step: successes, failures, p50/p95/max and the first
// refusal text. A desk stops when its doctor has no free slot left today (the day's capacity, not a fault).
// Before the run it opens the user's cashier shift (or finds it open) and signs any LOADTEST visit an interrupted run
// left in a doctor's room. --once runs one journey and prints the ids. See README.md (round 2).
import { readFileSync, writeFileSync } from 'node:fs';
import { spawnSync } from 'node:child_process';
const arg = (k, d) => { const i = process.argv.indexOf('--' + k); return i > 0 ? process.argv[i + 1] : d; };
const BASE = arg('base', 'https://localhost:7183').replace(/\/$/, '');
const USER = arg('user'), PWFILE = arg('password-file');
const USERS = Math.max(1, Math.min(30, +arg('users', 5))), SECONDS = Math.max(5, Math.min(600, +arg('seconds', 60)));
const ONCE = process.argv.includes('--once'), OUT = arg('out', 'write-report.json');
const PRACS = (arg('practitioners', '1,2,3,4,5,6,7,8,9,10,11,12,13,14')).split(',').map(Number);
const LAB = +arg('lab', 10), EXTRA = +arg('extra', 31);
if (!['localhost', '127.0.0.1'].includes(new URL(BASE).hostname)) { console.error('Refused: localhost only.'); process.exit(2); }
{ const r = spawnSync('sqlcmd', ['-S', 'localhost', '-d', 'CrossBuyDB2', '-E', '-C', '-b', '-h', '-1', '-Q', "IF @@SERVERNAME LIKE '%vmi3405503%' THROW 51999,'PRODUCTION',1; SELECT 1"], { encoding: 'utf8' });
  if (r.status !== 0) { console.error('Refused: the local database check failed.'); process.exit(3); } }
process.env.NODE_TLS_REJECT_UNAUTHORIZED = '0'; process.removeAllListeners('warning');
const PW = readFileSync(PWFILE, 'utf8').split(/\r?\n/).find(l => /^password:/.test(l))?.replace(/^password:\s*/, '').trim();

async function session() {
  const jar = new Map();
  const keep = res => { for (const c of res.headers.getSetCookie?.() ?? []) { const [kv] = c.split(';'); const i = kv.indexOf('='); jar.set(kv.slice(0, i), kv.slice(i + 1)); } };
  const cookie = () => [...jar].map(([k, v]) => k + '=' + v).join('; ');
  let token = '';
  const page = async p => { const r = await fetch(BASE + p, { headers: { cookie: cookie() }, redirect: 'manual' }); keep(r); const h = await r.text(); token = h.match(/name="__RequestVerificationToken"[^>]*value="([^"]+)"/)?.[1] ?? token; return r.status; };
  await page('/Account/Login');
  const res = await fetch(BASE + '/Account/Login', { method: 'POST', body: new URLSearchParams({ UserName: USER, Password: PW, __RequestVerificationToken: token }), headers: { cookie: cookie(), 'content-type': 'application/x-www-form-urlencoded' }, redirect: 'manual' });
  keep(res); if ((await res.json().catch(() => ({}))).success !== true) throw new Error('sign-in failed');
  const ps = await page('/Hospital'); if (process.env.DBG) console.error('page', ps, 'token', token.length);
  const post = async (p, body) => {
    const r = await fetch(BASE + '/Hospital/' + p, { method: 'POST', body: JSON.stringify(body ?? {}), headers: { cookie: cookie(), 'content-type': 'application/json', 'X-Requested-With': 'XMLHttpRequest', RequestVerificationToken: token }, redirect: 'manual' });
    keep(r); const t = await r.text(); let j = null; try { j = JSON.parse(t); } catch {}
    return { status: r.status, j, t: t.slice(0, 300) };
  };
  return { post, page };
}

const stats = {}; const firstErr = {};
async function step(name, fn) {
  const t0 = performance.now(); let r;
  try { r = await fn(); } catch (e) { r = { status: 'error', t: String(e.message) }; }
  const ms = performance.now() - t0, s = (stats[name] ??= { ok: 0, fail: 0, ms: [] });
  const ok = r.status === 200 && r.j && r.j.ok !== false;
  if (ok) { s.ok++; s.ms.push(ms); } else { s.fail++; firstErr[name] ??= (r.j?.error || r.j?.message || r.j?.code || r.t || String(r.status)); }
  return ok ? r.j : null;
}

let seq = 0, noSlot = 0;
const NOTE = { ChiefComplaint: 'LOADTEST fever', History: 'two days', Examination: 'stable', PlanNote: 'CBC', BpSystolic: 120, BpDiastolic: 80, HeartRate: 80, TemperatureC: 37.8, SpO2: 98, OrderServiceIds: [LAB], Diagnoses: [{ Code: 'R50.9', Primary: true }] };
const sql = q => spawnSync('sqlcmd', ['-S', 'localhost', '-d', 'CrossBuyDB2', '-E', '-C', '-b', '-h', '-1', '-W', '-Q', 'SET NOCOUNT ON; ' + q], { encoding: 'utf8' }).stdout.split(/\r?\n/).map(x => x.trim()).filter(Boolean);
// finish what an earlier, interrupted run left in a doctor's room (LOADTEST patients only)
async function finishLeftovers(s) {
  const drafts = sql("SELECT e.ID FROM HospitalEncounters e JOIN HospitalPatients p ON p.ID=e.PatientId WHERE e.CompanyId=1 AND e.Status='Draft' AND p.NameEn LIKE 'LOADTEST%'");
  for (const id of drafts) await s.post('Consult/' + id + '/Sign', NOTE);
  const waiting = sql("SELECT a.ID FROM HospitalAppointments a JOIN HospitalPatients p ON p.ID=a.PatientId WHERE a.CompanyId=1 AND a.Status='Arrived' AND p.NameEn LIKE 'LOADTEST%' AND NOT EXISTS (SELECT 1 FROM HospitalEncounters e WHERE e.AppointmentId=a.ID)");
  for (const id of waiting) { const o = await s.post('Consult/Open/' + id); if (o.j?.id) await s.post('Consult/' + o.j.id + '/Sign', NOTE); }
  return { drafts: drafts.length, waiting: waiting.length };
}
async function journey(s, u) {
  const n = ++seq, stamp = Date.now().toString(36);
  const p = await step('1 register', () => s.post('Patients/Save', { Name: 'LOADTEST مريض ' + n, NameEn: 'LOADTEST Patient ' + n + ' ' + stamp, Sex: n % 2 ? 'M' : 'F', BirthDate: '1980-01-01', Phone: '5' + String(1e7 + n * 7919 % 9e6).slice(0, 7), ConsentSigned: true }));
  if (!p?.id) return;
  const pr = PRACS[u % PRACS.length];
  const a = await step('2 walk-in', () => s.post('FrontDesk/WalkIn', { PatientId: p.id, PractitionerId: pr, VisitType: 'New' }));
  if (!a?.id) { if (/no free slot/i.test(firstErr['2 walk-in'] || '')) { noSlot++; return 'stop'; } return; }
  const e = await step('3 open visit', () => s.post('Consult/Open/' + a.id));
  if (!e?.id) return;
  const note = NOTE;
  await step('4 save note + CBC', () => s.post('Consult/' + e.id + '/Save', note));
  const sg = await step('5 sign visit', () => s.post('Consult/' + e.id + '/Sign', note));
  if (!sg) return;
  const [ids] = sql(`SELECT CONCAT((SELECT TOP 1 ID FROM HospitalLabOrders WHERE EncounterId=${+e.id} ORDER BY ID), '|', (SELECT TOP 1 ID FROM HospitalBills WHERE EncounterId=${+e.id} ORDER BY ID))`);
  const [lab, bill] = (ids || '|').split('|').map(x => +x || null);
  if (lab) {
    await step('6 lab collect', () => s.post('Lab/' + lab + '/Collect', { ScanOverride: 'LOADTEST: no scanner in the load test' }));
    await step('7 lab receive', () => s.post('Lab/' + lab + '/Receive', {}));
    await step('8 lab results', () => s.post('Lab/' + lab + '/Results', { Values: { '1': '13.5', '2': '7.2', '3': '4.8', '4': '41', '5': '250', '6': '60' }, Comment: 'LOADTEST' }));
  } else (stats['6 lab collect'] ??= { ok: 0, fail: 0, ms: [] }).fail++, firstErr['6 lab collect'] ??= 'no lab order after signing';
  if (bill) {
    await step('9 bill line', () => s.post('Bill/' + bill + '/Lines', { ServiceId: EXTRA, Quantity: 1 }));
    await step('10 card payment', () => s.post('Bill/' + bill + '/Collect', { Amount: 1, Method: 'Card' }));
  } else (stats['9 bill line'] ??= { ok: 0, fail: 0, ms: [] }).fail++, firstErr['9 bill line'] ??= 'no bill after signing';
  return { patient: p.id, appt: a.id, enc: e.id, sign: sg, lab, bill };
}

const pct = (a, q) => a.length ? Math.round(a[Math.min(a.length - 1, Math.floor(a.length * q))]) : null;
(async () => {
  const sessions = []; for (let i = 0; i < USERS; i++) sessions.push(await session());
  const sh = await sessions[0].post('Cashier/Open', { Desk: 'LOADTEST desk', OpeningFloat: 0 }); console.error('shift', sh.status, JSON.stringify(sh.j));
  const left = await finishLeftovers(sessions[0]); console.error('leftovers finished', JSON.stringify(left));
  if (ONCE) { const r = await journey(sessions[0], 0); console.log(JSON.stringify({ r, stats, firstErr, noSlot }, null, 1)); return; }
  const end = Date.now() + SECONDS * 1000; let journeys = 0;
  await Promise.all(sessions.map(async (s, u) => { while (Date.now() < end) { const r = await journey(s, u); journeys++; if (r === 'stop') break; } }));
  const out = { users: USERS, seconds: SECONDS, journeys, noSlot, steps: Object.fromEntries(Object.entries(stats).sort().map(([k, v]) => { const a = v.ms.sort((x, y) => x - y); return [k, { ok: v.ok, fail: v.fail, p50: pct(a, .5), p95: pct(a, .95), max: pct(a, 1) }]; })), firstErr };
  writeFileSync(OUT, JSON.stringify(out, null, 2)); console.log(JSON.stringify(out, null, 1));
})().catch(e => { console.error(String(e.message || e)); process.exit(1); });
