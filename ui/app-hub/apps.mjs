// The application hub's tile list and the rule for what each tile shows.
// Used by the dev server (to build GET /hub/api/apps) and by the tests. No DOM here.
//
// One row per application, in display order. To add an application: add a row with its
// own `url` (each application has its own address), set `status: "live"`, and give the
// server a way to ask that application whether the signed-in user may open it
// (`access` below).
//
// status  "live"         the application exists; the tile opens `url` when the user has access
//         "coming_soon"  not built yet; the tile is shown greyed out and cannot be opened

export const APPS = [
  {
    id: "payments",
    name: "Payments",
    description: "Partners, clients, locations and their settings.",
    url: "/",
    status: "live",
  },
  { id: "reports", name: "Reports", description: "", status: "coming_soon" },
  { id: "back-office", name: "Back office", description: "", status: "coming_soon" },
];

/** The words shown on a tile that cannot be opened. An open tile shows none. */
export const STATE_LABELS = {
  coming_soon: "Coming soon",
  no_access: "No access",
  unavailable: "Not available right now",
};

/** DEC-536: the header shows "Supervisor" for the Location Admin role, as the admin shell does. */
export function roleLabel(role) {
  if (role === "Location Admin") return "Supervisor";
  return typeof role === "string" ? role : "";
}

/**
 * What the hub page draws.
 * `access` maps an application id to true (may open), false (may not) or null (could not be asked).
 * A tile is never left out: one the user cannot open is shown greyed out with the reason.
 */
export function hubView({ productName = "", role = "", access = {}, apps = APPS } = {}) {
  return {
    product_name: typeof productName === "string" ? productName : "",
    role: roleLabel(role),
    apps: apps.map((app) => {
      let state = "coming_soon";
      if (app.status === "live") {
        const may = access[app.id];
        state = may === true ? "open" : may === false ? "no_access" : "unavailable";
      }
      return {
        id: app.id,
        name: app.name,
        description: app.description || "",
        state,
        // Only an open tile carries an address.
        href: state === "open" ? app.url : null,
      };
    }),
  };
}

/**
 * Payments is the admin shell. Its own API says who may come in: GET /api/nav answers 200 with a
 * role for an admin. `status` is that response's HTTP status, or 0 when the API did not answer.
 */
export function paymentsAccess(status, nav) {
  if (status === 0 || status >= 500) return null;
  return status === 200 && !!nav && typeof nav.role === "string" && nav.role !== "";
}
