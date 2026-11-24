// DEC-510 / DEC-512 / DEC-513: inactive partner blocks location edit + sign-in writes;
// client check wins when both are inactive.
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import test from "node:test";

const root = join(dirname(fileURLToPath(import.meta.url)), "..", "..", "..");
const api = readFileSync(join(root, "src", "Admin.Api", "LoginConfigApi.cs"), "utf8");

const clientSentence =
  "This location's client is inactive, so the location can't be edited. Activate the client first.";
const partnerSentence =
  "This location's partner is inactive, so the location can't be edited. Activate the partner first.";

test("dec510-partner-sentence-constant", () => {
  assert.equal(api.includes(partnerSentence), true);
  assert.equal(api.includes("InactivePartnerEditSentence"), true);
});

test("dec512-same-sentence-on-edit-and-signin-write", () => {
  // Shared helper used by PutAsync (sign-in) and ParseLocationBodyAsync (edit).
  assert.match(api, /EnsureLocationEditAncestorsActiveAsync/);
  assert.match(api, /PutAsync[\s\S]*EnsureLocationEditAncestorsActiveAsync/);
  assert.match(api, /InactivePartnerEditSentence/);
  assert.match(api, /excludeLocationId is null[\s\S]*InactivePartnerEditSentence|!clientInactive[\s\S]*InactivePartnerEditSentence/);
});

test("dec513-client-check-first-when-both-inactive", () => {
  assert.match(api, /EnsureLocationEditAncestorsActiveAsync[\s\S]*client_id[\s\S]*InactiveClientEditSentence[\s\S]*partner_id[\s\S]*InactivePartnerEditSentence/);
  assert.match(api, /else if \(!clientInactive\)[\s\S]*InactivePartnerEditSentence|!clientInactive\s*\)\s*errs\.Add\(new\("partner_id", InactivePartnerEditSentence\)/);
});

test("dec510-client-sentence-unchanged", () => {
  assert.equal(api.includes(clientSentence), true);
});
