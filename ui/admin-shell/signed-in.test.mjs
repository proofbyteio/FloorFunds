// F-08. The header role badge uses role from /api/nav. It does not guess.
// UX-R11: the badge shows the role only (no "Signed in as <id> · Role:" prefix).
import { spawnSync } from "node:child_process";
import { readFileSync, writeFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const repo = join(dirname(fileURLToPath(import.meta.url)), "..", "..");
const shellFile = join(dirname(fileURLToPath(import.meta.url)), "shell.js");
let failed = 0;
function check(name, ok, detail) {
  if (ok) console.log("PASS " + name);
  else { failed += 1; console.log("FAIL " + name + (detail ? " :: " + detail : "")); }
}

function el(tag) {
  return {
    tag, text: "", children: [], className: "", href: "", hidden: false,
    classList: { toggle() { return false; }, contains() { return false; }, remove() {}, add() {} },
    set textContent(v) { this.text = String(v); },
    get textContent() { return this.text; },
    append(...xs) { this.children.push(...xs.flat()); },
    replaceChildren(...xs) { this.children = xs.flat(); },
    setAttribute() {},
    addEventListener() {},
  };
}
const header = el("p");
globalThis.document = {
  title: "",
  querySelector(sel) {
    if (sel === "#main" || sel === "#nav") return el(sel);
    if (sel === "#signed-in") return header;
    return el("p");
  },
  createElement: el,
};
// #/catalog keeps the draw on a screen this small fake DOM can render.
globalThis.location = { hash: "#/catalog", pathname: "/", assign() {} };
globalThis.history = { replaceState() {} };
globalThis.window = { addEventListener() {} };
globalThis.fetch = async (url) => {
  const path = String(url);
  if (path === "/api/nav") {
    return { status: 200, async text() { return JSON.stringify({ screens: ["catalog"], product_name: "Northwind", signed_in_as: "cashier_db", role: "Partner Admin" }); } };
  }
  if (path === "/api/screens/catalog") return { status: 200, async text() { return JSON.stringify({ screen: "catalog" }); } };
  return { status: 404, async text() { return "{}"; } };
};

const shell = await import("./shell.js");
await shell.started;
check("signed-in-uses-the-nav-payload", header.text === "Partner Admin" && header.hidden === false, header.text);
check("signed-in-shows-role-only", !header.text.includes("cashier_db") && !header.text.includes("Signed in as"), header.text);

if (!process.argv.includes("--child")) {
  const role = spawnSync("dotnet", ["run", "--project", "src/Admin.Api/Admin.Api.csproj", "--no-restore", "--", "--signed-in-check"], { cwd: repo, encoding: "utf8" });
  const roleOut = (role.stdout || "") + (role.stderr || "");
  check("nav-role-is-the-resolved-display-name", roleOut.includes("PASS nav-role-is-the-resolved-display-name"), roleOut.trim().split("\n").slice(-6).join(" | "));

  const src = readFileSync(shellFile, "utf8");
  const needle = "signedIn.textContent = roleBadgeLabel(navRole);";
  const mutated = src.replace(needle, 'signedIn.textContent = "Super Admin";');
  check("hardcoded-text-mutant-applied", mutated !== src);
  let childOut = "";
  try {
    writeFileSync(shellFile, mutated);
    const child = spawnSync(process.execPath, [fileURLToPath(import.meta.url), "--child"], { cwd: repo, encoding: "utf8" });
    childOut = (child.stdout || "") + (child.stderr || "");
  } finally {
    writeFileSync(shellFile, src);
  }
  check("mutant-hardcoded-signed-in-killed", childOut.includes("FAIL signed-in-uses-the-nav-payload"), childOut.trim().split("\n").slice(-6).join(" | "));
}

if (failed !== 0) process.exit(1);
