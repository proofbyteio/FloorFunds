// DEC-520: hide the role badge on every Access denied (403) and Sign in required (401)
// page/state in the admin shell and llc. Badge still present on a normal page.
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { dirname, join } from "node:path";
import test from "node:test";
import { fileURLToPath } from "node:url";

const root = join(dirname(fileURLToPath(import.meta.url)), "..", "..");
const shellSrc = readFileSync(join(root, "ui", "admin-shell", "shell.js"), "utf8");
const llcSrc = readFileSync(join(root, "ui", "orgs", "js", "llc-page.mjs"), "utf8");

/** Strip // and /* * / comments so source matches ignore comment-only hits. */
function stripComments(s) {
  return s.replace(/\/\*[\s\S]*?\*\//g, "").replace(/(^|[^:])\/\/.*$/gm, "$1");
}

const shellCode = stripComments(shellSrc);
const llcCode = stripComments(llcSrc);

// ----- Inventory (file:line) of every 403 Access denied / 401 Sign in required state -----
// Asserted here so the list stays truthful against source.

/**
 * Every Access denied (403) / Sign in required (401) page/state (file:line at this tip):
 *
 * Shell — Access denied (403) → hideRoleBadge via denied() / noAssignment():
 * - ui/admin-shell/shell.js:306 denied() [h1 Access denied]
 * - ui/admin-shell/shell.js:317 noAssignment() [403 empty grant]
 * - ui/admin-shell/shell.js:333 Home locations 403 → noAssignment()
 * - ui/admin-shell/shell.js:451–458 create-location grant/role gates → denied()
 * - ui/admin-shell/shell.js:845–846 partner create/edit grant → denied()
 * - ui/admin-shell/shell.js:971 config probe 403 → denied()
 * - ui/admin-shell/shell.js:1040 catalog non-200 → denied()
 * - ui/admin-shell/shell.js:1056–1062 client create/edit gates / partners 403 → denied()
 * - ui/admin-shell/shell.js:1284 #/denied route → denied()
 * - ui/admin-shell/shell.js:1301 my_partner missing grant → denied()
 * - ui/admin-shell/shell.js:1310 my_client missing grant → denied()
 * - ui/admin-shell/shell.js:1332–1341 detail/create missing id → denied()
 * - ui/admin-shell/org-list.mjs:209–214 list grant / locations canOpen → denied()
 * - ui/admin-shell/org-list.mjs:265 list API 403 → denied()
 * - ui/admin-shell/org-detail.mjs:212 detail API 403 → denied()
 * - ui/admin-shell/roles-grid.mjs:429 list roles 403 → denied()
 * - ui/admin-shell/roles-grid.mjs:471 get permissions 403 → denied()
 * - ui/admin-shell/roles-grid.mjs:895 release-check 403 → denied()
 *
 * Shell — Sign in required (401) → hideRoleBadge via goSignIn():
 * - ui/admin-shell/shell.js:91 goSignIn() [DEC-520 hide]
 * - ui/admin-shell/shell.js:107 api() every 401 → goSignIn
 * - ui/admin-shell/shell.js:1250 draw() nav 401 (api already signed out)
 * - ui/admin-shell/org-list.mjs:264 list 401 (api already signed out)
 * - ui/admin-shell/org-detail.mjs:211 detail 401 (api already signed out)
 *
 * LLC — Access denied (403) / Sign in required (401) → hideChip():
 * - ui/orgs/js/llc-page.mjs:328 showReadError 403 load → hideChip
 * - ui/orgs/js/llc-page.mjs:339 applyErrors 401|403 → hideChip
 * - ui/orgs/js/llc-page.mjs:854 handleLimitsBlock create 401/403 → hideChip
 * - ui/orgs/js/llc-page.mjs:1078 start() create before access known → hideChip (UX N5)
 */
test("dec520-inventory-shell-access-denied-403", () => {
  assert.match(shellSrc, /function denied\(\) \{[\s\S]*?hideRoleBadge\(\);[\s\S]*?Access denied/);
  assert.match(shellSrc, /function noAssignment\(\) \{[\s\S]*?hideRoleBadge\(\);/);
  for (const f of [
    "ui/admin-shell/org-list.mjs",
    "ui/admin-shell/org-detail.mjs",
    "ui/admin-shell/roles-grid.mjs",
  ]) {
    const t = readFileSync(join(root, f), "utf8");
    assert.match(t, /denied\(\)/, f + " must call denied() on 403");
  }
});

test("dec520-inventory-shell-sign-in-required-401", () => {
  // goSignIn is the Sign in required (401) handoff; api() routes every 401 there.
  assert.match(shellSrc, /function goSignIn\([\s\S]*?hideRoleBadge\(\);/);
  assert.match(shellCode, /if \(res\.status === 401\) \{[\s\S]*?goSignIn/);
});

test("dec520-inventory-llc-401-403", () => {
  // Create limits 401/403 (handleLimitsBlock), load 403 (showReadError), applyErrors 401/403.
  assert.match(llcSrc, /DEC-520[\s\S]{0,200}hideChip\(\)/);
  assert.match(llcCode, /if \(r\.status === 401 \|\| r\.status === 403\) hideChip\(\)/);
  assert.match(llcCode, /if \(limitsAccessDenied\(lr\)[\s\S]*?hideChip\(\)/);
});

// ----- Behaviour: badge absent on 403 / 401; present on normal page -----

function makeSignedInDom(roleText) {
  const el = {
    textContent: roleText,
    hidden: false,
    querySelector() { return null; },
  };
  return {
    el,
    document: {
      querySelector(sel) {
        if (sel === "#signed-in") return el;
        return null;
      },
    },
  };
}

test("dec520-shell-hideRoleBadge-clears-and-hides", () => {
  // Extract and eval just hideRoleBadge against a fake document.
  const { el, document: doc } = makeSignedInDom("Partner Admin");
  const body = shellSrc.match(/function hideRoleBadge\(\) \{[\s\S]*?\n\}/)[0]
    .replace(/document\.querySelector/g, "doc.querySelector");
  const fn = new Function("doc", `${body}\nhideRoleBadge();`);
  fn(doc);
  assert.equal(el.textContent, "");
  assert.equal(el.hidden, true);
});

test("dec520-shell-denied-calls-hideRoleBadge", () => {
  assert.match(shellCode, /function denied\(\) \{[\s\S]*?hideRoleBadge\(\);[\s\S]*?h\("h1", "Access denied"\)/);
});

test("dec520-shell-goSignIn-calls-hideRoleBadge", () => {
  assert.match(shellCode, /function goSignIn\([\s\S]*?hideRoleBadge\(\);[\s\S]*?location\.assign/);
});

test("dec520-shell-normal-draw-shows-badge", () => {
  // Normal draw restores visibility and sets role text (not left hidden).
  // DEC-544 / DEC-536: badge paints roleBadgeLabel(navRole) ("Supervisor" for Location Admin).
  assert.match(
    shellCode,
    /signedIn\.hidden = false;[\s\S]*?signedIn\.textContent = roleBadgeLabel\(navRole\)/,
  );
});

test("dec520-llc-hideChip-on-403-showReadError", () => {
  assert.match(
    llcCode,
    /r\.status === 403[\s\S]*?hideChip\(\);[\s\S]*?load_forbidden/,
  );
});

test("dec520-llc-hideChip-on-401-applyErrors", () => {
  assert.match(llcCode, /if \(r\.status === 401 \|\| r\.status === 403\) hideChip\(\)/);
});

test("dec520-llc-normal-page-still-setChip", () => {
  // Normal success path still shows the chip (create after limits OK; edit after load OK).
  assert.match(llcCode, /setChip\(st\.kind, st\.route\.partnerId\)/);
  assert.match(llcCode, /setChip\(st\.kind, st\.view\.partner_id\)/);
  assert.match(llcSrc, /function setChip\([\s\S]*?show\(\$\("role-chip"\), true\)/);
});

test("dec520-no-copy-change", () => {
  // Access denied heading and session-ended 401 copy stay the same.
  assert.match(shellSrc, /h\("h1", "Access denied"\)/);
  assert.equal(
    readFileSync(join(root, "ui", "orgs", "js", "error-copy.mjs"), "utf8").includes(
      '401: { title: "Your session has ended.", text: "Sign in again, then try again." }',
    ),
    true,
  );
});
