// Dev-only single origin for the admin shell. Listens on loopback, proxies /api to
// Admin.Api and /standin to the stand-in, and keeps the access token in this process.
import http from "node:http";
import fs from "node:fs";
import path from "node:path";
import crypto from "node:crypto";
import { fileURLToPath } from "node:url";
import { hubView, paymentsAccess } from "../app-hub/apps.mjs";

const root = path.dirname(fileURLToPath(import.meta.url));
const port = Number(process.env.ADMIN_SHELL_PORT || 5088);
const apiOrigin = process.env.ADMIN_API_ORIGIN || "http://127.0.0.1:18090";
const standinOrigin = process.env.STANDIN_FRONT_ORIGIN || "http://127.0.0.1:18080";
const tokenUrl = process.env.STANDIN_TOKEN_URL || "http://127.0.0.1:18081/standin/connect/token";
const publicOrigin = `http://127.0.0.1:${port}`;
// Which sign-in service this shell hands off to. The defaults are the stand-in. For the database
// sign-in (src/Login.Service) the start script sets the path to /login and the client to admin_shell;
// STANDIN_FRONT_ORIGIN and STANDIN_TOKEN_URL then name that service's two ports.
const loginPath = process.env.ADMIN_SHELL_LOGIN_PATH || "/standin";
const clientId = process.env.ADMIN_SHELL_CLIENT_ID || "admin_dev_shell";

if (process.env.ADMIN_DEV_SHELL !== "1") {
  console.error("admin shell refused to start: ADMIN_DEV_SHELL must be 1");
  process.exit(2);
}
if (process.env.ASPNETCORE_ENVIRONMENT !== "Development") {
  console.error("admin shell refused to start: ASPNETCORE_ENVIRONMENT must be Development");
  process.exit(2);
}
if (!/^\/[a-z][a-z0-9-]{0,31}$/.test(loginPath) || ["/api", "/hub", "/signin", "/session"].includes(loginPath)) {
  console.error("admin shell refused to start: ADMIN_SHELL_LOGIN_PATH is not a sign-in path");
  process.exit(2);
}
if (!/^[a-z][a-z0-9_]{0,63}$/.test(clientId)) {
  console.error("admin shell refused to start: ADMIN_SHELL_CLIENT_ID is not a client id");
  process.exit(2);
}
if (!Number.isInteger(port) || port < 1024 || port > 65535) {
  console.error("admin shell refused to start: ADMIN_SHELL_PORT is not a loopback port");
  process.exit(2);
}

const sessions = new Map();

// Inactivity sign-out: a signed-in session with no activity for this long is closed here, so the
// token is not used again. Activity is an API call or the page's own report (POST /session/touch).
// ADMIN_SHELL_IDLE_SECONDS exists for the tests; it can only shorten the limit, never lengthen it.
const IDLE_LIMIT_MS = 15 * 60 * 1000;
const idleOverride = Number(process.env.ADMIN_SHELL_IDLE_SECONDS);
const idleMs = Number.isFinite(idleOverride) && idleOverride > 0 && idleOverride * 1000 < IDLE_LIMIT_MS
  ? idleOverride * 1000 : IDLE_LIMIT_MS;

/** The signed-in session for this request, or null. A session found idle is closed and stays closed. */
function liveSession(req) {
  const session = sessions.get(cookie(req));
  if (!session?.token) return null;
  if (Date.now() - session.lastSeen >= idleMs) {
    session.token = "";
    session.idleClosed = true;
    return null;
  }
  return session;
}

/** 401 for a request with no live session. A session closed for inactivity says session_expired. */
function refuse(req, res) {
  const idle = sessions.get(cookie(req))?.idleClosed === true;
  sendJson(res, 401, { error: idle ? "session_expired" : "unauthorized" });
}

function b64url(buf) {
  return Buffer.from(buf).toString("base64").replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/g, "");
}

function cookie(req) {
  const raw = req.headers.cookie || "";
  for (const part of raw.split(";")) {
    const i = part.indexOf("=");
    if (i > 0 && part.slice(0, i).trim() === "admin_shell") return part.slice(i + 1).trim();
  }
  return "";
}

function setCookie(res, id) {
  res.setHeader("set-cookie", `admin_shell=${id}; HttpOnly; SameSite=Lax; Path=/`);
}

function readBody(req, limit = 65536) {
  return new Promise((resolve, reject) => {
    const chunks = [];
    let n = 0;
    req.on("data", (c) => {
      n += c.length;
      if (n > limit) reject(new Error("too_large"));
      else chunks.push(c);
    });
    req.on("end", () => resolve(Buffer.concat(chunks)));
    req.on("error", reject);
  });
}

// Location create: FFP body uses client_id (partner derived on the API). Legacy partner_id
// path kept for older callers. Server remains authoritative for scope.
async function enforceExistingPartner(token, body) {
  let parsed;
  try { parsed = JSON.parse(body.toString("utf8")); } catch { return null; }
  if (!parsed || typeof parsed !== "object") return { status: 422, error: "partner_not_in_list" };
  const headers = { authorization: "Bearer " + token };
  if (typeof parsed.client_id === "string" && parsed.client_id) {
    const got = await fetch(apiOrigin + "/api/orgs/clients/" + encodeURIComponent(parsed.client_id), { headers });
    if (got.status === 404) return { status: 422, error: "Select a client." };
    if (!got.ok) return { status: 403, error: "forbidden" };
    return null;
  }
  if (typeof parsed.partner_id !== "string") return { status: 422, error: "partner_not_in_list" };
  const listed = await fetch(apiOrigin + "/api/screens/location-partners", { headers });
  if (!listed.ok) return { status: 403, error: "forbidden" };
  const ids = new Set((await listed.json()).partners ?? []);
  if (!ids.has(parsed.partner_id)) return { status: 422, error: "partner_not_in_list" };
  return null;
}

function sendJson(res, status, obj) {
  const raw = Buffer.from(JSON.stringify(obj));
  res.writeHead(status, { "content-type": "application/json; charset=utf-8", "cache-control": "no-store", "content-length": raw.length });
  res.end(raw);
}

async function proxy(req, res, target, body, extra, after) {
  const headers = { ...req.headers, host: new URL(target).host };
  delete headers.connection;
  delete headers["transfer-encoding"];
  if (extra) Object.assign(headers, extra);
  if (body) headers["content-length"] = String(body.length);
  const upstream = await fetch(target, { method: req.method, headers, body: body && req.method !== "GET" && req.method !== "HEAD" ? body : undefined, redirect: "manual" });
  const out = Buffer.from(await upstream.arrayBuffer());
  const hop = new Set(["connection", "transfer-encoding", "keep-alive", "content-encoding"]);
  const headersOut = {};
  upstream.headers.forEach((value, key) => { if (!hop.has(key) && key !== "set-cookie") headersOut[key] = value; });
  // Each cookie keeps its own header line; joined into one they would be unreadable to the browser.
  const cookies = typeof upstream.headers.getSetCookie === "function" ? upstream.headers.getSetCookie() : [];
  if (after) after(upstream, cookies);
  if (cookies.length) headersOut["set-cookie"] = cookies;
  headersOut["content-length"] = String(out.length);
  res.writeHead(upstream.status, headersOut);
  res.end(out);
}

function secretPath() {
  if (process.env.ADMIN_DEV_SHELL_SECRET_PATH) return process.env.ADMIN_DEV_SHELL_SECRET_PATH;
  // Match Login.StandIn Clients.DevShell: <temp>/ff-db/admin-dev-shell.secret (Unix /tmp, Windows %TEMP%).
  // r4-SA-I8: warn when using the shared default (set ADMIN_DEV_SHELL_SECRET_PATH for isolation).
  const temp = process.platform === "win32" ? (process.env.TEMP || process.env.TMP || ".") : "/tmp";
  const shared = path.join(temp, "ff-db", "admin-dev-shell.secret");
  if (!secretPath._warnedDefault) {
    secretPath._warnedDefault = true;
    console.error("admin-dev-shell: using shared default secret path; set ADMIN_DEV_SHELL_SECRET_PATH for an isolated file");
  }
  return shared;
}

async function exchange(code, verifier) {
  const secret = fs.readFileSync(secretPath(), "utf8").trim();
  const basic = Buffer.from(clientId + ":" + secret).toString("base64");
  const body = new URLSearchParams({
    grant_type: "authorization_code",
    code,
    redirect_uri: publicOrigin + "/signin-oidc",
    code_verifier: verifier,
  });
  const res = await fetch(tokenUrl, {
    method: "POST",
    headers: { authorization: "Basic " + basic, "content-type": "application/x-www-form-urlencoded" },
    body,
  });
  if (!res.ok) return null;
  const json = await res.json();
  return typeof json.access_token === "string" ? json.access_token : null;
}

function serveFile(res, file) {
  const types = { ".html": "text/html; charset=utf-8", ".css": "text/css; charset=utf-8", ".js": "text/javascript; charset=utf-8", ".mjs": "text/javascript; charset=utf-8", ".ttf": "font/ttf", ".woff2": "font/woff2", ".svg": "image/svg+xml", ".png": "image/png", ".ico": "image/x-icon", ".txt": "text/plain; charset=utf-8" };
  const raw = fs.readFileSync(file);
  res.writeHead(200, { "content-type": types[path.extname(file)] || "application/octet-stream", "content-length": raw.length, "cache-control": "no-store" });
  res.end(raw);
}

const server = http.createServer(async (req, res) => {
  try {
    const url = new URL(req.url, publicOrigin);
    // Attaches a session this process already created. It does not accept a token.
    if (url.pathname === "/dev-session") {
      const existing = sessions.get(url.searchParams.get("id") || "");
      if (!existing?.token) { sendJson(res, 404, { error: "not_found" }); return; }
      res.writeHead(302, { location: "/", "set-cookie": `admin_shell=${url.searchParams.get("id")}; HttpOnly; SameSite=Lax; Path=/`, "cache-control": "no-store" });
      res.end();
      return;
    }
    if (url.pathname === "/signin") {
      const id = b64url(crypto.randomBytes(32));
      const verifier = b64url(crypto.randomBytes(32));
      const state = b64url(crypto.randomBytes(16));
      const challenge = b64url(crypto.createHash("sha256").update(verifier).digest());
      // Fixed enum only (DEC-524/525). Never echo arbitrary query text into the handoff.
      const rawReason = url.searchParams.get("reason");
      const reason = rawReason === "expired" ? "expired"
        : rawReason === "access_changed" ? "access_changed" : "";
      // A new sign-in lands on the application hub. A sign-in the admin shell asked for again
      // (expired session, access changed) returns to the shell, unless the hub itself asked.
      const returnTo = reason && url.searchParams.get("from") !== "hub" ? "/" : "/hub/";
      sessions.set(id, { verifier, state, token: "", reason, returnTo });
      const q = new URLSearchParams({
        client_id: clientId,
        redirect_uri: publicOrigin + "/signin-oidc",
        response_type: "code",
        scope: "openid backoffice_api",
        state,
        code_challenge: challenge,
        code_challenge_method: "S256",
      });
      if (reason === "expired") q.set("ff_reason", "expired");
      else if (reason === "access_changed") q.set("ff_reason", "access_changed");
      setCookie(res, id);
      res.writeHead(302, { location: loginPath + "/connect/authorize?" + q.toString() });
      res.end();
      return;
    }
    if (url.pathname === "/signin-oidc") {
      const session = sessions.get(cookie(req));
      if (!session || url.searchParams.get("state") !== session.state) {
        sendJson(res, 400, { error: "invalid_state" });
        return;
      }
      const token = await exchange(url.searchParams.get("code") || "", session.verifier);
      if (!token) { sendJson(res, 400, { error: "invalid_grant" }); return; }
      session.token = token;
      session.lastSeen = Date.now();
      session.verifier = "";
      res.writeHead(302, { location: session.returnTo === "/" ? "/" : "/hub/" });
      res.end();
      return;
    }
    // Inactivity sign-out (ui/admin-shell/idle.mjs). /session/state reports the time left and does
    // not count as activity; /session/touch is the page saying the person is still there.
    if (url.pathname === "/session/state" || url.pathname === "/session/touch") {
      const touch = url.pathname === "/session/touch";
      if (req.method !== (touch ? "POST" : "GET")) { sendJson(res, 405, { error: "method_not_allowed" }); return; }
      const session = liveSession(req);
      if (!session) { refuse(req, res); return; }
      if (touch) {
        session.lastSeen = Date.now();
        res.writeHead(204, { "cache-control": "no-store" });
        res.end();
        return;
      }
      sendJson(res, 200, { idle_ms: idleMs, idle_remaining_ms: Math.max(0, idleMs - (Date.now() - session.lastSeen)) });
      return;
    }
    // The application hub (ui/app-hub): the page after sign-in, one tile per application.
    if (url.pathname === "/hub") {
      res.writeHead(302, { location: "/hub/" });
      res.end();
      return;
    }
    if (url.pathname === "/hub/api/apps") {
      const session = liveSession(req);
      if (!session) { refuse(req, res); return; }
      session.lastSeen = Date.now();
      // Each live application is asked whether this user may open it. Payments is this shell's API.
      let status = 0;
      let nav = null;
      try {
        const asked = await fetch(apiOrigin + "/api/nav", { headers: { authorization: "Bearer " + session.token } });
        status = asked.status;
        try { nav = await asked.json(); } catch { nav = null; }
      } catch { status = 0; }
      if (status === 401) {
        const error = nav && (nav.error === "session_expired" || nav.error === "access_changed") ? nav.error : "unauthorized";
        sendJson(res, 401, { error });
        return;
      }
      sendJson(res, 200, hubView({
        productName: nav && nav.product_name,
        role: nav && nav.role,
        access: { payments: paymentsAccess(status, nav) },
      }));
      return;
    }
    if (url.pathname.startsWith("/hub/")) {
      const hubRoot = path.resolve(root, "../app-hub");
      const rel = url.pathname.slice("/hub/".length) || "index.html";
      const file = path.resolve(hubRoot, rel);
      if (!file.startsWith(hubRoot + path.sep) || !fs.existsSync(file) || !fs.statSync(file).isFile() || file.endsWith(".test.mjs")) {
        sendJson(res, 404, { error: "not_found" });
        return;
      }
      serveFile(res, file);
      return;
    }
    // The pages' Sign out links name the stand-in's address. With another sign-in service they go there.
    if (loginPath !== "/standin" && url.pathname === "/standin/connect/endsession") {
      res.writeHead(302, { location: loginPath + "/connect/endsession", "cache-control": "no-store" });
      res.end();
      return;
    }
    if (url.pathname.startsWith(loginPath + "/")) {
      const body = req.method === "GET" || req.method === "HEAD" ? null : await readBody(req);
      // A confirmed sign-out ends this application's own session too. The sign-in service answers a
      // confirmed sign-out by sending the browser away from its sign-out page; anything else (the
      // question page, a refused form) sends it back there and signs nobody out.
      const signOut = req.method === "POST" && url.pathname === loginPath + "/connect/endsession";
      await proxy(req, res, standinOrigin + url.pathname + url.search, body, null, signOut ? (upstream, cookies) => {
        const to = upstream.headers.get("location") || "";
        if (upstream.status < 300 || upstream.status > 399 || !to) return;
        let toPath = "";
        try { toPath = new URL(to, publicOrigin).pathname; } catch { return; }
        if (toPath === url.pathname) return;
        sessions.delete(cookie(req));
        cookies.push("admin_shell=; HttpOnly; SameSite=Lax; Path=/; Max-Age=0");
      } : null);
      return;
    }
    if (url.pathname.startsWith("/api/")) {
      const session = liveSession(req);
      if (!session) { refuse(req, res); return; }
      session.lastSeen = Date.now();
      const body = req.method === "GET" || req.method === "HEAD" ? null : await readBody(req);
      // r4c-SA-I6: case-insensitive path; drop "." segments and a trailing slash so
      // /api/Orgs/Locations, /API/orgs/locations, /api/orgs/./locations all hit the pre-check
      // (ASP.NET routing is case-insensitive; exact-path matching was bypassable).
      const apiPathNorm = ("/" + url.pathname.split("/").filter((p) => p && p !== ".").join("/"))
        .replace(/\/+$/, "")
        .toLowerCase() || "/";
      if (req.method === "POST" && apiPathNorm === "/api/orgs/locations") {
        const refused = await enforceExistingPartner(session.token, body);
        if (refused) { sendJson(res, refused.status, { error: refused.error }); return; }
      }
      await proxy(req, res, apiOrigin + url.pathname + url.search, body, { authorization: "Bearer " + session.token });
      return;
    }
    if (url.pathname === "/address/country-rules.json") {
      const file = path.resolve(root, "../address/country-rules.json");
      if (!fs.existsSync(file)) { sendJson(res, 404, { error: "not_found" }); return; }
      serveFile(res, file);
      return;
    }
    if (url.pathname.startsWith("/theme/")) {
      const themeRoot = path.resolve(root, "../theme");
      const file = path.resolve(themeRoot, url.pathname.slice("/theme/".length));
      if (!file.startsWith(themeRoot + path.sep) || !fs.existsSync(file) || !fs.statSync(file).isFile()) {
        sendJson(res, 404, { error: "not_found" });
        return;
      }
      serveFile(res, file);
      return;
    }
    // F-20 / UX F-06. Real /orgs paths are served as the shell; shell.js routes the view.
    const orgsNew = /^\/orgs\/[0-9a-fA-F-]{36}\/locations\/new\/?$/.test(url.pathname);
    const orgsSignIn = /^\/orgs\/[0-9a-fA-F-]{36}\/locations\/[0-9a-fA-F-]{36}\/sign-in\/?$/.test(url.pathname);
    if (orgsNew || orgsSignIn || url.pathname === "/") {
      serveFile(res, path.resolve(root, "index.html"));
      return;
    }
    // F-23. Smaller safe change: serve the existing catalog-presentation app at /catalog
    // so family list links resolve on this shell host (no new copy or behaviour).
    const catalogRoot = path.resolve(root, "../catalog-presentation");
    if (url.pathname === "/catalog" || url.pathname === "/catalog/") {
      serveFile(res, path.resolve(catalogRoot, "index.html"));
      return;
    }
    if (url.pathname.startsWith("/catalog/")) {
      const rel = url.pathname.slice("/catalog/".length);
      const file = path.resolve(catalogRoot, rel);
      if (!file.startsWith(catalogRoot + path.sep) || !fs.existsSync(file) || !fs.statSync(file).isFile()) {
        sendJson(res, 404, { error: "not_found" });
        return;
      }
      serveFile(res, file);
      return;
    }
    const rel = url.pathname.slice(1);
    const file = path.resolve(root, rel);
    if (!file.startsWith(root + path.sep) || !fs.existsSync(file) || !fs.statSync(file).isFile()) {
      sendJson(res, 404, { error: "not_found" });
      return;
    }
    if (file.endsWith("server.mjs") || file.endsWith("start.sh")) { sendJson(res, 404, { error: "not_found" }); return; }
    serveFile(res, file);
  } catch (e) {
    console.error("admin shell request failed:", e instanceof Error ? e.name : "error");
    if (!res.headersSent) sendJson(res, 500, { error: "server_error" });
    else res.end();
  }
});

server.listen(port, "127.0.0.1", () => {
  console.log("admin shell " + publicOrigin);
});
