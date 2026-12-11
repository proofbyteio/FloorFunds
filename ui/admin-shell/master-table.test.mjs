// Master tables (owner request 2026-12-01): the lists under #/master/{list}, and the values a
// location supports under #/locations/{id}/supported-types.
// Super Admin adds, changes, activates and deactivates. Every other admin role views. Nothing is deleted.
import { allNodes, el, findNamed, hasHeading, installDom, settle, textsOf } from "./fake-dom.mjs";
import { MASTER_LISTS, readMasterValue } from "./master-table.mjs";

let failed = 0;
function check(name, ok, detail) {
  if (ok) console.log("PASS " + name);
  else { failed += 1; console.log("FAIL " + name + (detail ? " :: " + detail : "")); }
}

// ---------- the client checks ----------
check("six-lists-in-menu-order",
  MASTER_LISTS.map((l) => l.list).join() === "transaction-types,check-types,card-types,id-types,terminal-types,processors"
  && MASTER_LISTS.map((l) => l.label).join() === "Transaction types,Check types,Card types,ID types,Terminal types,Processors");
check("name-is-required", readMasterValue({ name: "  " }).fields[0]?.code === "Enter a name.");
check("name-is-at-most-100", readMasterValue({ name: "x".repeat(101) }).fields[0]?.field === "name" && readMasterValue({ name: "x".repeat(100) }).body !== null);
check("code-is-letters-numbers-hyphen-underscore",
  readMasterValue({ name: "Visa", code: "V I" }).fields[0]?.field === "code"
  && readMasterValue({ name: "Visa", code: "x".repeat(21) }).fields[0]?.field === "code"
  && readMasterValue({ name: "Visa", code: "VISA_1-a" }).body.code === "VISA_1-a");
check("description-is-at-most-500", readMasterValue({ name: "Visa", description: "d".repeat(501) }).fields[0]?.field === "description");
check("blank-code-and-description-are-sent-as-null",
  JSON.stringify(readMasterValue({ name: " Visa ", code: " ", description: "" }).body) === '{"name":"Visa","code":null,"description":null}');

// ---------- a fake API ----------
const location1 = "22222222-2222-4222-8222-222222222222";
const viewOnlyLocation = "44444444-4444-4444-8444-444444444444";
let nav = { screens: ["list_partners", "list_locations", "create_location", "location_options", "master_tables", "roles"], role: "Super Admin" };
let canEdit = true;
let nextId = 10;
const store = {
  "transaction-types": [
    { value_id: "t-1", name: "ATM", code: null, description: null, is_active: true, row_version: 1, updated_at: "2026-12-01T09:00:00.000000Z", updated_by_name: "System" },
    { value_id: "t-2", name: "Check", code: null, description: null, is_active: true, row_version: 1, updated_at: "2026-12-01T09:00:00.000000Z", updated_by_name: "System" },
  ],
  "check-types": [], "card-types": [
    { value_id: "c-1", name: "Visa", code: "VISA", description: null, is_active: true, row_version: 1, updated_at: "2026-12-01T09:00:00.000000Z", updated_by_name: "System" },
    { value_id: "c-2", name: "Diners", code: null, description: null, is_active: false, row_version: 2, updated_at: "2026-12-01T09:00:00.000000Z", updated_by_name: "sam.super" },
  ], "id-types": [],
  "terminal-types": [
    { value_id: "m-1", name: "Cage", code: "CAGE", description: null, is_active: true, row_version: 1, updated_at: "2026-12-03T09:00:00.000000Z", updated_by_name: "System" },
  ],
};
const calls = [];
let writeMode = "ok";
let selection = { "transaction-types": ["t-1"], "check-types": [], "card-types": ["c-2"], "id-types": [], "terminal-types": [] };
let selectionVersion = 0;

function listView(list) {
  const def = MASTER_LISTS.find((l) => l.list === list);
  return { list, label: def.label, can_edit: canEdit, items: store[list].map((x) => ({ ...x })) };
}
function supportedView(id, editable) {
  return {
    location_id: id, name: "North Desk", client_name: "Acme Client", partner_name: "Acme Partner", status: "active",
    row_version: selectionVersion, updated_at: null, updated_by_name: null, can_edit: editable,
    lists: MASTER_LISTS.filter((l) => l.list !== "processors").map((l) => ({
      list: l.list, label: l.label,
      items: store[l.list]
        .filter((x) => x.is_active || selection[l.list].includes(x.value_id))
        .map((x) => ({ value_id: x.value_id, name: x.name, code: x.code, is_active: x.is_active, selected: selection[l.list].includes(x.value_id) })),
    })),
  };
}
function json(status, body) {
  return { status, ok: status >= 200 && status < 300, async text() { return JSON.stringify(body); } };
}

globalThis.fetch = async (url, opts) => {
  const path = new URL(String(url), "http://shell.test").pathname;
  const method = (opts && opts.method) || "GET";
  if (path === "/api/nav") return json(200, { ...nav, product_name: "Northwind" });
  let m = path.match(/^\/api\/master\/([a-z-]+)(?:\/([^/]+)(?:\/(activate|deactivate))?)?$/);
  if (m) {
    const [, list, id, verb] = m;
    if (!store[list]) return json(404, { error: "not_found" });
    if (method === "GET") return json(200, listView(list));
    calls.push({ method, path, ifMatch: opts.headers?.["if-match"], body: opts.body ? JSON.parse(opts.body) : null });
    if (writeMode === "forbidden") return json(403, { error: "forbidden" });
    if (writeMode === "taken") return json(422, { error: "validation_failed", fields: [{ field: "name", code: "A value with this name already exists." }] });
    if (writeMode === "conflict") return json(409, { error: "concurrency_conflict", current_row_version: 9 });
    if (method === "POST" && !id) {
      store[list].push({ value_id: "n-" + (nextId += 1), ...JSON.parse(opts.body), is_active: true, row_version: 1, updated_at: "2026-12-01T10:00:00.000000Z", updated_by_name: "sam.super" });
      return json(201, listView(list));
    }
    const row = store[list].find((x) => x.value_id === id);
    if (!row) return json(404, { error: "not_found" });
    if (verb) row.is_active = verb === "activate";
    else Object.assign(row, JSON.parse(opts.body));
    row.row_version += 1;
    return json(200, listView(list));
  }
  m = path.match(/^\/api\/orgs\/locations\/([0-9a-f-]+)\/supported-types$/);
  if (m) {
    const editable = m[1] === location1;
    if (method === "GET") return json(200, supportedView(m[1], editable));
    calls.push({ method, path, ifMatch: opts.headers?.["if-match"], body: JSON.parse(opts.body) });
    if (writeMode === "conflict") return json(409, { error: "concurrency_conflict", current_row_version: 9 });
    if (writeMode === "inactive") return json(422, { error: "validation_failed", fields: [{ field: "card-types", code: "One of the selected values is no longer active. Reload the page and try again." }] });
    selection = JSON.parse(opts.body);
    selectionVersion += 1;
    return json(200, supportedView(m[1], true));
  }
  if (path === "/api/orgs/locations/" + location1) {
    return json(200, { location_id: location1, name: "North Desk", status: "active", client_id: null, client_name: null, partner_id: "p", partner_name: "Acme Partner",
      address: { address_line_1: "1 Main St", city: "Las Vegas", country: "US", region: "NV", postal_code: "89101", phone: "+17025550198", time_zone: "America/Los_Angeles" } });
  }
  if (path.startsWith("/api/lookups/")) return json(200, { countries: [], regions: [], time_zones: [] });
  return json(404, {});
};

const main = el("main");
const chip = el("span");
const navEl = el("nav");
const { loc } = installDom({
  fixed: { "#main": main, "#nav": navEl, "#signed-in": el("p"), "#view-only-chip": chip },
  hash: "#/master",
});
const shell = await import("./shell.js");
await settle(shell);

const formOf = () => allNodes(main).find((n) => n.tag === "form");
const rows = () => allNodes(main).filter((n) => n.tag === "tr" && n.getAttribute("data-value-id"));
const rowText = (tr) => textsOf(tr).join(" | ");
const button = (root, label) => allNodes(root).find((n) => n.tag === "button" && n.text === label);
const submit = (form) => form.listeners.submit({ preventDefault() {} });
const subs = () => navEl.children.filter((n) => n.tag === "a" && n.className === "shell__nav-sub");

// ---------- Super Admin: the menu and the first list ----------
check("master-opens-the-first-list", hasHeading(main, "Transaction types") && rows().length === 2);
const masterLink = navEl.children.find((n) => n.tag === "a" && n.textContent === "Master tables");
check("menu-entry-and-six-lists-under-it",
  Boolean(masterLink) && masterLink.getAttribute("aria-current") === "page"
  && subs().map((n) => n.textContent).join("|") === "Transaction types|Check types|Card types|ID types|Terminal types|Processors"
  && navEl.children[navEl.children.indexOf(masterLink) + 1] === subs()[0]
  && subs().filter((n) => n.getAttribute("aria-current") === "true").map((n) => n.textContent).join() === "Transaction types");
check("submenu-links", subs().map((n) => n.href).join() === "#/master/transaction-types,#/master/check-types,#/master/card-types,#/master/id-types,#/master/terminal-types,#/master/processors");

let form = formOf();
check("add-box-is-above-the-grid",
  Boolean(form) && textsOf(form).includes("Add a transaction type")
  && main.children.indexOf(form) < main.children.indexOf(allNodes(main).find((n) => n.tag === "table").parent ?? main.children[main.children.length - 1]));
check("add-box-has-name-code-description", ["name", "code", "description"].every((f) => findNamed(form, f)) && allNodes(form).filter((n) => n.tag === "input").length === 3);
check("grid-shows-status-and-row-actions",
  rowText(rows()[0]).includes("ATM") && rowText(rows()[0]).includes("Active") && Boolean(button(rows()[0], "Edit")) && Boolean(button(rows()[0], "Deactivate")));
check("no-delete-control-anywhere", !allNodes(main).some((n) => (n.tag === "button" || n.tag === "a") && /delete|remove/i.test(String(n.text || "") + String(n.getAttribute("aria-label") || ""))));
check("super-admin-has-no-view-only-chrome", chip.hidden === true && !main.querySelector("#banner-view-only"));

// ---------- add ----------
await submit(form);
check("add-needs-a-name", calls.length === 0 && textsOf(form).includes("Enter a name.") && findNamed(form, "name").getAttribute("aria-invalid") === "true");
findNamed(form, "name").value = " Debit ";
findNamed(form, "code").value = "DBT";
findNamed(form, "description").value = "";
await submit(form);
check("add-posts-the-value",
  calls.length === 1 && calls[0].method === "POST" && calls[0].path === "/api/master/transaction-types" && calls[0].ifMatch === undefined
  && JSON.stringify(calls[0].body) === '{"name":"Debit","code":"DBT","description":null}', JSON.stringify(calls[0]));
check("added-value-shows-in-the-grid-and-the-box-clears",
  rows().length === 3 && rowText(rows()[2]).includes("Debit") && rowText(rows()[2]).includes("DBT") && rowText(rows()[2]).includes("Active")
  && findNamed(form, "name").value === "" && findNamed(form, "code").value === "" && textsOf(main).includes("Added"));

writeMode = "taken";
findNamed(form, "name").value = "debit";
await submit(form);
check("duplicate-name-is-shown-on-the-field",
  textsOf(form).includes("A value with this name already exists.") && findNamed(form, "name").getAttribute("aria-invalid") === "true" && rows().length === 3);
writeMode = "ok";
findNamed(form, "name").value = "";

// ---------- change ----------
await button(rows()[0], "Edit").listeners.click();
check("edit-fills-the-box",
  findNamed(form, "name").value === "ATM" && textsOf(form).includes("Change transaction type") && textsOf(form).includes("Save changes")
  && button(form, "Cancel").hidden === false);
findNamed(form, "name").value = "ATM withdrawal";
findNamed(form, "description").value = "Cash from a machine";
let n = calls.length;
await submit(form);
check("change-puts-with-the-row-version",
  calls.length === n + 1 && calls[n].method === "PUT" && calls[n].path === "/api/master/transaction-types/t-1" && calls[n].ifMatch === '"1"'
  && calls[n].body.name === "ATM withdrawal" && calls[n].body.description === "Cash from a machine", JSON.stringify(calls[n]));
check("changed-value-shows-and-the-box-goes-back-to-add",
  rowText(rows()[0]).includes("ATM withdrawal") && rowText(rows()[0]).includes("Cash from a machine")
  && textsOf(form).includes("Add a transaction type") && button(form, "Cancel").hidden === true && textsOf(main).includes("Saved"));

await button(rows()[1], "Edit").listeners.click();
await button(form, "Cancel").listeners.click();
check("cancel-leaves-the-value-alone", findNamed(form, "name").value === "" && textsOf(form).includes("Add a transaction type") && rowText(rows()[1]).includes("Check"));

writeMode = "conflict";
await button(rows()[1], "Edit").listeners.click();
await submit(form);
check("stale-change-asks-for-a-reload", textsOf(main).some((t) => t.startsWith("Someone else changed this value")));
writeMode = "ok";
await button(form, "Cancel").listeners.click();

// ---------- deactivate and activate (soft delete) ----------
n = calls.length;
await button(rows()[1], "Deactivate").listeners.click();
check("deactivate-posts-with-the-row-version",
  calls.length === n + 1 && calls[n].method === "POST" && calls[n].path === "/api/master/transaction-types/t-2/deactivate" && calls[n].ifMatch === '"1"');
check("deactivated-value-stays-in-the-grid-as-inactive",
  rows().length === 3 && rowText(rows()[1]).includes("Check") && rowText(rows()[1]).includes("Inactive") && Boolean(button(rows()[1], "Activate"))
  && textsOf(main).some((t) => t.includes("stays in the list")));
n = calls.length;
await button(rows()[1], "Activate").listeners.click();
check("activate-brings-it-back",
  calls[n].path === "/api/master/transaction-types/t-2/activate" && calls[n].ifMatch === '"2"' && rowText(rows()[1]).includes("Active") && Boolean(button(rows()[1], "Deactivate")));

// ---------- the other lists ----------
loc.hash = "#/master/card-types";
await settle(shell);
check("card-types-list", hasHeading(main, "Card types") && rows().length === 2 && rowText(rows()[1]).includes("Diners") && rowText(rows()[1]).includes("Inactive")
  && subs().filter((s) => s.getAttribute("aria-current") === "true").map((s) => s.textContent).join() === "Card types");
loc.hash = "#/master/check-types";
await settle(shell);
check("empty-list-says-so", hasHeading(main, "Check types") && textsOf(main).includes("No values yet.") && Boolean(formOf()));
loc.hash = "#/master/colours";
await settle(shell);
check("unknown-list-is-refused", hasHeading(main, "Access denied"));

// ---------- Partner Admin: view only ----------
nav = { screens: ["list_clients", "list_locations", "location_options", "master_tables"], role: "Partner Admin" };
canEdit = false;
loc.hash = "#/master/card-types";
await settle(shell);
check("other-admins-see-the-values", hasHeading(main, "Card types") && rows().length === 2 && rowText(rows()[0]).includes("Visa"));
check("other-admins-have-no-add-box-and-no-row-actions",
  !formOf() && !allNodes(main).some((x) => x.tag === "button") && !textsOf(main).includes("Actions"));
check("other-admins-see-view-only-chrome",
  chip.hidden === false && textsOf(main).includes("You can view this list but not change it."));

// A role with no menu key cannot open the screen from a typed address.
nav = { screens: ["list_locations"], role: "Client Admin" };
loc.hash = "#/master/id-types";
await settle(shell);
check("no-menu-key-no-screen", hasHeading(main, "Access denied") && !navEl.children.some((x) => x.textContent === "Master tables"));

// ---------- supported types for a location ----------
nav = { screens: ["list_clients", "list_locations", "create_location", "location_options", "fees", "dynamic_pricing", "master_tables"], role: "Partner Admin" };
loc.hash = "#/locations/" + location1 + "/supported-types";
await settle(shell);
form = formOf();
const boxes = () => allNodes(form).filter((x) => x.tag === "input" && x.type === "checkbox");
const box = (id) => boxes().find((b) => b.value === id);
check("supported-types-page", hasHeading(main, "Supported types") && textsOf(main).includes("North Desk · Acme Client"));
check("five-sections-in-order",
  allNodes(form).filter((x) => x.tag === "h2").map((x) => x.text).join("|") === "Transaction types|Check types|Card types|ID types|Terminal types");
check("active-values-and-kept-inactive-ones-are-listed",
  boxes().length === 6 && box("m-1").checked === false && box("t-1").checked === true && box("t-2").checked === false && box("c-1").checked === false && box("c-2").checked === true
  && textsOf(form).includes("Diners (inactive)") && textsOf(form).includes("No active values in this list yet."));
check("submenu-has-supported-types",
  subs().map((s) => s.textContent).join("|") === "Details|Location options|Supported types|Player tiers|Fee configuration|Dynamic pricing"
  && subs().filter((s) => s.getAttribute("aria-current") === "true").map((s) => s.textContent).join() === "Supported types"
  && subs()[2].href === "#/locations/" + location1 + "/supported-types");

box("t-2").checked = true;
box("c-1").checked = true;
box("c-2").checked = false;
n = calls.length;
await submit(form);
check("save-sends-all-five-lists-with-if-match-0",
  calls.length === n + 1 && calls[n].method === "PUT" && calls[n].ifMatch === '"0"'
  && JSON.stringify(calls[n].body) === JSON.stringify({ "transaction-types": ["t-1", "t-2"], "check-types": [], "card-types": ["c-1"], "id-types": [], "terminal-types": [] }),
  JSON.stringify(calls[n]));
check("saved-and-the-unticked-inactive-value-is-gone",
  textsOf(main).includes("Saved") && boxes().length === 5 && !textsOf(form).includes("Diners (inactive)") && box("c-1").checked === true);
n = calls.length;
await submit(form);
check("next-save-sends-the-new-version", calls[n].ifMatch === '"1"');

writeMode = "inactive";
await submit(form);
check("refused-list-is-named",
  textsOf(form).includes("One of the selected values is no longer active. Reload the page and try again.") && Boolean(form.querySelector("#error-summary")));
writeMode = "conflict";
await submit(form);
check("stale-save-asks-for-a-reload", textsOf(main).some((t) => t.startsWith("Someone else changed these")) && !form.querySelector("#error-summary"));
writeMode = "ok";

// Client Admin: view only.
nav = { screens: ["list_locations", "location_options", "master_tables"], role: "Client Admin" };
loc.hash = "#/locations/" + viewOnlyLocation + "/supported-types";
await settle(shell);
form = formOf();
check("view-only-role-cannot-change-the-selection",
  hasHeading(main, "Supported types") && boxes().length > 0 && boxes().every((b) => b.disabled === true)
  && !allNodes(form).some((x) => x.tag === "button" && x.type === "submit")
  && chip.hidden === false && textsOf(main).includes("You can view this setting but not change it."));
n = calls.length;
await submit(form);
check("view-only-submit-sends-nothing", calls.length === n);

// The route exists for locations only, and the submenu entry needs the screen key.
loc.hash = "#/clients/" + location1 + "/supported-types";
await settle(shell);
check("supported-types-route-is-locations-only", hasHeading(main, "Access denied"));
nav = { screens: ["list_locations", "master_tables"], role: "Client Admin" };
loc.hash = "#/locations";
await settle(shell);
loc.hash = "#/locations/" + location1;
await settle(shell);
check("submenu-hides-supported-types-without-view", subs().map((s) => s.textContent).join("|") === "Details");

if (failed !== 0) process.exit(1);
console.log("master-table.test.mjs: all checks passed");
