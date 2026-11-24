// DEC-547 / DEC-550 / DEC-567: "View only" chip + info banner on read-only screens.
// Round-added file (e48bcb1) — extend here for DEC-567 / L2 pins. Do not edit older tests.
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { dirname, join } from "node:path";
import test from "node:test";
import { fileURLToPath } from "node:url";

const here = dirname(fileURLToPath(import.meta.url));
const shellSrc = readFileSync(join(here, "shell.js"), "utf8");
const shellCss = readFileSync(join(here, "shell.css"), "utf8");
const indexHtml = readFileSync(join(here, "index.html"), "utf8");
const detailSrc = readFileSync(join(here, "org-detail.mjs"), "utf8");
const listSrc = readFileSync(join(here, "org-list.mjs"), "utf8");
const llcSrc = readFileSync(join(here, "..", "orgs", "js", "llc-page.mjs"), "utf8");

function stripComments(s) {
  return s.replace(/\/\*[\s\S]*?\*\//g, "").replace(/(^|[^:])\/\/.*$/gm, "$1");
}
const shellCode = stripComments(shellSrc);
const detailCode = stripComments(detailSrc);
const listCode = stripComments(listSrc);

const CHIP_TEXT = "View only";
const BANNER_TEXT = "You can view this setting but not change it.";

test("dec547-chip-element-in-shell-header", () => {
  assert.match(indexHtml, /id="view-only-chip"/);
  assert.match(indexHtml, /id="signed-in"/);
  // Chip is a SEPARATE element next to the role badge, exact text.
  assert.match(
    indexHtml,
    /id="signed-in"><\/p>\s*<span class="chip shell__view-only" id="view-only-chip" hidden>View only<\/span>/,
  );
});

test("dec547-role-badge-still-roleBadgeLabel", () => {
  // DEC-536 unchanged: #signed-in stays roleBadgeLabel(navRole).
  assert.match(
    shellCode,
    /signedIn\.textContent = roleBadgeLabel\(navRole\)/,
  );
  assert.ok(
    !/signedIn\.textContent = ["']View only["']/.test(shellCode),
    "must not overwrite role badge with View only",
  );
  assert.match(
    shellSrc,
    /function roleBadgeLabel\(role\) \{[\s\S]*?if \(role === "Location Admin"\) return "Supervisor"/,
  );
});

test("dec547-setViewOnlyChrome-exact-chip-text", () => {
  assert.match(
    shellCode,
    /function setViewOnlyChrome\(on\) \{[\s\S]*?chip\.textContent = "View only"/,
  );
  assert.match(shellCode, /querySelector\("#view-only-chip"\)/);
});

test("dec547-banner-exact-copy", () => {
  assert.match(detailCode, new RegExp(`"${BANNER_TEXT.replace(/[.*+?^${}()|[\]\\]/g, "\\$&")}"`));
  assert.match(listCode, new RegExp(`"${BANNER_TEXT.replace(/[.*+?^${}()|[\]\\]/g, "\\$&")}"`));
  assert.match(detailCode, /id = "banner-view-only"/);
  assert.match(listCode, /id = "banner-view-only"/);
});

test("dec547-present-on-location-detail-level-gated", () => {
  // DEC-567: location detail uses Locations Edit wire (create_location), never role alone.
  const detailFn =
    detailCode.match(/function isViewOnlyDetail\(kind, role, navSelf, grant = \[\]\) \{[\s\S]*?\n\}/)?.[0] ||
    detailCode.match(/function isViewOnlyDetail\([\s\S]*?\n\}/)?.[0] ||
    "";
  assert.ok(detailFn, "isViewOnlyDetail missing");
  assert.match(detailFn, /kind === "location"/);
  assert.match(detailFn, /!grant\.includes\("create_location"\)/);
  assert.ok(
    !/kind === "location"[\s\S]*?role === "Client Admin" \|\| role === "Location Admin"/.test(detailFn),
    "location detail must not gate View only on CA/LA role alone",
  );
  assert.match(detailCode, /ctx\.setViewOnlyChrome\?\.\(viewOnly\)/);
  assert.match(detailCode, /if \(viewOnly\) main\.append\(viewOnlyInfoBanner\(\)\)/);
  assert.match(detailCode, /isViewOnlyDetail\(kind, role, navSelf, grant\)/);
  assert.match(
    shellCode,
    /showOrgDetail\(\{[\s\S]*?grant,[\s\S]*?setViewOnlyChrome/,
  );
});

test("dec547-present-on-locations-list-for-ca-and-supervisor", () => {
  assert.match(
    listCode,
    /function isViewOnlyList\(kind, role\) \{[\s\S]*?kind === "locations" && \(role === "Client Admin" \|\| role === "Location Admin"\)/,
  );
  assert.match(listCode, /ctx\.setViewOnlyChrome\?\.\(viewOnly\)/);
  assert.match(listCode, /if \(viewOnly\) root\.append\(viewOnlyInfoBanner\(\)\)/);
});

test("dec547-present-on-ca-client-detail-including-clients-id", () => {
  // DEC-547 L2: CA #/clients/<id> (navSelf false) as well as #/my-client.
  const detailFn =
    detailCode.match(/function isViewOnlyDetail\([\s\S]*?\n\}/)?.[0] || "";
  assert.match(detailFn, /kind === "client" && role === "Client Admin"/);
  assert.ok(
    !/kind === "client" && navSelf && role === "Client Admin"/.test(detailFn),
    "must not require navSelf for CA client View only",
  );
  // Supervisor / Location Admin must not get View only on client pages.
  assert.ok(
    !/kind === "client"[\s\S]*?Location Admin/.test(detailFn),
  );
});

test("dec547-absent-for-sa-pa", () => {
  // List stays CA / Location Admin only. Location detail is level/wire (create_location), not role.
  const detailFn = detailCode.match(/function isViewOnlyDetail\([\s\S]*?\n\}/)?.[0] || "";
  const listFn = listCode.match(/function isViewOnlyList\(kind, role\) \{[\s\S]*?\n\}/)?.[0] || "";
  assert.ok(detailFn, "isViewOnlyDetail missing");
  assert.ok(listFn, "isViewOnlyList missing");
  assert.ok(!detailFn.includes("Super Admin"), "SA must not be in view-only detail gate");
  assert.ok(!detailFn.includes("Partner Admin"), "PA must not be in view-only detail gate");
  assert.ok(!listFn.includes("Super Admin"), "SA must not be in view-only list gate");
  assert.ok(!listFn.includes("Partner Admin"), "PA must not be in view-only list gate");
});

test("dec567-location-edit-wire-hides-chip-and-banner-together", () => {
  // Chip and banner share viewOnly; both off when create_location present, both on when absent.
  const detailFn = detailCode.match(/function isViewOnlyDetail\([\s\S]*?\n\}/)?.[0] || "";
  assert.match(detailFn, /return !grant\.includes\("create_location"\)/);
  assert.match(detailCode, /const viewOnly = isViewOnlyDetail\(kind, role, navSelf, grant\)/);
  assert.match(detailCode, /ctx\.setViewOnlyChrome\?\.\(viewOnly\)/);
  assert.match(detailCode, /if \(viewOnly\) main\.append\(viewOnlyInfoBanner\(\)\)/);
});

test("dec568-mobile-still-hides-view-only-chip", () => {
  // DEC-568: chip stays hidden on mobile (CSS); do not change that.
  assert.match(
    shellCss,
    /\.shell__signed-in \{ display: none; \}[\s\S]*?\.shell__view-only \{ display: none; \}/,
  );
});

test("dec547-absent-on-401-403-access-denied", () => {
  // Chip cleared with role badge on every Access denied / 401 path (DEC-520 family).
  assert.match(
    shellCode,
    /function hideRoleBadge\(\) \{[\s\S]*?#view-only-chip[\s\S]*?chip\.hidden = true/,
  );
  assert.match(shellCode, /function denied\(\) \{[\s\S]*?hideRoleBadge\(\);/);
  assert.match(shellCode, /function goSignIn\([\s\S]*?hideRoleBadge\(\);/);
  assert.match(shellCode, /function noAssignment\(\) \{[\s\S]*?hideRoleBadge\(\);/);
  assert.match(
    shellCode,
    /function deniedClientAdminLocation\([\s\S]*?hideRoleBadge\(\);/,
  );
});

test("dec547-draw-defaults-chip-off", () => {
  // Leaving an in-scope screen clears the chip before the next screen decides.
  assert.match(
    shellCode,
    /signedIn\.textContent = roleBadgeLabel\(navRole\)[\s\S]*?setViewOnlyChrome\(false\)/,
  );
});

test("dec547-does-not-touch-llc-orgV-chip", () => {
  // Do not change location sign-in View only (org:V) chip.
  assert.match(llcSrc, /View only \(org:V\)/);
  assert.ok(
    !shellSrc.includes("View only (org:V)"),
    "admin shell must not adopt the org:V chip label",
  );
  assert.equal(CHIP_TEXT, "View only");
});

test("dec547-shell-css-places-chip-next-to-badge", () => {
  assert.match(shellCss, /\.shell__view-only/);
  // Mobile: hide with the role badge (DEC-312 / DEC-341 family).
  assert.match(shellCss, /\.shell__signed-in \{ display: none; \}[\s\S]*?\.shell__view-only \{ display: none; \}/);
});
