// DEC-478: roles-grid button labels (owner-approved UX wording).
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import test from "node:test";

const root = dirname(fileURLToPath(import.meta.url));
const ui = readFileSync(join(root, "roles-grid.mjs"), "utf8");

const LABELS = [
  "Save changes",
  "Discard",
  "+ New role",
  "Rename role",
  "Deactivate role",
  "Activate role",
];

test("dec478-button-labels-present", () => {
  for (const label of LABELS) {
    assert.match(ui, new RegExp(label.replace(/[.*+?^${}()|[\]\\]/g, "\\$&")));
  }
});

test("dec478-no-old-save-levels-or-reactivate", () => {
  assert.equal(ui.includes("Save levels"), false);
  assert.equal(/\bReactivate\b/.test(ui), false);
});

test("dec478-no-short-legacy-button-literals", () => {
  assert.equal(ui.includes('text: "New custom role"'), false);
  assert.equal(ui.includes('text: "Rename"'), false);
  assert.equal(ui.includes('text: "Deactivate"'), false);
  assert.equal(ui.includes('text: "Activate"'), false);
  assert.equal(ui.includes('textContent = "Save levels"'), false);
  assert.equal(ui.includes('textContent = "Save changes"'), true);
  assert.equal(ui.includes('text: "+ New role"'), true);
  assert.equal(ui.includes('text: "Rename role"'), true);
  assert.equal(ui.includes('text: active ? "Deactivate role" : "Activate role"'), true);
});
