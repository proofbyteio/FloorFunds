// DEC-429: shell bindTrimBeforeMaxlength at-limit live region (typing + paste).
import { atLimitCopy, bindTrimBeforeMaxlength, setScalarMaxLength } from "./location-address-options.mjs";

let failed = 0;
function check(name, ok, detail) {
  if (ok) console.log("PASS " + name);
  else { failed += 1; console.log("FAIL " + name + (detail ? " :: " + detail : "")); }
}

function makeEl(maxLength) {
  const attrs = Object.create(null);
  const listeners = Object.create(null);
  const el = {
    id: "client-name",
    name: "name",
    value: "",
    maxLength,
    dataset: Object.create(null),
    selectionStart: 0,
    selectionEnd: 0,
    getAttribute(name) { return attrs[name] ?? null; },
    setAttribute(name, v) { attrs[name] = String(v); },
    addEventListener(type, fn) { (listeners[type] ??= []).push(fn); },
    setSelectionRange(a, b) { this.selectionStart = a; this.selectionEnd = b; },
    dispatchEvent() {},
    closest() { return null; },
    insertAdjacentElement() {},
    _listeners: listeners,
  };
  const created = [];
  globalThis.document = {
    getElementById(id) { return created.find((n) => n.id === id) || null; },
    createElement(tag) {
      const node = {
        tagName: tag.toUpperCase(),
        id: "",
        className: "",
        hidden: false,
        textContent: "",
        dataset: Object.create(null),
        setAttribute(name, v) { this._attrs = this._attrs || Object.create(null); this._attrs[name] = String(v); },
        getAttribute(name) { return (this._attrs && this._attrs[name]) ?? null; },
      };
      created.push(node);
      return node;
    },
  };
  bindTrimBeforeMaxlength(el, "collapse");
  return { el, created, listeners };
}

{
  const { el, created, listeners } = makeEl(5);
  el.value = "abcde";
  for (const fn of listeners.input || []) fn();
  const status = created.find((n) => n.id === "client-name-limit-status");
  check("shell-at-limit-shows-live-region", !!status && status.hidden === false && status.textContent === atLimitCopy(5)
    && status.getAttribute("role") === "status" && status.getAttribute("aria-live") === "polite");
  el.value = "ab";
  for (const fn of listeners.input || []) fn();
  check("shell-below-limit-hides-live-region", status.hidden === true && status.textContent === "");
}

{
  const { el, created, listeners } = makeEl(5);
  for (const fn of listeners.paste || []) {
    fn({ clipboardData: { getData: () => "zzzzzzzz" }, preventDefault() {} });
  }
  const status = created.find((n) => n.id === "client-name-limit-status");
  check("shell-paste-at-limit-announces", el.value === "zzzzz" && status && status.hidden === false
    && status.textContent === atLimitCopy(5));
}

{
  const { el, listeners } = makeEl(10);
  setScalarMaxLength(el, 7);
  for (const fn of listeners.paste || []) {
    fn({ clipboardData: { getData: () => "1234567890" }, preventDefault() {} });
  }
  check("shell-SA-R1-live-postal-budget", el.value === "1234567" && Number(el.dataset.scalarMax) === 7);
}

if (failed !== 0) process.exit(1);
