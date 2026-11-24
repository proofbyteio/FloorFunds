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
  const hits = api.split(sentence).length - 1;
  assert.ok(hits >= 2, `expected sentence at least twice (DEC-418 edit + DEC-509), got ${hits}`);
  assert.match(api, /DEC-509[\s\S]{0,900}Validation\(\[new\("client_id"/);
});

test("dec509-sa-not-exempt", () => {
  assert.match(api, /DEC-509[\s\S]{0,500}(not exempt|does not exempt SA)/i);
});
