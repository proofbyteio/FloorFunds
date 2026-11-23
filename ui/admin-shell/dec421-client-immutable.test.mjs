// DEC-421 / DEC-457: client is locked on location edit (UI).
// Asserts shell.js sets clientReadOnly when editing, and location-form honors clientReadOnly.
import { readFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const here = dirname(fileURLToPath(import.meta.url));
let failed = 0;
function check(name, ok, detail) {
  if (ok) console.log("PASS " + name);
  else {
    failed += 1;
    console.log("FAIL " + name + (detail ? " :: " + detail : ""));
  }
}

const shell = readFileSync(join(here, "shell.js"), "utf8");
const form = readFileSync(join(here, "location-form.mjs"), "utf8");

check(
  "shell-sets-clientReadOnly-when-editing",
  /let\s+clientReadOnly\s*=\s*editing\s*\|\|/.test(shell),
  "expected `let clientReadOnly = editing || …` in shell.js",
);

check(
  "shell-passes-clientReadOnly-to-location-form",
  /clientReadOnly\s*,/.test(shell) && shell.includes("appendLocationFields"),
  "expected clientReadOnly passed into appendLocationFields",
);

check(
  "location-form-accepts-clientReadOnly",
  /clientReadOnly\s*=\s*false/.test(form) || /clientReadOnly\?:/.test(form),
  "expected clientReadOnly option in location-form.mjs",
);

check(
  "location-form-hides-client-when-readOnly",
  form.includes("if (clientReadOnly)") && form.includes("clientSelect.hidden = true"),
  "expected client select hidden when clientReadOnly",
);

if (failed) process.exit(1);
console.log("ALL PASS (" + (4 - failed) + " checks)");
