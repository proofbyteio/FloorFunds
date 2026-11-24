// DEC-597/598/599/601/602: roles-grid user-visible string updates (source scan).
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import test from "node:test";

const root = dirname(fileURLToPath(import.meta.url));
const ui = readFileSync(join(root, "roles-grid.mjs"), "utf8");

test("dec597-built-in-role-note", () => {
  assert.match(ui, /is a built-in role: you can set its access here, but it can't be renamed or deactivated/);
});

test("dec598-held-role-note", () => {
  assert.match(ui, /You hold \$\{roleName\}, so you can't change its access, rename it or deactivate it/);
});

test("dec599-deactivated-role-note", () => {
  assert.match(ui, /is deactivated\. It can't be given to anyone, and its screens below are read-only/);
});

test("dec601-couldnt-load-roles", () => {
  assert.match(ui, /Couldn't load roles\./);
  assert.match(ui, /roles-grid__retry[\s\S]*Try again[\s\S]*showRolesGrid\(opts\)/);
});

test("dec602-couldnt-load-role", () => {
  assert.match(ui, /Couldn't load \$\{roleLabel\}\./);
});

test("dec600-607-unchanged-no-one-holds", () => {
  assert.match(ui, /No one holds this role\./);
});

test("ux-r2-3-deactivate-dec378-body", () => {
  assert.match(ui, /No one has this role\. After you deactivate it/);
  assert.doesNotMatch(ui, /People keep the role until you move them/);
  assert.match(ui, /confirmDanger: !turningOn/);
});