// Fee configuration (owner request 2026-12-02): a location's player tiers (#/locations/{id}/player-tiers)
// and fees (#/locations/{id}/fees). The Fees row in Roles & permissions decides who changes them; the rest view.
// A deleted fee leaves the list; the server keeps the row.
import { allNodes, el, findNamed, hasHeading, installDom, settle, textsOf } from "./fake-dom.mjs";
import { amountRange, feeWords, money, percent, feeStatus, readFee, readPlayerTier, replacedByNewer, today } from "./fee-config.mjs";

let failed = 0;
function check(name, ok, detail) {
  if (ok) console.log("PASS " + name);
  else { failed += 1; console.log("FAIL " + name + (detail ? " :: " + detail : "")); }
}

// ---------- the client checks ----------
const good = { transaction_type_id: "t-1", tier_id: "", terminal_type_id: "", amount_from: "0", amount_to: "", base_fee: "5", fee_percent: "2.5", min_fee: "", max_fee: "", effective_from: "2026-12-01" };
const fieldOf = (raw) => readFee({ ...good, ...raw }).fields.map((f) => f.field).join();
check("tier-name-is-required", readPlayerTier({ name: " " }).fields[0]?.code === "Enter a tier name.");
check("tier-code-shape", readPlayerTier({ name: "Gold", code: "G O" }).fields[0]?.field === "code" && readPlayerTier({ name: " Gold ", code: " GLD " }).body.code === "GLD");
check("tier-blank-code-is-null", JSON.stringify(readPlayerTier({ name: "Gold", code: "" }).body) === '{"name":"Gold","code":null}');
check("fee-good-body",
  JSON.stringify(readFee(good).body) === JSON.stringify({
    transaction_type_id: "t-1", tier_id: null, terminal_type_id: null, amount_from: "0", amount_to: null,
    base_fee: "5", fee_percent: "2.5", min_fee: null, max_fee: null, effective_from: "2026-12-01",
  }), JSON.stringify(readFee(good)));
check("fee-needs-a-transaction-type", fieldOf({ transaction_type_id: "" }) === "transaction_type_id");
check("fee-needs-amount-from", fieldOf({ amount_from: "" }) === "amount_from" && fieldOf({ amount_from: "-1" }) === "amount_from" && fieldOf({ amount_from: "1.005" }) === "amount_from");
check("fee-amount-to-is-optional-but-not-below-from", fieldOf({ amount_to: "" }) === "" && fieldOf({ amount_from: "100", amount_to: "99.99" }) === "amount_to" && fieldOf({ amount_from: "100", amount_to: "100" }) === "");
check("fee-base-only-percent-only-or-both",
  readFee({ ...good, base_fee: "", fee_percent: "3" }).body.base_fee === "0"
  && readFee({ ...good, base_fee: "4.50", fee_percent: "" }).body.fee_percent === "0"
  && readFee({ ...good, base_fee: "4.50", fee_percent: "3" }).body.base_fee === "4.50");
check("fee-percent-is-0-to-100", fieldOf({ fee_percent: "100.001" }) === "fee_percent" && fieldOf({ fee_percent: "2.1234" }) === "fee_percent" && fieldOf({ fee_percent: "100" }) === "");
check("fee-max-is-not-below-min", fieldOf({ min_fee: "5", max_fee: "4" }) === "max_fee" && fieldOf({ min_fee: "5", max_fee: "5" }) === "");
check("fee-needs-a-real-date", fieldOf({ effective_from: "" }) === "effective_from" && fieldOf({ effective_from: "2026-02-30" }) === "effective_from");
check("money-and-percent-words",
  money(1234.5) === "1,234.50" && money("0") === "0.00" && money(null) === "" && percent(2.5) === "2.5%" && percent("2.000") === "2%"
  && amountRange({ amount_from: 0, amount_to: 500 }) === "0.00 to 500.00" && amountRange({ amount_from: 500.01, amount_to: null }) === "500.01 and above");

check("fee-in-words",
  feeWords({ base_fee: 5, fee_percent: 2.5 }) === "5.00 + 2.5%" && feeWords({ base_fee: 0, fee_percent: 3 }) === "3%"
  && feeWords({ base_fee: 3.5, fee_percent: 0 }) === "3.50" && feeWords({ base_fee: 0, fee_percent: 0 }) === "0.00");

// ---------- a fake API ----------
const location1 = "22222222-2222-4222-8222-222222222222";
const viewOnlyLocation = "44444444-4444-4444-8444-444444444444";
let nav = { screens: ["list_clients", "list_locations", "create_location", "location_options", "fees", "dynamic_pricing", "master_tables"], role: "Partner Admin" };
const calls = [];
let writeMode = "ok";
let nextId = 10;
let tiers = [
  { tier_id: "p-1", name: "Gold", code: "GLD", is_active: true, row_version: 1, updated_at: "2026-12-03T09:00:00.000000Z", updated_by_name: "pat.partner" },
  { tier_id: "p-2", name: "Silver", code: null, is_active: false, row_version: 3, updated_at: "2026-12-03T09:00:00.000000Z", updated_by_name: "pat.partner" },
];
const types = [{ value_id: "t-1", name: "Credit" }, { value_id: "t-2", name: "Debit" }];
const terminals = [{ value_id: "m-1", name: "Cage" }, { value_id: "m-2", name: "Kiosk" }];
let fees = [
  { fee_id: "f-1", transaction_type_id: "t-1", transaction_type_name: "Credit", tier_id: null, tier_name: null, terminal_type_id: null, terminal_type_name: null,
    amount_from: 0, amount_to: 500, base_fee: 5, fee_percent: 2.5, min_fee: null, max_fee: 40, effective_from: "2026-12-01", is_active: true, row_version: 1 },
  { fee_id: "f-2", transaction_type_id: "t-9", transaction_type_name: "ATM", tier_id: "p-2", tier_name: "Silver", terminal_type_id: "m-1", terminal_type_name: "Cage",
    amount_from: 500.01, amount_to: null, base_fee: 0, fee_percent: 3, min_fee: 10, max_fee: null, effective_from: "2026-12-01", is_active: false, row_version: 4 },
  { fee_id: "f-3", transaction_type_id: "t-2", transaction_type_name: "Debit", tier_id: null, tier_name: null, terminal_type_id: null, terminal_type_name: null,
    amount_from: 0, amount_to: 200, base_fee: 2, fee_percent: 0, min_fee: null, max_fee: null, effective_from: "2026-12-01", is_active: true, row_version: 1 },
];
const header = (id, editable) => ({ location_id: id, name: "North Desk", client_name: "Acme Client", partner_name: "Acme Partner", status: "active", can_edit: editable, can_delete: editable });
const tiersView = (id, editable) => ({ ...header(id, editable), items: tiers.map((x) => ({ ...x })) });
const feesView = (id, editable) => ({
  ...header(id, editable), fees: fees.map((x) => ({ ...x })),
  transaction_types: types, tiers: tiers.filter((t) => t.is_active).map((t) => ({ tier_id: t.tier_id, name: t.name })), terminal_types: terminals, today: "2026-12-03",
});
function json(status, body) {
  return { status, ok: status >= 200 && status < 300, async text() { return JSON.stringify(body); } };
}
function refusal() {
  if (writeMode === "forbidden") return json(403, { error: "forbidden" });
  if (writeMode === "conflict") return json(409, { error: "concurrency_conflict", current_row_version: 9 });
  if (writeMode === "taken") return json(422, { error: "validation_failed", fields: [{ field: "name", code: "This location already has a tier with this name." }] });
  if (writeMode === "overlap") return json(422, { error: "validation_failed", fields: [{ field: "amount_from", code: "This amount range overlaps another active fee for the same transaction type, tier, terminal type and effective date." }] });
  return null;
}

globalThis.fetch = async (url, opts) => {
  const path = new URL(String(url), "http://shell.test").pathname;
  const method = (opts && opts.method) || "GET";
  if (path === "/api/nav") return json(200, { ...nav, product_name: "Northwind" });
  let m = path.match(/^\/api\/orgs\/locations\/([0-9a-f-]+)\/player-tiers(?:\/([^/]+)(?:\/(activate|deactivate))?)?$/);
  if (m) {
    const [, loc, id, verb] = m;
    const editable = loc === location1;
    if (method === "GET") return json(200, tiersView(loc, editable));
    calls.push({ method, path, ifMatch: opts.headers?.["if-match"], body: opts.body ? JSON.parse(opts.body) : null });
    const no = refusal();
    if (no) return no;
    if (method === "POST" && !id) {
      tiers.push({ tier_id: "n-" + (nextId += 1), ...JSON.parse(opts.body), is_active: true, row_version: 1, updated_at: "2026-12-03T10:00:00.000000Z", updated_by_name: "pat.partner" });
      return json(201, tiersView(loc, true));
    }
    const row = tiers.find((x) => x.tier_id === id);
    if (!row) return json(404, { error: "not_found" });
    if (verb) row.is_active = verb === "activate";
    else Object.assign(row, JSON.parse(opts.body));
    row.row_version += 1;
    return json(200, tiersView(loc, true));
  }
  m = path.match(/^\/api\/orgs\/locations\/([0-9a-f-]+)\/fees(?:\/([^/]+)(?:\/(activate|deactivate|delete))?)?$/);
  if (m) {
    const [, loc, id, verb] = m;
    const editable = loc === location1;
    if (method === "GET") return json(200, feesView(loc, editable));
    calls.push({ method, path, ifMatch: opts.headers?.["if-match"], body: opts.body ? JSON.parse(opts.body) : null });
    const no = refusal();
    if (no) return no;
    const named = (b) => ({
      ...b, amount_from: Number(b.amount_from), amount_to: b.amount_to === null ? null : Number(b.amount_to),
      base_fee: Number(b.base_fee), fee_percent: Number(b.fee_percent),
      min_fee: b.min_fee === null ? null : Number(b.min_fee), max_fee: b.max_fee === null ? null : Number(b.max_fee),
      transaction_type_name: types.find((t) => t.value_id === b.transaction_type_id)?.name ?? "ATM",
      tier_name: tiers.find((t) => t.tier_id === b.tier_id)?.name ?? null,
      terminal_type_name: terminals.find((t) => t.value_id === b.terminal_type_id)?.name ?? null,
    });
    if (method === "POST" && !id) {
      fees.push({ fee_id: "n-" + (nextId += 1), ...named(JSON.parse(opts.body)), is_active: true, row_version: 1 });
      return json(201, feesView(loc, true));
    }
    const row = fees.find((x) => x.fee_id === id);
    if (!row) return json(404, { error: "not_found" });
    if (verb === "delete") fees = fees.filter((x) => x !== row);
    else if (verb) row.is_active = verb === "activate";
    else Object.assign(row, named(JSON.parse(opts.body)));
    row.row_version += 1;
    return json(200, feesView(loc, true));
  }
  if (path.startsWith("/api/lookups/")) return json(200, { countries: [], regions: [], time_zones: [] });
  return json(404, {});
};

const main = el("main");
const chip = el("span");
const navEl = el("nav");
const { loc } = installDom({
  fixed: { "#main": main, "#nav": navEl, "#signed-in": el("p"), "#view-only-chip": chip },
  hash: "#/locations/" + location1 + "/player-tiers",
});
const shell = await import("./shell.js");
await settle(shell);

const formOf = () => allNodes(main).find((n) => n.tag === "form");
const rows = (attr) => allNodes(main).filter((n) => n.tag === "tr" && n.getAttribute(attr));
const rowText = (tr) => textsOf(tr).join(" | ");
const button = (root, label) => allNodes(root).find((n) => n.tag === "button" && n.text === label);
const submit = (form) => form.listeners.submit({ preventDefault() {} });
const subs = () => navEl.children.filter((n) => n.tag === "a" && n.className === "shell__nav-sub");

// ---------- player tiers ----------
let form = formOf();
const tierRows = () => rows("data-tier-id");
check("player-tiers-page", hasHeading(main, "Player tiers") && textsOf(main).includes("North Desk · Acme Client"));
check("submenu-has-both-screens",
  subs().map((s) => s.textContent).join("|") === "Details|Location options|Supported types|Player tiers|Fee configuration|Dynamic pricing"
  && subs().filter((s) => s.getAttribute("aria-current") === "true").map((s) => s.textContent).join() === "Player tiers"
  && subs()[3].href === "#/locations/" + location1 + "/player-tiers" && subs()[4].href === "#/locations/" + location1 + "/fees");
check("tier-add-box-and-grid",
  Boolean(form) && textsOf(form).includes("Add a tier") && ["name", "code"].every((f) => findNamed(form, f))
  && tierRows().length === 2 && rowText(tierRows()[0]).includes("Gold") && rowText(tierRows()[0]).includes("GLD") && rowText(tierRows()[1]).includes("Inactive"));
check("general-tier-is-shown-and-cannot-be-changed",
  allNodes(main).some((n) => n.tag === "tr" && n.className === "fc-general" && rowText(n).includes("General") && !allNodes(n).some((x) => x.tag === "button")));
check("tiers-have-no-delete", !allNodes(main).some((n) => n.tag === "button" && /delete|remove/i.test(String(n.text || ""))));

await submit(form);
check("tier-add-needs-a-name", calls.length === 0 && textsOf(form).includes("Enter a tier name."));
findNamed(form, "name").value = " Platinum ";
findNamed(form, "code").value = "PLT";
await submit(form);
check("tier-add-posts",
  calls.length === 1 && calls[0].method === "POST" && calls[0].path === "/api/orgs/locations/" + location1 + "/player-tiers"
  && calls[0].ifMatch === undefined && JSON.stringify(calls[0].body) === '{"name":"Platinum","code":"PLT"}', JSON.stringify(calls[0]));
check("tier-added-shows", tierRows().length === 3 && rowText(tierRows()[2]).includes("Platinum") && findNamed(form, "name").value === "" && textsOf(main).includes("Added"));

writeMode = "taken";
findNamed(form, "name").value = "gold";
await submit(form);
check("tier-duplicate-name-is-shown-on-the-field", textsOf(form).includes("This location already has a tier with this name.") && findNamed(form, "name").getAttribute("aria-invalid") === "true");
writeMode = "ok";

await button(tierRows()[0], "Edit").listeners.click();
check("tier-edit-fills-the-box", findNamed(form, "name").value === "Gold" && findNamed(form, "code").value === "GLD" && textsOf(form).includes("Change tier"));
findNamed(form, "name").value = "Gold Plus";
let n = calls.length;
await submit(form);
check("tier-change-puts-with-the-row-version",
  calls[n].method === "PUT" && calls[n].path.endsWith("/player-tiers/p-1") && calls[n].ifMatch === '"1"' && calls[n].body.name === "Gold Plus"
  && rowText(tierRows()[0]).includes("Gold Plus") && textsOf(form).includes("Add a tier"));

n = calls.length;
await button(tierRows()[0], "Deactivate").listeners.click();
check("tier-deactivate-keeps-the-row",
  calls[n].path.endsWith("/player-tiers/p-1/deactivate") && calls[n].ifMatch === '"2"' && tierRows().length === 3
  && rowText(tierRows()[0]).includes("Inactive") && Boolean(button(tierRows()[0], "Activate")));
n = calls.length;
await button(tierRows()[0], "Activate").listeners.click();
check("tier-activate-brings-it-back", calls[n].path.endsWith("/player-tiers/p-1/activate") && rowText(tierRows()[0]).includes("Active"));
writeMode = "conflict";
await button(tierRows()[0], "Deactivate").listeners.click();
check("tier-stale-change-asks-for-a-reload", textsOf(main).some((t) => t.startsWith("Someone else changed this tier")));
writeMode = "ok";

// ---------- fees ----------
loc.hash = "#/locations/" + location1 + "/fees";
await settle(shell);
form = formOf();
const feeRows = () => rows("data-fee-id");
const optionsOf = (name) => findNamed(form, name).options.map((o) => o.textContent).join("|");
check("fees-page", hasHeading(main, "Fee configuration") && subs().filter((s) => s.getAttribute("aria-current") === "true").map((s) => s.textContent).join() === "Fee configuration");
check("fee-form-has-every-field",
  ["transaction_type_id", "tier_id", "terminal_type_id", "amount_from", "amount_to", "base_fee", "fee_percent", "min_fee", "max_fee", "effective_from"].every((f) => findNamed(form, f)));
check("fee-effective-from-starts-as-today",
  today(new Date(2026, 11, 3, 23, 30)) === "2026-12-03" && today(new Date(2027, 0, 5)) === "2027-01-05"
  // The location's own today, as the API gives it, is the default and the earliest date offered.
  && findNamed(form, "effective_from").value === "2026-12-03" && findNamed(form, "effective_from").min === "2026-12-03", findNamed(form, "effective_from").value);
check("fee-choices",
  optionsOf("transaction_type_id") === "Select…|Credit|Debit"
  && optionsOf("tier_id") === "General (no player card)|Gold Plus|Platinum"
  && optionsOf("terminal_type_id") === "All|Cage|Kiosk", [optionsOf("transaction_type_id"), optionsOf("tier_id"), optionsOf("terminal_type_id")].join(" / "));
check("fee-grid-shows-the-rules-in-words",
  feeRows().length === 2
  && ["Credit", "General", "All", "0.00 to 500.00", "5.00 + 2.5%", "2026-12-01", "Active"].every((t) => rowText(feeRows()[0]).includes(t))
  && ["Debit", "General", "All", "0.00 to 200.00", "2.00", "Active"].every((t) => rowText(feeRows()[1]).includes(t))
  // f-2 is inactive: it stays in the data and is not listed.
  && !feeRows().some((r) => rowText(r).includes("ATM") || rowText(r).includes("Inactive"))
  // The minimum and maximum fee are set on the form; the grid does not list them.
  && !feeRows().some((r) => /(min|max) \d/.test(rowText(r))),
  rowText(feeRows()[0]) + " // " + rowText(feeRows()[1]));
// A fee is never edited, and an inactive one is not listed: a row offers Deactivate and Delete only.
check("fee-row-actions",
  feeRows().every((r) => button(r, "Deactivate") && button(r, "Delete") && !button(r, "Edit") && !button(r, "Activate")) && !button(form, "Cancel"));
{
  const f = (o) => ({ transaction_type_id: "t-1", tier_id: null, terminal_type_id: null, amount_from: 0, amount_to: 500, effective_from: "2026-10-01", is_active: true, ...o });
  const old = f({});
  const gone = (others) => replacedByNewer(old, [old, ...others], "2026-12-03");
  check("fee-replaced-by-a-newer-one-that-took-effect",
    gone([f({ effective_from: "2026-12-03" })]) && gone([f({ effective_from: "2026-11-01", amount_from: 300, amount_to: null })])
    // Not yet: the newer one is still Future. Not at all: another tier, terminal, type or range, an inactive one, or an older one.
    && !gone([f({ effective_from: "2026-12-04" })]) && !gone([f({ effective_from: "2026-12-03", tier_id: "p-1" })])
    && !gone([f({ effective_from: "2026-12-03", terminal_type_id: "m-1" })]) && !gone([f({ effective_from: "2026-12-03", transaction_type_id: "t-2" })])
    && !gone([f({ effective_from: "2026-12-03", amount_from: 500.01, amount_to: null })]) && !gone([f({ effective_from: "2026-12-03", is_active: false })])
    && !gone([f({ effective_from: "2026-09-01" })]) && !gone([]));
}
check("fee-status-is-inactive-future-or-active",
  feeStatus({ is_active: true, effective_from: "2026-12-03" }, "2026-12-03") === "Active"
  && feeStatus({ is_active: true, effective_from: "2026-12-04" }, "2026-12-03") === "Future"
  && feeStatus({ is_active: true, effective_from: "2026-12-01" }, "2026-12-03") === "Active"
  && feeStatus({ is_active: false, effective_from: "2026-12-04" }, "2026-12-03") === "Inactive");

n = calls.length;
await submit(form);
check("fee-add-is-checked-first",
  calls.length === n && textsOf(form).includes("Choose a transaction type.") && !textsOf(form).includes("Enter the date this fee takes effect.")
  && findNamed(form, "amount_from").getAttribute("aria-invalid") === "true");
findNamed(form, "transaction_type_id").value = "t-2";
findNamed(form, "tier_id").value = "p-1";
findNamed(form, "terminal_type_id").value = "m-2";
findNamed(form, "amount_from").value = "0";
findNamed(form, "amount_to").value = "1000";
findNamed(form, "base_fee").value = "3.50";
findNamed(form, "fee_percent").value = "";
findNamed(form, "effective_from").value = "2027-01-01";
await submit(form);
check("fee-add-posts",
  calls.length === n + 1 && calls[n].method === "POST" && calls[n].path === "/api/orgs/locations/" + location1 + "/fees" && calls[n].ifMatch === undefined
  && JSON.stringify(calls[n].body) === JSON.stringify({
    transaction_type_id: "t-2", tier_id: "p-1", terminal_type_id: "m-2", amount_from: "0", amount_to: "1000",
    base_fee: "3.50", fee_percent: "0", min_fee: null, max_fee: null, effective_from: "2027-01-01",
  }), JSON.stringify(calls[n]));
check("fee-added-shows-and-the-box-clears",
  feeRows().length === 3 && ["Debit", "Gold Plus", "Kiosk", "0.00 to 1,000.00", "3.50"].every((t) => rowText(feeRows()[2]).includes(t))
  && findNamed(form, "amount_from").value === "" && findNamed(form, "transaction_type_id").value === "" && textsOf(main).includes("Added"));
// It was added for 2027-01-01, after today: it shows as Future until that day.
check("fee-for-a-later-day-shows-as-future",
  rowText(feeRows()[2]).includes("Future") && !rowText(feeRows()[2]).includes("Active") && rowText(feeRows()[0]).includes("Active") && !rowText(feeRows()[0]).includes("Future")
  && textsOf(main).includes("The fee was added. It takes effect on 2027-01-01.") && Boolean(button(feeRows()[2], "Deactivate")) && Boolean(button(feeRows()[2], "Delete")));

findNamed(form, "transaction_type_id").value = "t-1";
findNamed(form, "amount_from").value = "400";
findNamed(form, "effective_from").value = "2026-12-02";
n = calls.length;
await submit(form);
check("fee-add-refuses-a-past-date",
  calls.length === n && textsOf(form).includes("Effective from cannot be before today.")
  && findNamed(form, "effective_from").getAttribute("aria-invalid") === "true" && feeRows().length === 3);

writeMode = "overlap";
findNamed(form, "effective_from").value = "2026-12-03";
await submit(form);
check("fee-overlap-is-shown-on-the-range",
  textsOf(form).some((t) => t.startsWith("This amount range overlaps another active fee")) && findNamed(form, "amount_from").getAttribute("aria-invalid") === "true" && feeRows().length === 3);
writeMode = "ok";

n = calls.length;
await button(feeRows()[0], "Deactivate").listeners.click();
check("fee-deactivate-takes-the-row-off-the-list",
  calls[n].path.endsWith("/fees/f-1/deactivate") && calls[n].ifMatch === '"1"' && feeRows().length === 2
  && !feeRows().some((r) => rowText(r).includes("0.00 to 500.00") || rowText(r).includes("Inactive"))
  && textsOf(main).includes("The fee is inactive and no longer shows in the list."));

// Delete asks twice, and Keep backs out.
n = calls.length;
await button(feeRows()[0], "Delete").listeners.click();
check("fee-delete-asks-first", calls.length === n && Boolean(button(feeRows()[0], "Confirm delete")) && Boolean(button(feeRows()[0], "Keep")) && !button(feeRows()[0], "Edit"));
await button(feeRows()[0], "Keep").listeners.click();
check("fee-keep-backs-out", calls.length === n && feeRows().length === 2 && Boolean(button(feeRows()[0], "Delete")));
await button(feeRows()[0], "Delete").listeners.click();
await button(feeRows()[0], "Confirm delete").listeners.click();
check("fee-delete-is-a-post-with-the-row-version-and-the-row-leaves-the-list",
  calls.length === n + 1 && calls[n].method === "POST" && calls[n].path.endsWith("/fees/f-3/delete") && calls[n].ifMatch === '"1"'
  && feeRows().length === 1 && textsOf(main).includes("Deleted"));
check("no-http-delete-is-ever-sent", !calls.some((c) => c.method === "DELETE"));
check("no-fee-is-ever-changed", !calls.some((c) => c.method === "PUT" && c.path.includes("/fees")));

// ---------- Client Admin: view only ----------
nav = { screens: ["list_locations", "location_options", "fees", "master_tables"], role: "Client Admin" };
loc.hash = "#/locations/" + viewOnlyLocation + "/fees";
await settle(shell);
check("view-only-fees",
  hasHeading(main, "Fee configuration") && !formOf() && !allNodes(main).some((x) => x.tag === "button") && feeRows().length === 1
  && !textsOf(main).includes("Actions") && chip.hidden === false && textsOf(main).includes("You can view this but not change it."));
loc.hash = "#/locations/" + viewOnlyLocation + "/player-tiers";
await settle(shell);
check("view-only-tiers", hasHeading(main, "Player tiers") && !formOf() && !allNodes(main).some((x) => x.tag === "button") && tierRows().length === 3);

// The routes exist for locations only, and the submenu entries need the screen key.
loc.hash = "#/clients/" + location1 + "/fees";
await settle(shell);
check("fees-route-is-locations-only", hasHeading(main, "Access denied"));
loc.hash = "#/partners/" + location1 + "/player-tiers";
await settle(shell);
check("player-tiers-route-is-locations-only", hasHeading(main, "Access denied"));

if (failed !== 0) process.exit(1);
console.log("fee-config.test.mjs: all checks passed");
