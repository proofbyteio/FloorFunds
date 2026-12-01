// DEC-237. Location name is required and posted as the existing name field.
// REQ-068: the form asks for Partner, then Client, then Location name. PQ-329: the name is
// 2 to 100 Unicode scalars. DEC-258/260: countries, regions, time zones and the postal rule
// come from GET /api/lookups/*; no country is preselected. Create opens the new detail page.
import { spawnSync } from "node:child_process";
import { readFileSync, writeFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import { allNodes, el, findNamed, hasHeading, installDom, settle, textsOf } from "./fake-dom.mjs";

const repo = join(dirname(fileURLToPath(import.meta.url)), "..", "..");
const validator = join(repo, "src/Admin.Api/LoginConfigInput.cs");
let failed = 0;
function check(name, ok, detail) {
  if (ok) console.log("PASS " + name);
  else { failed += 1; console.log("FAIL " + name + (detail ? " :: " + detail : "")); }
}

const partner = "11111111-1111-4111-8111-111111111111";
const clientId = "33333333-3333-4333-8333-333333333333";
const locationId = "22222222-2222-4222-8222-222222222222";
const posts = [];

const main = el("main");
const { loc } = installDom({
  fixed: { "#main": main, "#nav": el("nav"), "#signed-in": el("p"), ".admin-lockup__name": el("p") },
  hash: "#/locations/new",
});

globalThis.fetch = async (url, opts) => {
  const u = new URL(String(url), "http://shell.test");
  const path = u.pathname;
  const status = u.searchParams.get("status") || "active";
  const country = u.searchParams.get("country");
  if (path === "/api/nav") return json(200, { screens: ["create_location", "list_locations"], product_name: "Northwind", role: "Super Admin" });
  if (path === "/api/orgs/partners") {
    const items = status === "active" ? [{ partner_id: partner, name: "Acme Partner", status: "active" }] : [];
    return json(200, { items, total: items.length });
  }
  if (path === "/api/orgs/clients") {
    const mine = u.searchParams.get("partner_id") === partner && status === "active";
    const items = mine ? [{ client_id: clientId, partner_id: partner, name: "Acme Client", status: "active" }] : [];
    return json(200, { items, total: items.length });
  }
  // Same shapes as LoginConfigApi.Lookups: labels carry " (CODE)", which the form strips.
  if (path === "/api/lookups/countries") return json(200, { countries: [{ code: "CA", label: "Canada (CA)" }, { code: "US", label: "United States (US)" }] });
  if (path === "/api/lookups/regions") return json(200, { regions: country === "US" ? [{ code: "NV", label: "Nevada (NV)" }] : [{ code: "ON", label: "Ontario (ON)" }] });
  if (path === "/api/lookups/time-zones") return json(200, { time_zones: country === "US" ? [{ value: "America/Los_Angeles", label: "Pacific (America/Los_Angeles)" }] : [{ value: "America/Toronto", label: "Eastern (America/Toronto)" }] });
  if (path === "/api/lookups/postal-rule") {
    return json(200, country === "US"
      ? { pattern: "^\\d{5}(-\\d{4})?$", max_length: 10, normalize: "us_zip" }
      : { pattern: "^[A-Z]\\d[A-Z] \\d[A-Z]\\d$", max_length: 7, normalize: "ca_postal" });
  }
  if (path === "/api/orgs/locations" && opts && opts.method === "POST") {
    const body = JSON.parse(opts.body);
    posts.push(body);
    return json(201, { location_id: locationId, name: body.name });
  }
  if (path === "/api/orgs/locations/" + locationId) {
    return json(200, { location_id: locationId, name: "North Desk", status: "active", client_id: clientId, client_name: "Acme Client", partner_id: partner, partner_name: "Acme Partner", address: { address_line_1: "1 Main St", city: "Las Vegas", country: "US", region: "NV", postal_code: "89101", phone: "+17025550198", time_zone: "America/Los_Angeles" } });
  }
  if (path === "/api/orgs/clients/" + clientId) {
    return json(200, { client_id: clientId, name: "Acme Client", status: "active", partner_id: partner, partner_name: "Acme Partner" });
  }
  return json(404, {});
};
function json(status, body) {
  return { status, ok: status >= 200 && status < 300, async text() { return JSON.stringify(body); } };
}
const tick = () => new Promise((r) => setTimeout(r, 20));

const shell = await import("./shell.js");
await settle(shell);

check("blank-location-name-is-rejected-by-the-client", shell.locationNameClientError("  ") === "Enter a location name.", shell.locationNameClientError("  "));
check("location-name-limit-is-2-to-100-scalars",
  shell.locationNameClientError("n".repeat(101)) === "Location name must be 2 to 100 characters."
  && shell.locationNameClientError("n") === "Location name must be 2 to 100 characters."
  && shell.locationNameClientError("n".repeat(100)) === ""
  && shell.locationNameClientError("North Desk") === "");

const form = allNodes(main).find((n) => n.tag === "form");
check("create-location-form-is-shown", hasHeading(main, "Create location") && Boolean(form));
const field = (name) => findNamed(form, name);
const labels = allNodes(form).filter((n) => n.tag === "label").map((n) => n.text);
check("partner-then-client-then-location-name",
  labels[0] === "Partner" && labels[1] === "Client" && labels[2] === "Location name" && labels[3] === "Country",
  labels.join(" | "));

const nameInput = field("name");
// DEC-351 / DEC-430: 100 Unicode scalars (data-scalar-max); HTML maxlength is 2x; no placeholder.
check("location-name-has-no-placeholder",
  nameInput && nameInput.required === true && !nameInput.placeholder
  && nameInput.dataset.scalarMax === "100" && nameInput.maxLength === 200,
  `scalarMax=${nameInput?.dataset.scalarMax} maxLength=${nameInput?.maxLength}`);

const partnerSel = field("partner_id");
const clientSel = field("client_id");
check("client-picker-waits-for-a-partner", clientSel.disabled === true && clientSel.options.every((o) => !o.value));
partnerSel.value = partner;
partnerSel.listeners.change({ target: partnerSel });
await tick();
check("client-picker-lists-the-partners-active-clients",
  clientSel.disabled === false && clientSel.options.filter((o) => o.value).map((o) => o.value + "=" + o.text).join(",") === clientId + "=Acme Client",
  clientSel.options.map((o) => o.value).join(","));
clientSel.value = clientId;

nameInput.value = "   ";
await form.listeners.submit({ preventDefault() {} });
check("blank-name-does-not-submit",
  posts.length === 0 && textsOf(form).includes("Enter a location name."), String(posts.length));

const country = field("country");
const region = field("region");
const postal = field("postal_code");
const zone = field("time_zone");
const phone = field("phone");
const email = field("email");
check("country-starts-unselected-and-lists-lookup-countries",
  country?.value === ""
  && country.options.filter((o) => o.value).map((o) => o.value + "=" + o.text).join(",") === "CA=Canada,US=United States",
  country?.options?.map((o) => o.value + "=" + o.text).join(","));
check("region-postal-timezone-wait-for-a-country",
  region?.disabled === true && postal?.disabled === true && zone?.disabled === true);

country.value = "US";
country.listeners.change();
await tick();
const labelsUs = allNodes(form).filter((n) => n.tag === "label").map((n) => n.text);
check("state-is-a-required-select-for-us",
  region.tag === "select" && region.required === true && region.disabled === false
  && region.options.some((o) => o.value === "NV") && labelsUs.includes("State") && labelsUs.includes("ZIP code"),
  labelsUs.join(" | "));
check("timezone-is-a-required-select",
  zone.tag === "select" && zone.required === true && zone.disabled === false
  && zone.options.some((o) => o.value === "America/Los_Angeles"));
check("postal-phone-email-have-scalar-limits",
  postal.dataset.scalarMax === "10" && postal.maxLength === 20
  && phone.dataset.scalarMax === "32" && email.dataset.scalarMax === "100" && email.type === "email",
  `postal=${postal.dataset.scalarMax}/${postal.maxLength} phone=${phone.dataset.scalarMax} email=${email.dataset.scalarMax}/${email.type}`);

nameInput.value = "North Desk";
field("address_line_1").value = "1 Main St";
field("city").value = "Las Vegas";
region.value = "NV";
postal.value = "89101";
zone.value = "America/Los_Angeles";
phone.value = "7025550198";
await form.listeners.submit({ preventDefault() {} });
check("valid-form-posts-client-name-and-address",
  posts.length === 1
  && posts[0].client_id === clientId
  && posts[0].name === "North Desk"
  && posts[0].address?.country === "US"
  && posts[0].address?.region === "NV"
  && posts[0].address?.postal_code === "89101"
  && posts[0].address?.time_zone === "America/Los_Angeles"
  && posts[0].address?.phone === "+17025550198",
  JSON.stringify(posts[0] ?? null));

await settle(shell);
const banners = allNodes(main).filter((n) => String(n.className).includes("banner")).map((n) => textsOf(n).join(": "));
check("created-location-opens-its-detail-page",
  loc.hash === "#/locations/" + locationId && hasHeading(main, "North Desk") && banners.some((b) => b.startsWith("Created")),
  `hash=${loc.hash} banners=${banners.join(" | ")}`);

if (!process.argv.includes("--child")) {
  const good = spawnSync("dotnet", ["run", "--project", "src/Admin.Api/Admin.Api.csproj", "--no-restore", "--", "--name-required-check"], {
    cwd: repo, encoding: "utf8",
  });
  const goodOut = (good.stdout || "") + (good.stderr || "");
  check("blank-location-name-is-rejected-by-the-server", goodOut.includes("PASS create-rejects-blank-location-name"), goodOut.trim().split("\n").slice(-8).join(" | "));
  const original = readFileSync(validator, "utf8");
  const needle = 'if (!o.TryGetProperty("name", out var nm)) errs.Add(new("name", "required"));';
  const mutated = original.replace(needle, 'if (!o.TryGetProperty("name", out var nm)) { }');
  check("server-required-check-is-present", mutated !== original);
  let out = "";
  try {
    writeFileSync(validator, mutated);
    const built = spawnSync("dotnet", ["run", "--project", "src/Admin.Api/Admin.Api.csproj", "--no-restore", "--", "--name-required-check"], {
      cwd: repo, encoding: "utf8",
    });
    out = (built.stdout || "") + (built.stderr || "");
  } finally {
    writeFileSync(validator, original);
  }
  check("mutant-dropped-name-required-killed", out.includes("FAIL create-rejects-blank-location-name"), out.trim().split("\n").slice(-5).join(" | "));
}

if (failed !== 0) process.exit(1);
