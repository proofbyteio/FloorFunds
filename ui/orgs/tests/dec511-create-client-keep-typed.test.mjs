// DEC-511: Create location — changing client keeps typed values; no auto-replace; Copy still works.
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import test from "node:test";

const root = join(dirname(fileURLToPath(import.meta.url)), "..");
const page = readFileSync(join(root, "js", "llc-page.mjs"), "utf8");

/** Extract the onCreateClientChange function body for assertions. */
function onCreateClientChangeBody() {
  const m = page.match(/async function onCreateClientChange\(\) \{([\s\S]*?)\n\}/);
  assert.ok(m, "onCreateClientChange not found");
  return m[1];
}

test("dec511-no-auto-replace-on-client-change", () => {
  const body = onCreateClientChangeBody()
    .replace(/\/\*[\s\S]*?\*\//g, "")
    .replace(/(^|[^:])\/\/.*$/gm, "$1");
  assert.equal(body.includes("clearCreateContact("), false);
  assert.equal(body.includes("fillCreateAddressFromClient("), false);
  assert.equal(body.includes("fillCreateTimeZones("), false);
  assert.equal(body.includes("Address filled from the selected client"), false);
  assert.match(body, /st\.createClient = clientRes\.body/);
});

test("dec511-copy-from-client-still-present", () => {
  assert.match(page, /async function copyContactFromClient\(/);
  assert.match(page, /btn-copy-client/);
  assert.match(page, /Copied .* from the client/);
});

test("dec511-no-r3-6-held-status-line", () => {
  assert.equal(page.includes("R3-6 held"), false);
  assert.equal(
    page.includes("Address filled from the selected client. Phone, email, and time zone were cleared."),
    false,
  );
});
