// DEC-444 fix5.2 M3: behavioural guard for server.mjs forwarding
// ff_reason=access_changed on /signin (the q.set line after the expired branch).
// Not source-text matching: hits a live ADMIN_DEV_SHELL server and checks Location.
import { spawn } from "node:child_process";
import { createServer } from "node:net";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const repo = join(dirname(fileURLToPath(import.meta.url)), "..", "..");
const serverPath = join(repo, "ui/admin-shell/server.mjs");
let failed = 0;
function check(name, ok, detail) {
  if (ok) console.log("PASS " + name);
  else { failed += 1; console.log("FAIL " + name + (detail ? " :: " + detail : "")); }
}

function freePort() {
  return new Promise((resolve, reject) => {
    const s = createServer();
    s.listen(0, "127.0.0.1", () => {
      const { port } = s.address();
      s.close(() => resolve(port));
    });
    s.on("error", reject);
  });
}

async function startShell(port) {
  const child = spawn(process.execPath, [serverPath], {
    cwd: repo,
    env: {
      ...process.env,
      ADMIN_DEV_SHELL: "1",
      ASPNETCORE_ENVIRONMENT: "Development",
      ADMIN_SHELL_PORT: String(port),
      // Unused for /signin redirect; required only if other routes hit them.
      ADMIN_API_ORIGIN: "http://127.0.0.1:9",
      STANDIN_FRONT_ORIGIN: "http://127.0.0.1:9",
      STANDIN_TOKEN_URL: "http://127.0.0.1:9/standin/connect/token",
    },
    stdio: ["ignore", "pipe", "pipe"],
  });
  let ready = "";
  await new Promise((resolve, reject) => {
    const t = setTimeout(() => reject(new Error("shell start timeout: " + ready)), 8000);
    const onData = (buf) => {
      ready += buf.toString();
      if (ready.includes("listening") || ready.includes(String(port))) {
        clearTimeout(t);
        resolve();
      }
    };
    child.stdout.on("data", onData);
    child.stderr.on("data", onData);
    child.on("exit", (code) => {
      clearTimeout(t);
      reject(new Error("shell exited early rc=" + code + " " + ready));
    });
  });
  return child;
}

async function signinLocation(port, reason) {
  const res = await fetch(`http://127.0.0.1:${port}/signin?reason=${encodeURIComponent(reason)}`, {
    redirect: "manual",
  });
  return { status: res.status, location: res.headers.get("location") || "" };
}

const port = await freePort();
const child = await startShell(port);
try {
  const ac = await signinLocation(port, "access_changed");
  check("signin-access-changed-302", ac.status === 302, `status=${ac.status}`);
  check("signin-access-changed-sets-ff-reason",
    ac.location.includes("ff_reason=access_changed"),
    `location=${ac.location}`);

  const exp = await signinLocation(port, "expired");
  check("signin-expired-sets-ff-reason",
    exp.status === 302 && exp.location.includes("ff_reason=expired"),
    `location=${exp.location}`);

  const other = await signinLocation(port, "nope");
  check("signin-unknown-reason-omits-ff-reason",
    other.status === 302 && !other.location.includes("ff_reason="),
    `location=${other.location}`);
} finally {
  child.kill("SIGTERM");
  await new Promise((r) => child.on("exit", r));
}

if (failed !== 0) process.exit(1);
