// DEC-668: e2e.mjs PA chip expectations — Partner Admin / Partner Admin: {name}, never raw id / #role-chip-partner.
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { join, dirname } from "node:path";
import { fileURLToPath } from "node:url";
import test from "node:test";

const e2e = readFileSync(join(dirname(fileURLToPath(import.meta.url)), "../tests/e2e.mjs"), "utf8");
const lines = e2e.split("\n");
// 1-based lines 154 and 1021
const L154 = lines[153];
const L1021 = lines[1020];

test("dec668-line-154-no-raw-id-or-partner-span", () => {
  assert.match(L154, /Partner Admin/);
  assert.equal(L154.includes("`Partner Admin: ${H.partner_a}`"), false);
  assert.equal(L154.includes("#role-chip-partner"), false);
  assert.match(L154, /DEC-668/);
});

test("dec668-line-1021-no-raw-id-or-partner-span", () => {
  assert.match(L1021, /Partner Admin/);
  assert.equal(L1021.includes("`Partner Admin: ${H.partner_a}`"), false);
  assert.equal(L1021.includes("#role-chip-partner"), false);
  assert.match(L1021, /DEC-668/);
});
