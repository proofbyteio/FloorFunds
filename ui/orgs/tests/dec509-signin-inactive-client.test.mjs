// DEC-509: location sign-in settings writes blocked when client is inactive (source gate).
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import test from "node:test";

const root = join(dirname(fileURLToPath(import.meta.url)), "..", "..", "..");
const api = readFileSync(join(root, "src", "Admin.Api", "LoginConfigApi.cs"), "utf8");
const sentence =
  "This location's client is inactive, so the location can't be edited. Activate the client first.";

test("dec509-put-login-config-lists-and-gates", () => {
  // Endpoint: PUT /api/orgs/locations/{id}/login-config → PutAsync
  assert.match(api, /public Task<IResult> PutAsync\(/);
  assert.match(api, /DEC-509/);
  assert.equal(api.includes(sentence), true);
});

test("dec509-same-422-client_id-sentence-as-dec418", () => {
  // Shared const (DEC-476/418) used by EnsureLocationEditAncestorsActiveAsync for both
  // location edit and DEC-509 sign-in writes — one literal, two call sites.
  assert.match(api, /const string InactiveClientEditSentence\s*=\s*"This location's client is inactive/);
  assert.match(api, /EnsureLocationEditAncestorsActiveAsync/);
  const calls = api.split("EnsureLocationEditAncestorsActiveAsync").length - 1;
  assert.ok(calls >= 2, `expected helper used at least twice (edit + sign-in), got ${calls}`);
  assert.match(api, /DEC-509[\s\S]{0,900}EnsureLocationEditAncestorsActiveAsync|EnsureLocationEditAncestorsActiveAsync[\s\S]{0,400}PutAsync|PutAsync[\s\S]{0,1200}EnsureLocationEditAncestorsActiveAsync/);
});

test("dec509-sa-not-exempt", () => {
  assert.match(api, /Super Admin is not exempt/);
});
