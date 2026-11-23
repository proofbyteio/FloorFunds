// DEC-452: Client Admin location UI is read-only (create / edit / activate / deactivate hidden).
import { readFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const root = dirname(fileURLToPath(import.meta.url));
let failed = 0;
function check(name, ok, detail) {
  if (ok) console.log("PASS " + name);
  else {
    failed += 1;
    console.log("FAIL " + name + (detail ? " :: " + detail : ""));
  }
}

const listSrc = readFileSync(join(root, "org-list.mjs"), "utf8");
const detailSrc = readFileSync(join(root, "org-detail.mjs"), "utf8");
const shellSrc = readFileSync(join(root, "shell.js"), "utf8");

check(
  "list-hides-create-for-client-admin",
  listSrc.includes('!(kind === "locations" && role === "Client Admin")'),
);
check(
  "detail-location-rights-sa-pa-only",
  detailSrc.includes("DEC-452")
    && /const ok = role === "Super Admin" \|\| role === "Partner Admin";\s*\n\s*return \{ canEdit: ok, canStatus: ok \};/.test(detailSrc),
);
check(
  "shell-denies-create-for-client-admin",
  shellSrc.includes("DEC-452")
    && /navRole === "Location Admin" \|\|\s*\n\s*navRole === "Client Admin"/.test(shellSrc),
);
check(
  "shell-nav-skips-create-for-client-admin",
  shellSrc.includes('navRole === "Client Admin" && item.need && String(item.need).startsWith("create_")'),
);
check(
  "detail-edit-gated-by-canEdit",
  detailSrc.includes('if (rights.canEdit && status === "active")'),
);
check(
  "detail-status-gated-by-canStatus",
  detailSrc.includes("if (rights.canStatus)"),
);
check(
  "list-create-button-gated-by-canCreate",
  listSrc.includes("if (canCreate) pageHead.append(primaryLink"),
);

if (failed) process.exit(1);
console.log("ca-location-readonly.test.mjs: ok");
