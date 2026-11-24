// DEC-507: role holders count wording — "1 person" / "N people".
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import test from "node:test";
import { roleRefusalMessage } from "./roles-grid.mjs";

const root = dirname(fileURLToPath(import.meta.url));
const ui = readFileSync(join(root, "roles-grid.mjs"), "utf8");

test("dec507-refusal-one-person", () => {
  const msg = roleRefusalMessage("has_holders", { roleName: "Auditor", holderCount: 1 });
  assert.match(msg, /1 person still have this role/);
  assert.equal(msg.includes("1 people"), false);
});

test("dec507-refusal-n-people", () => {
  for (const n of [2, 5]) {
    const msg = roleRefusalMessage("has_holders", { roleName: "Auditor", holderCount: n });
    assert.match(msg, new RegExp(`${n} people still have this role`));
    assert.equal(msg.includes("1 person"), false);
  }
});

test("dec507-dialog-source-uses-person-people", () => {
  assert.match(ui, /n === 1 \? "1 person" : n \+ " people"/);
  assert.match(ui, /No one holds this role\./);
  // Zero case in the holders panel is not "0 people".
  assert.equal(/0 people still have this role/.test(ui), false);
});
