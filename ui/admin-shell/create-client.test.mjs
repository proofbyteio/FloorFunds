// Create client: partner picker, client name, then the shared address controls.
// DEC-258/260: countries, regions, time zones and the postal rule come from GET /api/lookups/*;
// no country is preselected. The write is live (POST /api/screens/create-client), no longer held.
import { allNodes, el, findNamed, hasHeading, installDom, settle, textsOf } from "./fake-dom.mjs";

let failed = 0;
function check(name, ok, detail) {
  if (ok) console.log("PASS " + name);
  else { failed += 1; console.log("FAIL " + name + (detail ? " :: " + detail : "")); }
}

const partner = "11111111-1111-4111-8111-111111111111";
const clientId = "33333333-3333-4333-8333-333333333333";
const posts = [];
let refuse = false;

const main = el("main");
const { loc } = installDom({
  fixed: { "#main": main, "#nav": el("nav"), "#signed-in": el("p"), ".admin-lockup__name": el("p") },
  hash: "#/clients/new",
});

globalThis.fetch = async (url, opts) => {
  const u = new URL(String(url), "http://shell.test");
  const path = u.pathname;
  const status = u.searchParams.get("status") || "active";
  const country = u.searchParams.get("country");
  if (path === "/api/nav") return json(200, { screens: ["create_client", "list_clients"], product_name: "Northwind", role: "Super Admin" });
  if (path === "/api/screens/create-client" && opts && opts.method === "POST") {
    posts.push(JSON.parse(opts.body));
    if (refuse) return json(403, { error: "forbidden" });
    return json(201, { client_id: clientId, name: JSON.parse(opts.body).name });
  }
  if (path === "/api/screens/create-client") return json(200, { screen: "create_client" });
  if (path === "/api/orgs/partners") {
    const items = status === "active" ? [{ partner_id: partner, name: "Acme Partner", status: "active" }] : [];
    return json(200, { items, total: items.length });
  }
  // Same shapes as LoginConfigApi.Lookups: labels carry " (CODE)", which the form strips.
  if (path === "/api/lookups/countries") return json(200, { countries: [{ code: "CA", label: "Canada (CA)" }, { code: "US", label: "United States (US)" }] });
  if (path === "/api/lookups/regions") return json(200, { regions: country === "CA" ? [{ code: "ON", label: "Ontario (ON)" }] : [{ code: "NV", label: "Nevada (NV)" }] });
  if (path === "/api/lookups/time-zones") return json(200, { time_zones: country === "CA" ? [{ value: "America/Toronto", label: "Eastern (America/Toronto)" }] : [{ value: "America/Los_Angeles", label: "Pacific (America/Los_Angeles)" }] });
  if (path === "/api/lookups/postal-rule") {
    return json(200, country === "CA"
      ? { pattern: "^[A-Z]\\d[A-Z] \\d[A-Z]\\d$", max_length: 7, normalize: "ca_postal" }
      : { pattern: "^\\d{5}(-\\d{4})?$", max_length: 10, normalize: "us_zip" });
  }
  if (path === "/api/orgs/clients/" + clientId) {
    return json(200, { client_id: clientId, name: "Acme Casino", status: "active", partner_id: partner, partner_name: "Acme Partner", address: { address_line_1: "1 Main St", city: "Toronto", country: "CA", region: "ON", postal_code: "M5V 2T6", phone: "+14165550198", time_zone: "America/Toronto" } });
  }
  return json(404, {});
};
function json(status, body) {
  return { status, ok: status >= 200 && status < 300, async text() { return JSON.stringify(body); } };
}
const tick = () => new Promise((r) => setTimeout(r, 20));

const shell = await import("./shell.js");
await settle(shell);

const form = allNodes(main).find((n) => n.tag === "form");
check("create-client-form-is-shown", hasHeading(main, "Create client") && Boolean(form));
const field = (name) => findNamed(form, name);
const labels = allNodes(form).filter((n) => n.tag === "label").map((n) => n.text);
check("partner-then-client-name-then-address",
  labels[0] === "Partner" && labels[1] === "Client name" && labels[2] === "Country" && labels[3] === "Street address line 1",
  labels.join(" | "));

const country = field("country");
const region = field("region");
const postal = field("postal_code");
const zone = field("time_zone");
const phone = field("phone");
const email = field("email");
const nameInput = field("name");

check("country-starts-unselected-and-lists-lookup-countries",
  country?.value === ""
  && country.options.filter((o) => o.value).map((o) => o.value + "=" + o.text).join(",") === "CA=Canada,US=United States",
  country?.options?.map((o) => o.value + "=" + o.text).join(","));
check("region-postal-timezone-wait-for-a-country",
  region?.disabled === true && postal?.disabled === true && zone?.disabled === true);

country.value = "CA";
country.listeners.change();
await tick();
const labelsCa = allNodes(form).filter((n) => n.tag === "label").map((n) => n.text);
check("province-is-a-required-select-for-ca",
  region.tag === "select" && region.required === true && region.disabled === false
  && region.options.some((o) => o.value === "ON") && labelsCa.includes("Province") && labelsCa.includes("Postal code"),
  labelsCa.join(" | "));
check("timezone-is-a-required-select",
  zone.tag === "select" && zone.required === true && zone.disabled === false
  && zone.options.some((o) => o.value === "America/Toronto"));
// DEC-430: the limit is counted in Unicode scalars (data-scalar-max); HTML maxlength is 2x.
check("name-postal-phone-email-have-scalar-limits",
  nameInput.dataset.scalarMax === "100" && nameInput.maxLength === 200
  && postal.dataset.scalarMax === "7" && postal.maxLength === 14
  && phone.dataset.scalarMax === "32" && email.dataset.scalarMax === "100" && email.type === "email",
  `name=${nameInput.dataset.scalarMax} postal=${postal.dataset.scalarMax}/${postal.maxLength} phone=${phone.dataset.scalarMax} email=${email.dataset.scalarMax}/${email.type}`);

nameInput.value = "  ";
await form.listeners.submit({ preventDefault() {} });
const blankTexts = textsOf(form);
check("blank-form-does-not-submit",
  posts.length === 0 && blankTexts.includes("Select a partner.") && blankTexts.includes("Enter a client name."),
  `posts=${posts.length} ` + blankTexts.filter((t) => /Select a partner|Enter a client/.test(t)).join(" | "));

field("partner_id").value = partner;
nameInput.value = "Acme Casino";
field("address_line_1").value = "1 Main St";
field("city").value = "Toronto";
region.value = "ON";
postal.value = "M5V 2T6";
zone.value = "America/Toronto";
phone.value = "4165550198";
email.value = "ops@example.com";

refuse = true;
await form.listeners.submit({ preventDefault() {} });
const refusedTexts = textsOf(form);
check("api-error-is-surfaced",
  posts.length === 1 && loc.hash === "#/clients/new"
  && refusedTexts.includes("Could not create the client") && refusedTexts.includes("forbidden"),
  `posts=${posts.length} hash=${loc.hash}`);

refuse = false;
await form.listeners.submit({ preventDefault() {} });
const sent = posts[1];
check("post-sends-partner-name-and-address-payload",
  posts.length === 2
  && sent.partner_id === partner
  && sent.name === "Acme Casino"
  && sent.address?.country === "CA"
  && sent.address?.region === "ON"
  && sent.address?.postal_code === "M5V 2T6"
  && sent.address?.time_zone === "America/Toronto"
  && sent.address?.phone === "+14165550198"
  && sent.address?.email === "ops@example.com",
  JSON.stringify(sent ?? null));

await settle(shell);
const banners = allNodes(main).filter((n) => String(n.className).includes("banner")).map((n) => textsOf(n).join(": "));
check("created-client-opens-its-detail-page",
  loc.hash === "#/clients/" + clientId && banners.some((b) => b.startsWith("Created")),
  `hash=${loc.hash} banners=${banners.join(" | ")}`);

if (failed !== 0) process.exit(1);
