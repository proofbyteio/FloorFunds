// Terminals (owner request 2026-12-10): a location's terminals (#/locations/{id}/terminals).
// The client checks, the words the grid shows, and the screen against a stand-in API.
// The server decides every write.
import { allNodes, el, installDom, textsOf } from "./fake-dom.mjs";
import { TERMINAL_SERVICES, processorWords, readTerminal } from "./terminals.mjs";

let failed = 0;
function check(name, ok, detail) {
  if (ok) console.log("PASS " + name);
  else { failed += 1; console.log("FAIL " + name + (detail ? " :: " + detail : "")); }
}

const good = {
  name: " Cage 1 ", terminal_identifier: " CAGE-001 ", terminal_type_id: "tt-1",
  credit_processor_id: "p-1", credit_tid: "T100", credit_mid: "M200",
  debit_processor_id: "", debit_tid: "", debit_mid: "",
  check_processor_id: "", check_tid: "", check_mid: "",
  atm_processor_id: "p-2", atm_tid: "ATM-9",
};
const fieldsOf = (raw) => readTerminal({ ...good, ...raw }).fields.map((f) => f.field).join();

// ---------- the client checks ----------
check("four-services-in-form-order", TERMINAL_SERVICES.map((s) => s.prefix).join() === "credit,debit,check,atm"
  && TERMINAL_SERVICES[3].ids.length === 1);
check("good-body",
  JSON.stringify(readTerminal(good).body) === JSON.stringify({
    name: "Cage 1", terminal_identifier: "CAGE-001", terminal_type_id: "tt-1",
    credit_processor_id: "p-1", credit_tid: "T100", credit_mid: "M200",
    debit_processor_id: null, debit_tid: null, debit_mid: null,
    check_processor_id: null, check_tid: null, check_mid: null,
    atm_processor_id: "p-2", atm_tid: "ATM-9",
  }), JSON.stringify(readTerminal(good)));
check("name-is-required", fieldsOf({ name: "  " }) === "name");
check("name-is-at-most-100", fieldsOf({ name: "x".repeat(101) }) === "name" && fieldsOf({ name: "x".repeat(100) }) === "");
check("identifier-is-required", fieldsOf({ terminal_identifier: "" }) === "terminal_identifier");
check("identifier-shape", fieldsOf({ terminal_identifier: "CAGE 1" }) === "terminal_identifier"
  && fieldsOf({ terminal_identifier: "-CAGE" }) === "terminal_identifier"
  && fieldsOf({ terminal_identifier: "x".repeat(41) }) === "terminal_identifier"
  && fieldsOf({ terminal_identifier: "k_1-A" }) === "");
check("type-is-required", fieldsOf({ terminal_type_id: "" }) === "terminal_type_id");
check("processors-are-optional", readTerminal({ name: "K", terminal_identifier: "K1", terminal_type_id: "tt-1" }).body !== null);
check("id-shape", fieldsOf({ credit_tid: "T 1" }) === "credit_tid");
check("id-needs-its-processor",
  fieldsOf({ debit_tid: "T1" }) === "debit_tid" && fieldsOf({ atm_processor_id: "", atm_tid: "A1" }) === "atm_tid"
  && readTerminal({ ...good, debit_mid: "M1" }).fields[0].code === "Choose the debit processor before entering this id.");
check("processor-words", processorWords({
  credit_processor_id: "p-1", credit_processor_name: "Fiserv", atm_processor_id: "p-2", atm_processor_name: "NCR",
}) === "Credit: Fiserv · ATM: NCR" && processorWords({}) === "");

// ---------- the screen against a stand-in API ----------
const types = [{ value_id: "tt-1", name: "Cage" }, { value_id: "tt-2", name: "Kiosk" }];
const processors = [{ value_id: "p-1", name: "Fiserv" }, { value_id: "p-2", name: "NCR" }];
let terminals = [{
  terminal_id: "t-1", name: "Cage 1", terminal_identifier: "CAGE-001", terminal_type_id: "tt-1", terminal_type_name: "Cage",
  credit_processor_id: "p-1", credit_processor_name: "Fiserv", credit_tid: "T100", credit_mid: null,
  debit_processor_id: null, check_processor_id: "p-9", check_processor_name: "OldCheck", atm_processor_id: null,
  is_active: true, row_version: 3,
}];
const calls = [];
function view(canEdit) {
  return { location_id: "loc-1", name: "North Desk", client_name: "Acme Client", status: "active", can_edit: canEdit,
    terminals: terminals.map((t) => ({ ...t })), terminal_types: types, processors };
}
function standIn(canEdit) {
  return async (path, opts = {}) => {
    calls.push({ path, method: opts.method || "GET", headers: opts.headers || {}, body: opts.body ? JSON.parse(opts.body) : null });
    const method = opts.method || "GET";
    if (method === "GET") return { status: 200, body: view(canEdit) };
    if (method === "POST" && path.endsWith("/terminals")) {
      const b = JSON.parse(opts.body);
      if (b.terminal_identifier.toLowerCase() === "cage-001") {
        return { status: 422, body: { error: "validation_failed", fields: [{ field: "terminal_identifier", code: "Another terminal already uses this identifier. An identifier is used once across all locations." }] } };
      }
      terminals.push({ ...b, terminal_id: "t-2", terminal_type_name: "Kiosk", is_active: true, row_version: 1 });
      return { status: 201, body: view(canEdit) };
    }
    if (method === "PUT") {
      const t = terminals[0];
      if (opts.headers["if-match"] !== '"' + t.row_version + '"') return { status: 409, body: { error: "concurrency_conflict" } };
      Object.assign(t, JSON.parse(opts.body), { row_version: t.row_version + 1 });
      return { status: 200, body: view(canEdit) };
    }
    if (path.endsWith("/deactivate") || path.endsWith("/activate")) {
      const t = terminals[0];
      t.is_active = path.endsWith("/activate");
      t.row_version += 1;
      return { status: 200, body: view(canEdit) };
    }
    return { status: 404, body: {} };
  };
}

const { showTerminals } = await import("./terminals.mjs");
installDom();
async function open(canEdit) {
  const main = el("main");
  await showTerminals({ main, api: standIn(canEdit), id: "loc-1", denied() {}, setCrumbs() {}, setViewOnlyChrome() {} });
  return main;
}
const text = (node) => textsOf(node).join(" ");
const rows = (main) => allNodes(main).filter((n) => n.tag === "tr" && n.getAttribute("data-terminal-id"));
const buttons = (root) => allNodes(root).filter((n) => n.tag === "button");
const formOf = (main) => allNodes(main).find((n) => n.tag === "form") ?? null;
const byId = (main, id) => allNodes(main).find((n) => n.id === id) ?? null;
const submit = (main) => formOf(main).listeners.submit({ preventDefault() {} });

let main = await open(true);
check("grid-shows-the-terminal", rows(main).length === 1 && text(rows(main)[0]).includes("Cage 1") && text(rows(main)[0]).includes("CAGE-001")
  && text(rows(main)[0]).includes("Credit: Fiserv"), text(main));
check("grid-has-edit-and-deactivate", buttons(rows(main)[0]).map((b) => b.text).join() === "Edit,Deactivate");
check("form-is-closed-until-asked", formOf(main).hidden === true && byId(main, "tm-new").text === "+ New terminal");
check("terminals-are-never-deleted", !buttons(main).some((b) => /delete|remove/i.test(b.text)));

await byId(main, "tm-new").listeners.click();
check("new-opens-an-empty-form", formOf(main).hidden === false && byId(main, "tm-name").value === ""
  && byId(main, "tm-new").hidden === true && byId(main, "tm-form-title").text === "New terminal");
await submit(main);
check("empty-form-is-stopped-before-the-server", calls.filter((c) => c.method === "POST").length === 0
  && text(formOf(main)).includes("Enter a terminal name."));

byId(main, "tm-name").value = "Kiosk 7";
byId(main, "tm-terminal_identifier").value = "cage-001";
byId(main, "tm-terminal_type_id").value = "tt-2";
await submit(main);
check("taken-identifier-shows-on-its-field", formOf(main).hidden === false
  && text(formOf(main)).includes("Another terminal already uses this identifier")
  && byId(main, "tm-terminal_identifier").getAttribute("aria-invalid") === "true", text(main));

byId(main, "tm-terminal_identifier").value = "KIOSK-007";
byId(main, "tm-atm_processor_id").value = "p-2";
byId(main, "tm-atm_tid").value = "ATM-9";
await submit(main);
const posted = calls.filter((c) => c.method === "POST").at(-1);
check("add-posts-the-body", posted.path === "/api/orgs/locations/loc-1/terminals" && posted.body.terminal_identifier === "KIOSK-007"
  && posted.body.atm_processor_id === "p-2" && posted.body.atm_tid === "ATM-9" && posted.body.credit_processor_id === null, JSON.stringify(posted));
check("add-closes-the-form-and-redraws", formOf(main).hidden === true && rows(main).length === 2 && text(main).includes("Kiosk 7 was added."));

await buttons(rows(main)[0])[0].listeners.click();
check("edit-fills-the-form", byId(main, "tm-name").value === "Cage 1" && byId(main, "tm-credit_tid").value === "T100"
  && byId(main, "tm-form-title").text === "Change terminal");
check("a-retired-processor-stays-a-choice", byId(main, "tm-check_processor_id").value === "p-9"
  && text(byId(main, "tm-check_processor_id")).includes("OldCheck (no longer offered)"));
byId(main, "tm-name").value = "Cage One";
await submit(main);
const put = calls.filter((c) => c.method === "PUT").at(-1);
check("edit-puts-with-the-row-version", put.path === "/api/orgs/locations/loc-1/terminals/t-1" && put.headers["if-match"] === '"3"'
  && put.body.name === "Cage One" && put.body.check_processor_id === "p-9", JSON.stringify(put));

await buttons(rows(main)[0])[1].listeners.click();
const off = calls.at(-1);
check("deactivate-posts-with-the-row-version", off.path === "/api/orgs/locations/loc-1/terminals/t-1/deactivate" && off.headers["if-match"] === '"4"');
check("deactivated-row-offers-activate", buttons(rows(main)[0]).map((b) => b.text).join() === "Edit,Activate"
  && text(main).includes("It is kept, and it can be activated again."));

main = await open(false);
check("view-only-has-no-form-or-actions", formOf(main) === null && byId(main, "tm-new") === null
  && buttons(rows(main)[0]).length === 0 && text(main).includes("You can view this but not change it."));

terminals = [];
main = await open(true);
check("empty-location-says-so", text(main).includes("No terminals yet. Choose New terminal to add the first one."));

console.log(failed === 0 ? "\nALL PASS" : "\n" + failed + " FAILED");
process.exit(failed === 0 ? 0 : 1);
