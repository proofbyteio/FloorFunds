// DEC-450 / DEC-625 / DEC-626: Partner Admin chip never shows the raw partner id.
import { readFileSync } from "node:fs";
import { join, dirname } from "node:path";
import { fileURLToPath } from "node:url";

const here = dirname(fileURLToPath(import.meta.url));
const src = readFileSync(join(here, "llc-page.mjs"), "utf8");

let failed = 0;
function check(name, ok, detail) {
  if (ok) console.log("PASS " + name);
  else {
    failed += 1;
    console.log("FAIL " + name + (detail ? " :: " + detail : ""));
  }
}

function noRawIdInSetChip(text) {
  // Inside setChip's partner branch: must not assign partnerId to visible chip text.
  const m = text.match(/function setChip\([\s\S]*?\n\}/);
  if (!m) return false;
  const body = m[0];
  if (/id\.textContent\s*=\s*partnerId/.test(body)) return false;
  if (/textContent\s*=\s*partnerId/.test(body)) return false;
  if (!/kind === "partner"/.test(body)) return false;
  return /text\(el, t\)/.test(body) || /textContent\s*=\s*t\b/.test(body);
}

check("dec625-setchip-no-raw-partner-id", noRawIdInSetChip(src));
check(
  "dec625-fill-uses-partner-admin-name-prefix",
  src.includes("Partner Admin: ${r.body.name}")
    || src.includes("Partner Admin: ${r.body?.name}"),
);
check(
  "dec626-fail-keeps-partner-admin-comment",
  /leave exactly "Partner Admin"/.test(src),
);

// Mutant: restore raw-id textContent assignment — product check must catch it.
{
  const mutant = src.replace(
    /if \(kind === "partner"\) \{[\s\S]*?\} else text\(el, t\);/,
    `if (kind === "partner") {
    const id = document.createElement("span"); id.className = "mono"; id.id = "role-chip-partner";
    id.textContent = partnerId ?? "";
    id.title = partnerId ?? "";
    el.replaceChildren(document.createTextNode(\`\${t}: \`), id);
    void fillPartnerChipName(partnerId, id);
  } else text(el, t);`,
  );
  check("dec625-mutant-applied", mutant !== src && /id\.textContent\s*=\s*partnerId/.test(mutant));
  check("dec625-mutant-caught", !noRawIdInSetChip(mutant));
}

if (failed !== 0) process.exit(1);
