// Inactivity sign-out for the admin shell and the application hub.
// The dev server (server.mjs) is the authority: it closes a session that has had no activity
// for 15 minutes. This file reports the person's activity to it, and leaves the page when the
// server says the session has gone idle. Activity in another tab counts, because the server
// holds the one clock.
//
// Activity is what the person does (pointer, keys, scrolling), not only API calls, so someone
// filling in a long form is not signed out while typing.

/** How often the page looks at its own clock. */
export const CHECK_EVERY_MS = 15_000;
/** Activity is reported to the server at most this often. */
export const TOUCH_EVERY_MS = 60_000;
/** Used until the server has said how long its idle limit is. */
export const DEFAULT_IDLE_MS = 15 * 60_000;

const ACTIVITY_EVENTS = ["pointerdown", "pointermove", "keydown", "wheel", "scroll", "touchstart"];

/**
 * The decision made on each check, kept apart from timers and the network so it can be tested.
 * state: { lastActive, lastTouch, idleMs }  (times in ms)
 * Returns "ask" (idle long enough here: ask the server), "touch" (report activity) or "wait".
 */
export function idleStep(state, now, touchEveryMs = TOUCH_EVERY_MS) {
  if (now - state.lastActive >= state.idleMs) return "ask";
  if (state.lastActive > state.lastTouch && now - state.lastTouch >= touchEveryMs) return "touch";
  return "wait";
}

/**
 * Starts the watch. Everything it needs is passed in, so the tests can drive it.
 *   target   where activity events are listened for (the document)
 *   now      () => ms
 *   request  (method, path) => Promise<{ status, body }>
 *   leave    () => void   called once, when the server says the session is idle or gone
 *   every    (fn, ms) => handle   a repeating timer
 * Returns { tick, state } (tick runs one check; the timer calls it).
 */
export function startIdleWatch({ target, now, request, leave, every, idleMs = DEFAULT_IDLE_MS, touchEveryMs = TOUCH_EVERY_MS }) {
  const start = now();
  const state = { lastActive: start, lastTouch: start, idleMs };
  let left = false;
  let busy = false;
  const seen = () => { state.lastActive = now(); };
  for (const name of ACTIVITY_EVENTS) target.addEventListener(name, seen, { passive: true, capture: true });

  function go() {
    if (left) return;
    left = true;
    leave();
  }

  async function tick() {
    if (left || busy) return;
    const step = idleStep(state, now(), touchEveryMs);
    if (step === "wait") return;
    busy = true;
    try {
      if (step === "touch") {
        const sent = now();
        const res = await request("POST", "/session/touch");
        if (res.status === 401) return go();
        if (res.status === 204 || res.status === 200) state.lastTouch = sent;
        return;
      }
      // Idle here. Another tab may have been active, so the server decides.
      const res = await request("GET", "/session/state");
      if (res.status === 401) return go();
      const remaining = res.status === 200 && res.body ? Number(res.body.idle_remaining_ms) : NaN;
      const limit = res.status === 200 && res.body ? Number(res.body.idle_ms) : NaN;
      if (Number.isFinite(limit) && limit > 0) state.idleMs = limit;
      if (!Number.isFinite(remaining)) return; // server did not answer properly: try again next check
      if (remaining <= 0) return go();
      // Still open because of activity elsewhere: wait out what the server has left.
      state.lastActive = now() - (state.idleMs - remaining);
      state.lastTouch = state.lastActive;
    } catch {
      // Network trouble is not a reason to sign out. The next check tries again.
    } finally {
      busy = false;
    }
  }

  const handle = every(tick, CHECK_EVERY_MS);
  if (handle && typeof handle.unref === "function") handle.unref();
  return { tick, state };
}

/** Starts the watch in a real page. Does nothing where there is no real document (tests under node). */
export function startIdleWatchInPage(leave) {
  if (typeof document === "undefined" || typeof document.addEventListener !== "function") return null;
  if (typeof setInterval !== "function" || typeof fetch !== "function") return null;
  const request = async (method, path) => {
    const res = await fetch(path, { method, credentials: "same-origin", cache: "no-store" });
    let body = null;
    try { body = await res.json(); } catch { body = null; }
    return { status: res.status, body };
  };
  const watch = startIdleWatch({
    target: document,
    now: () => Date.now(),
    every: (fn, ms) => setInterval(fn, ms),
    leave,
    request,
  });
  // The server holds the limit. Ask once at the start so the page and the server agree.
  request("GET", "/session/state").then((res) => {
    const limit = res.status === 200 && res.body ? Number(res.body.idle_ms) : NaN;
    if (Number.isFinite(limit) && limit > 0) watch.state.idleMs = limit;
  }).catch(() => {});
  return watch;
}
