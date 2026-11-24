// DEC-534 / DEC-535: Client Admin view-only Access denied on location edit / create.
// New file only — do not edit older Access denied / CA readonly tests (DEC-263).
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { dirname, join } from "node:path";
import test from "node:test";
import { fileURLToPath } from "node:url";

const here = dirname(fileURLToPath(import.meta.url));
const shellSrc = readFileSync(join(here, "shell.js"), "utf8");

function stripComments(s) {
  return s.replace(/\/\*[\s\S]*?\*\//g, "").replace(/(^|[^:])\/\/.*$/gm, "$1");
}
const shellCode = stripComments(shellSrc);

const MSG = "You can view locations but not add or change them.";
const BTN_EDIT = "View location";
const BTN_CREATE = "Back to Locations";

test("dec534-exact-message-in-shell", () => {
  assert.ok(shellSrc.includes(MSG), "DEC-535 message must appear verbatim");
});

test("dec534-edit-button-label", () => {
  assert.ok(shellSrc.includes(`"${BTN_EDIT}"`) || shellSrc.includes(`'${BTN_EDIT}'`), BTN_EDIT);
});

test("dec534-create-button-label", () => {
  assert.ok(shellSrc.includes(`"${BTN_CREATE}"`) || shellSrc.includes(`'${BTN_CREATE}'`), BTN_CREATE);
});

test("dec534-helper-hides-role-badge", () => {
  assert.match(
    shellCode,
    /function deniedClientAdminLocation\([\s\S]*?hideRoleBadge\(\);/,
  );
});

test("dec534-edit-href-to-location-detail", () => {
  assert.match(
    shellCode,
    /opts\.mode === "edit"[\s\S]*?#\/locations\/" \+ encodeURIComponent\(opts\.locationId\)/,
  );
});

test("dec534-create-href-to-locations-list", () => {
  assert.match(
    shellCode,
    /deniedClientAdminLocation\([\s\S]*?btn\.href = "#\/locations"/,
  );
});

test("dec534-showCreate-routes-ca-edit-to-variant", () => {
  assert.match(
    shellCode,
    /navRole === "Client Admin"[\s\S]*?deniedClientAdminLocation\(\{ mode: "edit", locationId: editId \}\)/,
  );
});

test("dec534-showCreate-routes-ca-create-to-variant", () => {
  assert.match(
    shellCode,
    /navRole === "Client Admin"[\s\S]*?deniedClientAdminLocation\(\{ mode: "create" \}\)/,
  );
});

test("dec534-other-roles-still-use-generic-denied", () => {
  // Location Admin (and non-SA/PA on edit) still fall through to denied().
  assert.match(
    shellCode,
    /navRole === "Location Admin"[\s\S]*?return denied\(\);/,
  );
  assert.match(
    shellCode,
    /if \(navRole === "Client Admin"\) \{\s*return deniedClientAdminLocation\(\{ mode: "edit"[\s\S]*?\}\s*return denied\(\);/,
  );
});

test("dec534-generic-denied-copy-unchanged", () => {
  assert.match(shellCode, /h\("h1", "Access denied"\)/);
  assert.ok(shellSrc.includes("You cannot open this screen"));
  assert.ok(shellSrc.includes("Back to Home"));
});

/** Behaviour: render CA edit / create / LA generic against a fake main + badge. */
function makeDom() {
  const nodes = [];
  const main = {
    children: [],
    replaceChildren(...kids) {
      this.children = kids;
    },
  };
  const badge = { textContent: "Client Admin", hidden: false };
  const document = {
    querySelector(sel) {
      if (sel === "#signed-in") return badge;
      return null;
    },
  };
  function h(tag, text) {
    const el = {
      tagName: String(tag).toUpperCase(),
      textContent: text == null ? "" : String(text),
      className: "",
      href: "",
      children: [],
      setAttribute() {},
      append(...c) {
        this.children.push(...c);
      },
    };
    nodes.push(el);
    return el;
  }
  function primaryControl(tag, text) {
    const el = h(tag, text);
    el.className = "button button--primary";
    return el;
  }
  function hideRoleBadge() {
    const el = document.querySelector("#signed-in");
    if (!el) return;
    el.textContent = "";
    el.hidden = true;
  }
  return { main, badge, document, h, primaryControl, hideRoleBadge, leaving: false };
}

function loadHelper(dom) {
  const match = shellSrc.match(
    /function deniedClientAdminLocation\(opts\) \{[\s\S]*?\n\}/,
  );
  assert.ok(match, "deniedClientAdminLocation missing");
  const body = match[0]
    .replace(/document\.querySelector/g, "document.querySelector");
  // Bind helpers used inside the function from the fake DOM.
  const fn = new Function(
    "opts",
    "main",
    "h",
    "primaryControl",
    "hideRoleBadge",
    "leaving",
    "document",
    `${body}\ndeniedClientAdminLocation(opts);`,
  );
  return (opts) =>
    fn(opts, dom.main, dom.h, dom.primaryControl, dom.hideRoleBadge, dom.leaving, dom.document);
}

test("dec535-behaviour-ca-edit-view-location", () => {
  const dom = makeDom();
  const run = loadHelper(dom);
  const locId = "5f0c3e1a-00c1-4000-8000-00000000d534";
  run({ mode: "edit", locationId: locId });
  assert.equal(dom.badge.hidden, true);
  assert.equal(dom.badge.textContent, "");
  const kids = dom.main.children;
  assert.equal(kids[0].textContent, "Access denied");
  assert.equal(kids[1].textContent, MSG);
  assert.equal(kids[2].textContent, BTN_EDIT);
  assert.equal(kids[2].href, "#/locations/" + encodeURIComponent(locId));
});

test("dec535-behaviour-ca-create-back-to-locations", () => {
  const dom = makeDom();
  const run = loadHelper(dom);
  run({ mode: "create" });
  assert.equal(dom.badge.hidden, true);
  const kids = dom.main.children;
  assert.equal(kids[0].textContent, "Access denied");
  assert.equal(kids[1].textContent, MSG);
  assert.equal(kids[2].textContent, BTN_CREATE);
  assert.equal(kids[2].href, "#/locations");
});

test("dec534-generic-denied-still-hides-badge-for-other-roles", () => {
  // Source gate: denied() unchanged for LA / non-CA path (DEC-520).
  assert.match(
    shellCode,
    /function denied\(\) \{[\s\S]*?hideRoleBadge\(\);[\s\S]*?h\("h1", "Access denied"\)/,
  );
});
