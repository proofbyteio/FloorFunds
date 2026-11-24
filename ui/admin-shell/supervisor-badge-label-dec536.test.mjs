// DEC-536: header / role badge shows "Supervisor"; internal navRole stays "Location Admin".
// New file only — do not edit SignedInCopy, navRole comparisons, or existing tests (DEC-263).
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { dirname, join } from "node:path";
import test from "node:test";
import { fileURLToPath } from "node:url";

const here = dirname(fileURLToPath(import.meta.url));
const shellSrc = readFileSync(join(here, "shell.js"), "utf8");
const signedInCopy = readFileSync(
  join(here, "..", "..", "src", "Admin.Api", "SignedInCopy.cs"),
  "utf8",
);

function stripComments(s) {
  return s.replace(/\/\*[\s\S]*?\*\//g, "").replace(/(^|[^:])\/\/.*$/gm, "$1");
}
const shellCode = stripComments(shellSrc);

function loadRoleBadgeLabel() {
  const m = shellSrc.match(/function roleBadgeLabel\(role\) \{[\s\S]*?\n\}/);
  assert.ok(m, "roleBadgeLabel missing");
  return new Function(`${m[0]}; return roleBadgeLabel;`)();
}

test("dec536-signedInCopy-unchanged", () => {
  assert.match(
    signedInCopy,
    /BuiltInRole\.LocationAdmin\s*=>\s*"Location Admin"/,
  );
});

test("dec536-navRole-comparisons-unchanged", () => {
  const hits = shellSrc.match(/navRole === "Location Admin"/g) || [];
  assert.ok(hits.length >= 3, `expected navRole === "Location Admin" gates, got ${hits.length}`);
  assert.match(shellCode, /role === "Location Admin"/);
});

test("dec536-badge-render-uses-roleBadgeLabel", () => {
  assert.match(
    shellCode,
    /signedIn\.textContent = roleBadgeLabel\(navRole\)/,
  );
  assert.ok(
    !/signedIn\.textContent = navRole\s*\|\|/.test(shellCode),
    "must not paint raw navRole into the badge",
  );
});

test("dec536-supervisor-badge-shows-Supervisor", () => {
  const label = loadRoleBadgeLabel();
  assert.equal(label("Location Admin"), "Supervisor");
});

test("dec536-internal-value-unchanged-for-logic", () => {
  // The helper maps display only; callers keep comparing against "Location Admin".
  const label = loadRoleBadgeLabel();
  assert.equal(label("Location Admin"), "Supervisor");
  assert.notEqual(label("Location Admin"), "Location Admin");
  assert.match(shellSrc, /navRole = typeof me\.body\?\.role === "string" \? me\.body\.role : ""/);
});

test("dec536-other-role-labels-unchanged", () => {
  const label = loadRoleBadgeLabel();
  assert.equal(label("Super Admin"), "Super Admin");
  assert.equal(label("Partner Admin"), "Partner Admin");
  assert.equal(label("Client Admin"), "Client Admin");
  assert.equal(label(""), "");
  assert.equal(label(undefined), "");
});
