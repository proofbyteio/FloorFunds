// DEC-429: at-limit aria-live on bindTrimBeforeMaxlength (typing + paste).
// node --test ui/orgs/tests/trim-maxlength-at-limit.test.mjs  (node built-ins only)
import test from "node:test";
import assert from "node:assert/strict";
import { AT_LIMIT_COPY, bindTrimBeforeMaxlength } from "../js/trim-maxlength.mjs";

function makeEl(maxLength) {
  const attrs = Object.create(null);
  const listeners = Object.create(null);
  const el = {
    id: "name",
    name: "name",
    value: "",
    maxLength,
    dataset: Object.create(null),
    selectionStart: 0,
    selectionEnd: 0,
    getAttribute(name) { return attrs[name] ?? null; },
    setAttribute(name, v) { attrs[name] = String(v); },
    removeAttribute(name) { delete attrs[name]; },
    addEventListener(type, fn) { (listeners[type] ??= []).push(fn); },
    setSelectionRange(a, b) { this.selectionStart = a; this.selectionEnd = b; },
    dispatchEvent() {},
    closest() { return null; },
    insertAdjacentElement(where, node) {
      if (where === "afterend") el._after = node;
    },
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
        setAttribute(name, v) { this[`attr_${name}`] = String(v); },
        getAttribute(name) { return this[`attr_${name}`] ?? null; },
      };
      created.push(node);
      return node;
    },
  };
  bindTrimBeforeMaxlength(el, "collapse");
  return { el, created, listeners };
}

test("DEC-429: at limit shows polite live region; below limit hides it", () => {
  const { el, created, listeners } = makeEl(5);
  assert.equal(Number(el.dataset.scalarMax), 5);

  el.value = "abcd";
  for (const fn of listeners.input || []) fn();
  const status = created.find((n) => n.id === "name-limit-status");
  assert.ok(status);
  assert.equal(status.getAttribute("role"), "status");
  assert.equal(status.getAttribute("aria-live"), "polite");
  assert.equal(status.hidden, true);

  el.value = "abcde";
  for (const fn of listeners.input || []) fn();
  assert.equal(status.hidden, false);
  assert.equal(status.textContent, AT_LIMIT_COPY);

  el.value = "abc";
  for (const fn of listeners.input || []) fn();
  assert.equal(status.hidden, true);
  assert.equal(status.textContent, "");
});

test("DEC-429: paste that fills the budget announces the limit", () => {
  const { el, created, listeners } = makeEl(5);
  const e = {
    clipboardData: { getData: () => "abcdefghij" },
    preventDefault() {},
  };
  for (const fn of listeners.paste || []) fn(e);
  assert.equal(el.value, "abcde");
  const status = created.find((n) => n.id === "name-limit-status");
  assert.equal(status.hidden, false);
  assert.equal(status.textContent, AT_LIMIT_COPY);
});
