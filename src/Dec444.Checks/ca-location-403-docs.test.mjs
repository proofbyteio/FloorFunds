// DEC-452 / DEC-455: documentation test — CA location write 403 gates stay in LoginConfigApi.
import { readdirSync, readFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const repo = join(dirname(fileURLToPath(import.meta.url)), "..", "..");
let failed = 0;
function check(name, ok, detail) {
  if (ok) console.log("PASS " + name);
  else {
    failed += 1;
    console.log("FAIL " + name + (detail ? " :: " + detail : ""));
  }
}

// Core handlers = LoginConfigApi.cs plus any other LoginConfigApi.*.cs partial except the roles one, with LF line endings.
const apiDir = join(repo, "src/Admin.Api");
const api = [
  "LoginConfigApi.cs",
  ...readdirSync(apiDir)
    .filter((f) => /^LoginConfigApi\..+\.cs$/.test(f) && f !== "LoginConfigApi.Roles.cs")
    .sort(),
]
  .map((f) => readFileSync(join(apiDir, f), "utf8").replace(/\r\n/g, "\n"))
  .join("\n");
const host = readFileSync(join(repo, "src/Admin.Api/AdminApiHost.cs"), "utf8");

check(
  "may-manage-locations-still-includes-client-admin",
  /public bool MayManageLocations\s*=>\s*IsAdmin\s*\|\|\s*IsClientAdmin\s*;/.test(api),
);

function methodSlice(name, window = 1400) {
  const re = new RegExp(`public Task<IResult> ${name}\\(`);
  const m = re.exec(api);
  if (!m) return "";
  return api.slice(m.index, m.index + window);
}

// DEC-573: PostAsync Err(403) moved past 1400 chars after DEC-562 level_denied inserts.
const post = methodSlice("PostAsync", 2000);
check("post-location-403-when-not-is-admin",
  post.includes("IsLocationAdmin || !who.IsAdmin") && post.includes("Err(403"));

const putLoc = methodSlice("PutOrgLocationAsync");
check("put-org-location-403-when-not-is-admin",
  putLoc.includes("!who.IsAdmin") && putLoc.includes("Err(403"));

const putCfg = methodSlice("PutAsync");
check("put-login-config-403-when-not-is-admin",
  putCfg.includes("!who.IsAdmin || !who.Grant.LoginMethodWrite") && putCfg.includes("Err(403"));

const deact = methodSlice("DeactivateLocationAsync");
check("deactivate-location-403-when-not-is-admin",
  deact.includes("!who.IsAdmin") && deact.includes("Err(403"));

const act = methodSlice("ActivateLocationAsync");
check("activate-location-403-when-not-is-admin",
  act.includes("!who.IsAdmin") && act.includes("Err(403"));

check("host-maps-post-locations", host.includes('MapPost("/api/orgs/locations"'));
check("host-maps-put-org-location", host.includes('MapPut("/api/orgs/locations/{location_id}"'));
check("host-maps-put-login-config", host.includes('MapPut("/api/orgs/locations/{location_id}/login-config"'));
check("host-maps-post-deactivate-location", host.includes('MapPost("/api/orgs/locations/{location_id}/deactivate"'));
check("host-maps-post-activate-location", host.includes('MapPost("/api/orgs/locations/{location_id}/activate"'));

if (failed) process.exit(1);
console.log("ca-location-403-docs.test.mjs: ok");
