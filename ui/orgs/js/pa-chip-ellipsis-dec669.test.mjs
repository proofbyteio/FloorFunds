// DEC-669: <=480px ellipsis on #role-chip-text (proposal b); no dead #role-chip-partner CSS.
import assert from "node:assert/strict";
import { readFileSync, writeFileSync, mkdtempSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join, dirname } from "node:path";
import { fileURLToPath } from "node:url";
import { spawn } from "node:child_process";
import test from "node:test";
import net from "node:net";
import http from "node:http";

const root = join(dirname(fileURLToPath(import.meta.url)), "..");
const css = readFileSync(join(root, "orgs.css"), "utf8");

test("dec669-no-role-chip-partner-selector", () => {
  // No CSS selector left for the removed partner span (comments may still mention the old id).
  assert.equal(/#role-chip-partner\s*[,{]/.test(css), false);
});

test("dec669-ellipsis-on-role-chip-text-at-480", () => {
  assert.match(css, /@media\s*\(\s*max-width:\s*480px\s*\)\s*\{[\s\S]*?#role-chip-text\s*\{[\s\S]*?text-overflow:\s*ellipsis/);
  assert.match(css, /@media\s*\(\s*max-width:\s*480px\s*\)\s*\{[\s\S]*?#role-chip-text\s*\{[\s\S]*?max-width:\s*9rem/);
  assert.equal(/@media\s*\(\s*max-width:\s*[5-9]\d{2}px/.test(css) && css.includes("role-chip-text"), false);
});

test("dec669-headless-measurements-390-360-1280", async () => {
  const longName = "N".repeat(96);
  const normalName = "Local Review Partner A";
  const dir = mkdtempSync(join(tmpdir(), "ff-dec669-"));
  const htmlPath = join(dir, "chip.html");
  writeFileSync(htmlPath, `<!doctype html><html><head>
<meta name="viewport" content="width=device-width,initial-scale=1">
<link rel="stylesheet" href="/orgs.css">
<style>body{margin:0;font:16px/1.4 system-ui} h1{margin:0.5rem}</style>
</head><body>
<span class="chip" id="role-chip"><span aria-hidden="true">🛡</span> <span id="role-chip-text"></span></span>
<h1 id="title">Sign-in method</h1>
<script>
const params = new URLSearchParams(location.search);
const name = params.get("name") || "";
const el = document.getElementById("role-chip-text");
el.textContent = name ? ("Partner Admin: " + name) : "Partner Admin";
el.title = name;
</script></body></html>`);

  const server = http.createServer((req, res) => {
    if (req.url === "/orgs.css") {
      res.writeHead(200, { "Content-Type": "text/css" });
      res.end(css);
      return;
    }
    res.writeHead(200, { "Content-Type": "text/html" });
    res.end(readFileSync(htmlPath));
  });
  const port = await new Promise((r) => {
    server.listen(0, "127.0.0.1", () => r(server.address().port));
  });

  async function measure(width, name) {
    const cdpPort = await freePort();
    const profile = mkdtempSync(join(tmpdir(), "ff-dec669-chrome-"));
    const chrome = spawn("google-chrome", [
      "--headless=new", `--remote-debugging-port=${cdpPort}`, "--remote-debugging-address=127.0.0.1",
      `--user-data-dir=${profile}`, "--no-first-run", "--no-default-browser-check",
      "--disable-background-networking", "--no-sandbox",
      `--window-size=${width},800`, "about:blank",
    ], { stdio: ["ignore", "ignore", "pipe"] });
    let ver = null;
    for (let i = 0; i < 100 && !ver; i++) {
      try { ver = await (await fetch(`http://127.0.0.1:${cdpPort}/json/version`)).json(); } catch { await sleep(50); }
    }
    if (!ver) { chrome.kill(); throw new Error("chrome failed"); }
    const ws = new WebSocket(ver.webSocketDebuggerUrl);
    await new Promise((r, j) => { ws.onopen = r; ws.onerror = j; });
    let seq = 0; const pending = new Map();
    ws.onmessage = (ev) => {
      const msg = JSON.parse(ev.data);
      if (msg.id && pending.has(msg.id)) {
        const { r, j } = pending.get(msg.id); pending.delete(msg.id);
        msg.error ? j(new Error(JSON.stringify(msg.error))) : r(msg.result);
      }
    };
    const send = (method, params = {}, sessionId) => new Promise((r, j) => {
      const id = ++seq; pending.set(id, { r, j });
      ws.send(JSON.stringify({ id, method, params, sessionId }));
    });
    const { targetId } = await send("Target.createTarget", { url: "about:blank" });
    const { sessionId: S } = await send("Target.attachToTarget", { targetId, flatten: true });
    const cdp = (method, params) => send(method, params, S);
    await cdp("Page.enable");
    await cdp("Runtime.enable");
    await cdp("Emulation.setDeviceMetricsOverride", {
      width, height: 800, deviceScaleFactor: 1, mobile: width < 800,
    });
    const url = `http://127.0.0.1:${port}/chip.html?name=${encodeURIComponent(name)}`;
    await cdp("Page.navigate", { url });
    await sleep(200);
    const m = await cdp("Runtime.evaluate", {
      expression: `(() => {
        const chip = document.getElementById("role-chip-text");
        const h1 = document.getElementById("title");
        const cr = chip.getBoundingClientRect();
        const hr = h1.getBoundingClientRect();
        return {
          text: chip.textContent,
          title: chip.title,
          chipH: Math.round(cr.height),
          chipW: Math.round(cr.width),
          h1Y: Math.round(hr.top),
          scrollW: document.documentElement.scrollWidth,
          clientW: document.documentElement.clientWidth,
          scrollEqual: document.documentElement.scrollWidth === document.documentElement.clientWidth,
        };
      })()`,
      returnByValue: true,
    });
    ws.close();
    chrome.kill();
    try { rmSync(profile, { recursive: true, force: true }); } catch { /* */ }
    return m.result.value;
  }

  try {
    const m390 = await measure(390, longName);
    const m360 = await measure(360, longName);
    const m1280 = await measure(1280, longName);
    const mNorm = await measure(390, normalName);

    console.log("dec669-measure", JSON.stringify({ m390, m360, m1280, mNorm }));

    assert.equal(m390.text.startsWith("Partner Admin: "), true);
    assert.equal(m390.text.includes("aaaaaaa"), false); // no raw id style
    assert.equal(m390.title, longName);
    assert.equal(m390.scrollEqual, true);
    assert.ok(m390.chipH <= 40, `390 chipH=${m390.chipH} (want single-line ellipsis, was ~70 when wrapping)`);
    assert.equal(m360.scrollEqual, true);
    assert.ok(m360.chipH <= 40, `360 chipH=${m360.chipH}`);
    // 1280: no <=480 rule; height may be taller if wrap — record only (unchanged policy).
    assert.equal(mNorm.text, `Partner Admin: ${normalName}`);
    assert.ok(mNorm.chipH <= 40, `normal chipH=${mNorm.chipH}`);
  } finally {
    server.close();
    try { rmSync(dir, { recursive: true, force: true }); } catch { /* */ }
  }
});

function sleep(ms) { return new Promise((r) => setTimeout(r, ms)); }
function freePort() {
  return new Promise((resolve, reject) => {
    const s = net.createServer();
    s.listen(0, "127.0.0.1", () => {
      const p = s.address().port;
      s.close(() => resolve(p));
    });
    s.on("error", reject);
  });
}
