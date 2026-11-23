// DEC-425 / DEC-445 parity (SA §4.1 item 10). New file only — do not edit older phone tests.
// UI pre-check must stay a subset of the server: fail if UI rejects a value the server would accept
// for a valid US number. CA-address + US-number is server-refused (DEC-445 option A, same country);
// that case is documented here, not asserted against a live Admin.Api.
import { dirname, join } from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";

const here = dirname(fileURLToPath(import.meta.url));
const shellRules = await import(pathToFileURL(join(here, "org-form-rules.mjs")).href);
const shellPhone = await import(pathToFileURL(join(here, "location-address-options.mjs")).href);
const llcPhone = await import(pathToFileURL(join(here, "..", "orgs", "js", "phone-parts.mjs")).href);

const SHAPE = "Enter a full 10-digit phone number, like 415 555 0198.";
const EMPTY = "Enter a phone number.";
const LETTERS = "Enter a valid phone number for the selected country.";
const CC_MSG = "Use +1 for US or Canada numbers.";

let failed = 0;
function check(name, ok, detail) {
  if (ok) console.log("PASS " + name);
  else {
    failed += 1;
    console.log("FAIL " + name + (detail ? " :: " + detail : ""));
  }
}

function input(value) {
  return { value: String(value ?? "") };
}

/** Shell path: absorb (force) → +1 gate → join → phoneError (empty / letters / NANP shape). */
function shellUi(cc, national) {
  const ccEl = input(cc);
  const natEl = input(national);
  shellPhone.absorbLeadingPlusFromNational(ccEl, natEl, { force: true });
  if (!shellPhone.isAcceptedCallingCode(ccEl.value || "+1")) {
    return { gate: "cc", msg: CC_MSG, joined: "" };
  }
  const joined = shellPhone.joinPhoneParts(ccEl.value || "+1", natEl.value);
  return { gate: "phone", msg: shellRules.phoneError(joined), joined };
}

/** LLC path: absorb → +1 gate → join → empty / nanpPhoneShapeError (DEC-425 create pre-check). */
function llcUi(cc, national) {
  const ccEl = input(cc);
  const natEl = input(national);
  llcPhone.absorbLeadingPlusFromNational(ccEl, natEl, { force: true });
  if (!llcPhone.isAcceptedCallingCode(ccEl.value || "+1")) {
    return { gate: "cc", msg: CC_MSG, joined: "" };
  }
  const joined = llcPhone.joinPhoneParts(ccEl.value || "+1", natEl.value);
  if (!String(joined).trim()) return { gate: "phone", msg: EMPTY, joined };
  const shape = llcPhone.nanpPhoneShapeError(joined);
  return { gate: "phone", msg: shape, joined };
}

/**
 * Expected server outcome for US region after join (libphonenumber final).
 * "accept" only for fixtures known valid for US; shape rejects are "reject".
 * DEC-445: CA address + US number → server reject (same-country); not exercised as UI accept.
 */
function expectServerUs(joined) {
  if (!joined) return "reject";
  if (!/^\+1[2-9][0-9]{2}[2-9][0-9]{6}$/.test(joined)) return "reject";
  // Known-good US fixtures used in seeds / SA notes (libphonenumber accepts these for US).
  const usOk = new Set(["+14155550198", "+15125550100", "+15125550123"]);
  if (usOk.has(joined)) return "accept";
  // Other NANP-shaped numbers may still fail IsValidNumberForRegion — UI may accept; that is OK
  // (UI subset). Only "UI reject + server accept" fails.
  return "maybe";
}

check(
  "shell-and-llc-shape-helpers-identical",
  shellRules.nanpPhoneShapeError("+14155550198") === ""
    && llcPhone.nanpPhoneShapeError("+14155550198") === ""
    && shellRules.nanpPhoneShapeError("+1123") === SHAPE
    && llcPhone.nanpPhoneShapeError("+1123") === SHAPE
    && shellRules.nanpPhoneShapeError("+1123") === llcPhone.nanpPhoneShapeError("+1123"),
);

// SA §4.1 item-10 sample list (national box unless noted).
const samples = [
  { name: "short-123", cc: "+1", national: "123", ui: SHAPE, server: "reject" },
  { name: "digits-7", cc: "+1", national: "4155550", ui: SHAPE, server: "reject" },
  { name: "digits-9", cc: "+1", national: "415555019", ui: SHAPE, server: "reject" },
  { name: "digits-11-leading-1", cc: "+1", national: "14155550198", ui: "", server: "accept" },
  { name: "digits-11-no-leading-1", cc: "+1", national: "41555501981", ui: SHAPE, server: "reject" },
  { name: "digits-12", cc: "+1", national: "141555501981", ui: SHAPE, server: "reject" },
  { name: "area-starts-0", cc: "+1", national: "0155550198", ui: SHAPE, server: "reject" },
  { name: "area-starts-1", cc: "+1", national: "1155550198", ui: SHAPE, server: "reject" },
  { name: "exchange-starts-0", cc: "+1", national: "4150550198", ui: SHAPE, server: "reject" },
  { name: "exchange-starts-1", cc: "+1", national: "4151550198", ui: SHAPE, server: "reject" },
  { name: "pasted-formatted", cc: "+1", national: "(415) 555-0198", ui: "", server: "accept" },
  { name: "plain-10", cc: "+1", national: "4155550198", ui: "", server: "accept" },
  { name: "empty", cc: "+1", national: "", ui: EMPTY, server: "reject" },
  { name: "letters", cc: "+1", national: "415555ABCD", ui: LETTERS, server: "reject", shellOnlyLetters: true },
];

for (const s of samples) {
  const shell = shellUi(s.cc, s.national);
  const llc = llcUi(s.cc, s.national);

  check(`shell-${s.name}`, shell.msg === s.ui, `got ${JSON.stringify(shell.msg)} joined=${shell.joined}`);
  if (s.shellOnlyLetters) {
    // LLC shape-only path: letters fail the NANP regex → PROVISIONAL shape copy (still UI-reject).
    check(`llc-${s.name}-rejects`, llc.msg !== "", `got ${JSON.stringify(llc.msg)}`);
  } else {
    check(`llc-${s.name}`, llc.msg === s.ui, `got ${JSON.stringify(llc.msg)} joined=${llc.joined}`);
  }

  // Fail only on UI-reject ∧ server-accept (valid US).
  for (const [label, res] of [["shell", shell], ["llc", llc]]) {
    const srv = s.server === "accept" ? "accept" : expectServerUs(res.joined);
    const uiRejects = res.msg !== "";
    const bad = uiRejects && srv === "accept";
    check(
      `parity-no-ui-reject-server-accept-${label}-${s.name}`,
      !bad,
      bad ? `UI ${JSON.stringify(res.msg)} but server would accept ${res.joined}` : "",
    );
  }
}

// N1 absorb: +1 autofill in national box.
{
  const shell = shellUi("+1", "+14155550198");
  const llc = llcUi("+1", "+14155550198");
  check("shell-absorb-plus1", shell.msg === "" && shell.joined === "+14155550198", JSON.stringify(shell));
  check("llc-absorb-plus1", llc.msg === "" && llc.joined === "+14155550198", JSON.stringify(llc));
  check(
    "parity-absorb-plus1",
    !(shell.msg && expectServerUs(shell.joined) === "accept")
      && !(llc.msg && expectServerUs(llc.joined) === "accept"),
  );
}

// N1 absorb: +44 → +1 gate (not shape). Same as r4c behaviour.
{
  const shell = shellUi("+1", "+442071838750");
  const llc = llcUi("+1", "+442071838750");
  check("shell-absorb-plus44-gate", shell.gate === "cc" && shell.msg === CC_MSG, JSON.stringify(shell));
  check("llc-absorb-plus44-gate", llc.gate === "cc" && llc.msg === CC_MSG, JSON.stringify(llc));
}

// Direct shape helper coverage (both copies).
for (const [label, fn] of [
  ["shell", shellRules.nanpPhoneShapeError],
  ["llc", llcPhone.nanpPhoneShapeError],
]) {
  check(`${label}-shape-ok`, fn("+14155550198") === "");
  check(`${label}-shape-short`, fn("+1123") === SHAPE);
  check(`${label}-shape-area0`, fn("+10155550198") === SHAPE);
  check(`${label}-shape-exch1`, fn("+14151550198") === SHAPE);
}

// DEC-445 option A (same country): a CA address with a valid US number is refused by the
// server (IsValidNumberForRegion("US" number, "CA")). UI shape still accepts the E.164;
// the mismatch is server-only. Documented, not a UI reject.
check(
  "dec445-ca-address-us-number-ui-shape-allows",
  shellRules.nanpPhoneShapeError("+14155550198") === ""
    && llcPhone.nanpPhoneShapeError("+14155550198") === "",
);
console.log(
  "NOTE DEC-445: CA address + US number +14155550198 is server-refused (same-country option A);"
    + " UI NANP shape allows it; libphonenumber for region CA rejects.",
);

if (failed) {
  console.error(`FAILED ${failed}`);
  process.exit(1);
}
console.log("OK phone-parity-dec445");
