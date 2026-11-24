// DEC-524/525: access_changed 401 → /signin?reason=access_changed + Handoff sentence.
import { readFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";

const repo = join(dirname(fileURLToPath(import.meta.url)), "..", "..");
let failed = 0;
function check(name, ok, detail) {
  if (ok) console.log("PASS " + name);
  else { failed += 1; console.log("FAIL " + name + (detail ? " :: " + detail : "")); }
}

const shellSrc = readFileSync(join(repo, "ui/admin-shell/shell.js"), "utf8");
const handoff = readFileSync(join(repo, "src/Login.StandIn/Handoff.cs"), "utf8");

check("shell-assigns-access-changed-reason",
  shellSrc.includes("access_changed") && shellSrc.includes("reason=access_changed"));
check("handoff-renders-access-changed-sentence",
  handoff.includes("Your access has changed. Sign in again to continue."));

function node() {
  return {
    text: "", children: [], className: "", href: "",
    set textContent(v) { this.text = String(v); },
    get textContent() { return this.text; },
    replaceChildren(...xs) { this.children = xs.flat(); },
    append(...xs) { this.children.push(...xs.flat()); },
    setAttribute() {}, addEventListener() {}, querySelector() { return null; },
  };
}
const main = node();
globalThis.document = {
  querySelector(sel) { return sel === "#main" ? main : null; },
  createElement() { return node(); },
};
globalThis.window = { addEventListener() {} };
globalThis.location = { assign(url) { this.went = url; }, went: "" };
globalThis.fetch = async () => ({
  status: 401,
  async text() { return JSON.stringify({ error: "access_changed" }); },
});

const shell = await import(pathToFileURL(join(repo, "ui/admin-shell/shell.js")).href + "?ac=" + Date.now());
await shell.api("/api/nav");
check("access-changed-goes-to-signin-reason", location.went === "/signin?reason=access_changed", `went=${location.went}`);

if (failed !== 0) process.exit(1);