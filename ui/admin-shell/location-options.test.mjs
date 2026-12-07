// Location Options screen (design doc v1.4 section 11). Route #/locations/{id}/options.
// DEC-720: Super Admin and Partner Admin edit; Client Admin and Supervisor view only. The page follows
// the server's can_edit and the owner's rules from section 11.4 (defaults, required fields, formats).
import { allNodes, el, findNamed, hasHeading, installDom, settle, textsOf } from "./fake-dom.mjs";

let failed = 0;
function check(name, ok, detail) {
  if (ok) console.log("PASS " + name);
  else { failed += 1; console.log("FAIL " + name + (detail ? " :: " + detail : "")); }
}

const partner = "11111111-1111-4111-8111-111111111111";
const client = "33333333-3333-4333-8333-333333333333";
const editable = "22222222-2222-4222-8222-222222222222";
const viewOnly = "44444444-4444-4444-8444-444444444444";
const refused = "55555555-5555-4555-8555-555555555555";

const FLAGS = [
  "tier_based_fee_check", "tier_based_fee_credit", "tier_based_fee_debit",
  "print_accounting_receipt_ccca", "print_merchant_copy_check", "print_merchant_copy_ccca",
  "allow_player_card_track", "allow_player_card_id", "enable_dynamic_pricing",
  "print_decline_receipt_check", "print_decline_receipt_ccca",
];
function defaults() {
  const o = {
    player_validation_url: null, beginning_receipt_number: 1, gaming_day_start: null,
    mtl_threshold_amount: 2999, customer_age_limit: 18, refund_hours: null, maximum_transaction_amount: 50000,
  };
  for (const f of FLAGS) o[f] = false;
  return o;
}

let nav = { screens: ["list_locations", "create_location", "location_options", "fees", "dynamic_pricing"], role: "Partner Admin" };
let stored = null; // the editable location's saved options
let version = 0;
let putMode = "ok";
const puts = [];

const main = el("main");
const chip = el("span");
const navEl = el("nav");
const { loc } = installDom({
  fixed: { "#main": main, "#nav": navEl, "#signed-in": el("p"), "#view-only-chip": chip },
  hash: "#/locations/" + editable + "/options",
});

function view(id, canEdit) {
  return {
    location_id: id, name: "North Desk", client_name: "Acme Client", partner_name: "Acme Partner", status: "active",
    saved: id === editable && stored !== null, row_version: id === editable ? version : 3,
    can_edit: canEdit, options: id === editable ? (stored ?? defaults()) : { ...defaults(), gaming_day_start: "06:00", allow_player_card_id: true },
  };
}

globalThis.fetch = async (url, opts) => {
  const u = new URL(String(url), "http://shell.test");
  const path = u.pathname;
  if (path === "/api/nav") return json(200, { ...nav, product_name: "Northwind" });
  if (path === "/api/orgs/locations/" + refused + "/options") return json(403, { error: "forbidden" });
  if (path === "/api/orgs/locations/" + viewOnly + "/options") return json(200, view(viewOnly, false));
  if (path === "/api/orgs/locations/" + editable + "/options" && opts && opts.method === "PUT") {
    puts.push({ ifMatch: opts.headers["if-match"], body: JSON.parse(opts.body) });
    if (putMode === "invalid") return json(422, { error: "validation_failed", fields: [{ field: "customer_age_limit", code: "Enter a customer age limit from 18 to 99." }] });
    if (putMode === "conflict") return json(409, { error: "concurrency_conflict", current_row_version: version + 1 });
    stored = JSON.parse(opts.body);
    version += 1;
    return json(200, view(editable, true));
  }
  if (path === "/api/orgs/locations/" + editable + "/options") return json(200, view(editable, true));
  if (path === "/api/orgs/locations/" + editable + "/options/changes") {
    return json(200, { items: [
      { change_id: "c2", at: "2026-11-30T10:05:00.000000Z", actor_user_id: "u-1", actor_name: "pat.admin", change_kind: "update", changed_fields: ["customer_age_limit", "allow_player_card_id"],
        before: { customer_age_limit: 18, allow_player_card_id: false }, after: { customer_age_limit: 21, allow_player_card_id: true }, row_version: 2 },
      { change_id: "c1", at: "2026-11-30T10:00:00.000000Z", actor_user_id: "u-1", change_kind: "create", changed_fields: [], before: null, after: defaults(), row_version: 1 },
    ] });
  }
  if (path === "/api/orgs/locations/" + editable) {
    return json(200, { location_id: editable, name: "North Desk", status: "active", client_id: client, client_name: "Acme Client", partner_id: partner, partner_name: "Acme Partner",
      address: { address_line_1: "1 Main St", city: "Las Vegas", country: "US", region: "NV", postal_code: "89101", phone: "+17025550198", time_zone: "America/Los_Angeles" } });
  }
  if (path === "/api/orgs/clients/" + client) return json(200, { client_id: client, name: "Acme Client", status: "active", partner_id: partner });
  if (path.startsWith("/api/lookups/")) return json(200, { countries: [], regions: [], time_zones: [] });
  return json(404, {});
};
function json(status, body) {
  return { status, ok: status >= 200 && status < 300, async text() { return JSON.stringify(body); } };
}

const shell = await import("./shell.js");
await settle(shell);

// ---------- Partner Admin, nothing saved yet ----------
let form = allNodes(main).find((n) => n.tag === "form");
const field = (name) => findNamed(form, name);
check("options-page-is-shown", hasHeading(main, "Location options") && Boolean(form) && textsOf(main).includes("North Desk · Acme Client"));
const sections = allNodes(form).filter((n) => n.tag === "h2").map((n) => n.text);
check("six-sections", sections.join(" | ") === "Player validation | Receipts and gaming day | Limits | Fees | Printing | Player card", sections.join(" | "));
const boxes = allNodes(form).filter((n) => n.tag === "input" && n.type === "checkbox");
const texts = allNodes(form).filter((n) => n.tag === "input" && n.type === "text");
check("seven-text-settings-and-eleven-toggles", texts.length === 7 && boxes.length === 11, `${texts.length}/${boxes.length}`);
check("no-credentials-field-yet", !allNodes(form).some((n) => /credential/i.test(String(n.name) + String(n.text))));
check("defaults-are-shown",
  field("beginning_receipt_number").value === "1" && field("mtl_threshold_amount").value === "2999"
  && field("customer_age_limit").value === "18" && field("maximum_transaction_amount").value === "50000"
  && field("gaming_day_start").value === "" && field("refund_hours").value === "" && field("player_validation_url").value === ""
  && boxes.every((b) => b.checked === false));
check("editor-sees-save-and-no-view-only-chrome",
  allNodes(form).some((n) => n.tag === "button" && n.type === "submit") && texts.every((t) => t.disabled === false)
  && chip.hidden === true && !main.querySelector("#banner-view-only") && Boolean(main.querySelector("#banner-not-saved")));

// Gaming Day Start is required and has no default: the first save cannot go through without it.
await form.listeners.submit({ preventDefault() {} });
check("first-save-needs-a-gaming-day", puts.length === 0 && textsOf(form).includes("Enter a gaming day start time."), String(puts.length));

field("player_validation_url").value = "ftp://cms.example.com";
field("beginning_receipt_number").value = "0100";
field("gaming_day_start").value = "4:00";
field("mtl_threshold_amount").value = "2999.50";
field("customer_age_limit").value = "17";
field("refund_hours").value = "0";
field("maximum_transaction_amount").value = "1000000";
await form.listeners.submit({ preventDefault() {} });
const bad = textsOf(form);
check("bad-values-are-refused-with-the-owner-sentences",
  puts.length === 0
  && bad.includes("Enter a web address that starts with http:// or https://.")
  && bad.includes("Enter a beginning receipt number from 1 to 9999.")
  && bad.includes("Enter the gaming day start as HH:MM on the 24-hour clock, like 04:00.")
  && bad.includes("Enter an MTL threshold amount from 1 to 99999.")
  && bad.includes("Enter a customer age limit from 18 to 99.")
  && bad.includes("Enter refund hours from 1 to 99, or leave it blank.")
  && bad.includes("Enter a maximum transaction amount from 1 to 999999."),
  bad.filter((t) => t.startsWith("Enter")).join(" | "));
check("errors-are-summarised-and-marked",
  Boolean(form.querySelector("#error-summary")) && field("customer_age_limit").getAttribute("aria-invalid") === "true"
  && allNodes(form).filter((n) => n.classList.contains("has-error")).length === 7);

field("player_validation_url").value = " http://cms.local/validate ";
field("beginning_receipt_number").value = "1000";
field("gaming_day_start").value = "04:00";
field("mtl_threshold_amount").value = "3000";
field("customer_age_limit").value = "21";
field("refund_hours").value = "";
field("maximum_transaction_amount").value = "50000";
field("allow_player_card_id").checked = true;
field("tier_based_fee_check").checked = true;
await form.listeners.submit({ preventDefault() {} });
const sent = puts[0]?.body;
check("valid-save-sends-every-setting-with-if-match-0",
  puts.length === 1 && puts[0].ifMatch === '"0"'
  && sent.player_validation_url === "http://cms.local/validate" && sent.beginning_receipt_number === 1000
  && sent.gaming_day_start === "04:00" && sent.mtl_threshold_amount === 3000 && sent.customer_age_limit === 21
  && sent.refund_hours === null && sent.maximum_transaction_amount === 50000
  && sent.allow_player_card_id === true && sent.tier_based_fee_check === true && sent.enable_dynamic_pricing === false
  && Object.keys(sent).length === 18,
  JSON.stringify(puts[0] ?? null));
check("saved-banner-and-no-errors",
  textsOf(main).includes("Saved") && !form.querySelector("#error-summary") && !main.querySelector("#banner-not-saved"));

field("refund_hours").value = "24";
await form.listeners.submit({ preventDefault() {} });
check("next-save-sends-the-new-version", puts.length === 2 && puts[1].ifMatch === '"1"' && puts[1].body.refund_hours === 24, JSON.stringify(puts[1]?.ifMatch));

putMode = "invalid";
await form.listeners.submit({ preventDefault() {} });
check("server-field-errors-are-shown", textsOf(form).includes("Enter a customer age limit from 18 to 99.") && Boolean(form.querySelector("#error-summary")));
putMode = "conflict";
await form.listeners.submit({ preventDefault() {} });
check("stale-version-asks-for-a-reload",
  textsOf(main).some((t) => t.startsWith("Someone else changed these options")) && !form.querySelector("#error-summary"));
putMode = "ok";

const toggle = allNodes(main).find((n) => n.tag === "button" && n.text === "View change history");
await toggle.listeners.click();
const history = textsOf(main.querySelector("#lo-history"));
check("change-history-lists-what-changed",
  history.includes("Customer age limit: 18 → 21") && history.includes("Allow player card ID: Off → On")
  && history.includes("Options saved for the first time.") && history.includes("Gaming day start: (blank)"),
  history.join(" | "));
// contract 8.16: the recorded sign-in user name; the older row has none and shows the user id.
check("change-history-shows-the-user-name", history.includes("pat.admin") && history.includes("u-1"), history.join(" | "));
// First-save lines follow the order of the form, whatever order the server sent.
check("first-save-lines-follow-the-form-order",
  history.indexOf("Player validation URL: (blank)") >= 0
  && history.indexOf("Player validation URL: (blank)") < history.indexOf("Beginning receipt number: 1")
  && history.indexOf("Beginning receipt number: 1") < history.indexOf("Maximum transaction amount: $50000"),
  history.join(" | "));

// ---------- Client Admin: view only ----------
nav = { screens: ["list_locations", "location_options"], role: "Client Admin" };
loc.hash = "#/locations/" + viewOnly + "/options";
await settle(shell);
form = allNodes(main).find((n) => n.tag === "form");
const inputs = allNodes(form).filter((n) => n.tag === "input");
check("view-only-role-cannot-change-anything",
  hasHeading(main, "Location options") && inputs.length === 18 && inputs.every((i) => i.disabled === true)
  && !allNodes(form).some((n) => n.tag === "button" && n.type === "submit"));
check("view-only-shows-the-saved-values", findNamed(form, "gaming_day_start").value === "06:00" && findNamed(form, "allow_player_card_id").checked === true);
check("view-only-chrome-is-on",
  chip.hidden === false && chip.text === "View only"
  && textsOf(main).includes("You can view this setting but not change it."));
const before = puts.length;
await form.listeners.submit({ preventDefault() {} });
check("view-only-submit-sends-nothing", puts.length === before);

// ---------- no View on the screen: Access denied ----------
loc.hash = "#/locations/" + refused + "/options";
await settle(shell);
check("refused-read-shows-access-denied", hasHeading(main, "Access denied") && !allNodes(main).some((n) => n.tag === "form"));

// ---------- the route exists for locations only ----------
loc.hash = "#/partners/" + partner + "/options";
await settle(shell);
check("options-route-is-locations-only", hasHeading(main, "Access denied"));

// ---------- the screen is a submenu entry under Locations, shown once a location is open ----------
const subs = () => navEl.children.filter((n) => n.tag === "a" && n.className === "shell__nav-sub");
const subLabels = () => subs().map((n) => n.textContent).join("|");
const currentSub = () => subs().filter((n) => n.getAttribute("aria-current") === "true").map((n) => n.textContent).join("|");
const optionsHref = "#/locations/" + editable + "/options";
nav = { screens: ["list_locations", "create_location", "location_options", "fees", "dynamic_pricing"], role: "Partner Admin" };
loc.hash = "#/locations";
await settle(shell);
check("no-submenu-on-the-locations-list", subs().length === 0);
loc.hash = "#/locations/" + editable;
await settle(shell);
check(
  "submenu-shows-when-a-location-is-open",
  hasHeading(main, "North Desk") && subLabels() === "Details|Location options|Supported types|Player tiers|Fee configuration|Dynamic pricing" && currentSub() === "Details"
    && subs()[0].href === "#/locations/" + editable && subs()[1].href === optionsHref
);
check("detail-page-has-no-options-button", !allNodes(main).some((n) => n.tag === "a" && n.href === optionsHref));
const locationsLink = navEl.children.find((n) => n.tag === "a" && n.textContent === "Locations");
check("submenu-sits-right-under-locations", navEl.children[navEl.children.indexOf(locationsLink) + 1] === subs()[0] && locationsLink.getAttribute("aria-current") === "page");
loc.hash = optionsHref;
await settle(shell);
check("submenu-marks-location-options-current", subLabels() === "Details|Location options|Supported types|Player tiers|Fee configuration|Dynamic pricing" && currentSub() === "Location options");
loc.hash = "#/clients";
await settle(shell);
check("submenu-goes-away-off-locations", subs().length === 0);
nav = { screens: ["list_locations"], role: "Client Admin" };
loc.hash = "#/locations";
await settle(shell);
loc.hash = "#/locations/" + editable;
await settle(shell);
check("submenu-hides-location-options-without-view", hasHeading(main, "North Desk") && subLabels() === "Details");
if (failed !== 0) process.exit(1);
