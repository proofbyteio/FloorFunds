// Sign-in rules (database sign-in, stage 2).
//   #/sign-in-rules                  password expiry for Super, Partner and Client Admins. Super Admin only.
//   #/locations/{id}/sign-in-rules   one location's rules: authenticator required, password expiry.
//                                    Super Admin and Partner Admin change them; others view.
// The server decides (can_edit in the GET, and every PUT); this page only reflects it.
// Client checks mirror LoginConfigApi.SignInRules.cs; the server is authoritative.

export const EXPIRY_PRESETS = [30, 60, 90];
export const EXPIRY_MESSAGE = "Enter a number of days from 1 to 365, or choose Never.";

/** How a saved value shows in the choice list: "never", "30", "60", "90" or "custom". */
export function expiryChoice(days) {
  if (days === null || days === undefined) return "never";
  return EXPIRY_PRESETS.includes(days) ? String(days) : "custom";
}

/**
 * Turns the choice and the typed number of days into the value to save.
 * @returns {{ ok: true, days: number|null } | { ok: false }}
 */
export function readExpiry(choice, typed) {
  if (choice === "never") return { ok: true, days: null };
  if (EXPIRY_PRESETS.map(String).includes(choice)) return { ok: true, days: Number(choice) };
  const t = String(typed ?? "").trim();
  // Digits only, and no leading zeros.
  if (!/^[1-9][0-9]{0,2}$/.test(t)) return { ok: false };
  const n = Number(t);
  return n >= 1 && n <= 365 ? { ok: true, days: n } : { ok: false };
}

export function expiryText(days) {
  if (days === null || days === undefined) return "Never";
  return days === 1 ? "Every day" : "Every " + days + " days";
}

function h(tag, props, text) {
  const node = document.createElement(tag);
  for (const [k, v] of Object.entries(props || {})) {
    if (v == null || v === false) continue;
    if (k === "className") node.className = v;
    else if (k === "htmlFor") node.htmlFor = v;
    else if (k in node && k !== "list") node[k] = v;
    else node.setAttribute(k, v === true ? "" : String(v));
  }
  if (text !== undefined) node.textContent = text;
  return node;
}

function banner(kind, title, text, id) {
  const b = h("div", { className: "banner banner--" + kind, role: kind === "error" ? "alert" : "status", id });
  b.append(h("span", {}, title));
  if (text) b.append(h("p", {}, text));
  return b;
}

function when(at) {
  return String(at || "").replace("T", " ").replace(/\.\d+Z$/, " UTC").replace(/Z$/, " UTC");
}

/** The expiry choice list plus the days box that shows for Custom. */
function expiryControls(grid, days, canEdit, hint) {
  const field = h("div", { className: "field span-4" });
  field.append(h("label", { htmlFor: "sr-expiry" }, "Password expires"));
  const select = h("select", { id: "sr-expiry", name: "password_expiry", className: "field__input" });
  for (const [value, label] of [["never", "Never"], ["30", "Every 30 days"], ["60", "Every 60 days"], ["90", "Every 90 days"], ["custom", "Custom"]]) {
    select.append(h("option", { value }, label));
  }
  select.value = expiryChoice(days);
  select.disabled = !canEdit;
  field.append(select, h("p", { className: "hint", id: "sr-expiry-hint" }, hint));
  select.setAttribute("aria-describedby", "sr-expiry-hint");

  const custom = h("div", { className: "field span-3" });
  custom.append(h("label", { htmlFor: "sr-days" }, "Number of days"));
  const input = h("input", { id: "sr-days", name: "password_expiry_days", type: "text", className: "field__input", autocomplete: "off", maxLength: 3, inputMode: "numeric" });
  input.value = select.value === "custom" ? String(days) : "";
  input.disabled = !canEdit;
  custom.append(input, h("p", { className: "hint", id: "sr-days-hint" }, "1 to 365."));
  input.setAttribute("aria-describedby", "sr-days-hint");
  custom.hidden = select.value !== "custom";
  select.addEventListener("change", () => { custom.hidden = select.value !== "custom"; });

  grid.append(field, custom);
  return {
    read: () => readExpiry(select.value, input.value),
    set(value) {
      select.value = expiryChoice(value);
      input.value = select.value === "custom" ? String(value) : "";
      custom.hidden = select.value !== "custom";
    },
    showError(form) {
      custom.hidden = false;
      custom.classList.add("has-error");
      input.setAttribute("aria-invalid", "true");
      custom.append(h("p", { className: "error-text", id: "sr-days-error" }, EXPIRY_MESSAGE));
      const summary = h("div", { className: "error-summary", role: "alert", id: "error-summary" });
      summary.append(h("h2", {}, "There is a problem"));
      const ul = h("ul");
      const li = h("li");
      li.append(h("a", { href: "#sr-days" }, EXPIRY_MESSAGE));
      ul.append(li);
      summary.append(ul);
      form.prepend(summary);
    },
    clearError(form) {
      form.querySelector(".error-summary")?.remove();
      custom.classList.remove("has-error");
      input.removeAttribute("aria-invalid");
      custom.querySelector(".error-text")?.remove();
    },
  };
}

function historyBlock(api, path, describe) {
  const history = h("div", { className: "lo-history", id: "sr-history", hidden: true });
  const toggle = h("button", { type: "button", className: "button button--secondary btn-secondary lo-history__toggle" }, "View change history");
  toggle.addEventListener("click", async () => {
    if (!history.hidden) { history.hidden = true; return; }
    const res = await api(path);
    if (res.status === 401) return;
    history.replaceChildren(h("h2", { className: "lo-history__title" }, "Change history"));
    const items = res.body?.items || [];
    if (res.status !== 200) history.append(h("p", {}, "The change history could not be loaded."));
    else if (!items.length) history.append(h("p", {}, "No changes yet."));
    else {
      const table = h("table", { className: "data lo-history__table" });
      const head = h("tr");
      for (const name of ["When", "Changed by", "What changed"]) head.append(h("th", { scope: "col" }, name));
      const thead = h("thead");
      thead.append(head);
      const tbody = h("tbody");
      for (const ch of items) {
        const tr = h("tr");
        const what = h("td");
        for (const line of describe(ch)) what.append(h("div", {}, line));
        tr.append(h("td", {}, when(ch.at)), h("td", {}, ch.actor_name || ch.actor_user_id || ""), what);
        tbody.append(tr);
      }
      table.append(thead, tbody);
      history.append(table);
    }
    history.hidden = false;
  });
  return { toggle, history, close() { history.hidden = true; history.replaceChildren(); } };
}

function changeLines(ch) {
  const lines = [];
  const before = ch.before;
  const after = ch.after || {};
  if ("authenticator_required" in after && (!before || before.authenticator_required !== after.authenticator_required)) {
    const text = (v) => (v ? "Required" : "Not required");
    lines.push(before ? `Authenticator: ${text(before.authenticator_required)} → ${text(after.authenticator_required)}` : `Authenticator: ${text(after.authenticator_required)}`);
  }
  if (!before || before.password_expiry_days !== after.password_expiry_days) {
    lines.push(before ? `Password expires: ${expiryText(before.password_expiry_days)} → ${expiryText(after.password_expiry_days)}` : `Password expires: ${expiryText(after.password_expiry_days)}`);
  }
  return lines;
}

/**
 * Shared page body. `fields(grid, state, canEdit)` adds the controls above the expiry choice and
 * returns { read(): object, set(state) } for them.
 */
async function showRules(ctx, o) {
  const { main, api, denied } = ctx;
  const got = await api(o.base);
  if (got.status === 401) return;
  if (got.status === 403) return denied();
  if (got.status !== 200) {
    main.replaceChildren(h("h1", {}, "Not found"), h("p", {}, "That record is not available."));
    return;
  }
  let state = got.body;
  const canEdit = state.can_edit === true;
  ctx.setViewOnlyChrome?.(!canEdit);
  ctx.setCrumbs?.(o.crumbs(state));

  const pageHead = h("div", { className: "page-head" });
  pageHead.append(h("h1", {}, o.title), h("p", { className: "page-lead" }, o.lead(state)));
  main.replaceChildren(pageHead);
  if (!canEdit) main.append(banner("info", o.viewOnly(state), "", "banner-view-only"));

  const form = h("form", { className: "card partner-form location-options-form sign-in-rules-form", noValidate: true });
  const sec = h("section", { className: "section", "aria-labelledby": "sr-sec" });
  sec.append(h("h2", { className: "section-title", id: "sr-sec" }, o.section));
  const grid = h("div", { className: "grid" });
  sec.append(grid);
  form.append(sec);
  const extra = o.fields ? o.fields(grid, state, canEdit) : null;
  const expiry = expiryControls(grid, state.password_expiry_days, canEdit, o.expiryHint);

  const saved = h("p", { className: "hint lo-note", id: "sr-saved" });
  const setSaved = () => {
    saved.textContent = state.updated_at ? "Last changed " + when(state.updated_at) + (state.updated_by ? " by " + state.updated_by : "") + "." : o.neverSaved;
  };
  setSaved();
  grid.append(saved);

  const actions = h("div", { className: "actions" });
  let submit = null;
  if (canEdit) {
    submit = h("button", { type: "submit", className: "button button--primary btn-primary" });
    submit.append(h("span", { className: "btn-primary__press" }, "Save"));
    actions.append(submit);
  }
  if (o.back) actions.append(h("a", { className: "button button--secondary btn-secondary", href: o.back }, canEdit ? "Cancel" : "Back to location"));
  form.append(actions);

  const hist = historyBlock(api, o.base + "/changes", changeLines);
  function note(kind, title, text) {
    main.querySelector("#sr-result")?.remove();
    form.before(banner(kind, title, text, "sr-result"));
  }

  form.addEventListener("submit", async (ev) => {
    ev.preventDefault();
    if (!canEdit) return;
    expiry.clearError(form);
    main.querySelector("#sr-result")?.remove();
    const read = expiry.read();
    if (!read.ok) return expiry.showError(form);
    const body = { ...(extra ? extra.read() : {}), password_expiry_days: read.days };
    submit.disabled = true;
    let res;
    try {
      res = await api(o.base, {
        method: "PUT",
        headers: { "content-type": "application/json", "if-match": '"' + String(state.row_version ?? 0) + '"' },
        body: JSON.stringify(body),
        signal: AbortSignal.timeout(12000),
      });
    } catch {
      submit.disabled = false;
      return note("error", "Timed out", "The request did not finish. Nothing was confirmed.");
    }
    submit.disabled = false;
    if (res.status === 401) return;
    if (res.status === 403) return denied();
    if (res.status === 200) {
      state = res.body;
      extra?.set(state);
      expiry.set(state.password_expiry_days);
      setSaved();
      hist.close();
      return note("info", "Saved", o.savedText(state));
    }
    if (res.status === 422) return expiry.showError(form);
    if (res.status === 409 && res.body?.error === "concurrency_conflict") {
      return note("error", "Not saved", "Someone else changed these rules while you were editing. Reload the page to see their changes, then try again.");
    }
    if (res.status === 409 && res.body?.error === "org_inactive") {
      return note("error", "Not saved", "This location is inactive, so its sign-in rules can't be changed.");
    }
    return note("error", "Could not save the rules", "The server refused the request.");
  });

  main.append(form, hist.toggle, hist.history);
}

/** #/sign-in-rules: password expiry for Super, Partner and Client Admins. */
export function showAdminSignInRules(ctx) {
  return showRules(ctx, {
    base: "/api/sign-in-rules",
    title: "Sign-in rules",
    lead: () => "For Super Admins, Partner Admins and Client Admins.",
    section: "Passwords",
    crumbs: () => [{ label: "Sign-in rules" }],
    viewOnly: () => "You can view this setting but not change it.",
    expiryHint: "When a password is older than this, the person chooses a new one at their next sign-in. These roles always use an authenticator.",
    neverSaved: "Not changed yet. Passwords never expire.",
    savedText: (s) => "Admin passwords now expire: " + expiryText(s.password_expiry_days).toLowerCase() + ".",
  });
}

/** #/locations/{id}/sign-in-rules: one location's rules. */
export function showLocationSignInRules(ctx) {
  const id = ctx.id;
  return showRules(ctx, {
    base: "/api/orgs/locations/" + encodeURIComponent(id) + "/sign-in-rules",
    title: "Sign-in rules",
    lead: (s) => [s.name, s.client_name].filter(Boolean).join(" · "),
    section: "People who sign in to this location",
    back: "#/locations/" + id,
    crumbs: (s) => [
      { label: "Locations", href: "#/locations" },
      { label: s.name || "Location", href: "#/locations/" + id },
      { label: "Sign-in rules" },
    ],
    viewOnly: (s) => (s.status === "inactive" && (ctx.role === "Super Admin" || ctx.role === "Partner Admin")
      ? "This location is inactive, so its sign-in rules can't be changed."
      : "You can view this setting but not change it."),
    expiryHint: "When a password is older than this, the person chooses a new one at their next sign-in.",
    neverSaved: "Not saved yet. These are the starting values.",
    savedText: (s) => "Sign-in rules for " + (s.name || "this location") + " were saved.",
    fields(grid, state, canEdit) {
      const box = h("div", { className: "lo-checks" });
      const lab = h("label", { className: "lo-check", htmlFor: "sr-authenticator" });
      const cb = h("input", { id: "sr-authenticator", name: "authenticator_required", type: "checkbox" });
      cb.checked = state.authenticator_required !== false;
      cb.disabled = !canEdit;
      lab.append(cb, h("span", {}, "Require an authenticator code at sign-in"));
      box.append(lab);
      grid.append(box, h("p", { className: "hint lo-note" },
        "When on, each person adds this account to an authenticator app on their phone and enters its 6-digit code at every sign-in. A person assigned to several locations follows the strictest of them."));
      return {
        read: () => ({ authenticator_required: cb.checked === true }),
        set(s) { cb.checked = s.authenticator_required !== false; },
      };
    },
  });
}
