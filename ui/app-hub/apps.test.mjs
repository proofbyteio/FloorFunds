// Application hub: the tile rules, the tile markup, and the dev server routes
// (sign-in lands on the hub; GET /hub/api/apps; the hub's static files).
// The server part runs a real ui/admin-shell/server.mjs against a fake API and a fake token
// endpoint in this process. It uses its own secret file, never the shared dev-shell secret.
import { spawn } from "node:child_process";
import http from "node:http";
import { createServer } from "node:net";
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import { el } from "../admin-shell/fake-dom.mjs";
import { APPS, STATE_LABELS, hubView, paymentsAccess, roleLabel } from "./apps.mjs";
import { signInUrl, tile } from "./hub.mjs";

const here = dirname(fileURLToPath(import.meta.url));
const repo = join(here, "..", "..");
let failed = 0;
function check(name, ok, detail) {
  if (ok) console.log("PASS " + name);
  else { failed += 1; console.log("FAIL " + name + (detail ? " :: " + detail : "")); }
}

// ---- the tile list ----
check("three-tiles-in-order", APPS.map((a) => a.id).join(",") === "payments,reports,back-office");
check("tile-names", APPS.map((a) => a.name).join("|") === "Payments|Reports|Back office");
check("only-payments-is-live", APPS.filter((a) => a.status === "live").map((a) => a.id).join(",") === "payments");
check("payments-opens-the-admin-shell", APPS[0].url === "/");
// The default product name lives only in appsettings (ui/theme/product-name.test.mjs), so it is not spelled here.
check("no-hardcoded-product-name", !new RegExp("Floor" + "Funds").test(readFileSync(join(here, "apps.mjs"), "utf8") + readFileSync(join(here, "hub.mjs"), "utf8") + readFileSync(join(here, "index.html"), "utf8")));

// ---- who may open Payments ----
check("payments-access-admin", paymentsAccess(200, { role: "Partner Admin" }) === true);
check("payments-access-no-role", paymentsAccess(200, { role: "" }) === false && paymentsAccess(200, {}) === false);
check("payments-access-refused", paymentsAccess(403, { error: "forbidden" }) === false);
check("payments-access-unknown-when-api-is-down", paymentsAccess(0, null) === null && paymentsAccess(503, null) === null);

// ---- what the page is told to draw ----
const admin = hubView({ productName: "TestBrandX", role: "Client Admin", access: { payments: true } });
check("view-carries-product-name-and-role", admin.product_name === "TestBrandX" && admin.role === "Client Admin");
check("view-keeps-every-tile", admin.apps.length === 3);
check("payments-open-with-address", admin.apps[0].state === "open" && admin.apps[0].href === "/");
check("others-coming-soon-without-address",
  admin.apps.slice(1).every((a) => a.state === "coming_soon" && a.href === null));
const none = hubView({ role: "", access: { payments: false } });
check("no-access-is-shown-not-hidden", none.apps.length === 3 && none.apps[0].state === "no_access" && none.apps[0].href === null);
const down = hubView({ access: { payments: null } });
check("api-down-is-not-called-no-access", down.apps[0].state === "unavailable" && down.apps[0].href === null);
check("coming-soon-never-opens-even-with-access",
  hubView({ access: { reports: true } }).apps[1].state === "coming_soon");
check("supervisor-label", roleLabel("Location Admin") === "Supervisor" && roleLabel("Super Admin") === "Super Admin" && roleLabel(undefined) === "");
check("state-labels", STATE_LABELS.coming_soon === "Coming soon" && STATE_LABELS.no_access === "No access");

// ---- tile markup ----
const openTile = tile(admin.apps[0], el);
check("open-tile-is-a-link", openTile.tag === "a" && openTile.href === "/" && openTile.getAttribute("aria-disabled") == null);
check("open-tile-has-no-state-words", !openTile.children.some((c) => c.className === "hub-tile__state"));
const soonTile = tile(admin.apps[1], el);
check("coming-soon-tile-is-not-a-link", soonTile.tag === "div" && !soonTile.href && soonTile.getAttribute("aria-disabled") === "true");
check("coming-soon-tile-says-so", soonTile.children.some((c) => c.className === "hub-tile__state" && c.textContent === "Coming soon"));
check("coming-soon-tile-is-greyed", soonTile.className.includes("hub-tile--off"));
const refused = tile(none.apps[0], el);
check("no-access-tile-is-greyed-and-says-so",
  refused.tag === "div" && refused.className.includes("hub-tile--off")
  && refused.children.some((c) => c.className === "hub-tile__state" && c.textContent === "No access"));
check("tile-with-open-state-but-no-address-is-not-a-link", tile({ id: "x", name: "X", state: "open", href: null }, el).tag === "div");

// ---- where the hub sends an unsigned visitor ----
check("hub-sign-in-returns-to-hub", signInUrl("") === "/signin?from=hub" && signInUrl("unauthorized") === "/signin?from=hub");
check("hub-sign-in-keeps-fixed-reasons",
  signInUrl("session_expired") === "/signin?from=hub&reason=expired" && signInUrl("access_changed") === "/signin?from=hub&reason=access_changed");

// ---- the dev server ----
function freePort() {
  return new Promise((resolve, reject) => {
    const s = createServer();
    s.listen(0, "127.0.0.1", () => { const { port } = s.address(); s.close(() => resolve(port)); });
    s.on("error", reject);
  });
}

// Fake Admin.Api (GET /api/nav) and fake token endpoint. `apiMode` picks the next answer.
let apiMode = "admin";
let navCalls = 0;
const fake = http.createServer((req, res) => {
  const send = (status, obj) => { res.writeHead(status, { "content-type": "application/json" }); res.end(JSON.stringify(obj)); };
  if (req.url === "/token") return send(200, { access_token: "fake-token" });
  if (req.url === "/api/nav") {
    navCalls += 1;
    if (req.headers.authorization !== "Bearer fake-token") return send(401, { error: "unauthorized" });
    if (apiMode === "admin") return send(200, { screens: ["list_locations"], product_name: "TestBrandX", role: "Location Admin" });
    if (apiMode === "norole") return send(200, { screens: [], product_name: "TestBrandX", role: "" });
    if (apiMode === "expired") return send(401, { error: "session_expired" });
    if (apiMode === "down") return send(503, { error: "down" });
  }
  return send(404, { error: "not_found" });
});
await new Promise((r) => fake.listen(0, "127.0.0.1", r));
const fakeOrigin = "http://127.0.0.1:" + fake.address().port;

const work = mkdtempSync(join(tmpdir(), "ff-hub-test-"));
const secretFile = join(work, "secret");
writeFileSync(secretFile, "test-secret");
const port = await freePort();
const origin = "http://127.0.0.1:" + port;
const child = spawn(process.execPath, [join(repo, "ui/admin-shell/server.mjs")], {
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

/** Runs the sign-in round trip against the server. Returns the cookie and where it landed. */
async function signIn(query) {
  const start = await fetch(origin + "/signin" + query, { redirect: "manual" });
  const cookie = (start.headers.get("set-cookie") || "").split(";")[0];
  const state = new URL(start.headers.get("location"), origin).searchParams.get("state");
  const back = await fetch(origin + "/signin-oidc?code=c&state=" + encodeURIComponent(state), { redirect: "manual", headers: { cookie } });
  return { cookie, status: back.status, landed: back.headers.get("location") || "" };
}
async function get(pathname, cookie) {
  const res = await fetch(origin + pathname, { redirect: "manual", headers: cookie ? { cookie } : {} });
  const text = await res.text();
  let body = null;
  try { body = JSON.parse(text); } catch { body = null; }
  return { status: res.status, body, text, type: res.headers.get("content-type") || "", location: res.headers.get("location") || "" };
}

try {
  const fresh = await signIn("");
  check("sign-in-lands-on-the-hub", fresh.status === 302 && fresh.landed === "/hub/", `landed=${fresh.landed}`);
  const expired = await signIn("?reason=expired");
  check("shell-re-sign-in-returns-to-the-shell", expired.landed === "/", `landed=${expired.landed}`);
  const changed = await signIn("?reason=access_changed");
  check("shell-access-changed-returns-to-the-shell", changed.landed === "/", `landed=${changed.landed}`);
  const hubExpired = await signIn("?from=hub&reason=expired");
  check("hub-re-sign-in-returns-to-the-hub", hubExpired.landed === "/hub/", `landed=${hubExpired.landed}`);
  const odd = await signIn("?from=elsewhere&reason=nope");
  check("unknown-reason-lands-on-the-hub", odd.landed === "/hub/", `landed=${odd.landed}`);

  const page = await get("/hub/");
  check("hub-page-served", page.status === 200 && page.type.startsWith("text/html") && page.text.includes('id="hub-apps"'));
  check("hub-without-slash-redirects", (await get("/hub")).location === "/hub/");
  const css = await get("/hub/hub.css");
  check("hub-css-served", css.status === 200 && css.type.startsWith("text/css"));
  const icon = await get("/hub/icons/payments.svg");
  check("hub-icon-served", icon.status === 200 && icon.type === "image/svg+xml");
  check("hub-test-file-not-served", (await get("/hub/apps.test.mjs")).status === 404);
  check("hub-path-escape-refused", (await get("/hub/..%2Fadmin-shell%2Fserver.mjs")).status === 404);

  const before = navCalls;
  const anon = await get("/hub/api/apps");
  check("apps-needs-a-session", anon.status === 401 && anon.body?.error === "unauthorized" && navCalls === before);

  apiMode = "admin";
  const ok = await get("/hub/api/apps", fresh.cookie);
  check("apps-for-an-admin", ok.status === 200 && ok.body.product_name === "TestBrandX" && ok.body.role === "Supervisor", JSON.stringify(ok.body));
  check("apps-payments-open", ok.body?.apps?.[0]?.id === "payments" && ok.body.apps[0].state === "open" && ok.body.apps[0].href === "/");
  check("apps-others-coming-soon", ok.body?.apps?.length === 3 && ok.body.apps[1].state === "coming_soon" && ok.body.apps[2].state === "coming_soon");
  check("apps-never-carries-the-token", !ok.text.includes("fake-token"));

  apiMode = "norole";
  const norole = await get("/hub/api/apps", fresh.cookie);
  check("apps-no-role-shows-no-access", norole.status === 200 && norole.body.apps[0].state === "no_access" && norole.body.apps[0].href === null);

  apiMode = "down";
  const apiDown = await get("/hub/api/apps", fresh.cookie);
  check("apps-api-down-shows-unavailable", apiDown.status === 200 && apiDown.body.apps[0].state === "unavailable");

  apiMode = "expired";
  const gone = await get("/hub/api/apps", fresh.cookie);
  check("apps-expired-session-is-401-with-reason", gone.status === 401 && gone.body?.error === "session_expired");

  const shell = await get("/");
  check("shell-still-served-at-root", shell.status === 200 && shell.text.includes('id="nav"'));
  check("shell-links-back-to-the-hub", shell.text.includes('class="shell__apps" href="/hub/"') && shell.text.includes("All applications"));
} finally {
  child.kill("SIGTERM");
  await new Promise((r) => child.on("exit", r));
  fake.close();
  rmSync(work, { recursive: true, force: true });
}

if (failed !== 0) process.exit(1);
console.log("apps.test.mjs: all checks passed");
