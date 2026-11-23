// DEC-477: final at-limit copy with {N}; shell + llc must agree.
import { atLimitCopy as shellCopy } from "./location-address-options.mjs";
import { atLimitCopy as llcCopy } from "../orgs/js/trim-maxlength.mjs";
import { bindTrimBeforeMaxlength } from "./location-address-options.mjs";

let failed = 0;
function check(name, ok, detail) {
  if (ok) console.log("PASS " + name);
  else { failed += 1; console.log("FAIL " + name + (detail ? " :: " + detail : "")); }
}

check("shell-llc-same-for-5", shellCopy(5) === llcCopy(5));
check("exact-wording-5", shellCopy(5) === "You've reached the 5-character limit.");
check("exact-wording-100", shellCopy(100) === "You've reached the 100-character limit.");
check("straight-apostrophe", shellCopy(1).charCodeAt(3) === 0x27);

{
  const attrs = Object.create(null);
  const listeners = Object.create(null);
  const created = [];
  const el = {
    id: "x", name: "x", value: "", maxLength: 5, dataset: Object.create(null),
    selectionStart: 0, selectionEnd: 0,
    getAttribute(n) { return attrs[n] ?? null; },
    setAttribute(n, v) { attrs[n] = String(v); },
    addEventListener(t, fn) { (listeners[t] ??= []).push(fn); },
    setSelectionRange() {}, dispatchEvent() {}, closest() { return null; },
    insertAdjacentElement() {},
  };
  globalThis.document = {
    getElementById(id) { return created.find((n) => n.id === id) || null; },
    createElement() {
      const node = {
        id: "", className: "", hidden: false, textContent: "",
        dataset: Object.create(null),
        setAttribute(n, v) { this._a = this._a || Object.create(null); this._a[n] = String(v); },
        getAttribute(n) { return (this._a && this._a[n]) ?? null; },
      };
      created.push(node);
      return node;
    },
  };
  bindTrimBeforeMaxlength(el, "collapse");
  el.value = "abcde";
  for (const fn of listeners.input || []) fn();
  const status = created.find((n) => n.id === "x-limit-status");
  check("live-region-uses-n", !!status && status.hidden === false
    && status.textContent === "You've reached the 5-character limit.");
}

if (failed !== 0) process.exit(1);
