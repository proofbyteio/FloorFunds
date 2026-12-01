// F-20. /orgs create and sign-in paths are served by the shell and routed by shell.js.
// REQ-068: the Locations list links to Create with the in-shell hash route #/locations/new
// (empty list redirects there; non-empty list shows one Create link). The list renders no
// server-path links, so the only /orgs paths that must be served are the two deep links.
import { spawn } from "node:child_process";
import { readFileSync } from "node:fs";
import http from "node:http";
import { createServer } from "node:net";
import { dirname, join } from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";
import { allNodes, el, hasHeading, installDom, settle } from "./fake-dom.mjs";

const repo = join(dirname(fileURLToPath(import.meta.url)), "..", "..");
const root = join(repo, "ui/admin-shell");
let failed = 0;
function check(name, ok, detail) {
  if (ok) console.log("PASS " + name);
  else { failed += 1; console.log("FAIL " + name + (detail ? " :: " + detail : "")); }
}

function freePort() {
  return new Promise((resolve, reject) => {
    const s = createServer();
    s.listen(0, "127.0.0.1", () => {
      const { port } = s.address();
      s.close((err) => err ? reject(err) : resolve(port));
    });
    s.on("error", reject);
  });
}

async function startShellServer() {
  const port = await freePort();
  const child = spawn(process.execPath, [join(root, "server.mjs")], {
    cwd: repo,
    env: {
      ...process.env,
      ADMIN_DEV_SHELL: "1",
      ASPNETCORE_ENVIRONMENT: "Development",
      ADMIN_SHELL_PORT: String(port),
    },
    stdio: ["ignore", "pipe", "pipe"],
  });
  let boot = "";
  await new Promise((resolve, reject) => {
    const t = setTimeout(() => reject(new Error("admin shell start timeout: " + boot)), 10000);
    const onData = (buf) => {
      boot += buf.toString();
      if (boot.includes("admin shell http://127.0.0.1:" + port)) {
        clearTimeout(t);
        child.stdout.off("data", onData);
        resolve();
      }
    };
    child.stdout.on("data", onData);
    child.stderr.on("data", (buf) => { boot += buf.toString(); });
    child.on("exit", (code) => {
      clearTimeout(t);
      reject(new Error("admin shell exited " + code + ": " + boot));
    });
  });
  return { port, child, base: `http://127.0.0.1:${port}` };
}

function httpGet(base, path) {
  // Use node:http — global fetch is mocked below for shell.js.
  return new Promise((resolve, reject) => {
    const url = new URL(path, base);
    http.get(url, (res) => {
      const chunks = [];
      res.on("data", (c) => chunks.push(c));
      res.on("end", () => {
        resolve({
          status: res.statusCode || 0,
          body: Buffer.concat(chunks).toString("utf8"),
          contentType: String(res.headers["content-type"] || ""),
        });
      });
    }).on("error", reject);
  });
}

function isShellHtml(res) {
  return res.status === 200 && /text\/html/i.test(res.contentType) && /<!doctype html|<html/i.test(res.body);
}

const shellSrc = readFileSync(join(root, "shell.js"), "utf8").replace(/\r\n/g, "\n");
const listSrc = readFileSync(join(root, "org-list.mjs"), "utf8").replace(/\r\n/g, "\n");
const serverSrc = readFileSync(join(root, "server.mjs"), "utf8");
check("server-serves-catalog", serverSrc.includes('url.pathname === "/catalog"') && serverSrc.includes("catalog-presentation"));
check("shell-routes-orgs-paths",
  shellSrc.includes('"^/orgs/(" + uuidRe + ")/locations/new/?$"')
  && shellSrc.includes('"^/orgs/(" + uuidRe + ")/locations/(" + uuidRe + ")/sign-in/?$"'));
const locationsMeta = (listSrc.match(/\n  locations: \{([\s\S]*?)\n  \},/) || [])[1] || "";
check("create-control-uses-hash-route",
  locationsMeta.includes('createHash: "#/locations/new"')
  && listSrc.includes("primaryLink(meta.createHash, meta.createLabel)")
  && listSrc.includes("location.hash = meta.createHash;"));

const partner = "11111111-1111-4111-8111-111111111111";
const client = "33333333-3333-4333-8333-333333333333";
const locationId = "22222222-2222-4222-8222-222222222222";
const shellServer = await startShellServer();
try {
  const newPath = `/orgs/${partner}/locations/new`;
  const signInPath = `/orgs/${partner}/locations/${locationId}/sign-in`;
  const newRes = await httpGet(shellServer.base, newPath);
  const signInRes = await httpGet(shellServer.base, signInPath);
  check("server-serves-orgs-new", isShellHtml(newRes), `status=${newRes.status}`);
  check("server-serves-orgs-sign-in", isShellHtml(signInRes), `status=${signInRes.status}`);

  const main = el("main");
  const navEl = el("nav");
  const { loc } = installDom({
    fixed: { "#main": main, "#nav": navEl, "#signed-in": el("p"), ".admin-lockup__name": el("p") },
    hash: "#/locations",
    pathname: "/orgs/" + partner + "/locations/new",
  });

  const locations = [];
  globalThis.fetch = async (url) => {
    const u = new URL(String(url), "http://shell.test");
    const path = u.pathname;
    const status = u.searchParams.get("status") || "active";
    if (path === "/api/nav") return json(200, { screens: ["create_location", "list_locations", "config"], product_name: "Northwind", signed_in_as: "sa", role: "Super Admin" });
    if (path === "/address/country-rules.json") return json(200, { rows: [{ country: "US", state: "required", postal: "required" }] });
    if (path === "/api/orgs/partners") {
      const items = status === "active" ? [{ partner_id: partner, name: "Acme Partner", status: "active" }] : [];
      return json(200, { items, total: items.length });
    }
    if (path === "/api/orgs/clients") {
      const items = status === "active" ? [{ client_id: client, partner_id: partner, name: "Acme Client", status: "active" }] : [];
      return json(200, { items, total: items.length });
    }
    if (path === "/api/orgs/locations") {
      const items = status === "active" ? [...locations] : [];
      return json(200, { items, total: items.length });
    }
    if (path === "/api/orgs/locations/" + locationId + "/login-config") {
      return json(200, { name: "North Desk", slug: "north-desk", provider_kind: "database", display_name: "A", mfa_required: false });
    }
    return json(404, {});
  };
  function json(status, body) {
    return { status, ok: status >= 200 && status < 300, async text() { return JSON.stringify(body); } };
  }

  const shell = await import(pathToFileURL(join(root, "shell.js")).href + "?orgs=" + Date.now());
  await settle(shell);

  const labels = () => allNodes(main).filter((n) => n.tag === "label" || String(n.className).includes("field__label")).map((n) => n.text);
  const hrefsOf = (node) => allNodes(node).filter((n) => n.tag === "a" && typeof n.href === "string" && n.href).map((n) => n.href);
  const createHrefs = () => hrefsOf(main).filter((h) => h === "#/locations/new");

  check("deep-link-create-shows-form",
    hasHeading(main, "Create location") && allNodes(main).some((n) => n.tag === "form") && labels().some((t) => t.startsWith("Location name")),
    labels().join(" | "));

  // Empty list for a creator: no dead end, the shell goes to the Create form.
  loc._path = "/";
  loc.hash = "#/locations";
  await settle(shell);
  check("empty-list-redirects-to-create-hash",
    loc.hash === "#/locations/new" && hasHeading(main, "Create location"),
    `hash=${loc.hash}`);

  // Non-empty list: exactly one Create link, and it is the hash route.
  locations.push({ location_id: locationId, partner_id: partner, client_id: client, client_name: "Acme Client", name: "North Desk", slug: "north-desk", status: "active" });
  loc.hash = "#/locations";
  await settle(shell);
  const listHrefs = hrefsOf(main);
  check("non-empty-list-create-uses-hash-route",
    hasHeading(main, "Locations") && createHrefs().length === 1,
    listHrefs.join(","));
  check("non-empty-list-links-the-row", listHrefs.includes("#/locations/" + locationId), listHrefs.join(","));
  // Nothing in the list depends on a server path: every link is an in-shell hash.
  check("list-links-are-in-shell-hashes",
    listHrefs.length > 0 && listHrefs.every((h) => h.startsWith("#")),
    listHrefs.join(" | "));

  // The Create link's route renders the form.
  loc.hash = "#/locations/new";
  await settle(shell);
  check("create-hash-route-shows-form", hasHeading(main, "Create location") && allNodes(main).some((n) => n.tag === "form"));

  loc._path = "/orgs/" + partner + "/locations/" + locationId + "/sign-in";
  loc._hash = "";
  await shell.redraw();
  await settle(shell);
  const dds = allNodes(main).filter((n) => n.tag === "dd").map((n) => n.text);
  check("deep-link-sign-in-shows-config",
    hasHeading(main, "Sign-in configuration") && dds.includes("north-desk"),
    allNodes(main).map((n) => n.text).filter(Boolean).join("|"));
} catch (e) {
  check("orgs-routes-ran-to-the-end", false, String(e && e.stack || e));
} finally {
  try { shellServer.child.kill("SIGTERM"); } catch { }
}

if (failed !== 0) process.exit(1);
