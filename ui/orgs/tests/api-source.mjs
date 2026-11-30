// Source text of the Admin API handlers for the source-gate tests (the JS twin of Dec444.Checks/ApiSource.cs).
// The handlers live in LoginConfigApi.cs plus the LoginConfigApi.*.cs partial files (roles are in LoginConfigApi.Roles.cs).
// Returned with LF line endings, so a test passes the same on a CRLF checkout (core.autocrlf=true) as on an LF one.
import { readdirSync, readFileSync } from "node:fs";
import { join } from "node:path";

const lf = (path) => readFileSync(path, "utf8").replace(/\r\n/g, "\n");

/** LoginConfigApi.cs followed by every other LoginConfigApi.*.cs partial except the roles one, sorted by name. */
export function handlersSource(repoRoot) {
  const dir = join(repoRoot, "src", "Admin.Api");
  const partials = readdirSync(dir)
    .filter((f) => /^LoginConfigApi\..+\.cs$/.test(f) && f !== "LoginConfigApi.Roles.cs")
    .sort();
  return ["LoginConfigApi.cs", ...partials].map((f) => lf(join(dir, f))).join("\n");
}

/** LoginConfigApi.Roles.cs */
export function rolesSource(repoRoot) {
  return lf(join(repoRoot, "src", "Admin.Api", "LoginConfigApi.Roles.cs"));
}
