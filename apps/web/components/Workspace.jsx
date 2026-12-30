"use client";
import { useCallback, useEffect, useRef, useState } from "react";
import {
  LayoutDashboard,
  UsersRound,
  CalendarCheck2,
  Sprout,
  WalletCards,
  ChartNoAxesCombined,
  Bell,
  Settings,
  HelpCircle,
  Menu,
  Search,
  ChevronRight,
  PanelLeft,
  ArrowUpRight,
  ChevronsUpDown,
  Check,
  MapPin,
  Leaf,
  HardDrive,
  ClipboardList,
  ShieldCheck,
} from "lucide-react";
import {
  initialState,
  TODAY,
  ROLES,
  PEOPLE,
  shortName,
  translations,
} from "../lib/estate";
import Overview from "./Overview";
import Fieldwork, { FieldEntry } from "./Fieldwork";
import { Payroll, Reports } from "./Finance";
import { Modal, Field, Empty } from "./UI";
import {
  ApiError,
  OfflineError,
  diffOps,
  enqueue,
  fetchWorkspace,
  flush,
  getSession,
  login,
  logout,
  pendingCount,
  serverAvailable,
  setSession,
} from "../lib/api";
const KEY = "estatetrack.workspace.v1";
const groups = [
  [
    "Workspace",
    [
      ["Overview", LayoutDashboard],
      ["Workers", UsersRound],
      ["Attendance", CalendarCheck2],
      ["Harvest logs", Sprout],
    ],
  ],
  [
    "Management",
    [
      ["Payroll", WalletCards],
      ["Reports", ChartNoAxesCombined],
      ["Notifications", Bell],
    ],
  ],
  ["Preferences", [["Settings", Settings]]],
];
const pages = groups.flatMap((g) => g[1]);
const slug = (s) => s.toLowerCase().replaceAll(" ", "-");
function pageFromHash() {
  return (
    pages.find(([s]) => slug(s) === window.location.hash.slice(1))?.[0] ||
    "Overview"
  );
}
function Brand() {
  return (
    <div className="brand">
      <img src="/icon.svg" width="36" height="36" alt="" />
      <strong>
        Estate<span>Track</span>
      </strong>
    </div>
  );
}
function DemoSignIn({ signIn, initialRole, server }) {
  const [role, setRole] = useState(initialRole || ROLES[0]);
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  return (
    <main className="sign-in">
      <section className="sign-in-image">
        <Brand />
        <div>
          <MapPin size={18} />
          <h2>Kelani Valley Estate</h2>
          <p>Nuwara Eliya, Sri Lanka</p>
        </div>
      </section>
      <section className="sign-in-form">
        <h1>Welcome back</h1>
        <p>
          {server
            ? "Sign in to the Kelani Valley estate workspace."
            : "Sign in to the estate demo workspace (offline mode)."}
        </p>
        <form
          onSubmit={async (event) => {
            event.preventDefault();
            setBusy(true);
            setError("");
            const problem = await signIn(
              role,
              String(new FormData(event.currentTarget).get("pin")),
            );
            setBusy(false);
            if (problem) setError(problem);
          }}
        >
          <Field label="Account">
            <select value={role} onChange={(e) => setRole(e.target.value)}>
              {ROLES.map((r) => (
                <option key={r} value={r}>
                  {PEOPLE[r]} · {r}
                </option>
              ))}
            </select>
          </Field>
          <Field label="Sample PIN">
            <input
              name="pin"
              inputMode="numeric"
              type="password"
              pattern="[0-9]{4}"
              required
              maxLength={4}
              autoComplete="off"
            />
          </Field>
          <p className="muted">
            Use <b>2026</b> for any demo account.
          </p>
          {error && (
            <p className="error" role="alert">
              {error}
            </p>
          )}
          <button className="btn primary full" disabled={busy}>
            {busy ? "Signing in…" : "Open workspace"}{" "}
            <ChevronRight size={16} />
          </button>
        </form>
      </section>
    </main>
  );
}
function SettingsView({ data, commit, switchRole, server }) {
  const edit = ["Administrator", "Estate Manager"].includes(data.role);
  return (
    <>
      <div className="page-title">
        <div>
          <h1>Settings</h1>
          <p>Manage your workspace, field language, and estate pay rules.</p>
        </div>
      </div>
      <div className="settings-grid">
        <section className="panel settings-card">
          <div className="headed-icon">
            <ShieldCheck />
            <h2>Workspace profile</h2>
          </div>
          <p className="muted">
            {server
              ? "Switch accounts to work as another estate role."
              : "Switch demo roles to explore the estate workflow."}
          </p>
          <Field label={server ? "Switch account" : "Preview role"}>
            <select
              value={data.role}
              onChange={(e) => switchRole(e.target.value)}
            >
              {ROLES.map((r) => (
                <option key={r}>{r}</option>
              ))}
            </select>
          </Field>
          <Field label="Field entry language">
            <select
              value={data.language}
              onChange={(e) => {
                const language = e.target.value;
                commit(
                  (s) => ({ ...s, language }),
                  "Language preference saved",
                  language,
                  "Settings",
                );
              }}
            >
              {Object.keys(translations).map((l) => (
                <option key={l}>{l}</option>
              ))}
            </select>
          </Field>
          <div className="settings-info">
            <HardDrive size={18} />
            <p>
              {server
                ? "Records are saved to the estate server and cached on this device for offline work."
                : "The estate server is not connected. Demo records and edits are stored in this browser."}
            </p>
          </div>
        </section>
        <section className="panel settings-card">
          <div className="headed-icon">
            <WalletCards />
            <h2>Pay rules</h2>
          </div>
          <p className="muted">
            Illustrative estate rates for wage estimates and new sheets.
          </p>
          <form
            key={data.role}
            onSubmit={(e) => {
              e.preventDefault();
              const f = new FormData(e.currentTarget);
              const rates = Object.fromEntries(
                Object.keys(data.rates).map((k) => [k, Number(f.get(k))]),
              );
              commit(
                (s) => ({ ...s, rates }),
                "Pay rules saved",
                "New sheets use the updated rates",
                "Settings",
              );
            }}
          >
            <div className="form-grid">
              {[
                ["norm", "Daily plucking norm (kg)"],
                ["bonus", "Over-kilo rate (LKR)"],
                ["employee", "Employee EPF (%)"],
                ["employer", "Employer EPF (%)"],
                ["etf", "Employer ETF (%)"],
              ].map(([key, label]) => (
                <Field key={key} label={label}>
                  <input
                    type="number"
                    name={key}
                    required
                    step=".01"
                    min="0"
                    max={key === "bonus" ? 10000 : key === "norm" ? 500 : 100}
                    disabled={!edit}
                    defaultValue={data.rates[key]}
                  />
                </Field>
              ))}
            </div>
            {edit && (
              <button className="btn primary">
                <Check size={15} />
                Save pay rules
              </button>
            )}
          </form>
        </section>
      </div>
    </>
  );
}
function Activity({ data, go }) {
  return (
    <>
      <div className="page-title">
        <div>
          <h1>Notifications</h1>
          <p>
            Review field updates, payroll decisions, and workspace activity.
          </p>
        </div>
      </div>
      <section className="panel">
        <div className="panel-head">
          <h2>Activity log</h2>
          <span className="counter">{data.activity.length} updates</span>
        </div>
        {data.activity.map((a) => (
          <div key={a.id} className="activity-row">
            <span className="metric-icon mint">
              {a.view === "Payroll" ? (
                <WalletCards size={18} />
              ) : (
                <ClipboardList size={18} />
              )}
            </span>
            <div>
              <b>{a.title}</b>
              <p>{a.detail}</p>
              <small>{a.date}</small>
            </div>
            {!(data.role === "Field Supervisor" && a.view === "Payroll") && (
              <button
                className="icon-btn"
                aria-label={"View " + a.view}
                onClick={() => go(a.view)}
              >
                <ArrowUpRight size={17} />
              </button>
            )}
          </div>
        ))}
      </section>
    </>
  );
}
function loadInitialState() {
  try {
    const raw = typeof localStorage !== "undefined" ? localStorage.getItem(KEY) : null;
    if (raw) {
      const saved = JSON.parse(raw);
      if (
        saved &&
        typeof saved === "object" &&
        Array.isArray(saved.workers) &&
        saved.rates &&
        Array.isArray(saved.sheets) &&
        saved.changes &&
        Array.isArray(saved.activity) &&
        ROLES.includes(saved.role)
      ) {
        return saved;
      }
    }
  } catch {
    // ignore
  }
  return initialState();
}

export default function Workspace() {
  const [data, setData] = useState(loadInitialState),
    [loaded] = useState(true),
    [mode, setMode] = useState("connecting"),
    [preferredRole, setPreferredRole] = useState(""),
    [sync, setSync] = useState({
      pending: pendingCount(),
      offline: false,
      saving: false,
    }),
    [view, setView] = useState("Overview"),
    [date, setDate] = useState(TODAY),
    [modal, setModal] = useState(""),
    [worker, setWorker] = useState(""),
    [mobile, setMobile] = useState(false),
    [compact, setCompact] = useState(false),
    [query, setQuery] = useState(""),
    [toast, setToast] = useState(""),
    [online, setOnline] = useState(true);
  const timer = useRef(null),
    latest = useRef(data);
  useEffect(() => {
    latest.current = data;
  }, [data]);
  const announce = useCallback((msg) => {
    setToast(msg);
    clearTimeout(timer.current);
    timer.current = setTimeout(() => setToast(""), 3500);
  }, []);
  const cache = (next) => {
    try {
      localStorage.setItem(KEY, JSON.stringify(next));
      return true;
    } catch {
      return false;
    }
  };
  const replace = useCallback((next) => {
    latest.current = next;
    setData(next);
    cache(next);
  }, []);
  const expire = useCallback(() => {
    setSession(null);
    replace({ ...latest.current, signedOut: true });
  }, [replace]);
  // Send queued changes, then load the authoritative workspace from the server.
  const refresh = useCallback(async () => {
    const result = await flush();
    setSync({ pending: result.pending, offline: result.offline, saving: false });
    if (result.errors.some((e) => e.status === 401)) return expire();
    if (result.errors.length)
      announce("The server rejected a change: " + result.errors[0].message);
    if (result.offline) return;
    try {
      const server = await fetchWorkspace();
      replace({ ...server, signedOut: false });
    } catch (error) {
      if (error instanceof ApiError && error.status === 401) expire();
      else setSync((s) => ({ ...s, offline: true }));
    }
  }, [announce, expire, replace]);
  const push = useCallback(async () => {
    setSync((s) => ({ ...s, saving: true }));
    const result = await flush();
    setSync({ pending: result.pending, offline: result.offline, saving: false });
    if (result.errors.some((e) => e.status === 401)) {
      announce("Your session expired. Sign in again.");
      return expire();
    }
    if (result.errors.length) {
      announce("The server rejected a change: " + result.errors[0].message);
      refresh();
    }
  }, [announce, expire, refresh]);
  useEffect(() => {
    let cancelled = false;
    serverAvailable().then((up) => {
      if (cancelled) return;
      setMode(up ? "server" : "local");
      if (!up) return;
      if (getSession()?.token) refresh();
      else replace({ ...latest.current, signedOut: true });
    });
    return () => {
      cancelled = true;
    };
  }, [refresh, replace]);
  useEffect(() => {
    if (mode !== "server") return;
    const reconnect = () => refresh();
    window.addEventListener("online", reconnect);
    return () => window.removeEventListener("online", reconnect);
  }, [mode, refresh]);
  useEffect(() => {
    try {
      const raw = localStorage.getItem(KEY);
      if (raw) {
        JSON.parse(raw);
      }
    } catch {
      setTimeout(() => {
        announce("Saved workspace could not be read. Showing the demo estate.");
      }, 0);
    }
    const hash = () => {
      setView(pageFromHash());
      setMobile(false);
      setModal("");
      window.scrollTo(0, 0);
    };
    hash();
    const net = () => setOnline(navigator.onLine);
    net();
    const key = (e) => {
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === "k") {
        e.preventDefault();
        setQuery("");
        setModal((v) => (v === "search" ? "" : "search"));
      }
      if (e.key === "Escape") setMobile(false);
    };
    window.addEventListener("hashchange", hash);
    window.addEventListener("keydown", key);
    window.addEventListener("online", net);
    window.addEventListener("offline", net);
    if (import.meta.env?.PROD && "serviceWorker" in navigator) {
      navigator.serviceWorker
        .register("/sw.js")
        .then(async () => {
          let reg = await navigator.serviceWorker.ready;
          reg.active?.postMessage({
            assets: performance
              .getEntriesByType("resource")
              .map((r) => r.name)
              .filter((s) => s.startsWith(location.origin + "/assets/")),
          });
        })
        .catch(() => {});
    }
    return () => {
      window.removeEventListener("hashchange", hash);
      window.removeEventListener("keydown", key);
      window.removeEventListener("online", net);
      window.removeEventListener("offline", net);
      clearTimeout(timer.current);
    };
  }, [announce]);
  useEffect(() => {
    document.title = view + " · EstateTrack";
  }, [view]);
  function go(v) {
    setView(v);
    setModal("");
    setMobile(false);
    if (window.location.hash !== "#" + slug(v)) window.location.hash = slug(v);
    window.scrollTo(0, 0);
  }
  function commit(update, title, detail, target, { local = false } = {}) {
    const prev = latest.current;
    const updated = update(prev);
    const next = {
      ...updated,
      activity: [
        {
          id: crypto.randomUUID(),
          title,
          detail,
          view: target,
          date: new Date().toLocaleDateString("en-CA", {
            timeZone: "Asia/Colombo",
          }),
        },
        ...updated.activity,
      ],
    };
    latest.current = next;
    setData(next);
    if (!cache(next) && mode !== "server") {
      announce("Device storage is unavailable. Your change could not be saved.");
      return;
    }
    announce(title);
    if (mode === "server" && !local && !prev.signedOut && !next.signedOut) {
      enqueue(diffOps(prev, next));
      setSync((s) => ({ ...s, pending: pendingCount() }));
      push();
    }
  }
  async function signIn(role, pin) {
    if (mode === "server") {
      try {
        await login(role, pin);
      } catch (error) {
        if (!(error instanceof OfflineError)) return error.message;
        setMode("local");
        if (pin !== "2026") return "Server unreachable. Use the demo PIN 2026 to work offline.";
      }
    } else if (pin !== "2026") return "Enter the sample PIN shown below.";
    setPreferredRole("");
    if (getSession()?.token) await refresh();
    commit(
      (s) => ({ ...s, role, signedOut: false }),
      "Signed in",
      PEOPLE[role] + " · " + role,
      "Settings",
    );
    go(role === "Field Supervisor" ? "Attendance" : "Overview");
    return null;
  }
  async function signOut(nextRole = "") {
    setModal("");
    setPreferredRole(nextRole);
    commit(
      (s) => ({ ...s, signedOut: true }),
      "Signed out",
      PEOPLE[latest.current.role],
      "Settings",
      { local: true },
    );
    if (mode === "server") {
      await flush();
      await logout();
      setSync({ pending: 0, offline: false, saving: false });
    }
  }
  function switchRole(role) {
    if (role === data.role) return;
    if (mode === "server") {
      signOut(role);
      return;
    }
    commit((s) => ({ ...s, role }), "Demo role changed", role, "Settings", { local: true });
    setModal("");
    if (role === "Field Supervisor" && view === "Payroll") go("Overview");
  }
  function openEntry(id) {
    setWorker(typeof id === "string" ? id : "");
    setModal("entry");
  }
  const allowed = (v) => v !== "Payroll" || data.role !== "Field Supervisor",
    page = allowed(view) ? view : "Overview",
    canEditStaff = ["Estate Clerk", "Estate Manager", "Administrator"].includes(
      data.role,
    );
  const close = () => setModal(""),
    pending = data.sheets.filter((s) => s.status === "Pending review").length,
    who = PEOPLE[data.role];
  if (mode === "connecting")
    return (
      <main className="loading-screen" aria-busy="true">
        <Brand />
        <p>Connecting to the estate workspace…</p>
      </main>
    );
  if (data.signedOut)
    return (
      <DemoSignIn
        key={preferredRole}
        server={mode === "server"}
        initialRole={preferredRole}
        signIn={signIn}
      />
    );
  return (
    <div
      className={
        "app " + (compact ? "compact " : "") + (mobile ? "mobile-open" : "")
      }
    >
      <a
        className="skip"
        href="#main-content"
        onClick={(e) => {
          e.preventDefault();
          document.getElementById("main-content").focus();
        }}
      >
        Skip to content
      </a>
      {mobile && (
        <button
          className="scrim"
          aria-label="Close navigation"
          onClick={() => setMobile(false)}
        />
      )}
      <aside className="sidebar">
        <a
          className="brand-link"
          href="#overview"
          aria-label="EstateTrack overview"
        >
          <Brand />
        </a>
        <div className="workspace-id">
          <div className="estate-icon">
            <Sprout size={19} />
          </div>
          <div>
            <b>Kelani Valley</b>
            <small>Tea estate</small>
          </div>
        </div>
        <nav aria-label="Main navigation">
          {groups.map(([g, items]) => (
            <div className="nav-group" key={g}>
              <div className="nav-label">{g}</div>
              {items
                .filter(([v]) => allowed(v))
                .map(([v, Icon]) => (
                  <a
                    href={"#" + slug(v)}
                    key={v}
                    aria-current={page === v ? "page" : undefined}
                    title={v}
                    className={"nav-link " + (page === v ? "active" : "")}
                    onClick={() => {
                      setMobile(false);
                      setModal("");
                    }}
                  >
                    <Icon size={18} />
                    <span>{v}</span>
                    {v === "Payroll" && pending > 0 && <small>{pending}</small>}
                  </a>
                ))}
            </div>
          ))}
        </nav>
        <div className="sidebar-bottom">
          <button className="help" onClick={() => setModal("help")}>
            <HelpCircle size={17} /> <span>Help & support</span>
          </button>
          <button className="profile" onClick={() => setModal("profile")}>
            <span className="profile-avatar">{shortName(who)}</span>
            <span className="profile-meta">
              <b>{who}</b>
              <small>{data.role}</small>
            </span>
            <ChevronsUpDown size={14} />
          </button>
        </div>
      </aside>
      <div className="workspace">
        <header className="topbar">
          <div className="breadcrumbs">
            <button
              className="icon-btn desktop-toggle"
              aria-label="Toggle sidebar"
              onClick={() => setCompact(!compact)}
            >
              <PanelLeft size={17} />
            </button>
            <button
              className="icon-btn mobile-toggle"
              aria-label="Open navigation"
              onClick={() => setMobile(true)}
            >
              <Menu size={21} />
            </button>
            <span className="divider" />
            <span>Workspace</span>
            <ChevronRight size={13} />
            <b>{page}</b>
          </div>
          <div className="top-actions">
            <button
              className="search-button"
              aria-label="Search workspace"
              onClick={() => {
                setQuery("");
                setModal("search");
              }}
            >
              <Search size={15} />
              <span>Search workspace...</span>
              <kbd>Ctrl K</kbd>
            </button>
            <button
              className="bell-btn"
              aria-label="View notifications"
              onClick={() => go("Notifications")}
            >
              <Bell size={18} />
              {data.activity.length > 0 && <i />}
            </button>
          </div>
        </header>
        <main id="main-content" tabIndex="-1" key={page} className="main">
          {page === "Overview" ? (
            <Overview {...{ data, date, setDate, go, openEntry }} />
          ) : ["Workers", "Attendance", "Harvest logs"].includes(page) ? (
            <Fieldwork
              view={page}
              {...{ data, date, setDate, commit, openEntry, canEditStaff }}
              canEnter={true}
              canDelete={["Estate Manager", "Administrator"].includes(data.role)}
            />
          ) : page === "Payroll" ? (
            <Payroll {...{ data, date, commit }} />
          ) : page === "Reports" ? (
            <Reports {...{ data, date }} />
          ) : page === "Settings" ? (
            <SettingsView {...{ data, commit, switchRole }} server={mode === "server"} />
          ) : (
            <Activity {...{ data, go }} />
          )}
          <footer>
            <span>
              <Leaf size={12} /> EstateTrack
            </span>
            <span>
              <i
                className={
                  "status-dot" +
                  (mode === "server" && (sync.offline || !online)
                    ? " warn"
                    : "")
                }
              />
              {mode === "local"
                ? online
                  ? "Local demo workspace · server not connected"
                  : "Offline · saved on this device"
                : sync.saving
                  ? "Saving to estate server…"
                  : sync.offline || !online
                    ? "Offline · " +
                      sync.pending +
                      " change" +
                      (sync.pending === 1 ? "" : "s") +
                      " waiting to sync"
                    : sync.pending
                      ? sync.pending + " changes waiting to sync"
                      : "Synced with estate server"}
            </span>
          </footer>
        </main>
      </div>
      {loaded && modal === "entry" && (
        <FieldEntry {...{ data, date, commit, close }} initialId={worker} />
      )}
      {modal === "search" && (
        <Modal title="Search workspace" close={close}>
          <label className="search-input big">
            <Search size={18} />
            <input
              autoFocus
              value={query}
              onChange={(e) => setQuery(e.target.value)}
              aria-label="Search pages"
              placeholder="Find a page or tool…"
            />
          </label>
          <div className="search-results">
            {pages
              .filter(
                ([v]) =>
                  allowed(v) && v.toLowerCase().includes(query.toLowerCase()),
              )
              .map(([v, Icon]) => (
                <button key={v} onClick={() => go(v)}>
                  <Icon size={17} />
                  {v}
                  <ChevronRight size={15} />
                </button>
              ))}
            {!pages.some(
              ([v]) =>
                allowed(v) && v.toLowerCase().includes(query.toLowerCase()),
            ) && (
              <Empty
                title="No matching pages"
                detail="Try searching for attendance, reports, or payroll."
              />
            )}
          </div>
        </Modal>
      )}
      {modal === "profile" && (
        <Modal title="Workspace profile" close={close}>
          <div className="profile-card">
            <span className="profile-avatar">{shortName(who)}</span>
            <div>
              <b>{who}</b>
              <p>{data.role} · Kelani Valley Estate</p>
            </div>
          </div>
          <Field
            label={mode === "server" ? "Switch account" : "Preview a demo role"}
          >
            <select
              value={data.role}
              onChange={(e) => switchRole(e.target.value)}
            >
              {ROLES.map((r) => (
                <option key={r}>{r}</option>
              ))}
            </select>
          </Field>
          <p className="muted">
            {mode === "server"
              ? "Switching accounts signs you out. Enter the PIN for the new account."
              : "Role previews use fictional staff and records on this device."}
          </p>
          <button className="btn full" onClick={() => signOut()}>
            Sign out
          </button>
        </Modal>
      )}
      {modal === "help" && (
        <Modal title="Workspace guide" close={close}>
          {[
            [
              "Record the day",
              "Open Record field entry, choose the worker and date, mark attendance, and enter the leaf weight and field block.",
            ],
            [
              "Prepare wages",
              "In Payroll, generate a sheet for one division and pay period. A manager can approve or reject the sheet and print individual slips.",
            ],
            [
              "Work in the field",
              "Choose Sinhala or Tamil in the entry form. Changes are kept on this device when the network drops and sync to the estate server when you reconnect.",
            ],
            [
              "Review contributions",
              "Choose EPF / ETF in Reports and select a date range containing an approved pay period to export its figures.",
            ],
          ].map(([k, v]) => (
            <div className="guide" key={k}>
              <h3>{k}</h3>
              <p>{v}</p>
            </div>
          ))}
        </Modal>
      )}
      {toast && (
        <div role="status" className="toast">
          <Check size={16} />
          {toast}
        </div>
      )}
    </div>
  );
}
