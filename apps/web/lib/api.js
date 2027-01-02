// Client for the EstateTrack .NET workspace API (backend/EstateTrack.Api).
// Changes are computed as a diff between workspace states, queued in an
// on-device outbox and sent in order, so edits survive network drops.
const BASE = (import.meta.env?.VITE_API_URL || "/api").replace(/\/$/, "");
const SESSION_KEY = "estatetrack.session.v1";
const OUTBOX_KEY = "estatetrack.outbox.v1";

export class ApiError extends Error {
  constructor(status, message) {
    super(message);
    this.status = status;
  }
}
export class OfflineError extends Error {
  constructor() {
    super("The estate server could not be reached.");
  }
}

const read = (key, fallback) => {
  try {
    return JSON.parse(localStorage.getItem(key)) ?? fallback;
  } catch {
    return fallback;
  }
};
const write = (key, value) => {
  try {
    if (value == null) localStorage.removeItem(key);
    else localStorage.setItem(key, JSON.stringify(value));
  } catch {
    // storage unavailable; keep working in memory
  }
};

export const getSession = () => read(SESSION_KEY, null);
export const setSession = (s) => write(SESSION_KEY, s);

export async function request(path, { method = "GET", body, token } = {}) {
  const auth = token ?? getSession()?.token;
  let res;
  try {
    res = await fetch(BASE + path, {
      method,
      headers: {
        ...(body !== undefined ? { "Content-Type": "application/json" } : {}),
        ...(auth ? { Authorization: "Bearer " + auth } : {}),
      },
      body: body === undefined ? undefined : JSON.stringify(body),
    });
  } catch {
    throw new OfflineError();
  }
  // Vite answers unknown paths with index.html when no API is running.
  if (!(res.headers.get("content-type") || "").includes("application/json"))
    throw new OfflineError();
  const data = await res.json().catch(() => ({}));
  if (!res.ok) throw new ApiError(res.status, data.error || "Request failed");
  return data;
}

export async function serverAvailable() {
  try {
    await request("/health", { token: "" });
    return true;
  } catch {
    return false;
  }
}

export async function login(role, pin) {
  const session = await request("/auth/login", {
    method: "POST",
    body: { role, pin },
    token: "",
  });
  setSession(session);
  return session;
}

export async function logout() {
  try {
    await request("/auth/logout", { method: "POST" });
  } catch {
    // ignore: the session is cleared locally either way
  }
  setSession(null);
  write(OUTBOX_KEY, null);
}

export const fetchWorkspace = () => request("/workspace");

const same = (a, b) => JSON.stringify(a) === JSON.stringify(b);
const byId = (list) => new Map(list.map((x) => [x.id, x]));

// Translate the difference between two workspace states into API calls.
export function diffOps(prev, next) {
  const ops = [];
  const oldWorkers = byId(prev.workers),
    newWorkers = byId(next.workers);
  for (const [id, w] of newWorkers) {
    if (!oldWorkers.has(id))
      ops.push({ method: "POST", path: "/workers", body: w });
    else if (!same(oldWorkers.get(id), w))
      ops.push({ method: "PUT", path: "/workers/" + encodeURIComponent(id), body: w });
  }
  for (const id of oldWorkers.keys())
    if (!newWorkers.has(id))
      ops.push({ method: "DELETE", path: "/workers/" + encodeURIComponent(id) });

  const entries = Object.entries(next.changes)
    .filter(([k, v]) => !same(prev.changes[k], v))
    .map(([k, v]) => {
      const [date, workerId] = [k.slice(0, 10), k.slice(11)];
      return { date, workerId, ...v };
    });
  for (let i = 0; i < entries.length; i += 1000)
    ops.push({ method: "PUT", path: "/entries", body: { entries: entries.slice(i, i + 1000) } });

  const oldSheets = byId(prev.sheets),
    newSheets = byId(next.sheets);
  for (const [id, s] of newSheets) {
    const before = oldSheets.get(id);
    if (!before)
      ops.push({
        method: "POST",
        path: "/sheets",
        body: { id, division: s.division, start: s.start, end: s.end },
      });
    else if (before.status !== s.status)
      ops.push({
        method: "PATCH",
        path: "/sheets/" + encodeURIComponent(id),
        body: { status: s.status, note: s.note },
      });
  }
  for (const id of oldSheets.keys())
    if (!newSheets.has(id))
      ops.push({ method: "DELETE", path: "/sheets/" + encodeURIComponent(id) });

  const settings = {};
  if (!same(prev.rates, next.rates)) settings.rates = next.rates;
  if (prev.language !== next.language) settings.language = next.language;
  if (Object.keys(settings).length)
    ops.push({ method: "PUT", path: "/settings", body: settings });

  const seen = new Set(prev.activity.map((a) => a.id));
  for (const a of [...next.activity].reverse())
    if (!seen.has(a.id)) ops.push({ method: "POST", path: "/activity", body: a });
  return ops;
}

export const pendingCount = () => read(OUTBOX_KEY, []).length;
export function enqueue(ops) {
  if (ops.length) write(OUTBOX_KEY, [...read(OUTBOX_KEY, []), ...ops]);
}

let flushing = null;
// Send queued operations in order. Resolves to { offline, errors, pending }.
export function flush() {
  if (flushing) return flushing;
  flushing = (async () => {
    const errors = [];
    let offline = false;
    for (;;) {
      const queue = read(OUTBOX_KEY, []);
      if (!queue.length) break;
      const [op] = queue;
      try {
        await request(op.path, op);
      } catch (error) {
        if (error instanceof OfflineError) {
          offline = true;
          break;
        }
        if (error.status === 401) {
          errors.push(error);
          break;
        }
        errors.push(error); // rejected by the server: drop it and continue
      }
      write(OUTBOX_KEY, read(OUTBOX_KEY, []).slice(1));
    }
    return { offline, errors, pending: pendingCount() };
  })().finally(() => {
    flushing = null;
  });
  return flushing;
}
