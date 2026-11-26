// DEC-450 / DEC-648..651: exact UI refusal strings for named role-save codes.
import { readFileSync } from "node:fs";
import { join, dirname } from "node:path";
import { fileURLToPath } from "node:url";

const here = dirname(fileURLToPath(import.meta.url));
const grid = readFileSync(join(here, "roles-grid.mjs"), "utf8");

let failed = 0;
function check(name, ok, detail) {
  if (ok) console.log("PASS " + name);
  else { failed += 1; console.log("FAIL " + name + (detail ? " :: " + detail : "")); }
}

check("ui-reason-length", grid.includes("Please enter a reason of at least 10 characters."));
check("ui-level-above-max", grid.includes("Please choose a valid permission level for every row."));
check("ui-stronger-than-pa", grid.includes("A role cannot have more access than Partner Admin."));

const mutant = grid
  .replace("Please enter a reason of at least 10 characters.", "Enter a reason of at least 10 characters.")
  .replace("A role cannot have more access than Partner Admin.", "would give more access than Partner Admin.");
check("dec648-ui-mutant-applied", mutant !== grid);
check("dec648-ui-mutant-caught",
  !(mutant.includes("Please enter a reason of at least 10 characters.")
    && mutant.includes("A role cannot have more access than Partner Admin.")));

if (failed !== 0) process.exit(1);
