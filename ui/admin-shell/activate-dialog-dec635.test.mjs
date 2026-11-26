// DEC-450 / DEC-635: Activate dialog body matches approved r5 matrix.html:669.
import { readFileSync } from "node:fs";
import { join, dirname } from "node:path";
import { fileURLToPath } from "node:url";

const here = dirname(fileURLToPath(import.meta.url));
const grid = readFileSync(join(here, "roles-grid.mjs"), "utf8");

let failed = 0;
function check(name, ok, detail) {
  if (ok) console.log("PASS " + name);
  else {
    failed += 1;
    console.log("FAIL " + name + (detail ? " :: " + detail : ""));
  }
}

const needle =
  "can be given to people again. It comes back with the screens it had when it was deactivated:";
check("dec635-activate-uses-when-not-before", grid.includes(needle));
check("dec635-activate-ends-no-one-has-it-yet",
  grid.includes(". No one has it yet."));
check("dec635-activate-builds-screen-list",
  /activateScreens/.test(grid)
  && /LEVEL_LABELS\[lvl\]/.test(grid)
  && /screenLabel\(s\.screen_key\)/.test(grid));
check("dec635-no-old-before-wording",
  !grid.includes("screens it had before it was deactivated."));

// Mutant: restore pre-r5 "before" wording without screen list / "No one has it yet."
{
  const mutant = grid.replace(
    /\$\{rName\} can be given to people again\. It comes back with the screens it had when it was deactivated: \$\{activateScreens\}\. No one has it yet\./,
    "${rName} can be given to people again. It comes back with the screens it had before it was deactivated.",
  );
  check("dec635-mutant-applied", mutant !== grid && mutant.includes("before it was deactivated"));
  const mutantOk =
    mutant.includes(needle)
    && mutant.includes(". No one has it yet.")
    && !mutant.includes("screens it had before it was deactivated.");
  check("dec635-mutant-caught", !mutantOk);
}

if (failed !== 0) process.exit(1);
