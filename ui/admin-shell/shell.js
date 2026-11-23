// Nav comes from GET /api/nav. A screen that is not in that grant is not linked,
// and opening it still calls the API so the server can refuse it.
// PQ-284 reversible default: the partner control is a <select> filled from
// GET /api/screens/location-partners. There is no text field for a partner id.
// Swap this default by replacing fillPartners() and the select below together
// with enforceExistingPartner in server.mjs.
import { applyProductName, productNameFromConfig } from "./branding.mjs";
import {
  DEFAULT_COUNTRY,
  FIELD_LIMITS,
  fillPhoneFields,
  joinPhoneParts,
  loadCountries,
  loadPostalRule,
  loadRegions,
  loadTimeZones,
  normalizePostal,
  postalMaxLength,
} from "./location-address-options.mjs";
import {
  addressFieldErrors,
  entityNameError,
  fieldsBannerDetail,
} from "./org-form-rules.mjs";
import { appendPartnerFields, clearPartnerErrors, renderPartnerErrors } from "./partner-form.mjs";
import { appendClientFields, clearClientErrors, renderClientErrors } from "./client-form.mjs";
import { appendLocationFields, clearLocationErrors, renderLocationErrors } from "./location-form.mjs";
import {
  CA_LOCATION_ROLE_HINT,
  CLIENT_PAGE_LEAD,
  LOCATION_PAGE_LEAD,
  PA_CLIENT_PARTNER_HINT,
  PA_LOCATION_ROLE_HINT,
  SELECT_A_CLIENT,
  SELECT_A_PARTNER,
} from "./dec241-defaults.mjs";
import { fetchAllOrgRows, showOrgList } from "./org-list.mjs";
import { resolveMyOrgId, showOrgDetail } from "./org-detail.mjs";
import { openLaLocationPicker } from "./la-location-picker.mjs";

const main = document.querySelector("#main");
const navEl = document.querySelector("#nav");
const crumbsEl = document.querySelector("#shell-crumbs");
let leaving = false;
/** Survives hashchange → draw() so Created/Saved banners are not dropped after redirect. */
let flash = null;
let navRole = "";

let grant = [];

// Gate literals kept for F-21 / route-gates mutants. Nav rendering uses NAV_DEFS
// (REQ-068 list landings). Sign-in config and create-location remain need-gated.
const pages = {
  create: { label: "Create location", need: "create_location" },
  config: { label: "Sign-in config", need: "config" },
};

/** REQ-068 nav from /api/nav screen keys (list_* preferred; create_* backward compat). */
const NAV_DEFS = [
  { id: "home", label: "Home", need: null, href: "#/home" },
  { id: "partners", label: "Partners", need: "list_partners", legacyNeed: "create_partner", href: "#/partners" },
  { id: "my-partner", label: "My partner", need: "my_partner", href: "#/my-partner" },
  { id: "clients", label: "Clients", need: "list_clients", legacyNeed: "create_client", href: "#/clients" },
  { id: "my-client", label: "My client", need: "my_client", href: "#/my-client" },
  { id: "locations", label: "Locations", need: "list_locations", legacyNeed: "create_location", href: "#/locations" },
  // DEC-341: "Create Location Admin" nav shortcut removed (it opened the location
  // BUSINESS form via #/create). Keep the #/create route / showCreate() for deep links.
  { id: "catalog", label: "Catalog", need: "catalog", href: "#/catalog" },
];
// pages.create / pages.config stay as the F-21 gate surface (not listed in NAV_DEFS).
if (pages.create.need !== "create_location" || pages.config.need !== "config") {
  throw new Error("nav gate literals drifted");
}

// FFP STEP 4 / PQ-329: location name is 2–100 after normalization (owner sentences via
// entityNameError). Count by code points ([...value]), not UTF-16 .length. HTML maxlength is 100
// on the live forms (DEC-346).
export function locationNameClientError(value) {
  return entityNameError("location", value);
}

function goSignIn(reason) {
  leaving = true;
  // Fixed enum only. session_expired uses reason=expired; other 401s have no reason.
  location.assign(reason === "expired" ? "/signin?reason=expired" : "/signin");
}

export async function api(path, opts) {
  const res = await fetch(path, { credentials: "same-origin", ...opts });
  const text = await res.text();
  let body = null;
  try { body = text ? JSON.parse(text) : null; } catch { body = { raw: text }; }
  // Expired, revoked, and logged-out sessions are one 401. Leave for /signin
  // before the assignment or screen banners can draw. The expiry sentence is
  // rendered on the admin sign-in page after the handoff (F-TL-B / DEC-220).
  if (res.status === 401) {
    goSignIn(body && body.error === "session_expired" ? "expired" : "");
    return { status: 401, body };
  }
  return { status: res.status, body };
}

const uuidRe = "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}";
const orgsNewRe = new RegExp("^/orgs/(" + uuidRe + ")/locations/new/?$");
const orgsSignInRe = new RegExp("^/orgs/(" + uuidRe + ")/locations/(" + uuidRe + ")/sign-in/?$");
const orgEntityRe = new RegExp(
  "^(partners|clients|locations)(?:/(new)|/(" + uuidRe + ")(?:/(edit))?)?$",
);

function orgsRoute() {
  const path = location.pathname || "/";
  let m = path.match(orgsNewRe);
  if (m) return { kind: "create", partnerId: m[1] };
  m = path.match(orgsSignInRe);
  if (m) return { kind: "config", partnerId: m[1], locationId: m[2] };
  return null;
}

/**
 * Hash router for REQ-068.
 * @returns {{ nav: string, view: string, kind?: string, id?: string, entity?: "partner"|"client"|"location" }}
 */
function parseRoute() {
  if (orgsRoute()) return { nav: "locations", view: "orgs-path" };
  const raw = (location.hash || "#/home").slice(2) || "home";
  const [pathPart, queryPart] = raw.split("?");
  const path = pathPart || "home";
  const qs = new URLSearchParams(queryPart || "");

  if (path === "home") return { nav: "home", view: "home" };
  if (path === "config") return { nav: "config", view: "config" };
  if (path === "catalog") return { nav: "catalog", view: "catalog" };
  // DEC-343: highlight Locations on #/create (NAV_DEFS create entry removed in DEC-341).
  if (path === "create") return { nav: "locations", view: "location-create-admin" };
  if (path === "my-partner") return { nav: "my-partner", view: "my-partner" };
  if (path === "my-client") return { nav: "my-client", view: "my-client" };

  // Legacy edit hashes.
  if (path === "partner-edit") {
    return { nav: "partners", view: "edit", entity: "partner", id: qs.get("id") || "" };
  }
  if (path === "client-edit") {
    return { nav: "clients", view: "edit", entity: "client", id: qs.get("id") || "" };
  }
  if (path === "location-edit") {
    return { nav: "locations", view: "edit", entity: "location", id: qs.get("id") || "" };
  }

  const m = path.match(orgEntityRe);
  if (!m) return { nav: "", view: "denied" };
  const kind = m[1]; // partners|clients|locations
  const entity = kind.slice(0, -1); // partner|client|location
  if (m[2] === "new") return { nav: kind, view: "create", entity, kind };
  if (m[3] && m[4] === "edit") return { nav: kind, view: "edit", entity, kind, id: m[3] };
  if (m[3]) return { nav: kind, view: "detail", entity, kind, id: m[3] };
  return { nav: kind, view: "list", entity, kind };
}

/** DEC-333 / PO F-01: SA→partners, PA→clients, CA→locations. */
function landingHashForRole(role) {
  if (role === "Super Admin") return "#/partners";
  if (role === "Partner Admin") return "#/clients";
  if (role === "Client Admin") return "#/locations";
  // DEC-334: LA uses Home as the picker/detail landing entry.
  if (role === "Location Admin") return "#/home";
  return null;
}

/**
 * DEC-334 Location Admin home.
 * PM defaults (DEC-241): (a) one active location → detail, no popup;
 * (b) picker lists ACTIVE rows from GET /api/orgs/locations?status=active (server-scoped);
 * (c) zero → empty state (tip: LA cannot sign in with 0 locations — AssignmentResolver);
 * (d) "Switch location" reopens picker; (e) Playerhub dialog chrome.
 * DEC-335: LA never sees Create.
 */
async function landLocationAdmin({ forcePicker = false } = {}) {
  const rows = await fetchAllOrgRows(api, "locations", { status: "active" });
  if (rows.length === 0) {
    return showOrgList({
      main,
      api,
      grant,
      role: navRole,
      kind: "locations",
      denied,
      setCrumbs: (parts) => setCrumbs(parts),
    });
  }
  if (rows.length === 1 && !forcePicker) {
    const id = rows[0].location_id;
    const dest = `#/locations/${id}`;
    if ((location.hash || "") !== dest) history.replaceState(null, "", dest);
    return showEntityDetail("location", id, false);
  }
  openLaLocationPicker({
    locations: rows,
    allowDismiss: forcePicker,
    onPick: (id) => {
      location.hash = `#/locations/${id}`;
    },
  });
}

function renderNav(currentNav) {
  navEl.replaceChildren();
  if (grant.length === 0) return;
  const hideHome =
    navRole === "Super Admin" || navRole === "Partner Admin" || navRole === "Client Admin";
  for (const item of NAV_DEFS) {
    if (item.id === "home" && hideHome) continue;
    // DEC-335: never surface create_* nav for Location Admin.
    if (navRole === "Location Admin" && item.need && String(item.need).startsWith("create_")) continue;
    if (item.need && !grant.includes(item.need)) {
      // ASSUMPTION: old create_* keys temporarily map to list nav labels.
      if (!(item.legacyNeed && grant.includes(item.legacyNeed))) continue;
    }
    const a = document.createElement("a");
    a.href = item.href;
    a.textContent = item.label;
    if (item.id === currentNav) a.setAttribute("aria-current", "page");
    navEl.append(a);
  }
  if (navRole === "Location Admin") {
    const switchBtn = document.createElement("button");
    switchBtn.type = "button";
    switchBtn.className = "shell__nav-action";
    switchBtn.textContent = "Switch location";
    switchBtn.addEventListener("click", () => {
      void landLocationAdmin({ forcePicker: true });
    });
    navEl.append(switchBtn);
  }
}

function setCrumbs(parts) {
  if (!crumbsEl) return;
  crumbsEl.replaceChildren();
  if (!parts || !parts.length) {
    crumbsEl.hidden = true;
    return;
  }
  crumbsEl.hidden = false;
  parts.forEach((p, i) => {
    if (i) {
      const sep = h("span", "/");
      sep.className = "crumbs-sep";
      sep.setAttribute("aria-hidden", "true");
      crumbsEl.append(sep);
    }
    const label = typeof p === "string" ? p : p.label;
    const href = typeof p === "string" ? null : p.href;
    if (i === parts.length - 1 || !href) {
      const span = h("span", label);
      span.className = "crumbs-current";
      if (i === parts.length - 1) span.setAttribute("aria-current", "page");
      crumbsEl.append(span);
    } else {
      const a = h("a", label);
      a.href = href;
      crumbsEl.append(a);
    }
  });
}

function h(tag, text) {
  const el = document.createElement(tag);
  if (text !== undefined) el.textContent = text;
  return el;
}

function primaryControl(tag, text) {
  const el = h(tag);
  el.className = "button button--primary btn-primary";
  const press = h("span", text);
  press.className = "btn-primary__press";
  el.append(press);
  return el;
}

function banner(kind, title, text) {
  const b = h("div");
  b.className = "banner banner--" + kind;
  b.setAttribute("role", kind === "error" ? "alert" : "status");
  b.append(h("span", title));
  if (text) b.append(h("p", text));
  return b;
}

function denied() {
  if (leaving) return;
  const back = primaryControl("a", "Back to Home");
  back.href = "#/home";
  const alert = banner("error", "You cannot open this screen", "This screen is not in the server-resolved grant for the current assignment. The item is hidden from the menu. Reaching it directly does not show catalog rows, names, or any other record.");
  alert.setAttribute("role", "alert");
  main.replaceChildren(h("h1", "Access denied"), alert, back);
}

function noAssignment() {
  if (leaving) return;
  const signOut = h("a", "Sign out");
  signOut.href = "/standin/connect/endsession";
  signOut.className = "button button--secondary";
  main.replaceChildren(
    h("h1", "No access, contact your administrator"),
    h("p", "No server-side role or partner assignment was found. Access is denied (DEC-197). This page does not list screens, clients, locations, or catalog values. Nothing here is a grant. The menu is omitted because there is no resolved assignment."),
    signOut,
  );
}

async function showHome() {
  const list = await api("/api/orgs/locations?status=active&page=1&sort=name&dir=asc");
  if (list.status === 403) return noAssignment();
  const rows = list.body?.items ?? list.body?.locations ?? [];
  const total = Number.isFinite(list.body?.total) ? Number(list.body.total) : rows.length;
  main.replaceChildren(h("h1", "Home"));
  setCrumbs([{ label: "Home" }]);
  if (total === 0) {
    main.append(h("h2", "Guided setup"));
    const steps = document.createElement("ol");
    steps.append(h("li", "1  Clients"), h("li", "2  Locations"), h("li", "3  Catalog and access"));
    main.append(steps);
    return;
  }
  main.append(h("p", total + (total === 1 ? " location." : " locations.")));
  const a = h("a", "View locations");
  a.href = "#/locations";
  a.className = "button button--secondary";
  main.append(a);
}

function table(rows) {
  const t = document.createElement("table");
  t.className = "shell__table";
  const head = document.createElement("tr");
  for (const name of ["Location", "Client", "Partner", "Sign-in config", "Actions"]) head.append(h("th", name));
  t.append(head);
  for (const row of rows) {
    const tr = document.createElement("tr");
    const config = h("a", "Sign-in");
    config.href = "/orgs/" + row.partner_id + "/locations/" + row.location_id + "/sign-in";
    const edit = h("a", "Edit");
    edit.href = "#/location-edit?id=" + encodeURIComponent(row.location_id);
    tr.append(
      h("td", row.name),
      h("td", row.client_id || "(unlinked)"),
      h("td", row.partner_id),
      h("td"),
      h("td"),
    );
    tr.children[3].append(config);
    tr.children[4].append(edit);
    t.append(tr);
  }
  return t;
}

async function fillPartners(select) {
  const res = await api("/api/screens/location-partners");
  select.replaceChildren();
  if (res.status !== 200) return false;
  for (const id of res.body.partners ?? []) {
    const o = document.createElement("option");
    o.value = id;
    o.textContent = id;
    select.append(o);
  }
  return select.options.length > 0;
}

function fillSelect(select, options, { blankLabel = "Select…", selected = "" } = {}) {
  select.replaceChildren();
  const blank = document.createElement("option");
  blank.value = "";
  blank.textContent = blankLabel;
  select.append(blank);
  for (const opt of options) {
    const o = document.createElement("option");
    o.value = opt.code ?? opt.value;
    o.textContent = opt.label;
    if (selected && o.value === selected) o.selected = true;
    select.append(o);
  }
  if (selected) select.value = selected;
}

/** Shared US/CA address block for Create location and Create client. */
export async function appendNorthAmericaAddressFields(form, address) {
  function textField(label, fieldName, required, opts = {}) {
    const input = document.createElement("input");
    input.className = "field__input";
    input.name = fieldName;
    if (required) input.required = true;
    if (opts.type) input.type = opts.type;
    if (opts.maxLength) input.maxLength = opts.maxLength;
    if (opts.autocomplete) input.autocomplete = opts.autocomplete;
    if (opts.inputMode) input.inputMode = opts.inputMode;
    if (opts.placeholder) input.placeholder = opts.placeholder;
    const field = h("label");
    field.className = "field";
    field.append(h("span", label), input);
    field.querySelector("span").className = "field__label";
    address[fieldName] = input;
    return field;
  }
  function selectField(label, fieldName, required) {
    const select = document.createElement("select");
    select.className = "field__input";
    select.name = fieldName;
    if (required) select.required = true;
    const field = h("label");
    field.className = "field";
    field.append(h("span", label), select);
    field.querySelector("span").className = "field__label";
    address[fieldName] = select;
    return field;
  }
  const countryField = selectField("Country *", "country", true);
  const regionField = selectField("State / province *", "region", true);
  const zoneField = selectField("Time zone *", "time_zone", true);
  for (const field of [
    textField("Address line 1 *", "address_line_1", true),
    textField("Address line 2 (optional)", "address_line_2", false),
    textField("City *", "city", true),
    countryField,
    regionField,
    textField("ZIP / postal code *", "postal_code", true, {
      autocomplete: "postal-code",
      maxLength: postalMaxLength(DEFAULT_COUNTRY),
      placeholder: "12345 or 12345-6789",
    }),
  ]) form.append(field);

  // Phone: country-code picker (US/CA, both +1) + national input. Server is authoritative.
  const phoneCountry = document.createElement("select");
  phoneCountry.className = "field__input";
  phoneCountry.name = "phone_country";
  phoneCountry.required = true;
  fillSelect(phoneCountry, [
    { code: "US", label: "+1 United States (US)" },
    { code: "CA", label: "+1 Canada (CA)" },
  ], { blankLabel: "", selected: DEFAULT_COUNTRY });
  const phoneCountryField = h("label");
  phoneCountryField.className = "field";
  phoneCountryField.append(h("span", "Phone country *"), phoneCountry);
  phoneCountryField.querySelector("span").className = "field__label";
  address.phone_country = phoneCountry;
  form.append(phoneCountryField);
  form.append(textField("Primary contact phone *", "phone", true, {
    type: "tel",
    autocomplete: "tel",
    inputMode: "tel",
    maxLength: FIELD_LIMITS.phone,
    placeholder: "702 555 0100",
  }));
  form.append(textField("Primary contact email (optional)", "email", false, {
    type: "email",
    autocomplete: "email",
    maxLength: FIELD_LIMITS.email,
    placeholder: "name@example.com",
  }));
  form.append(zoneField);

  // DEC-258/260: dropdowns from GET /api/lookups/* (not hard-coded lists).
  const countries = await loadCountries(api);
  fillSelect(address.country, countries, { blankLabel: "Select a country…", selected: DEFAULT_COUNTRY });
  address._postalRule = null;
  async function applyCountry(opts = {}) {
    const { clearDependent = false } = opts;
    const code = address.country.value;
    address.region.disabled = !code;
    address.time_zone.disabled = !code;
    address.postal_code.disabled = !code;
    if (!code) {
      fillSelect(address.region, [], { blankLabel: "Select a state or province…" });
      fillSelect(address.time_zone, [], { blankLabel: "Select a time zone…" });
      address.region.value = "";
      address.time_zone.value = "";
      address.postal_code.value = "";
      address._postalRule = null;
      return;
    }
    const [regions, zones, rule] = await Promise.all([
      loadRegions(api, code),
      loadTimeZones(api, code),
      loadPostalRule(api, code),
    ]);
    address._postalRule = rule;
    fillSelect(address.region, regions, { blankLabel: "Select a state or province…" });
    fillSelect(address.time_zone, zones, { blankLabel: "Select a time zone…" });
    address.region.required = true;
    address.time_zone.required = true;
    address.postal_code.required = true;
    address.postal_code.maxLength = postalMaxLength(code, rule);
    address.postal_code.placeholder = code === "CA" ? "A1A 1A1" : "12345 or 12345-6789";
    if (clearDependent) {
      // Rules L13 / mock: changing country clears region, postal and tz. Do not re-normalize the old postal.
      address.region.value = "";
      address.time_zone.value = "";
      address.postal_code.value = "";
    } else {
      // F1: normalize without truncating (CA formats only when exactly 6 alphanumerics).
      address.postal_code.value = normalizePostal(code, address.postal_code.value, rule);
    }
    // Phone region follows address country when US/CA (picker default +1).
    if (address.phone_country && (code === "US" || code === "CA")) address.phone_country.value = code;
  }
  address._applyCountry = applyCountry;
  address.country.addEventListener("change", () => { void applyCountry({ clearDependent: true }); });
  address.postal_code.addEventListener("blur", () => {
    const code = address.country.value;
    if (!code) return;
    // F1: write-back formats CA only when exactly 6 chars; never slices extras away.
    address.postal_code.value = normalizePostal(code, address.postal_code.value, address._postalRule);
  });
  await applyCountry();
}

export function addressPayload(address) {
  const postal = address.postal_code.disabled ? "" : address.postal_code.value.trim();
  // DEC-359 PM DEFAULT, TO CONFIRM: UI joins cc + national into one E.164 string; no API/DB change.
  const phone = joinPhoneParts(address.phoneCc?.value || "+1", address.phone.value);
  return {
    address_line_1: address.address_line_1.value.trim(),
    address_line_2: address.address_line_2.value.trim(),
    city: address.city.value.trim(),
    country: address.country.value,
    region: address.region.disabled ? "" : address.region.value.trim(),
    postal_code: postal,
    phone,
    // F5: picker value; server validates IsValidNumberForRegion against it (defaults to address country).
    phone_country: address.phone_country?.value || address.country.value,
    email: address.email.value.trim(),
    time_zone: address.time_zone.value.trim(),
  };
}

export function addressLengthError(address) {
  // Prefer exact owner sentences via addressFieldErrors; keep a length-only fallback.
  const fields = addressFieldErrors(address);
  if (fields.length) return { title: "Check the address", detail: fieldsBannerDetail(fields), fields };
  return null;
}

function showValidationBanner(form, title, fieldsOrDetail) {
  main.querySelector(".banner--error")?.remove();
  form.querySelector(".banner--error")?.remove();
  // Exact owner sentences live in fields[].code (joined by fieldsBannerDetail).
  // Never fall back to a blank/" " detail — that hid the sentence at the banner.
  const detail = typeof fieldsOrDetail === "string"
    ? fieldsOrDetail
    : fieldsBannerDetail(fieldsOrDetail);
  form.prepend(banner("error", title, detail));
}

export async function showCreate(state, editId) {
  const editing = Boolean(editId);
  // Create requires create_location; edit requires list/create AND SA/PA (SSE2 F2 / DEC-335).
  // PutOrgLocation already 403s non-IsAdmin; shell must not paint the form for CA/LA.
  if (editing) {
    if (!(grant.includes("create_location") || grant.includes("list_locations"))) return denied();
    if (navRole !== "Super Admin" && navRole !== "Partner Admin") return denied();
  } else if (!grant.includes("create_location") || navRole === "Location Admin") {
    return denied();
  }
  const role = navRole;
  const isPartnerAdmin = role === "Partner Admin";
  const isClientAdmin = role === "Client Admin";

  const pageHead = h("div");
  pageHead.className = "page-head";
  pageHead.append(h("h1", editing ? "Edit location" : "Create location"));
  // UX-R13: declare lead outside create-only branch so Edit can set the record name.
  const lead = h("p", editing ? "" : LOCATION_PAGE_LEAD);
  lead.className = "page-lead";
  if (!editing) pageHead.append(lead);
  main.replaceChildren(pageHead);
  setCrumbs(
    editing
      ? [{ label: "Locations", href: "#/locations" }, { label: "Location", href: editId ? `#/locations/${editId}` : "#/locations" }, { label: "Edit" }]
      : [{ label: "Locations", href: "#/locations" }, { label: "Create" }],
  );
  if (state === "timeout") {
    main.append(banner("warning", "Timed out", "The request did not finish. Nothing was confirmed."));
  }
  if (flash) {
    main.append(banner(flash.kind, flash.title, flash.text));
    flash = null;
  }

  const form = document.createElement("form");
  form.className = "card location-form";
  form.noValidate = true;
  const partner = document.createElement("select");
  const client = document.createElement("select");
  const name = document.createElement("input");
  const address = {};

  const partnerRows = await fetchAllOrgRows(api, "partners", { status: "active" });
  fillSelect(partner, partnerRows.map((p) => ({
    code: p.partner_id,
    label: p.name,
  })), { blankLabel: "Select a partner" });

  // DEC-275: CA locks Partner + Client to own; PA locks Partner only.
  // On Edit, parents are always fixed plain text (DEC-304/306).
  let partnerReadOnly = editing || ((isPartnerAdmin || isClientAdmin) && partnerRows.length === 1);
  if (partnerReadOnly && partnerRows.length === 1) partner.value = partnerRows[0].partner_id;

  async function loadClientsForPartner(partnerId, selectedClientId) {
    if (!partnerId) {
      fillSelect(client, [], { blankLabel: "Select a partner first" });
      client.disabled = true;
      return [];
    }
    const rows = (await fetchAllOrgRows(api, "clients", { status: "active" }))
      .filter((row) => !partnerId || row.partner_id === partnerId);
    // Prefer scoped API when partner_id filter is supported (still works with list page shape).
    const clientsRes = await api(
      "/api/orgs/clients?partner_id=" + encodeURIComponent(partnerId) + "&status=active&page=1&sort=name&dir=asc",
    );
    const fromApi = clientsRes.status === 200
      ? (clientsRes.body?.items ?? clientsRes.body?.clients ?? rows)
      : rows;
    // If page_size capped results, fall back to full fetch filtered by partner.
    const list = fromApi.length >= 10
      ? rows
      : fromApi;
    fillSelect(client, list.map((row) => ({
      code: row.client_id,
      label: row.name,
    })), { blankLabel: "Select a client", selected: selectedClientId || "" });
    client.disabled = false;
    return list;
  }

  let clientRows = [];
  if (partner.value) clientRows = await loadClientsForPartner(partner.value);
  let clientReadOnly = editing || (isClientAdmin && clientRows.length === 1);
  if (clientReadOnly && clientRows.length === 1) client.value = clientRows[0].client_id;

  const roleHint = !editing && isClientAdmin && partnerReadOnly && clientReadOnly
    ? CA_LOCATION_ROLE_HINT
    : (!editing && partnerReadOnly && !isClientAdmin ? PA_LOCATION_ROLE_HINT : "");

  await appendLocationFields(form, address, api, {
    nameInput: name,
    partnerSelect: partner,
    clientSelect: client,
    partnerReadOnly,
    clientReadOnly,
    partnerLabel: partnerReadOnly
      ? (partnerRows.find((p) => p.partner_id === partner.value)?.name || partnerRows[0]?.name || "")
      : "",
    clientLabel: clientReadOnly
      ? (clientRows.find((c) => c.client_id === client.value)?.name || clientRows[0]?.name || "")
      : "",
    roleHint,
    parentFixedText: editing,
    onPartnerChange: (partnerId) => { void loadClientsForPartner(partnerId); },
  });

  // Pull address: address fields only — no phone, email, or time zone (DEC-145 / DEC-273).
  const pullRow = document.createElement("div");
  pullRow.className = "pull-row";
  const pull = document.createElement("button");
  pull.type = "button";
  pull.className = "button button--secondary btn-secondary";
  pull.textContent = "Pull address from client";
  pull.setAttribute("aria-describedby", "pull-hint");
  const pullHint = h("p", "One-time fill of street, city, country, region, and postal code from the selected client. Does not copy phone, email, or time zone, and does not sync later.");
  pullHint.id = "pull-hint";
  pullHint.className = "field-hint";
  pullRow.append(pull, pullHint);
  const locSection = form.querySelector("#sec-location")?.closest("section");
  if (locSection && locSection.nextSibling) {
    form.insertBefore(pullRow, locSection.nextSibling);
  } else {
    form.append(pullRow);
  }

  const actions = document.createElement("div");
  actions.className = "actions";
  // DEC-295: Edit save says "Save".
  const submit = primaryControl("button", editing ? "Save" : "Create location");
  submit.type = "submit";
  const cancel = document.createElement("a");
  cancel.className = "button button--secondary btn-secondary";
  cancel.textContent = "Cancel";
  cancel.href = editing && editId ? `#/locations/${editId}` : "#/locations";
  actions.append(submit, cancel);
  form.append(actions);

  if (!partner.value) {
    fillSelect(client, [], { blankLabel: "Select a partner first" });
    client.disabled = true;
  } else if (!clientRows.length) {
    clientRows = await loadClientsForPartner(partner.value);
  }

  if (!partnerRows.length && !editing) {
    partner.disabled = true;
    submit.disabled = true;
    pull.disabled = true;
    form.prepend(banner("info", "No partners", "Create a partner and client before creating a location."));
  }

  async function fillAddressFromClient(clientId) {
    if (!clientId) return;
    const got = await api("/api/orgs/clients/" + clientId);
    if (got.status !== 200 || !got.body?.address) return;
    const a = got.body.address;
    address.address_line_1.value = a.address_line_1 ?? "";
    address.address_line_2.value = a.address_line_2 ?? "";
    address.city.value = a.city ?? "";
    if (a.country) {
      address.country.value = a.country;
      await address._applyCountry();
      address.region.value = a.region ?? "";
      address.postal_code.value = a.postal_code ?? "";
      if (a.country === "US" || a.country === "CA") address.phone_country.value = a.country;
    }
    // Intentionally do not copy phone, email, or time_zone.
  }
  pull.addEventListener("click", () => { void fillAddressFromClient(client.value); });

  if (editing) {
    const got = await api("/api/orgs/locations/" + editId);
    if (got.status !== 200) {
      main.append(banner("error", "Not found", "That location is not available."));
      return;
    }
    if (got.body.status === "inactive") {
      location.hash = `#/locations/${editId}`;
      return;
    }
    name.value = got.body.name ?? "";
    // UX-R13: page lead under Edit title is the record name.
    lead.textContent = got.body.name || "";
    if (!lead.isConnected) pageHead.append(lead);
    // Resolve partner from client when API returns client_id.
    let partnerId = got.body.partner_id || "";
    if (got.body.client_id && !partnerId) {
      const cGot = await api("/api/orgs/clients/" + got.body.client_id);
      if (cGot.status === 200) partnerId = cGot.body.partner_id || "";
    }
    if (partnerId) {
      // Ensure option exists even if not in active page.
      if (![...partner.options].some((o) => o.value === partnerId)) {
        const o = document.createElement("option");
        o.value = partnerId;
        o.textContent = got.body.partner_name || partnerId;
        partner.append(o);
      }
      partner.value = partnerId;
      clientRows = await loadClientsForPartner(partnerId, got.body.client_id || "");
    }
    if (got.body.client_id) {
      if (![...client.options].some((o) => o.value === got.body.client_id)) {
        const o = document.createElement("option");
        o.value = got.body.client_id;
        o.textContent = got.body.client_name || got.body.client_id;
        client.append(o);
      }
      client.value = got.body.client_id;
    }
    // Refresh fixed-parent labels after values are known (DEC-306).
    const partnerRo = form.querySelector("#partner-readonly");
    if (partnerRo) {
      partnerRo.textContent =
        partner.selectedOptions?.[0]?.textContent || got.body.partner_name || partner.value;
    }
    const clientRo = form.querySelector("#client-readonly");
    if (clientRo) {
      clientRo.textContent =
        client.selectedOptions?.[0]?.textContent || got.body.client_name || client.value;
    }
    // Hide pull-address on edit (parent fixed; address already loaded).
    pullRow.hidden = true;
    const a = got.body.address;
    if (a) {
      address.address_line_1.value = a.address_line_1 ?? "";
      address.address_line_2.value = a.address_line_2 ?? "";
      address.city.value = a.city ?? "";
      if (a.country) {
        address.country.value = a.country;
        await address._applyCountry();
        address.region.value = a.region ?? "";
        address.postal_code.value = a.postal_code ?? "";
        address.time_zone.value = a.time_zone ?? "";
        fillPhoneFields(address.phoneCc, address.phone, a.phone_e164 || a.phone || "");
        address.email.value = a.email ?? "";
        if (a.country === "US" || a.country === "CA") address.phone_country.value = a.country;
      }
    }
    setCrumbs([
      { label: "Locations", href: "#/locations" },
      { label: got.body.name || "Location", href: `#/locations/${editId}` },
      { label: "Edit" },
    ]);
  }

  form.addEventListener("submit", async (ev) => {
    ev.preventDefault();
    clearLocationErrors(form);
    const fields = [];
    if (!partner.value) fields.push({ field: "partner_id", code: SELECT_A_PARTNER });
    if (!client.value) fields.push({ field: "client_id", code: SELECT_A_CLIENT });
    const nameMsg = locationNameClientError(name.value);
    if (nameMsg) fields.push({ field: "name", code: nameMsg });
    for (const f of addressFieldErrors(address)) fields.push(f);
    if (fields.length) {
      renderLocationErrors(form, fields);
      return;
    }
    submit.disabled = true;
    const body = {
      client_id: client.value,
      name: name.value.trim(),
      address: addressPayload(address),
    };
    let res;
    try {
      res = await api(editing ? "/api/orgs/locations/" + editId : "/api/orgs/locations", {
        method: editing ? "PUT" : "POST",
        headers: { "content-type": "application/json" },
        body: JSON.stringify(body),
        signal: AbortSignal.timeout(12000),
      });
    } catch {
      if (editing) return showCreate("timeout", editId);
      location.hash = "#/locations/new";
      return showCreate("timeout");
    }
    if (res.status === 408) return showCreate("timeout", editId);
    if (res.status >= 400) {
      if (res.status === 422 && Array.isArray(res.body?.fields) && res.body.fields.length) {
        renderLocationErrors(form, res.body.fields);
      } else {
        const detail = res.body?.error || "The server refused the request.";
        showValidationBanner(form, editing ? "Could not save the location" : "Could not create the location", detail);
      }
      submit.disabled = false;
      return;
    }
    const id = res.body?.location_id || editId;
    flash = {
      kind: "info",
      title: editing ? "Saved" : "Created",
      text: "Location " + (res.body?.name || "") + " was accepted.",
    };
    location.hash = "#/locations/" + encodeURIComponent(id);
    submit.disabled = false;
  });
  main.append(form);
}

async function showPartners(editId) {
  const editing = Boolean(editId);
  if (!editing && !grant.includes("create_partner")) return denied();
  if (editing && !grant.includes("create_partner") && !grant.includes("list_partners")) return denied();
  const pageHead = h("div");
  pageHead.className = "page-head";
  pageHead.append(h("h1", editing ? "Edit partner" : "Create partner"));
  // UX-R13: declare lead outside create-only branch so Edit can set the record name.
  const lead = h("p", editing ? "" : "Add a partner organization.");
  lead.className = "page-lead";
  if (!editing) pageHead.append(lead);
  main.replaceChildren(pageHead);
  setCrumbs(
    editing
      ? [{ label: "Partners", href: "#/partners" }, { label: "Partner", href: editId ? `#/partners/${editId}` : "#/partners" }, { label: "Edit" }]
      : [{ label: "Partners", href: "#/partners" }, { label: "Create" }],
  );
  if (flash) {
    main.append(banner(flash.kind, flash.title, flash.text));
    flash = null;
  }
  const form = document.createElement("form");
  form.className = "card partner-form";
  form.noValidate = true;
  const name = document.createElement("input");
  const address = {};
  await appendPartnerFields(form, address, api, { nameInput: name });
  const actions = document.createElement("div");
  actions.className = "actions";
  const submit = primaryControl("button", editing ? "Save" : "Create partner");
  submit.type = "submit";
  const cancel = document.createElement("a");
  cancel.className = "button button--secondary btn-secondary";
  cancel.textContent = "Cancel";
  cancel.href = editing && editId ? `#/partners/${editId}` : "#/partners";
  actions.append(submit, cancel);
  form.append(actions);
  if (editing) {
    const got = await api("/api/orgs/partners/" + editId);
    if (got.status !== 200) {
      main.append(banner("error", "Not found", "That partner is not available."));
      return;
    }
    if (got.body.status === "inactive") {
      location.hash = `#/partners/${editId}`;
      return;
    }
    name.value = got.body.name ?? "";
    // UX-R13: page lead under Edit title is the record name.
    lead.textContent = got.body.name || "";
    if (!lead.isConnected) pageHead.append(lead);
    setCrumbs([
      { label: "Partners", href: "#/partners" },
      { label: got.body.name || "Partner", href: `#/partners/${editId}` },
      { label: "Edit" },
    ]);
    const a = got.body.address ?? {};
    address.address_line_1.value = a.address_line_1 ?? "";
    address.address_line_2.value = a.address_line_2 ?? "";
    address.city.value = a.city ?? "";
    if (a.country) {
      address.country.value = a.country;
      await address._applyCountry();
      address.region.value = a.region ?? "";
      address.postal_code.value = a.postal_code ?? "";
      address.time_zone.value = a.time_zone ?? "";
      fillPhoneFields(address.phoneCc, address.phone, a.phone_e164 || a.phone || "");
      address.email.value = a.email ?? "";
      if (a.country === "US" || a.country === "CA") {
        address.phone_country.value = a.country;
      }
    }
  }
  form.addEventListener("submit", async (ev) => {
    ev.preventDefault();
    clearPartnerErrors(form);
    const clientFields = [];
    const nameMsg = entityNameError("partner", name.value);
    if (nameMsg) clientFields.push({ field: "name", code: nameMsg });
    for (const f of addressFieldErrors(address)) clientFields.push(f);
    if (clientFields.length) {
      renderPartnerErrors(form, clientFields);
      return;
    }
    submit.disabled = true;
    const body = { name: name.value.trim(), address: addressPayload(address) };
    const path = editing ? "/api/orgs/partners/" + editId : "/api/orgs/partners";
    const method = editing ? "PUT" : "POST";
    let res;
    try {
      res = await api(path, {
        method,
        headers: { "content-type": "application/json" },
        body: JSON.stringify(body),
        signal: AbortSignal.timeout(12000),
      });
    } catch {
      showValidationBanner(form, "Timed out", "The request did not finish. Nothing was confirmed.");
      submit.disabled = false;
      return;
    }
    if (res.status >= 400) {
      if (res.status === 422 && Array.isArray(res.body?.fields) && res.body.fields.length) {
        renderPartnerErrors(form, res.body.fields);
      } else {
        const detail = res.body?.error || "The server refused the request.";
        showValidationBanner(form, "Could not save the partner", detail);
      }
      submit.disabled = false;
      return;
    }
    const id = res.body?.partner_id || editId;
    flash = {
      kind: "info",
      title: editing ? "Saved" : "Created",
      text: "Partner " + (res.body?.name || "") + " was accepted.",
    };
    location.hash = "#/partners/" + encodeURIComponent(id);
    submit.disabled = false;
  });
  main.append(form);
}

async function showConfig(selectedLocationId) {
  // Config picker: load active locations across pages.
  const rows = await fetchAllOrgRows(api, "locations", { status: "active" });
  if (!grant.includes("config") && rows.length === 0) {
    const probe = await api("/api/orgs/locations?status=active&page=1");
    if (probe.status === 403) return denied();
  }
  main.replaceChildren(h("h1", "Sign-in configuration"));
  if (rows.length === 0) {
    main.append(banner("info", "No locations", "Create a location before configuring sign-in."));
    return;
  }
  const select = document.createElement("select");
  select.className = "field__input";
  select.id = "signin-config-location";
  select.setAttribute("aria-label", "Location");
  for (const row of rows) {
    const o = document.createElement("option");
    o.value = row.location_id;
    o.textContent = row.name;
    if (selectedLocationId && row.location_id === selectedLocationId) o.selected = true;
    select.append(o);
  }
  if (selectedLocationId && ![...select.options].some((o) => o.value === selectedLocationId)) {
    select.value = rows[0].location_id;
  }
  const out = h("div");
  async function load() {
    const res = await api("/api/orgs/locations/" + select.value + "/login-config");
    out.replaceChildren();
    if (res.status !== 200) {
      out.append(banner("error", "Not available", "The server did not return this configuration."));
      return;
    }
    const dl = document.createElement("dl");
    dl.className = "card";
    for (const key of ["name", "slug", "provider_kind", "display_name", "mfa_required"]) {
      dl.append(h("dt", key), h("dd", String(res.body[key] ?? "")));
    }
    out.append(dl);
  }
  select.addEventListener("change", load);
  const locationLabel = h("label", "Location");
  locationLabel.htmlFor = select.id;
  locationLabel.className = "field__label";
  main.append(locationLabel, select, out);
  await load();
}

const catalogNames = [
  ["01", "Catalog release", "catalog_release"],
  ["02", "Transaction type", "transaction_type"],
  ["03", "Channel", "channel"],
  ["04", "Device category", "device_category"],
  ["05", "Manufacturer", "manufacturer"],
  ["06", "Device model", "device_model"],
  ["07", "Hardware capability kind", "hardware_capability_kind"],
  ["08", "Model hardware claim", "model_hardware_claim"],
  ["09", "Card network", "card_network"],
  ["10", "Card funding class", "card_funding_class"],
  ["11", "Payment rail", "payment_rail"],
  ["12", "Check instrument kind", "check_instrument_kind"],
  ["13", "Check drawer class", "check_drawer_class"],
  ["14", "Check purpose", "check_purpose"],
  ["15", "Processor", "processor"],
  ["16", "Transaction status", "transaction_status"],
  ["17", "Reason code", "reason_code"],
  ["18", "ID document type", "id_document_type"],
  ["19", "Currency", "currency"],
  ["20", "Fee type", "fee_type"],
];

async function showCatalog() {
  const res = await api("/api/screens/catalog");
  if (res.status !== 200) return denied();
  main.replaceChildren(h("h1", "Catalog"));
  const ul = document.createElement("ul");
  for (const [n, title, wire] of catalogNames) {
    const li = document.createElement("li");
    const a = h("a", n + " " + title);
    // F-23. admin-shell serves ui/catalog-presentation under /catalog (see server.mjs).
    a.href = "/catalog/#/family/" + wire + "/list";
    li.append(a);
    ul.append(li);
  }
  main.append(ul);
}

export async function showClients(editId) {
  // DEC-303: CA has no client create/edit; my_client is read-only detail.
  if (navRole === "Client Admin") return denied();
  const editing = Boolean(editId);
  if (!editing && !grant.includes("create_client")) return denied();
  if (editing && !(grant.includes("create_client") || grant.includes("list_clients"))) return denied();
  if (!editing) {
    const res = await api("/api/screens/create-client");
    if (res.status === 403) return denied();
  }
  const role = navRole;
  const isPartnerAdmin = role === "Partner Admin";

  const pageHead = h("div");
  pageHead.className = "page-head";
  pageHead.append(h("h1", editing ? "Edit client" : "Create client"));
  // UX-R13: declare lead outside create-only branch so Edit can set the record name.
  const lead = h("p", editing ? "" : CLIENT_PAGE_LEAD);
  lead.className = "page-lead";
  if (!editing) pageHead.append(lead);
  main.replaceChildren(pageHead);
  setCrumbs(
    editing
      ? [{ label: "Clients", href: "#/clients" }, { label: "Client", href: editId ? `#/clients/${editId}` : "#/clients" }, { label: "Edit" }]
      : [{ label: "Clients", href: "#/clients" }, { label: "Create" }],
  );
  if (flash) {
    main.append(banner(flash.kind, flash.title, flash.text));
    flash = null;
  }

  const form = document.createElement("form");
  form.className = "card client-form";
  form.noValidate = true;
  const partner = document.createElement("select");
  const name = document.createElement("input");
  const address = {};

  const partnerRows = await fetchAllOrgRows(api, "partners", { status: "active" });
  fillSelect(partner, partnerRows.map((p) => ({
    code: p.partner_id,
    label: p.name,
  })), { blankLabel: "Select a partner" });

  // Create: PA partner read-only when single. Edit: always fixed plain text (DEC-306).
  const partnerReadOnly = editing || (isPartnerAdmin && partnerRows.length === 1);
  if (partnerReadOnly && partnerRows.length === 1) {
    partner.value = partnerRows[0].partner_id;
  }

  await appendClientFields(form, address, api, {
    nameInput: name,
    partnerSelect: partner,
    partnerReadOnly,
    partnerLabel: partnerReadOnly ? (partnerRows[0]?.name || "") : "",
    partnerHint: !editing && partnerReadOnly ? PA_CLIENT_PARTNER_HINT : "",
    parentFixedText: editing,
  });

  const actions = document.createElement("div");
  actions.className = "actions";
  const submit = primaryControl("button", editing ? "Save" : "Create client");
  submit.type = "submit";
  const cancel = document.createElement("a");
  cancel.className = "button button--secondary btn-secondary";
  cancel.textContent = "Cancel";
  cancel.href = editing && editId ? `#/clients/${editId}` : "#/clients";
  actions.append(submit, cancel);
  form.append(actions);

  if (!partnerRows.length && !editing) {
    partner.disabled = true;
    submit.disabled = true;
    form.prepend(banner("info", "No partners", "Create a partner before creating a client."));
  }

  if (editing) {
    const got = await api("/api/orgs/clients/" + editId);
    if (got.status !== 200) {
      main.append(banner("error", "Not found", "That client is not available."));
      return;
    }
    if (got.body.status === "inactive") {
      location.hash = `#/clients/${editId}`;
      return;
    }
    if (got.body.partner_id && ![...partner.options].some((o) => o.value === got.body.partner_id)) {
      const o = document.createElement("option");
      o.value = got.body.partner_id;
      o.textContent = got.body.partner_name || got.body.partner_id;
      partner.append(o);
    }
    partner.value = got.body.partner_id ?? "";
    name.value = got.body.name ?? "";
    // UX-R13: page lead under Edit title is the record name.
    lead.textContent = got.body.name || "";
    if (!lead.isConnected) pageHead.append(lead);
    const partnerRo = form.querySelector("#partner-readonly");
    if (partnerRo) {
      partnerRo.textContent =
        partner.selectedOptions?.[0]?.textContent || got.body.partner_name || partner.value;
    }
    setCrumbs([
      { label: "Clients", href: "#/clients" },
      { label: got.body.name || "Client", href: `#/clients/${editId}` },
      { label: "Edit" },
    ]);
    const a = got.body.address ?? {};
    address.address_line_1.value = a.address_line_1 ?? "";
    address.address_line_2.value = a.address_line_2 ?? "";
    address.city.value = a.city ?? "";
    if (a.country) {
      address.country.value = a.country;
      await address._applyCountry();
      address.region.value = a.region ?? "";
      address.postal_code.value = a.postal_code ?? "";
      address.time_zone.value = a.time_zone ?? "";
      fillPhoneFields(address.phoneCc, address.phone, a.phone_e164 || a.phone || "");
      address.email.value = a.email ?? "";
      if (a.country === "US" || a.country === "CA") address.phone_country.value = a.country;
    }
  }

  form.addEventListener("submit", async (ev) => {
    ev.preventDefault();
    clearClientErrors(form);
    const clientFields = [];
    if (!partner.value) clientFields.push({ field: "partner_id", code: SELECT_A_PARTNER });
    const nameMsg = entityNameError("client", name.value);
    if (nameMsg) clientFields.push({ field: "name", code: nameMsg });
    for (const f of addressFieldErrors(address)) clientFields.push(f);
    if (clientFields.length) {
      renderClientErrors(form, clientFields);
      return;
    }
    submit.disabled = true;
    const body = {
      partner_id: partner.value,
      name: name.value.trim(),
      address: addressPayload(address),
    };
    const path = editing ? "/api/orgs/clients/" + editId : "/api/screens/create-client";
    const method = editing ? "PUT" : "POST";
    let write;
    try {
      write = await api(path, {
        method,
        headers: { "content-type": "application/json" },
        body: JSON.stringify(body),
        signal: AbortSignal.timeout(12000),
      });
    } catch {
      showValidationBanner(form, "Timed out", "The request did not finish. Nothing was confirmed.");
      submit.disabled = false;
      return;
    }
    if (write.status >= 400) {
      if (write.status === 422 && Array.isArray(write.body?.fields) && write.body.fields.length) {
        renderClientErrors(form, write.body.fields);
      } else {
        const detail = write.body?.error || "The server refused the request.";
        showValidationBanner(form, editing ? "Could not save the client" : "Could not create the client", detail);
      }
      submit.disabled = false;
      return;
    }
    const id = write.body?.client_id || editId;
    flash = {
      kind: "info",
      title: editing ? "Saved" : "Created",
      text: "Client " + (write.body?.name || "") + " was accepted.",
    };
    location.hash = "#/clients/" + encodeURIComponent(id);
    submit.disabled = false;
  });
  main.append(form);
}

async function showEntityDetail(entity, id, navSelf) {
  return showOrgDetail({
    main,
    api,
    role: navRole,
    kind: entity,
    id,
    denied,
    flash,
    clearFlash: () => { flash = null; },
    setCrumbs,
    navSelf: Boolean(navSelf),
    redraw,
  });
}

async function draw() {
  const me = await api("/api/nav");
  if (me.status === 401) return;
  const productName = productNameFromConfig(me.body);
  applyProductName(document.querySelector(".admin-lockup__name"), productName);
  applyProductName(document.querySelector(".mobile-lockup__name"), productName);
  if (productName) document.title = productName;
  const signedIn = document.querySelector("#signed-in");
  navRole = typeof me.body?.role === "string" ? me.body.role : "";
  if (signedIn) {
    // UX-R11 ASSUMPTION: show role only (pack match). Drop "Signed in as UUID · Role:".
    signedIn.textContent = navRole || "";
  }
  grant = me.status === 200 ? (me.body.screens ?? []) : [];
  const deep = orgsRoute();
  let r = parseRoute();

  // DEC-333: retire Home as landing for SA/PA/CA; replace hash so evidence shows the list URL.
  // DEC-334: LA stays on #/home as the picker/detail entry.
  if (!deep && r.view === "home") {
    const dest = landingHashForRole(navRole);
    if (dest && dest !== "#/home") {
      const cur = location.hash || "#/home";
      if (cur !== dest) history.replaceState(null, "", dest);
      r = parseRoute();
    }
  }

  renderNav(deep ? "locations" : r.nav);
  setCrumbs([]);
  if (grant.length === 0) return noAssignment();
  if (deep?.kind === "create") return showCreate();
  if (deep?.kind === "config") return showConfig(deep.locationId);

  if (r.view === "denied") return denied();
  // DEC-334: LA Home → picker / single-location detail. showHome kept for non-LA.
  if (r.view === "home") {
    if (navRole === "Location Admin") return landLocationAdmin();
    return showHome();
  }
  if (r.view === "config") return showConfig();
  if (r.view === "catalog") return showCatalog();
  if (r.view === "location-create-admin") return showCreate();

  if (r.view === "my-partner") {
    if (!grant.includes("my_partner")) return denied();
    const id = await resolveMyOrgId(api, "partner");
    if (!id) {
      main.replaceChildren(h("h1", "My partner"), h("p", "No partner is assigned."));
      return;
    }
    return showEntityDetail("partner", id, true);
  }
  if (r.view === "my-client") {
    if (!grant.includes("my_client")) return denied();
    const id = await resolveMyOrgId(api, "client");
    if (!id) {
      main.replaceChildren(h("h1", "My client"), h("p", "No client is assigned."));
      return;
    }
    return showEntityDetail("client", id, true);
  }

  if (r.view === "list") {
    const kind = r.kind; // partners|clients|locations
    return showOrgList({
      main,
      api,
      grant,
      role: navRole,
      kind,
      denied,
      setCrumbs: (parts) => setCrumbs(parts),
    });
  }
  if (r.view === "detail") {
    if (!r.id) return denied();
    return showEntityDetail(r.entity, r.id, false);
  }
  if (r.view === "create") {
    if (r.entity === "partner") return showPartners();
    if (r.entity === "client") return showClients();
    if (r.entity === "location") return showCreate();
  }
  if (r.view === "edit") {
    if (!r.id) return denied();
    if (r.entity === "partner") return showPartners(r.id);
    if (r.entity === "client") return showClients(r.id);
    if (r.entity === "location") return showCreate(undefined, r.id);
  }
}

export let started = Promise.resolve();
export function redraw() {
  started = draw();
  return started;
}
function wireMobileNav() {
  const shell = document.querySelector(".shell");
  const btn = document.querySelector("#shell-menu-btn");
  if (!shell || !btn) return;
  btn.addEventListener("click", () => {
    const open = shell.classList.toggle("nav-open");
    btn.setAttribute("aria-expanded", open ? "true" : "false");
    btn.setAttribute("aria-label", open ? "Close menu" : "Open menu");
  });
  navEl?.addEventListener("click", (ev) => {
    if (ev.target.closest("a") && shell.classList.contains("nav-open")) {
      shell.classList.remove("nav-open");
      btn.setAttribute("aria-expanded", "false");
      btn.setAttribute("aria-label", "Open menu");
    }
  });
}

if (main) {
  wireMobileNav();
  window.addEventListener("hashchange", () => { started = draw(); });
  started = draw();
}
