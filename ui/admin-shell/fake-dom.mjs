// TEST ONLY. A small fake DOM for the shell tests that import shell.js under node
// (orgs-routes, create-client, create-location). It models just what the shell screens
// use: a node tree with parents, id / class / tag lookups, attributes, and listeners.
// It does not parse HTML: innerHTML is stored as text and yields one placeholder child.

export function el(tag) {
  const node = {
    tag: String(tag).toLowerCase(),
    text: "",
    children: [],
    parentElement: null,
    className: "",
    href: "",
    name: "",
    _value: "",
    // A <select> reports the chosen option: the value last set if an option has it,
    // else the option marked selected, else the first option (like a browser).
    get value() {
      if (this.tag !== "select") return this._value;
      if (this.options.some((o) => o.value === this._value)) return this._value;
      const marked = this.options.find((o) => o.selected);
      return marked ? marked.value : (this.options[0]?.value ?? "");
    },
    set value(v) { this._value = v == null ? "" : String(v); },
    id: "",
    type: "",
    htmlFor: "",
    required: false,
    maxLength: -1,
    selected: false,
    disabled: false,
    hidden: false,
    isConnected: true,
    dataset: {},
    style: {},
    options: [],
    listeners: {},
    _attrs: Object.create(null),
    _html: "",
    classList: {
      _set: new Set(),
      add(...xs) { for (const x of xs) this._set.add(x); },
      remove(...xs) { for (const x of xs) this._set.delete(x); },
      contains(x) { return this._set.has(x); },
      toggle(x) { if (this._set.has(x)) { this._set.delete(x); return false; } this._set.add(x); return true; },
    },
    set textContent(v) { this.text = String(v); this._adopt([]); },
    get textContent() { return this.text; },
    set innerHTML(v) { this._html = String(v); this._adopt(this._html ? [el("#html")] : []); },
    get innerHTML() { return this._html; },
    get firstChild() { return this.children[0] ?? null; },
    get childNodes() { return this.children; },
    get nextSibling() {
      const sibs = this.parentElement?.children ?? [];
      const at = sibs.indexOf(this);
      return at >= 0 ? (sibs[at + 1] ?? null) : null;
    },
    get selectedOptions() { return this.options.filter((o) => o.value === this.value); },
    _adopt(list) {
      this.children = list.filter((x) => x != null);
      for (const x of this.children) if (typeof x === "object") x.parentElement = this;
      this.options = this.children.filter((x) => x && x.tag === "option");
    },
    _take(x) {
      if (x == null) return;
      if (typeof x !== "object") x = textNode(String(x));
      if (x.parentElement && x.parentElement !== this) x.remove();
      x.parentElement = this;
      return x;
    },
    append(...xs) {
      for (const raw of xs.flat()) {
        const x = this._take(raw);
        if (!x) continue;
        this.children.push(x);
        if (x.tag === "option") this.options.push(x);
      }
    },
    appendChild(x) { this.append(x); return x; },
    prepend(raw) {
      const x = this._take(raw);
      if (x) this.children.unshift(x);
    },
    insertBefore(raw, before) {
      const x = this._take(raw);
      if (!x) return;
      const at = this.children.indexOf(before);
      if (at < 0) this.children.push(x);
      else this.children.splice(at, 0, x);
    },
    before(raw) {
      const p = this.parentElement;
      if (p) p.insertBefore(raw, this);
    },
    replaceChildren(...xs) {
      for (const old of this.children) if (old && typeof old === "object") old.parentElement = null;
      this.children = [];
      this.options = [];
      this.append(...xs);
    },
    remove() {
      const p = this.parentElement;
      if (!p) return;
      p.children = p.children.filter((x) => x !== this);
      p.options = p.options.filter((x) => x !== this);
      this.parentElement = null;
    },
    setAttribute(k, v) {
      const val = v == null ? "" : String(v);
      this._attrs[k] = val;
      if (k === "name") this.name = val;
      else if (k === "id") this.id = val;
      else if (k === "type") this.type = val;
      else if (k === "value") this.value = val;
      else if (k === "class") this.className = val;
      else if (k === "for") this.htmlFor = val;
      else if (k === "maxlength") this.maxLength = Number(val);
      else if (k === "required") this.required = true;
      else if (k === "disabled") this.disabled = true;
      else if (k === "hidden") this.hidden = true;
    },
    getAttribute(k) { return k in this._attrs ? this._attrs[k] : null; },
    hasAttribute(k) { return k in this._attrs; },
    removeAttribute(k) {
      delete this._attrs[k];
      if (k === "required") this.required = false;
      else if (k === "disabled") this.disabled = false;
      else if (k === "hidden") this.hidden = false;
    },
    addEventListener(type, fn) { this.listeners[type] = fn; },
    removeEventListener(type) { delete this.listeners[type]; },
    dispatchEvent(ev) { this.listeners[ev?.type]?.(ev); return true; },
    focus() {},
    blur() {},
    scrollIntoView() {},
    setCustomValidity() {},
    matches(sel) { return matchesAny(this, sel); },
    closest(sel) {
      for (let n = this; n; n = n.parentElement) if (matchesAny(n, sel)) return n;
      return null;
    },
    querySelector(sel) { return this.querySelectorAll(sel)[0] ?? null; },
    querySelectorAll(sel) {
      const out = [];
      (function walk(n) {
        for (const c of n.children ?? []) {
          if (!c || typeof c !== "object") continue;
          if (matchesAny(c, sel)) out.push(c);
          walk(c);
        }
      })(this);
      return out;
    },
  };
  return node;
}

export function textNode(text) {
  const n = el("#text");
  n.text = String(text);
  return n;
}

// Supports comma lists of simple selectors: #id, .class, tag, [attr], [attr="v"], tag.class.
function matchesAny(node, sel) {
  return String(sel).split(",").some((part) => matchesOne(node, part.trim()));
}
function matchesOne(node, sel) {
  if (!sel || sel.includes(" ")) return false;
  const m = sel.match(/^([a-zA-Z0-9]*)((?:[#.][\w-]+|\[[^\]]+\])*)$/);
  if (!m) return false;
  if (m[1] && node.tag !== m[1].toLowerCase()) return false;
  for (const bit of m[2].match(/[#.][\w-]+|\[[^\]]+\]/g) ?? []) {
    if (bit[0] === "#") { if (node.id !== bit.slice(1)) return false; }
    else if (bit[0] === ".") {
      const classes = String(node.className).split(/\s+/);
      if (!classes.includes(bit.slice(1)) && !node.classList.contains(bit.slice(1))) return false;
    } else {
      const a = bit.slice(1, -1).match(/^([\w-]+)(?:=["']?([^"']*)["']?)?$/);
      if (!a) return false;
      const own = a[1] === "name" ? node.name : a[1] === "id" ? node.id : node.getAttribute(a[1]);
      if (own == null || own === "") return false;
      if (a[2] !== undefined && String(own) !== a[2]) return false;
    }
  }
  return true;
}

/**
 * Installs document, location, history and window on globalThis.
 * `fixed` maps selectors (#main, #nav, ...) to the nodes the page already has.
 * Setting location.hash fires hashchange like a browser; history.replaceState does not.
 */
export function installDom({ fixed = {}, hash = "#/home", pathname = "/" } = {}) {
  const hashListeners = [];
  const loc = {
    _hash: hash,
    _path: pathname,
    assigned: [],
    assign(url) { this.assigned.push(String(url)); },
    get pathname() { return this._path; },
    set pathname(v) { this._path = v; },
  };
  Object.defineProperty(loc, "hash", {
    get() { return this._hash; },
    set(v) { this._hash = v; for (const fn of hashListeners) fn(); },
  });
  const body = el("body");
  const doc = {
    title: "",
    body,
    activeElement: null,
    querySelector(sel) {
      if (sel in fixed) return fixed[sel];
      for (const root of [...Object.values(fixed), body]) {
        const hit = root.matches(sel) ? root : root.querySelector(sel);
        if (hit) return hit;
      }
      return null;
    },
    getElementById(id) { return this.querySelector("#" + id); },
    createElement(tag) { return el(tag); },
    createTextNode(text) { return textNode(text); },
    addEventListener() {},
    removeEventListener() {},
  };
  globalThis.document = doc;
  globalThis.location = loc;
  globalThis.history = { replaceState(_s, _t, url) { if (typeof url === "string" && url.startsWith("#")) loc._hash = url; } };
  globalThis.window = {
    addEventListener(type, fn) { if (type === "hashchange") hashListeners.push(fn); },
    removeEventListener() {},
    setTimeout: (...a) => setTimeout(...a),
    clearTimeout: (t) => clearTimeout(t),
    location: loc,
  };
  return { loc, doc };
}

/** Every node under root (root included), depth first. */
export function allNodes(root, out = []) {
  if (!root || typeof root !== "object") return out;
  out.push(root);
  for (const c of root.children ?? []) allNodes(c, out);
  return out;
}

export function hasHeading(root, text) {
  return allNodes(root).some((n) => n.tag === "h1" && n.text === text);
}

export function textsOf(root) {
  return allNodes(root).map((n) => n.text).filter(Boolean);
}

export function findNamed(root, field) {
  return allNodes(root).find((n) => n.name === field) ?? null;
}

/** shell.started is replaced on every hashchange; wait until draws stop chaining. */
export async function settle(shell, rounds = 6) {
  for (let i = 0; i < rounds; i++) {
    await shell.started;
    await new Promise((r) => setTimeout(r, 5));
  }
}
