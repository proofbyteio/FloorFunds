// Inactivity sign-out: the page's idle watch (idle.mjs) and the dev server's idle rule
// (server.mjs). The server part runs a real server.mjs with a short idle limit against a fake
// API and a fake token endpoint. It uses its own secret file, never the shared dev-shell secret.
import { spawn } from "node:child_process";
import http from "node:http";
import { createServer } from "node:net";
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import { CHECK_EVERY_MS, DEFAULT_IDLE_MS, TOUCH_EVERY_MS, idleStep, startIdleWatch } from "./idle.mjs";

const here = dirname(fileURLToPath(import.meta.url));
const repo = join(here, "..", "..");
let failed = 0;
function check(name, ok, detail) {
  if (ok) console.log("PASS " + name);
  else { failed += 1; console.log("FAIL " + name + (detail ? " :: " + detail : "")); }
}
const MIN = 60_000;

// ---- the limit ----
check("idle-limit-is-15-minutes", DEFAULT_IDLE_MS === 15 * MIN);
const serverSrc = readFileSync(join(here, "server.mjs"), "utf8");
check("server-limit-is-15-minutes", serverSrc.includes("const IDLE_LIMIT_MS = 15 * 60 * 1000;"));
check("server-override-can-only-shorten", serverSrc.includes("idleOverride * 1000 < IDLE_LIMIT_MS"));

// ---- the decision on each check ----
const base = { lastActive: 0, lastTouch: 0, idleMs: 15 * MIN };
check("step-waits-when-nothing-happened", idleStep(base, 5 * MIN) === "wait");
check("step-asks-at-the-limit", idleStep(base, 15 * MIN) === "ask" && idleStep(base, 15 * MIN - 1) === "wait");
check("step-reports-activity-after-a-minute", idleStep({ ...base, lastActive: 30_000 }, TOUCH_EVERY_MS) === "touch");
check("step-does-not-report-more-often", idleStep({ ...base, lastActive: 30_000 }, TOUCH_EVERY_MS - 1) === "wait");
check("step-does-not-report-without-new-activity", idleStep({ ...base, lastActive: 0, lastTouch: 0 }, 5 * MIN) === "wait");

// ---- the watch, driven by a fake clock ----
function harness(answers) {
  const h = { t: 0, calls: [], left: 0, listeners: {}, timer: null };
  h.watch = startIdleWatch({
    target: { addEventListener(name, fn) { h.listeners[name] = fn; } },
    now: () => h.t,
    every: (fn, ms) => { h.timer = { fn, ms }; return h.timer; },
    leave: () => { h.left += 1; },
    request: async (method, path) => {
      h.calls.push(method + " " + path);
      return answers(method, path, h);
    },
  });
  h.act = () => h.listeners.keydown();
  h.at = async (ms) => { h.t = ms; await h.watch.tick(); };
  return h;
}

let h = harness(() => ({ status: 401, body: { error: "session_expired" } }));
check("watch-checks-every-15-seconds", h.timer.ms === CHECK_EVERY_MS && CHECK_EVERY_MS === 15_000);
check("watch-listens-for-pointer-keys-and-scroll",
  ["pointerdown", "pointermove", "keydown", "wheel", "scroll", "touchstart"].every((n) => typeof h.listeners[n] === "function"));
await h.at(14 * MIN);
check("no-call-and-no-leave-before-the-limit", h.calls.length === 0 && h.left === 0);
await h.at(15 * MIN);
check("idle-asks-the-server-then-leaves", h.calls.join() === "GET /session/state" && h.left === 1, h.calls.join());
await h.at(16 * MIN);
check("leaves-only-once", h.left === 1 && h.calls.length === 1);

h = harness((method) => (method === "POST" ? { status: 204, body: null } : { status: 200, body: { idle_ms: 15 * MIN, idle_remaining_ms: 0 } }));
h.t = 10 * MIN; h.act();
await h.at(10 * MIN + 15_000);
check("activity-is-reported-to-the-server", h.calls.join() === "POST /session/touch", h.calls.join());
await h.at(24 * MIN);
check("activity-restarts-the-15-minutes", h.left === 0 && h.calls.length === 1);
await h.at(25 * MIN);
check("idle-after-activity-leaves-when-server-has-no-time-left", h.left === 1 && h.calls[1] === "GET /session/state");

// Another tab was active: the server still has time left, so this tab stays.
h = harness(() => ({ status: 200, body: { idle_ms: 15 * MIN, idle_remaining_ms: 6 * MIN } }));
await h.at(15 * MIN);
check("stays-when-the-server-has-time-left", h.left === 0 && h.calls.length === 1);
await h.at(20 * MIN);
check("waits-out-what-the-server-had-left", h.calls.length === 1 && h.left === 0);
await h.at(21 * MIN);
check("asks-again-when-that-time-is-up", h.calls.length === 2);

// The server's own limit replaces the default.
h = harness(() => ({ status: 200, body: { idle_ms: 2 * MIN, idle_remaining_ms: 2 * MIN } }));
await h.at(15 * MIN);
check("takes-the-limit-from-the-server", h.watch.state.idleMs === 2 * MIN);

// Trouble reaching the server is not a sign-out.
h = harness(() => { throw new Error("offline"); });
await h.at(15 * MIN);
check("network-error-does-not-sign-out", h.left === 0);
h = harness(() => ({ status: 500, body: null }));
await h.at(15 * MIN);
check("server-error-does-not-sign-out", h.left === 0);
h = harness((method) => (method === "POST" ? { status: 401, body: { error: "session_expired" } } : { status: 200, body: {} }));
h.t = MIN; h.act();
await h.at(2 * MIN);
check("refused-activity-report-leaves", h.left === 1 && h.calls.join() === "POST /session/touch");

// ---- wiring ----
const shellSrc = readFileSync(join(here, "shell.js"), "utf8");
check("shell-starts-the-watch-and-leaves-as-expired", shellSrc.includes('startIdleWatchInPage(() => goSignIn("expired"))'));
const hubSrc = readFileSync(join(repo, "ui/app-hub/hub.mjs"), "utf8");
check("hub-starts-the-watch-and-returns-to-the-hub", hubSrc.includes('startIdleWatchInPage(() => location.assign(signInUrl("session_expired")))'));

// ---- the dev server, with a 2-second idle limit ----
function freePort() {
  return new Promise((resolve, reject) => {
    const s = createServer();
    s.listen(0, "127.0.0.1", () => { const { port } = s.address(); s.close(() => resolve(port)); });
    s.on("error", reject);
  });
}
let navCalls = 0;
const fake = http.createServer((req, res) => {
  const send = (status, obj) => { res.writeHead(status, { "content-type": "application/json" }); res.end(JSON.stringify(obj)); };
  if (req.url === "/token") return send(200, { access_token: "fake-token" });
  if (req.url === "/api/nav") { navCalls += 1; return send(200, { screens: [], product_name: "TestBrandX", role: "Super Admin" }); }
  return send(404, { error: "not_found" });
});
await new Promise((r) => fake.listen(0, "127.0.0.1", r));
const fakeOrigin = "http://127.0.0.1:" + fake.address().port;
const work = mkdtempSync(join(tmpdir(), "ff-idle-test-"));
const secretFile = join(work, "secret");
writeFileSync(secretFile, "test-secret");
const port = await freePort();
const origin = "http://127.0.0.1:" + port;
const child = spawn(process.execPath, [join(here, "server.mjs")], {
  cwd: repo,
  env: {
    ...process.env,
    ADMIN_DEV_SHELL: "1",
    ASPNETCORE_ENVIRONMENT: "Development",
    ADMIN_SHELL_PORT: String(port),
    ADMIN_API_ORIGIN: fakeOrigin,
    STANDIN_FRONT_ORIGIN: "http://127.0.0.1:9",
    STANDIN_TOKEN_URL: fakeOrigin + "/token",
    ADMIN_DEV_SHELL_SECRET_PATH: secretFile,
    ADMIN_SHELL_IDLE_SECONDS: "2",
  },
  stdio: ["ignore", "pipe", "pipe"],
});
let log = "";
await new Promise((resolve, reject) => {
  const t = setTimeout(() => reject(new Error("server start timeout: " + log)), 8000);
  const on = (b) => { log += b.toString(); if (log.includes(String(port))) { clearTimeout(t); resolve(); } };
  child.stdout.on("data", on);
  child.stderr.on("data", on);
  child.on("exit", (code) => { clearTimeout(t); reject(new Error("server exited rc=" + code + " " + log)); });
});
async function signIn() {
  const start = await fetch(origin + "/signin", { redirect: "manual" });
  const cookie = (start.headers.get("set-cookie") || "").split(";")[0];
  const state = new URL(start.headers.get("location"), origin).searchParams.get("state");
  await fetch(origin + "/signin-oidc?code=c&state=" + encodeURIComponent(state), { redirect: "manual", headers: { cookie } });
  return cookie;
}
async function call(method, pathname, cookie) {
  const res = await fetch(origin + pathname, { method, redirect: "manual", headers: cookie ? { cookie } : {} });
  const text = await res.text();
  let body = null;
  try { body = JSON.parse(text); } catch { body = null; }
  return { status: res.status, body };
}
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

try {
  check("state-needs-a-session", (await call("GET", "/session/state")).status === 401);
  check("touch-needs-a-session", (await call("POST", "/session/touch")).status === 401);

  let cookie = await signIn();
  const state = await call("GET", "/session/state", cookie);
  check("state-reports-limit-and-time-left",
    state.status === 200 && state.body.idle_ms === 2000 && state.body.idle_remaining_ms > 0 && state.body.idle_remaining_ms <= 2000, JSON.stringify(state.body));
  check("touch-must-be-post", (await call("GET", "/session/touch", cookie)).status === 405);
  check("state-must-be-get", (await call("POST", "/session/state", cookie)).status === 405);

  // Activity keeps the session open past the limit.
  await sleep(1200);
  check("touch-accepted", (await call("POST", "/session/touch", cookie)).status === 204);
  await sleep(1200);
  check("api-call-works-after-touch", (await call("GET", "/api/nav", cookie)).status === 200);
  await sleep(1200);
  check("api-call-counts-as-activity", (await call("GET", "/hub/api/apps", cookie)).status === 200);
  await sleep(1200);
  check("hub-call-counts-as-activity", (await call("GET", "/session/state", cookie)).status === 200);

  // Looking at the time left is not activity.
  cookie = await signIn();
  await sleep(1100);
  check("state-readable-before-the-limit", (await call("GET", "/session/state", cookie)).status === 200);
  await sleep(1100);
  const gone = await call("GET", "/session/state", cookie);
  check("state-is-not-activity", gone.status === 401 && gone.body?.error === "session_expired", JSON.stringify(gone));

  // An idle session is closed for the API, the hub and touch, and stays closed.
  cookie = await signIn();
  await sleep(2200);
  const before = navCalls;
  const api = await call("GET", "/api/nav", cookie);
  check("idle-session-refused-by-api", api.status === 401 && api.body?.error === "session_expired");
  check("idle-session-token-not-used", navCalls === before);
  check("idle-session-refused-by-hub", (await call("GET", "/hub/api/apps", cookie)).status === 401);
  const late = await call("POST", "/session/touch", cookie);
  check("idle-session-cannot-be-revived", late.status === 401 && late.body?.error === "session_expired");
  check("idle-session-cannot-be-attached", (await call("GET", "/dev-session?id=" + cookie.split("=")[1])).status === 404);

  // Signing in again gives a working session.
  cookie = await signIn();
  check("new-sign-in-works", (await call("GET", "/api/nav", cookie)).status === 200);
} finally {
  child.kill("SIGTERM");
  await new Promise((r) => child.on("exit", r));
  fake.close();
  rmSync(work, { recursive: true, force: true });
}

if (failed !== 0) process.exit(1);
console.log("idle-logout.test.mjs: all checks passed");
