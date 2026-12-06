// Users (#/users) and Edit user (#/users/{id}/edit): the parts that decide without the server.
// What the server allows is checked against a running stack; see docs/local-run.md.
import { ROLE_LABELS, displayName, listedRolesFor, statusCopy, usersQuery } from "./users.mjs";

let failed = 0;
function check(name, ok, detail) {
  if (ok) console.log("PASS " + name);
  else { failed += 1; console.log("FAIL " + name + (detail ? " :: " + detail : "")); }
}

check("super-admin-sees-every-kind", listedRolesFor("Super Admin").join() === "super_admin,partner_admin,client_admin,supervisor");
check("partner-admin-sees-the-kinds-below", listedRolesFor("Partner Admin").join() === "client_admin,supervisor");
check("client-admin-sees-location-users", listedRolesFor("Client Admin").join() === "supervisor");
check("nobody-else-sees-the-list", listedRolesFor("Location Admin").length === 0 && listedRolesFor("").length === 0);
check("every-listed-kind-has-a-label", listedRolesFor("Super Admin").every((r) => typeof ROLE_LABELS[r] === "string" && ROLE_LABELS[r].length > 0));

check("no-filters-no-query", usersQuery({ client_id: "", location_id: "", role: "", status: "" }) === "");
check("filters-become-the-query",
  usersQuery({ client_id: "c-1", location_id: "", role: "supervisor", status: "inactive" }) === "?client_id=c-1&role=supervisor&status=inactive",
  usersQuery({ client_id: "c-1", location_id: "", role: "supervisor", status: "inactive" }));
check("unknown-filter-keys-are-dropped", usersQuery({ role: "client_admin", q: "x" }) === "?role=client_admin");

check("name-is-first-and-last", displayName({ first_name: "Ana", last_name: "Lopez", username: "ana.l" }) === "Ana Lopez");
check("name-falls-back-to-the-user-name", displayName({ first_name: null, last_name: null, username: "ana.l" }) === "ana.l" && displayName(null) === "");

const u = { username: "ana.l", first_name: "Ana", last_name: "Lopez" };
const del = statusCopy("delete", u), off = statusCopy("deactivate", u), on = statusCopy("activate", u);
check("delete-asks-first-and-says-it-stays-gone", del.title === "Delete ana.l?" && del.confirmLabel === "Delete" && del.mode === "deactivate" && /no longer appear/.test(del.body));
check("deactivate-asks-first", off.title === "Deactivate ana.l?" && off.confirmLabel === "Deactivate" && off.mode === "deactivate" && /activated again/.test(off.body));
check("activate-asks-first", on.title === "Activate ana.l?" && on.confirmLabel === "Activate" && on.mode === "activate");

if (failed !== 0) process.exit(1);
console.log("users.test.mjs: all checks passed");
