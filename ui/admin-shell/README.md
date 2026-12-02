# Admin shell (dev only)

One URL: <http://127.0.0.1:5088/>

**Windows (this machine):** run `pwsh -File ui/admin-shell/start.ps1` (requires `FF_PG_SUPERUSER_PASSWORD`). Prefer free ports 18080/18081/18090/18091/5088; if 18080 is busy the script uses **5188 / 19080–19082 / 19090 / 19091**. Then: `$env:REQ064_DEV_SEED=1; $env:STANDIN_ISSUER='http://127.0.0.1:<shell-port>/standin'; $env:FF_PG_SUPERUSER_PASSWORD=…; pwsh -File ui/admin-shell/seed-dev-assignment.ps1`. Open the shell URL → Sign in as `super_admin`. TOTP from the control port (`base+2`). Password from `%TEMP%\ff-db\admin-shell-standin\standin-<base>\fixture-secrets.json`.

The supported path on the Linux box is `ctl.sh`. `ui/admin-shell/start.sh` is the in-repo bash script and uses the same host settings. It refuses to run unless this machine is the dev stand-in (`ADMIN_DEV_SHELL=1`, `ASPNETCORE_ENVIRONMENT=Development`, loopback only). It drops and recreates the synthetic kit database `ff_kit_adminshell` on `127.0.0.1:5432` when that database already carries the `floorfunds-kit` marker, then loads the current migrations and the seed through `db/setup.sh`. A database of that name without the marker is refused. Passwords are generated in the script. It does not read `/tmp/req064-env.sh` or any file outside this repo. It starts the stand-in, the issuer, Admin.Api, and this shell only after the listen port is free, and it accepts the listener only when the process is the one this script started. Admin.Api is given `BackofficeAuth__IssuerUrl` and is not given `BackofficeAuth__JwksPath`, the issuer connection string, or the issuer secret. The browser uses the one URL. `/api` is proxied to Admin.Api and `/standin` is proxied to the stand-in. The access token stays on the server. An expired, revoked, or logged-out session is HTTP 401 and the shell goes to `/signin`. It does not reopen the session.

The script does not grant the fixture Super Admin or the fixture Partner Admin. Those assignments are a separate dev-only step:

`REQ064_DEV_SEED=1 ui/admin-shell/seed-dev-assignment.sh`

The seed refuses to run unless `REQ064_DEV_SEED=1` is set, the environment is not Production, and the target is a local disposable database: host `127.0.0.1`, `localhost`, or `::1`, port `5432` or `5433`, name `ff_kit_*`, and the `floorfunds-kit` marker. It reads `CONNECTION_STRING` or the file `start.sh` writes at `/tmp/ff-db/adminshell.env`. It does not read `/tmp/req064-env.sh`.

Sign in as the fixture Super Admin after that seed. The generated password is in the stand-in state directory `fixture-secrets.json` (mode 0600, under `/tmp`, not in this repo). The one-time code comes from the stand-in control port, which is not proxied.

The menu is `GET /api/nav` from the resolved grant. A screen that is not in the grant is also refused by Admin.Api. Clients is a placeholder: the screen loads, and the write stays held.

`/dev-session` only attaches a session this process already created through the stand-in. It does not accept a token.

Screens 13–26 are not in this shell.

## Inactivity sign-out

A signed-in session with no activity for 15 minutes is closed. Owner request, 2026-12-01; no DEC number yet.

- The server (`server.mjs`) holds the clock. Activity is an API call, a hub call, or the page's own report
  (`POST /session/touch`). An idle session's token is dropped and the next request gets 401 `session_expired`.
- The page (`idle.mjs`, used by the shell and the hub) watches pointer, key and scroll activity, reports it at most
  once a minute, and after 15 idle minutes asks the server (`GET /session/state`). If the server agrees, the page goes
  to sign-in with the "asks for your sign-in again" sentence. Activity in another tab keeps every tab signed in.
- The one-hour access token is unchanged: a session still ends one hour after sign-in, active or not.
- It relies on the login service's own 15-minute idle rule (contract 4.7) to ask for the password again. If the
  two limits ever differ, an idle sign-out here could be followed by a silent sign-in there.
- `ADMIN_SHELL_IDLE_SECONDS` is for tests. It can only shorten the limit.

## Partner picker (PQ-284)

Location create asks the server for existing partners (`GET /api/screens/location-partners`) and offers them in a select. A partner id cannot be typed. The shell also refuses a create whose partner id is not in that list. This is a reversible default while PQ-284 is open. To swap it, change `fillPartners()` in `shell.js` and `enforceExistingPartner()` in `server.mjs` together.

## Master tables

Four lists a Super Admin maintains: transaction types, check types, card types and ID types. The menu entry is **Master tables**, with the four lists under it (`#/master/{list}`). Each screen has an add box on top and the values in a grid below, with Edit and Deactivate / Activate on each row. Nothing is deleted: Deactivate is the soft delete.

- Every admin role sees the lists. Only a Super Admin changes them; the others get no add box and no row actions.
- **Supported types** is a per-location screen in the Locations submenu (`#/locations/{id}/supported-types`). It ticks which values that location supports. It uses the Location options screen key: View to read, and Super Admin or Partner Admin with Edit to change.
- A deactivated value is no longer offered to locations. A location that already had it ticked keeps it, shown as "(inactive)", until someone unticks it.
- Nothing reads these lists yet; the transaction screens will.

The screens are in `master-table.mjs`; the API is `src/Admin.Api/LoginConfigApi.MasterTables.cs`. Tests: `node ui/admin-shell/master-table.test.mjs`, and the source checks `Dec444.Checks --master-tables-docs`.
