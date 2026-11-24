// DEC-531: live phone parity against a real Admin.Api (throwaway kit).
// New file only — do not edit phone-parity-dec445.test.mjs (DEC-263).
// Rule: UI must never reject a value the server accepts for a US partner create.
// Requires ADMIN_API_BASE + SA_TOKEN (same throwaway stack as DEC-552 HTTP).
import { dirname, join } from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";
import assert from "node:assert/strict";
import { describe, it } from "node:test";

const here = dirname(fileURLToPath(import.meta.url));
const shellRules = await import(pathToFileURL(join(here, "org-form-rules.mjs")).href);
const shellPhone = await import(pathToFileURL(join(here, "location-address-options.mjs")).href);

const base = (process.env.ADMIN_API_BASE || "").replace(/\/$/, "");
const token = process.env.SA_TOKEN || "";
const live = base.length > 0 && token.length > 0;

function input(value) {
  return { value: String(value ?? "") };
}

/** Shell UI path: absorb → +1 gate → join → phoneError. */
function shellUi(cc, national) {
  const ccEl = input(cc);
  const natEl = input(national);
  shellPhone.absorbLeadingPlusFromNational(ccEl, natEl, { force: true });
  if (!shellPhone.isAcceptedCallingCode(ccEl.value || "+1")) {
    return { gate: "cc", msg: "Use +1 for US or Canada numbers.", joined: "" };
  }
  const joined = shellPhone.joinPhoneParts(ccEl.value || "+1", natEl.value);
  return { gate: "phone", msg: shellRules.phoneError(joined), joined };
}

async function postPartner(name, phone) {
  const body = {
    name,
    address: {
      address_line_1: "1 Market St",
      city: "San Francisco",
      region: "CA",
      postal_code: "94105",
      country: "US",
      phone,
      time_zone: "America/Los_Angeles",
    },
  };
  const res = await fetch(`${base}/api/orgs/partners`, {
    method: "POST",
    headers: {
      Authorization: `Bearer ${token}`,
      "Content-Type": "application/json",
    },
    body: JSON.stringify(body),
  });
  const text = await res.text();
  return { status: res.status, body: text };
}

const samples = [
  { name: "plain-10-valid", national: "4155550198", expectServer: "accept" },
  { name: "formatted-valid", national: "(415) 555-0198", expectServer: "accept" },
  { name: "e164-national-box", national: "+14155550198", expectServer: "accept" },
  { name: "leading-1-11", national: "14155550198", expectServer: "accept" },
  { name: "short-8", national: "41555501", expectServer: "reject" },
  { name: "area-0", national: "0155550198", expectServer: "reject" },
  { name: "exchange-1", national: "4151550198", expectServer: "reject" },
  { name: "empty", national: "", expectServer: "reject" },
];

describe("DEC-531 live phone parity (UI ⊆ server)", { skip: !live }, () => {
  it("requires ADMIN_API_BASE and SA_TOKEN", () => {
    assert.ok(base.length > 0, "set ADMIN_API_BASE");
    assert.ok(token.length > 0, "set SA_TOKEN");
  });

  for (const s of samples) {
    it(`parity-${s.name}`, async () => {
      assert.ok(base && token, "live env required");
      const ui = shellUi("+1", s.national);
      const stamp = Date.now().toString(36) + Math.random().toString(36).slice(2, 6);
      const phoneForServer = s.national === "" ? "" : (ui.joined || s.national);
      const srv = await postPartner(`Dec531 ${s.name} ${stamp}`, phoneForServer);
      const serverAccept = srv.status >= 200 && srv.status < 300;
      const serverReject = srv.status === 400 || srv.status === 422;
      assert.ok(
        serverAccept || serverReject,
        `unexpected status ${srv.status} body=${srv.body.slice(0, 200)}`,
      );
      if (s.expectServer === "accept") {
        assert.equal(serverAccept, true, `server should accept: ${srv.status} ${srv.body.slice(0, 160)}`);
      } else {
        assert.equal(serverReject, true, `server should reject: ${srv.status} ${srv.body.slice(0, 160)}`);
      }
      // Hard rule: UI must not reject a value the server accepts.
      if (serverAccept) {
        assert.equal(
          ui.msg,
          "",
          `UI rejected (${JSON.stringify(ui.msg)}) but server accepted joined=${ui.joined}`,
        );
      }
      console.log(
        `LIVE ${s.name}: ui=${JSON.stringify(ui.msg)} joined=${ui.joined} server=${srv.status}`,
      );
    });
  }
});
