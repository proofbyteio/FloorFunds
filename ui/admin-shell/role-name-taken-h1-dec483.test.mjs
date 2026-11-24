// H-1 (carries out DEC-483): server builds name_taken from a role-table lookup, not ex.Detail.
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import test from "node:test";

const root = join(dirname(fileURLToPath(import.meta.url)), "..", "..");
const roles = readFileSync(join(root, "src", "Admin.Api", "LoginConfigApi.Roles.cs"), "utf8");
const copy = readFileSync(join(root, "src", "Admin.Api", "RoleNameTakenCopy.cs"), "utf8");

test("h1-throw-name-taken-looks-up-stored-name", () => {
  assert.match(roles, /ThrowNameTakenAsync/);
  assert.match(roles, /SELECT name FROM auth\.role WHERE lower\(name\) = lower\(\$1\)/);
  assert.match(roles, /ex\.SqlState == "22023" && ex\.MessageText == "name_taken"/);
  // Must not use redacted Detail for the user-visible name (comments may mention it).
  const code = roles
    .replace(/\/\*[\s\S]*?\*\//g, "")
    .replace(/(^|[^:])\/\/.*$/gm, "$1");
  assert.equal(/ex\.Detail/.test(code), false);
  assert.equal(/Include Error Detail/i.test(code), false);
});

test("h1-dec483-copy-template-unchanged", () => {
  assert.match(
    copy,
    /A role named \\"\{name\}\\" already exists\. Choose a different name\./,
  );
});
