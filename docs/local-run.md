# Local run (laptop Postgres)

Owner path (DEC-339): get latest on your laptop, connect to **your own** Postgres, sign in as Super Admin / Partner Admin / Client Admin / Location Admin, and create / edit / view / test the org forms.

**Windows is first-class** — use the `.ps1` scripts. Bash twins are provided for macOS/Linux.

Cloud agents do **not** push or open PRs for this work; you pull/merge yourself after verifying.

---

## 1. Prerequisites

| Tool | Version (from repo) | Install |
|---|---|---|
| .NET SDK | **10.0** (`TargetFramework` `net10.0` in `src/Admin.Api/Admin.Api.csproj`, `Login.StandIn`, `Auth.Issuer`) | Windows: `winget install Microsoft.DotNet.SDK.10` · macOS: `brew install --cask dotnet-sdk` |
| Node.js | Any current LTS (shell is plain `node ui/admin-shell/server.mjs`; no `package.json` required) | Windows: `winget install OpenJS.NodeJS.LTS` · macOS: `brew install node` |
| PostgreSQL | **17** client + server (migrations assume PG17; `gen_random_uuid` / modern SQL) | Windows: `winget install PostgreSQL.PostgreSQL` · macOS: `brew install postgresql@17` |
| PowerShell 7 | Required for `.ps1` | Windows: usually present · macOS: `brew install powershell/tap/powershell` |
| `psql` on PATH | Same major as the server | Add Postgres `bin` to PATH (Windows often `C:\Program Files\PostgreSQL\17\bin`) |

Also need `curl` (Windows 10+ has it) for TOTP helper health checks.

---

## 2. Connect to your Postgres

Defaults (overridable):

| Setting | Env / flag | Default |
|---|---|---|
| Host | `FF_DB_HOST` / `-DbHost` / `--host` | `127.0.0.1` |
| Port | `FF_DB_PORT` / `-Port` / `--port` | `5432` (your laptop server — fine) |
| Superuser | `FF_PG_SUPERUSER` / `-Superuser` | `postgres` |
| Superuser password | `PGPASSWORD` or peer auth | — |
| Database + owner role | `FF_DB_NAME` / `-Db` | `floorfunds_local` |
| Role | `FF_DB_ROLE` / `-Role` | same as db name |

`db/setup.sh` and `db/setup.ps1` accept host/port/db/role via **CLI** and, as of this tip, via **`FF_DB_*` env defaults** when CLI is omitted. They never hard-require a specific database name.

**Passwords for kit roles** (`FF_DB_PASSWORD`, `FF_ADMIN_API_PASSWORD`, `FF_LOGIN_PASSWORD`, `FF_ISSUER_PASSWORD`): set in the environment, or let `init-db` generate them into `.local-run/secrets.env` (git-ignored, `0600` / Windows ACL). **Never commit passwords. Docs never print them.**

---

## 3. One-time database create

### Windows (preferred)

```powershell
cd <repo>
# Optional: $env:PGPASSWORD = '<your postgres superuser password>'
pwsh -File .\scripts\local\init-db.ps1
# If the DB already exists and you intend to wipe it:
pwsh -File .\scripts\local\init-db.ps1 -Reset
```

### macOS / Linux

```bash
cd <repo>
# Optional: export PGPASSWORD='...'
bash scripts/local/init-db.sh
bash scripts/local/init-db.sh --reset   # wipe + recreate
```

What it does:

1. **Refuses** if `floorfunds_local` already exists unless `-Reset` / `--reset`.
2. Runs `db/setup.ps1 -Seed` / `db/setup.sh --seed` (migrations + kit TEST-ONLY seed).  
   **SA L-6:** `setup.ps1 -Seed` plants `db/kit/sse2-fake-partners.sql` the same way `setup.sh` does.
3. Loads **`scripts/local/review-seed.sql`** (review-only; not part of kit seed).
4. Writes `.local-run/secrets.env` (connection strings + role passwords).

Touches **only** the dedicated kit database/roles. It does not alter other databases on your server.

---

## 4. Review users (sign-in)

| Username | DB role_wire | Notes |
|---|---|---|
| `local_sa` | `super_admin` | Full create/edit/view |
| `local_pa` | `partner_admin` | Own partner (Partner A) |
| `local_ca` | `client_admin` | Own client; **no** partners list (DEC-331) |
| `local_la` | `supervisor` → Location Admin | **2+ active locations** under one client (DEC-334 picker) |
| `local_la_one` | `supervisor` → Location Admin | Single location → lands on detail |

Stand-in fixtures: `scripts/local/review-fixtures.json` (includes base fixture users plus the `local_*` users).  
CA/LA use stand-in `admin_type=partner` so `/admin` + Issuer accept them; **authorization still comes from `auth.resolve_grant`** via matching `user_id`.

Passwords: generated at stand-in start into `.local-run/standin-passwords.json` (copy of `fixture-secrets.json`).  
TOTP: `scripts/local/totp.ps1 local_sa` or `scripts/local/totp.sh local_sa`.

---

## 5. Start / stop

### Windows

```powershell
pwsh -File .\scripts\local\start.ps1
# other terminal:
pwsh -File .\scripts\local\totp.ps1 local_sa
pwsh -File .\scripts\local\stop.ps1
```

### macOS / Linux

```bash
bash scripts/local/start.sh          # shell stays in foreground
bash scripts/local/totp.sh local_sa
bash scripts/local/stop.sh
```

Bound to **127.0.0.1** only. Default ports (override with `FF_SHELL_PORT`, `FF_STANDIN_PORT`, `FF_API_PORT`, `FF_ISSUER_PORT`):

| Service | Port |
|---|---|
| Admin shell | 5099 |
| Stand-in front / token / control | 18280 / 18281 / 18282 |
| Admin.Api | 18290 |
| Auth.Issuer | 18291 |

PID files and logs: `.local-run/*.pid`, `.local-run/*.log`.

Open:

- Shell: `http://127.0.0.1:5099/`
- Admin sign-in: `http://127.0.0.1:5099/standin/admin`

---

## 5a. Database sign-in (user name, password, authenticator code)

The stand-in above signs in fixture users. The database sign-in (`src/Login.Service`) signs in real
people whose passwords are kept in the database, starting with a Super Admin who confirms each sign-in
with a code from an authenticator app on their phone. Windows only for now; the `.sh` scripts still start the stand-in.

```powershell
pwsh -File scripts/local/start.ps1 -DbLogin
# other terminal, once:
pwsh -File scripts/local/create-super-admin.ps1 -Username <name>
```

`create-super-admin.ps1` prints a temporary password once. It works for 24 hours and for one sign-in.
At that sign-in the person chooses their own password, then scans a QR code with an authenticator app
(Google Authenticator, Microsoft Authenticator, Authy, 1Password and others) and types the 6-digit code
it shows. Every later sign-in asks for the user name, the password and a new code from the app.

| Need | Command |
|---|---|
| Forgot the password, or lost the phone | `create-super-admin.ps1 -Username <name> -Reset` (new temporary password, authenticator removed, open sessions closed) |
| A second Super Admin | `create-super-admin.ps1 -Username <other> -Additional` |

Rules: at least 12 characters with letters and numbers, not containing the user name, not one of the
last 5 passwords. Five wrong tries in a row pause sign-in for 30 minutes. A code works once.

**Users** in the menu lists the people the signed-in person looks after: a Super Admin sees everyone,
a Partner Admin the Client Admins and location users under their partner, a Client Admin the location
users under their client. The filters above the grid narrow it by client, location, role and status.
Each row has:

| Action | What it does |
|---|---|
| Edit | Changes the first name, last name, email and, for a location user, the locations. The kind of user, partner, client and user name do not change. Save asks first. |
| Deactivate / Activate | A deactivated user is signed out and cannot sign in; they stay in the list as Inactive and can be activated again. Asks first. |
| Delete | The user cannot sign in and leaves the list for good. The rows stay in the database, and the user name is not given out again. Asks first. |

The Edit user page also has **Reset password** for someone who signs in with a user name and password:
a new temporary password is shown once, the old password and authenticator stop working, and the
person is signed out. Nobody changes their own row here, and Super Admins are changed only with
`create-super-admin.ps1`.

How much of this a Partner Admin or a Client Admin gets is set on **Roles & permissions**, in the
**Users** row:

| Level | Allows |
|---|---|
| View | See the list and the filters. |
| Edit | Also Create user, Edit and Reset password. |
| Delete | Also Deactivate, Activate and Delete. |

Both roles start with Delete. With no level the Users menu entry is hidden and the server refuses the
calls. No other role can be given the Users screen, and a Super Admin is not held to levels.

**Create user**, at the top of the Users page, adds the other people. Choose the kind of user, then work down: a Partner
Admin needs a partner; a Client Admin a partner and a client; a location user a partner, a client and
one or more of that client's locations. A Super Admin creates any of them, a Partner Admin creates
Client Admins and location users under their partner, a Client Admin creates location users under
their client. Every user has a first name, a last name and an email. The page shows a temporary
password once (24 hours, one sign-in); nobody types a password for someone else. Sending that
password to the person's email is not built: it needs a mail service.

How a location's people sign in is set in the **Sign-in** part of its **Location options** page:

| Setting | Meaning |
|---|---|
| User name and password | Kept in the database. Choose whether an authenticator code is required, and how often passwords expire (Never, 30, 60, 90 or a custom 1 to 365 days). |
| Microsoft Entra | Enter the Entra tenant ID. The email given on Create user is then the person's Microsoft account, and they choose **Sign in with Microsoft** on the sign-in page. |

A person assigned to several locations follows the strictest of them, and the locations chosen for one
person must all sign in the same way. Once a location has users, its way of signing in can't be
switched; the authenticator and expiry settings still can. Super Admins and Partner Admins change
these settings and every change is kept with who made it.

Partner Admins and Client Admins always sign in with a user name, password and authenticator code.
**Sign-in rules** in the Super Admin menu sets how often Super, Partner and Client Admin passwords
expire; an expired password still signs in, and the person then has to choose a new one.

**Sign in with Microsoft.** The sign-in page shows the button once the login service knows an Entra
app registration. In the Microsoft Entra admin center, register an application with:

- Supported account types: accounts in any organizational directory (multitenant).
- A **Web** redirect URI of `http://localhost:5099/login/signin/microsoft/callback`, then in the
  app's manifest change `localhost` to `127.0.0.1` (the portal only accepts `localhost` when typed).
- A client secret.

Put the Application (client) ID in `.local-run/login/entra-client.id` and the secret's value in
`.local-run/login/entra-client.secret`, then stop and start. Microsoft checks the password and the
second step. Afterwards the person is let in only if a user was created for that Microsoft account
at a location whose tenant ID is the account's tenant. The first sign-in matches the email; from
then on the account's id decides, so a renamed address still signs in and a reused one does not.
This was tested against a stand-in for Microsoft, not against a real tenant.

The login service keeps three files in `.local-run/login/`: `data.key` (protects the authenticator
keys stored in the database), `signing-key.pem` (signs tokens) and `shell-client.secret`. Keep
`data.key`: without it every enrolled authenticator has to be reset. Switching between the stand-in and
`-DbLogin` needs only a stop and a start; the review fixture users exist only with the stand-in.

---

## 6. Role matrix (verified by R7 HTTP evidence, tip of this branch)

| Action | SA | PA | CA | LA |
|---|---|---|---|---|
| Landing after sign-in (DEC-333/334) | Partners list | Clients list | Locations list | Home picker (2+) or detail (1) |
| GET partners list (DEC-331) | 200 | 200 (own) | **403** | **403** |
| GET clients list | 200 | 200 | — (my_client) | **403** |
| GET locations list | 200 | 200 | 200 (scoped) | 200 (assigned only) |
| Create partner | yes | no | no | **no** (DEC-335) |
| Create client | yes | yes | no | **no** (DEC-335) |
| Create location | yes | yes | no (OPEN: server `IsAdmin`) | **no** (DEC-335) |
| Edit partner | yes | no | no | no |
| Edit client | yes | yes | no | no |
| Edit location | yes | yes | no | no |
| Activate / deactivate | SA partner; SA/PA client+location | PA client+location | no | no |
| **Create Partner Admin (user)** | **Deferred (DEC-336 / DEC-337)** | — | — | — |

HTTP evidence this round: `evidence/r7-02-counts.txt` → **pass=51 fail=0** (includes DEC-331 CA/LA partners 403, DEC-335 LA create 403s, DEC-334 LA multi `total=2`).

---

## 7. Known OPEN items

See `REQ068-BUILD-R7.md` finding table. Highlights:

- **DEC-336 / PQ-362** Create Partner Admin — deferred (DEC-337); blocked by `no-revoke-or-assign-api` + credential-store design (§6d).
- **PQ-363 / UX-R16** dummy-data banner — HELD.
- **UX-R14** seed name padding — HELD (DEC-263).
- **PQ-366 / PQ-367** — still OPEN as listed in R7.
- **CA Create location** — OPEN (server does not grant `create_location` to CA).
- **SA L-8 / I-2** — NOT FIXED (EF migrator drift / cannot split existing migration txns).

---

## 8. Troubleshooting

| Symptom | Fix |
|---|---|
| Port in use | `stop.ps1` / `stop.sh`, or change `FF_*_PORT`; on Windows `Get-NetTCPConnection -LocalPort 5099` |
| Execution policy | `Set-ExecutionPolicy -Scope CurrentUser RemoteSigned` |
| `psql` / `pg_ctl` not found (Windows) | Add `C:\Program Files\PostgreSQL\17\bin` to PATH; open a new terminal |
| Firewall prompt | Allow Node / `dotnet` for private networks (loopback-only binds should not need it) |
| `Refused: database … already exists` | Intentional — pass `-Reset` / `--reset` only when you mean to wipe **that** kit DB |
| TOTP 404 | Start services first; control port is stand-in base **+2** |
| Auth.Data.Checks / suite “not post-seed” | Do **not** run review-seed into the suite kit DB; review-seed is local-run only |

---

## 9. Git-ignored local files

`.local-run/` (secrets, PIDs, logs, stand-in state, passwords). Never commit.
