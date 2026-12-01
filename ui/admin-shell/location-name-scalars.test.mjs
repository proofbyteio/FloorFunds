// F-24 / PQ-329. Location name length is counted in Unicode scalars, not UTF-16 units.
// Client (org-form-rules.mjs entityNameError): 2 to 100 scalars, owner sentence on failure.
// Server: LocationNameProbe still exercises the legacy ValidateCreate path at its 200-scalar
// bound (see the note in LocationNameProbe.cs); the product rule lives in OrgFormValidation.
import { spawnSync } from "node:child_process";
import { readFileSync, writeFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";

const repo = join(dirname(fileURLToPath(import.meta.url)), "..", "..");
const shellFile = join(repo, "ui/admin-shell/shell.js");
const rulesFile = join(repo, "ui/admin-shell/org-form-rules.mjs");
let failed = 0;
function check(name, ok, detail) {
  if (ok) console.log("PASS " + name);
  else { failed += 1; console.log("FAIL " + name + (detail ? " :: " + detail : "")); }
}

// U+10400 is a letter outside the BMP: one Unicode scalar, two UTF-16 code units.
// (An emoji would be refused by the name character rule before length matters.)
const astral = "\u{10400}";
const atLimit = astral.repeat(100);
const over = astral.repeat(101);
const tooLong = "Location name must be 2 to 100 characters.";
check("utf16-length-differs-from-scalars", atLimit.length === 200 && [...atLimit].length === 100);

function el() {
  return {
    text: "", children: [], hidden: false,
    set textContent(v) { this.text = String(v); },
    get textContent() { return this.text; },
    replaceChildren() {}, append() {}, setAttribute() {}, removeAttribute() {},
    addEventListener() {}, querySelector() { return null; },
  };
}
// No #main, so shell.js loads its exports without drawing a screen.
globalThis.document = {
  querySelector() { return null; },
  createElement() { return el(); },
};
globalThis.location = { hash: "#/home", pathname: "/", assign() {} };
globalThis.history = { replaceState() {} };
globalThis.window = { addEventListener() {} };
globalThis.fetch = async () => ({ status: 200, async text() { return JSON.stringify({ screens: [] }); } });

const shell = await import(pathToFileURL(shellFile).href + "?scalars=" + Date.now());
await shell.started.catch(() => {});
check("client-accepts-100-astral-scalars", shell.locationNameClientError(atLimit) === "", shell.locationNameClientError(atLimit));
check("client-rejects-101-astral-scalars", shell.locationNameClientError(over) === tooLong, shell.locationNameClientError(over));

const probe = spawnSync("dotnet", ["run", "--project", "src/Admin.Api/Admin.Api.csproj", "--no-restore", "--", "--name-required-check"], {
  cwd: repo, encoding: "utf8",
});
const out = (probe.stdout || "") + (probe.stderr || "");
check("server-accepts-200-astral-scalars", out.includes("PASS server-accepts-200-astral-scalars"), out.trim().split("\n").slice(-8).join(" | "));
check("server-rejects-201-astral-scalars", out.includes("PASS server-rejects-201-astral-scalars"), out.trim().split("\n").slice(-8).join(" | "));

// Mutant: revert the client scalar count to UTF-16 .length. 100 astral letters are then
// 200 units and wrongly refused, so the mutant is killed.
const src = readFileSync(rulesFile, "utf8");
const mutated = src.replace('return [...String(value ?? "")].length;', 'return String(value ?? "").length;');
check("utf16-mutant-applied", mutated !== src);
let mutErr = "";
try {
  writeFileSync(rulesFile, mutated);
  const mut = await import(pathToFileURL(rulesFile).href + "?mut=" + Date.now());
  mutErr = mut.entityNameError("location", atLimit);
} finally {
  writeFileSync(rulesFile, src);
}
check("mutant-client-utf16-length-killed", mutErr === tooLong, `err=${mutErr}`);

if (failed !== 0) process.exit(1);
