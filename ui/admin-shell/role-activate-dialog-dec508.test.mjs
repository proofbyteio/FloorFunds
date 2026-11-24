// DEC-508: role Activate uses the same in-page dialog as Deactivate (no prompt).
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import test from "node:test";

const root = dirname(fileURLToPath(import.meta.url));
const ui = readFileSync(join(root, "roles-grid.mjs"), "utf8");

test("dec508-shared-active-confirm-dialog", () => {
  assert.match(ui, /function openRoleActiveConfirmDialog\(/);
  assert.match(ui, /openRoleActiveConfirmDialog\(\{/);
  assert.match(ui, /askReason: turningOn/);
  // UX-R2-3 / DEC-378: title includes the role name (Activate {Role}? / Deactivate {Role}?).
  assert.match(ui, /title: turningOn \? `Activate \$\{rName\}\?` : `Deactivate \$\{rName\}\?`/);
  assert.match(ui, /confirmLabel: turningOn \? "Activate role" : "Deactivate role"/);
  assert.equal(/\bReactivate\b/.test(ui), false);
});

test("dec508-no-browser-prompt-confirm-alert", () => {
  // Strip block/line comments so mention of prompt() in docs does not count as a call.
  const code = ui
    .replace(/\/\*[\s\S]*?\*\//g, "")
    .replace(/(^|[^:])\/\/.*$/gm, "$1");
  assert.equal(/\bprompt\s*\(/.test(code), false);
  assert.equal(/\bconfirm\s*\(/.test(code), false);
  assert.equal(/\balert\s*\(/.test(code), false);
});

test("dec508-activate-still-posts-reason-deactivate-empty", () => {
  // Activate asks for reason in the dialog; Deactivate keeps reason "".
  assert.match(ui, /askReason: turningOn/);
  assert.match(ui, /body: JSON\.stringify\(\{ version, active: turningOn, reason: why \}\)/);
});
