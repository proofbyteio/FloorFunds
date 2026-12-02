// The application hub page: one tile per application. The server decides each tile's state
// (GET /hub/api/apps); this file only draws it.
import { STATE_LABELS } from "./apps.mjs";

/** Where to sign in again. Fixed reasons only; `from=hub` brings the user back here. */
export function signInUrl(error) {
  const reason = error === "session_expired" ? "expired" : error === "access_changed" ? "access_changed" : "";
  return "/signin?from=hub" + (reason ? "&reason=" + reason : "");
}

/** One tile. `make(tag)` creates an element, so the tests can pass a fake. */
export function tile(app, make) {
  const open = app.state === "open" && typeof app.href === "string";
  const node = make(open ? "a" : "div");
  node.className = "hub-tile" + (open ? "" : " hub-tile--off");
  node.setAttribute("data-app", app.id);
  node.setAttribute("data-state", app.state);
  if (open) node.href = app.href;
  else node.setAttribute("aria-disabled", "true");

  const icon = make("span");
  icon.className = "hub-tile__icon hub-tile__icon--" + app.id;
  icon.setAttribute("aria-hidden", "true");

  const name = make("span");
  name.className = "hub-tile__name";
  name.textContent = app.name;

  node.append(icon, name);
  if (app.description) {
    const about = make("span");
    about.className = "hub-tile__about";
    about.textContent = app.description;
    node.append(about);
  }
  if (!open) {
    const state = make("span");
    state.className = "hub-tile__state";
    state.textContent = STATE_LABELS[app.state] || "";
    node.append(state);
  }
  return node;
}

async function start() {
  const res = await fetch("/hub/api/apps", { credentials: "same-origin" });
  let body = null;
  try { body = await res.json(); } catch { body = null; }
  if (res.status === 401) { location.assign(signInUrl(body && body.error)); return; }
  const list = document.querySelector("#hub-apps");
  const problem = document.querySelector("#hub-problem");
  if (res.status !== 200 || !body || !Array.isArray(body.apps)) {
    problem.hidden = false;
    return;
  }
  // Inactivity sign-out, shared with the admin shell. Loaded here because this file is also
  // imported by the tests under node, where the shell's address does not exist.
  const { startIdleWatchInPage } = await import("/idle.mjs");
  startIdleWatchInPage(() => location.assign(signInUrl("session_expired")));
  const name = typeof body.product_name === "string" ? body.product_name : "";
  const nameEl = document.querySelector(".admin-lockup__name");
  nameEl.textContent = name;
  if (name) { nameEl.setAttribute("title", name); document.title = name; }
  const signedIn = document.querySelector("#signed-in");
  signedIn.textContent = body.role || "";
  signedIn.hidden = !body.role;
  list.replaceChildren(...body.apps.map((app) => {
    const item = document.createElement("li");
    item.append(tile(app, (tag) => document.createElement(tag)));
    return item;
  }));
}

if (typeof document !== "undefined") start();
