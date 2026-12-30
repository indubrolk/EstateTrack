// EstateTrack workspace API used by the web app (apps/web).
// Run with `npm run api` (defaults to http://127.0.0.1:8788/api).
import { createServer } from 'node:http';
import { DatabaseSync } from 'node:sqlite';
import { createHash, randomBytes, scryptSync, timingSafeEqual } from 'node:crypto';
import { pathToFileURL } from 'node:url';
import {
  DIVISIONS,
  ROLES,
  PEOPLE,
  DEFAULT_RATES,
  initialState,
  sheetRows,
  shift,
} from '../apps/web/lib/estate.js';

const SESSION_HOURS = 12;
const STATUSES = ['Present', 'Half-day', 'Absent'];
const SHEET_STATUSES = ['Pending review', 'Approved', 'Rejected'];
const STAFF_EDITORS = ['Estate Clerk', 'Estate Manager', 'Administrator'];
const APPROVERS = ['Estate Manager', 'Administrator'];
const DATE = /^\d{4}-\d{2}-\d{2}$/;

export class ApiError extends Error {
  constructor(status, message) {
    super(message);
    this.status = status;
  }
}
const fail = (status, message) => {
  throw new ApiError(status, message);
};

const hashPin = (pin, salt) => scryptSync(String(pin), salt, 32).toString('hex');
const sha = (value) => createHash('sha256').update(value).digest('hex');
const now = () => new Date().toISOString();

export function openWorkspace(path = ':memory:', { pin = process.env.ESTATE_DEMO_PIN ?? '2026' } = {}) {
  const db = new DatabaseSync(path);
  db.exec(`PRAGMA journal_mode=WAL; PRAGMA foreign_keys=ON;
    CREATE TABLE IF NOT EXISTS users (role TEXT PRIMARY KEY, name TEXT NOT NULL, salt TEXT NOT NULL, pin_hash TEXT NOT NULL);
    CREATE TABLE IF NOT EXISTS sessions (token_hash TEXT PRIMARY KEY, role TEXT NOT NULL REFERENCES users(role), expires_at TEXT NOT NULL);
    CREATE TABLE IF NOT EXISTS workers (id TEXT PRIMARY KEY, sort INTEGER NOT NULL, body TEXT NOT NULL);
    CREATE TABLE IF NOT EXISTS entries (
      date TEXT NOT NULL, worker_id TEXT NOT NULL, status TEXT NOT NULL, kg REAL NOT NULL, block TEXT NOT NULL,
      updated_at TEXT NOT NULL, updated_by TEXT NOT NULL, PRIMARY KEY (date, worker_id));
    CREATE TABLE IF NOT EXISTS sheets (id TEXT PRIMARY KEY, sort INTEGER NOT NULL, body TEXT NOT NULL);
    CREATE TABLE IF NOT EXISTS settings (key TEXT PRIMARY KEY, value TEXT NOT NULL);
    CREATE TABLE IF NOT EXISTS activity (seq INTEGER PRIMARY KEY AUTOINCREMENT, id TEXT NOT NULL UNIQUE,
      title TEXT NOT NULL, detail TEXT NOT NULL, view TEXT NOT NULL, date TEXT NOT NULL);`);
  if (!db.prepare('SELECT COUNT(*) AS n FROM users').get().n) seed(db, pin);
  return db;
}

function seed(db, pin) {
  const state = initialState();
  db.exec('BEGIN');
  try {
    for (const role of ROLES) {
      const salt = randomBytes(16).toString('hex');
      db.prepare('INSERT INTO users(role, name, salt, pin_hash) VALUES (?, ?, ?, ?)').run(role, PEOPLE[role], salt, hashPin(pin, salt));
    }
    state.workers.forEach((w, i) => db.prepare('INSERT INTO workers(id, sort, body) VALUES (?, ?, ?)').run(w.id, i, JSON.stringify(w)));
    state.sheets.forEach((s, i) => db.prepare('INSERT INTO sheets(id, sort, body) VALUES (?, ?, ?)').run(s.id, i, JSON.stringify(s)));
    db.prepare('INSERT INTO settings(key, value) VALUES (?, ?)').run('rates', JSON.stringify(state.rates));
    db.prepare('INSERT INTO settings(key, value) VALUES (?, ?)').run('language', JSON.stringify(state.language));
    [...state.activity].reverse().forEach((a) =>
      db.prepare('INSERT INTO activity(id, title, detail, view, date) VALUES (?, ?, ?, ?, ?)').run(a.id, a.title, a.detail, a.view, a.date));
    db.exec('COMMIT');
  } catch (error) {
    db.exec('ROLLBACK');
    throw error;
  }
}

function transaction(db, fn) {
  db.exec('BEGIN IMMEDIATE');
  try {
    const result = fn();
    db.exec('COMMIT');
    return result;
  } catch (error) {
    db.exec('ROLLBACK');
    throw error;
  }
}

// ---------- Auth ----------
const attempts = new Map();
export function login(db, { role, pin } = {}) {
  if (!ROLES.includes(role)) fail(400, 'Choose a valid account');
  const lock = attempts.get(role);
  if (lock && lock.count >= 5 && Date.now() - lock.at < 60_000) fail(429, 'Too many attempts. Try again in a minute.');
  const user = db.prepare('SELECT * FROM users WHERE role = ?').get(role);
  const supplied = Buffer.from(hashPin(pin ?? '', user.salt), 'hex');
  if (!timingSafeEqual(supplied, Buffer.from(user.pin_hash, 'hex'))) {
    attempts.set(role, { count: (lock?.count ?? 0) + 1, at: Date.now() });
    fail(401, 'Incorrect PIN');
  }
  attempts.delete(role);
  const token = randomBytes(32).toString('base64url');
  const expires = new Date(Date.now() + SESSION_HOURS * 3600_000).toISOString();
  db.prepare('DELETE FROM sessions WHERE expires_at < ?').run(now());
  db.prepare('INSERT INTO sessions(token_hash, role, expires_at) VALUES (?, ?, ?)').run(sha(token), role, expires);
  return { token, role, name: user.name, expiresAt: expires };
}

export function authenticate(db, header = '') {
  const token = header.startsWith('Bearer ') ? header.slice(7) : '';
  if (!token) fail(401, 'Sign in required');
  const session = db.prepare('SELECT role, expires_at FROM sessions WHERE token_hash = ?').get(sha(token));
  if (!session || session.expires_at < now()) fail(401, 'Session expired. Sign in again.');
  return { role: session.role, name: PEOPLE[session.role], tokenHash: sha(token) };
}

const allow = (user, roles, action) => {
  if (!roles.includes(user.role)) fail(403, `${user.role} cannot ${action}`);
};

// ---------- Reads ----------
const workers = (db) => db.prepare('SELECT body FROM workers ORDER BY sort').all().map((r) => JSON.parse(r.body));
const sheets = (db) => db.prepare('SELECT body FROM sheets ORDER BY sort').all().map((r) => JSON.parse(r.body));
const setting = (db, key, fallback) => {
  const row = db.prepare('SELECT value FROM settings WHERE key = ?').get(key);
  return row ? JSON.parse(row.value) : fallback;
};
const changes = (db) =>
  Object.fromEntries(
    db.prepare('SELECT * FROM entries').all().map((e) => [e.date + '/' + e.worker_id, { status: e.status, kg: e.kg, block: e.block }]),
  );

export function workspace(db, user) {
  return {
    workers: workers(db),
    changes: changes(db),
    sheets: sheets(db),
    rates: setting(db, 'rates', DEFAULT_RATES),
    language: setting(db, 'language', 'English'),
    activity: db.prepare('SELECT id, title, detail, view, date FROM activity ORDER BY seq DESC LIMIT 200').all().map((a) => ({ ...a })),
    role: user.role,
  };
}

// ---------- Validation ----------
const text = (value, max, label, required = false) => {
  const s = String(value ?? '').trim();
  if (required && !s) fail(400, `${label} is required`);
  if (s.length > max) fail(400, `${label} is too long`);
  return s;
};

function cleanWorker(input, existing) {
  if (!input || typeof input !== 'object') fail(400, 'Worker details are required');
  const id = existing?.id ?? text(input.id, 20, 'Worker ID', true);
  if (!/^[A-Z0-9-]+$/i.test(id)) fail(400, 'Worker ID may contain letters, numbers and dashes');
  const division = input.division ?? existing?.division;
  if (!DIVISIONS.includes(division)) fail(400, 'Choose a valid division');
  const rate = Number(input.rate ?? existing?.rate);
  if (!Number.isFinite(rate) || rate <= 0 || rate > 100000) fail(400, 'Daily pay must be between 1 and 100,000');
  return {
    ...(existing ?? {}),
    id,
    name: text(input.name ?? existing?.name, 80, 'Name', true),
    division,
    rate,
    active: input.active === undefined ? existing?.active ?? true : Boolean(input.active),
    nic: text(input.nic ?? existing?.nic, 40, 'NIC'),
    epf: text(input.epf ?? existing?.epf, 40, 'EPF number'),
    etf: text(input.etf ?? existing?.etf, 40, 'ETF number'),
    ...(existing?.seed != null ? { seed: existing.seed } : {}),
  };
}

function cleanEntry(input, known) {
  if (!input || !DATE.test(input.date ?? '')) fail(400, 'Each entry needs a valid date');
  if (!known.has(input.workerId)) fail(400, `Unknown worker ${input.workerId}`);
  if (!STATUSES.includes(input.status)) fail(400, 'Attendance must be Present, Half-day or Absent');
  const kg = input.status === 'Absent' ? 0 : Number(input.kg);
  if (!Number.isFinite(kg) || kg < 0 || kg > 500) fail(400, 'Harvest weight must be between 0 and 500 kg');
  return { date: input.date, workerId: input.workerId, status: input.status, kg, block: text(input.block, 40, 'Field block') };
}

function cleanRates(input) {
  const limits = { norm: 500, bonus: 10000, employee: 100, employer: 100, etf: 100 };
  return Object.fromEntries(
    Object.entries(limits).map(([key, max]) => {
      const v = Number(input?.[key]);
      if (!Number.isFinite(v) || v < 0 || v > max) fail(400, `Rate "${key}" must be between 0 and ${max}`);
      return [key, v];
    }),
  );
}

// ---------- Mutations ----------
export function saveWorker(db, user, input, id) {
  allow(user, STAFF_EDITORS, 'edit workers');
  return transaction(db, () => {
    const row = id ? db.prepare('SELECT body FROM workers WHERE id = ?').get(id) : null;
    if (id && !row) fail(404, 'Worker not found');
    const worker = cleanWorker(input, row && JSON.parse(row.body));
    if (!id) {
      if (db.prepare('SELECT 1 FROM workers WHERE id = ?').get(worker.id)) fail(409, 'A worker with this ID already exists');
      const sort = (db.prepare('SELECT MIN(sort) AS s FROM workers').get().s ?? 0) - 1;
      db.prepare('INSERT INTO workers(id, sort, body) VALUES (?, ?, ?)').run(worker.id, sort, JSON.stringify(worker));
    } else {
      db.prepare('UPDATE workers SET body = ? WHERE id = ?').run(JSON.stringify(worker), id);
    }
    return worker;
  });
}

export function deleteWorker(db, user, id) {
  allow(user, APPROVERS, 'delete workers');
  return transaction(db, () => {
    if (!db.prepare('SELECT 1 FROM workers WHERE id = ?').get(id)) fail(404, 'Worker not found');
    if (db.prepare('SELECT 1 FROM entries WHERE worker_id = ? LIMIT 1').get(id)) fail(409, 'This worker has recorded entries. Deactivate them instead.');
    if (sheets(db).some((s) => s.rows.some((r) => r.id === id))) fail(409, 'This worker appears on a wage sheet. Deactivate them instead.');
    const body = JSON.parse(db.prepare('SELECT body FROM workers WHERE id = ?').get(id).body);
    if (body.seed != null) fail(409, 'Workers with attendance history cannot be deleted. Deactivate them instead.');
    db.prepare('DELETE FROM workers WHERE id = ?').run(id);
    return { deleted: id };
  });
}

export function saveEntries(db, user, list) {
  if (!Array.isArray(list) || !list.length || list.length > 1000) fail(400, 'Send between 1 and 1000 entries');
  return transaction(db, () => {
    const known = new Set(workers(db).map((w) => w.id));
    const clean = list.map((e) => cleanEntry(e, known));
    const stamp = now();
    const stmt = db.prepare(`INSERT INTO entries(date, worker_id, status, kg, block, updated_at, updated_by) VALUES (?, ?, ?, ?, ?, ?, ?)
      ON CONFLICT(date, worker_id) DO UPDATE SET status = excluded.status, kg = excluded.kg, block = excluded.block,
      updated_at = excluded.updated_at, updated_by = excluded.updated_by`);
    for (const e of clean) stmt.run(e.date, e.workerId, e.status, e.kg, e.block, stamp, user.role);
    return { saved: clean.length };
  });
}

export function createSheet(db, user, input = {}) {
  allow(user, ['Estate Clerk', ...APPROVERS], 'generate wage sheets');
  const { division, start, end } = input;
  if (!DIVISIONS.includes(division)) fail(400, 'Choose a valid division');
  if (!DATE.test(start ?? '') || !DATE.test(end ?? '') || end < start || end > shift(start, 365)) fail(400, 'Choose a pay period of up to one year');
  return transaction(db, () => {
    if (sheets(db).some((s) => s.status !== 'Rejected' && s.division === division && s.start <= end && s.end >= start))
      fail(409, 'An existing wage sheet covers this division and pay period.');
    const rows = sheetRows(workers(db).filter((w) => w.division === division), changes(db), start, end, setting(db, 'rates', DEFAULT_RATES));
    if (!rows.length) fail(400, 'Record attendance for this division before generating a wage sheet.');
    const id = /^WS-[A-Z0-9]{1,10}$/.test(input.id ?? '') ? input.id : 'WS-' + randomBytes(3).toString('hex').toUpperCase();
    if (db.prepare('SELECT 1 FROM sheets WHERE id = ?').get(id)) fail(409, 'Wage sheet ID already exists');
    const sheet = { id, division, start, end, rows, status: 'Pending review', createdBy: user.role, createdAt: now() };
    const sort = (db.prepare('SELECT MIN(sort) AS s FROM sheets').get().s ?? 0) - 1;
    db.prepare('INSERT INTO sheets(id, sort, body) VALUES (?, ?, ?)').run(id, sort, JSON.stringify(sheet));
    return sheet;
  });
}

export function decideSheet(db, user, id, { status, note } = {}) {
  allow(user, APPROVERS, 'approve or reject wage sheets');
  if (!['Approved', 'Rejected'].includes(status)) fail(400, 'Status must be Approved or Rejected');
  return transaction(db, () => {
    const row = db.prepare('SELECT body FROM sheets WHERE id = ?').get(id);
    if (!row) fail(404, 'Wage sheet not found');
    const sheet = JSON.parse(row.body);
    if (sheet.status !== 'Pending review') fail(409, `This wage sheet is already ${sheet.status.toLowerCase()}`);
    const reason = text(note, 300, 'Reason');
    if (status === 'Rejected' && !reason) fail(400, 'Give a reason for rejecting the wage sheet');
    const next = { ...sheet, status, note: reason || undefined, decidedBy: user.role, decidedAt: now() };
    db.prepare('UPDATE sheets SET body = ? WHERE id = ?').run(JSON.stringify(next), id);
    return next;
  });
}

export function deleteSheet(db, user, id) {
  allow(user, ['Estate Clerk', ...APPROVERS], 'delete wage sheets');
  return transaction(db, () => {
    const row = db.prepare('SELECT body FROM sheets WHERE id = ?').get(id);
    if (!row) fail(404, 'Wage sheet not found');
    if (JSON.parse(row.body).status === 'Approved') fail(409, 'Approved wage sheets cannot be deleted');
    db.prepare('DELETE FROM sheets WHERE id = ?').run(id);
    return { deleted: id };
  });
}

export function saveSettings(db, user, input = {}) {
  const out = {};
  transaction(db, () => {
    if (input.rates !== undefined) {
      allow(user, APPROVERS, 'change pay rules');
      out.rates = cleanRates(input.rates);
      db.prepare('INSERT INTO settings(key, value) VALUES (?, ?) ON CONFLICT(key) DO UPDATE SET value = excluded.value').run('rates', JSON.stringify(out.rates));
    }
    if (input.language !== undefined) {
      if (!['English', 'සිංහල', 'தமிழ்'].includes(input.language)) fail(400, 'Unsupported language');
      out.language = input.language;
      db.prepare('INSERT INTO settings(key, value) VALUES (?, ?) ON CONFLICT(key) DO UPDATE SET value = excluded.value').run('language', JSON.stringify(input.language));
    }
  });
  return out;
}

export function addActivity(db, user, a = {}) {
  const item = {
    id: text(a.id, 64, 'Activity ID') || randomBytes(8).toString('hex'),
    title: text(a.title, 120, 'Title', true),
    detail: text(a.detail, 200, 'Detail'),
    view: text(a.view, 40, 'View') || 'Settings',
    date: DATE.test(a.date ?? '') ? a.date : now().slice(0, 10),
  };
  db.prepare('INSERT OR IGNORE INTO activity(id, title, detail, view, date) VALUES (?, ?, ?, ?, ?)').run(item.id, item.title, item.detail, item.view, item.date);
  return item;
}

// ---------- HTTP ----------
async function readJson(request) {
  let length = 0;
  const chunks = [];
  for await (const chunk of request) {
    length += chunk.length;
    if (length > 2 * 1024 * 1024) fail(413, 'Request too large');
    chunks.push(chunk);
  }
  if (!length) return {};
  try {
    return JSON.parse(Buffer.concat(chunks).toString('utf8'));
  } catch {
    fail(400, 'Invalid JSON');
  }
}

export function createApiServer({ database }) {
  return createServer(async (request, response) => {
    const reply = (code, value) => {
      response.writeHead(code, {
        'Content-Type': 'application/json; charset=utf-8',
        'Cache-Control': 'no-store',
        'X-Content-Type-Options': 'nosniff',
      });
      response.end(JSON.stringify(value));
    };
    try {
      const url = new URL(request.url, 'http://localhost');
      const parts = url.pathname.replace(/\/+$/, '').split('/').slice(1).map(decodeURIComponent);
      const method = request.method;
      if (parts[0] !== 'api') fail(404, 'Not found');
      const [, resource, id] = parts;

      if (resource === 'health' && method === 'GET') return reply(200, { ok: true });
      if (resource === 'auth' && id === 'login' && method === 'POST') return reply(200, login(database, await readJson(request)));

      const user = authenticate(database, request.headers.authorization);
      if (resource === 'auth' && id === 'logout' && method === 'POST') {
        database.prepare('DELETE FROM sessions WHERE token_hash = ?').run(user.tokenHash);
        return reply(200, { ok: true });
      }
      if (resource === 'auth' && id === 'me' && method === 'GET') return reply(200, { role: user.role, name: user.name });
      if (resource === 'workspace' && !id && method === 'GET') return reply(200, workspace(database, user));
      if (resource === 'workers') {
        if (!id && method === 'POST') return reply(201, saveWorker(database, user, await readJson(request)));
        if (id && method === 'PUT') return reply(200, saveWorker(database, user, await readJson(request), id));
        if (id && method === 'DELETE') return reply(200, deleteWorker(database, user, id));
      }
      if (resource === 'entries' && !id && method === 'PUT') return reply(200, saveEntries(database, user, (await readJson(request)).entries));
      if (resource === 'sheets') {
        if (!id && method === 'POST') return reply(201, createSheet(database, user, await readJson(request)));
        if (id && method === 'PATCH') return reply(200, decideSheet(database, user, id, await readJson(request)));
        if (id && method === 'DELETE') return reply(200, deleteSheet(database, user, id));
      }
      if (resource === 'settings' && !id && method === 'PUT') return reply(200, saveSettings(database, user, await readJson(request)));
      if (resource === 'activity' && !id && method === 'POST') return reply(201, addActivity(database, user, await readJson(request)));
      fail(404, 'Not found');
    } catch (error) {
      request.resume();
      if (error instanceof ApiError) reply(error.status, { error: error.message });
      else {
        console.error(error);
        reply(500, { error: 'Unexpected server error' });
      }
    }
  });
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  const database = openWorkspace(process.env.ESTATE_API_DB ?? 'estate-workspace.sqlite');
  const server = createApiServer({ database });
  const port = Number(process.env.API_PORT ?? 8788);
  server.requestTimeout = 30_000;
  server.listen(port, '127.0.0.1', () => console.log(`EstateTrack workspace API: http://127.0.0.1:${port}/api`));
}
