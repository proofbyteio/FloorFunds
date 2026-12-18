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

Five lists a Super Admin maintains: transaction types, check types, card types, ID types and terminal types (Cage, Kiosk, Mobile, Kiosk NFC). The menu entry is **Master tables**, with the lists under it (`#/master/{list}`). Each screen has an add box on top and the values in a grid below, with Edit and Deactivate / Activate on each row. Nothing is deleted: Deactivate is the soft delete.

- Every admin role sees the lists. Only a Super Admin changes them; the others get no add box and no row actions.
- **Supported types** is a per-location screen in the Locations submenu (`#/locations/{id}/supported-types`). It ticks which values that location supports. It uses the Location options screen key: View to read, and Super Admin or Partner Admin with Edit to change.
- A deactivated value is no longer offered to locations. A location that already had it ticked keeps it, shown as "(inactive)", until someone unticks it.
- Nothing reads these lists yet; the transaction screens will.

The screens are in `master-table.mjs`; the API is `src/Admin.Api/LoginConfigApi.MasterTables.cs`. Tests: `node ui/admin-shell/master-table.test.mjs`, and the source checks `Dec444.Checks --master-tables-docs`.

## Fee configuration

Two per-location screens in the Locations submenu. Both use the Location options screen key: View to read, and Super Admin or Partner Admin with Edit to change.

- **Player tiers** (`#/locations/{id}/player-tiers`): the tiers that location's player cards use, each with an optional lookup code (the value the player card lookup returns). A tier is deactivated, never deleted. "General" is not a stored tier: it is the fee for a patron with no player card.
- **Fee configuration** (`#/locations/{id}/fees`): one row per transaction type, player tier, terminal type and amount range, with a base fee, a fee percentage, an optional minimum and maximum fee, a status and an effective-from date. The grid lists Active and Future fees only: an active fee whose effective-from date is after today shows as Future and waits until that day. An inactive fee is not listed; it stays in the database. A fee also leaves the list on the day a newer fee for the same transaction type, tier and terminal type with an overlapping amount range takes effect; the screen works this out from the dates, and the tidy-up job below marks the old row inactive within the hour. The fee is the base fee plus the percentage of the amount; either may be zero. Tier "General" and terminal type "All" are the fallbacks.
- The form offers only the transaction types and terminal types ticked under Supported types, and the location's active tiers.
- Two active fees for the same transaction type, tier, terminal type and effective-from date may not cover the same amount. The save is refused and the range is marked.
- Effective from starts as today and may not be before today, on the location's own calendar (its time zone). Pick a later day to set up a fee change ahead of time. The form checks this and the database checks it again.
- A fee is never edited. Each row has Deactivate and Delete only, and a deactivated fee leaves the list; to change a price, add a new fee (for today or a later day) and deactivate or delete the old one. Delete asks for a second click. It is a soft delete: the row leaves the screen and stays in the database.
- **Fee lookup** (database, migration `20261205120000_FeeLookup`): `auth.quote_location_fee(location, transaction type, tier, terminal type, amount)` returns the fee for one transaction and the row it came from. Among the active fees of the transaction type whose range holds the amount and whose effective-from date is not after today (on the location's calendar), the most specific wins, in this order: the patron's tier and the terminal type together; the tier with terminal type All; General with the terminal type; General with All. Tier wins over terminal type (owner decision, 2026-12-03). Within that level the latest effective-from date is charged. The fee is the base fee plus the percentage of the amount, rounded to the cent, then raised to the minimum and capped at the maximum. A Future fee is never charged, and neither is a replaced one: a fee is replaced when a newer fee for the same transaction type, tier and terminal type with an overlapping amount range has taken effect, the same rule the grid hides rows by. No screen or route calls the quote yet; the transaction screens will. Surge and the supervisor override are separate work.
- **Tidy-up job**: the Admin API calls `auth.retire_replaced_fees()` when it starts and then once an hour. It marks replaced fees inactive and stamps them as changed by System. Nothing depends on when it runs, because the lookup and the grid leave replaced fees out by the same rule; a failed run is logged and tried again the next hour.

The screens are in `fee-config.mjs`; the API is `src/Admin.Api/LoginConfigApi.FeeConfiguration.cs`; the tables and functions are in `src/Auth.Data/Migrations/FeeConfiguration.sql`. Tests: `node ui/admin-shell/fee-config.test.mjs`, and the source checks `Dec444.Checks --fee-configuration-docs`.

## Fees and Dynamic pricing in Roles & permissions (owner request 2026-12-06)

Player tiers and Fee configuration no longer follow the Location options row. They have their own row, **Fees**, and Dynamic pricing has its own row too (migration `20261210120000_DynamicPricing`).

- View shows the screen. Edit adds and deactivates (and adds and changes tiers). Delete deletes.
- Partner Admin starts with all three. Client Admin starts with View and can be given Edit and Delete. Every other role can hold View only. A Super Admin is not held to levels.
- Changing a role's levels signs the people who hold it out, as for every other row; they sign in again to pick the change up.

## Dynamic pricing (owner request 2026-12-06)

`#/locations/{id}/pricing`, in the location submenu. Pricing rules change the fee that Fee configuration gives, for a time.

- A rule is **Every week** (days and a from/to time on the same day) or a **One-time event** (a start and an end). Times are on the location's own clock, in its time zone. A rule that runs past midnight is two rules.
- A rule is for a transaction type, a player tier and a terminal type, or All for any of them.
- A rule raises or lowers the fee by a percentage or by an amount, or sets a fixed fee (0 waives it).
- One rule applies at a time. An event wins over a weekly rule; then the most specific rule wins (tier, then terminal type, then transaction type); then the newest. Two active rules of the same kind for the same group may not overlap in time: the save is refused and names the other rule.
- The result is never below zero and never above the fee's own maximum. The fee's minimum is not applied again, so a rule can lower the fee below it.
- Rules do nothing until **Enable dynamic pricing** is ticked in Location options. The page says so when it is off.
- A rule is never edited. Each row has Deactivate and Delete; Delete asks for a second click and is a soft delete.
- **Week view** under the list draws the switched-on rules on a Monday-to-Sunday grid, midnight at the top. A weekly rule shows on its days from its effective-from date; an event shows on the days it touches. Rules that overlap sit side by side. Previous week, This week and Next week move the week; nothing is fetched again.
- **Test a price** at the bottom shows the fee from Fee configuration, the rule that applies and the fee charged, for a chosen transaction and moment. It saves nothing.
- `auth.quote_location_fee`, the lookup a transaction will call, now applies the rule in effect at that moment and returns `table_fee` (before the rule), `fee` (charged) and the rule.

The screen is `dynamic-pricing.mjs`; the API is `src/Admin.Api/LoginConfigApi.DynamicPricing.cs`; the table and functions are in `src/Auth.Data/Migrations/DynamicPricing.sql`. Tests: `node ui/admin-shell/dynamic-pricing.test.mjs`, and the source checks `Dec444.Checks --dynamic-pricing-docs`.

## Terminals and Processors (owner request 2026-12-10)

`#/locations/{id}/terminals`, in the location submenu. A terminal is one cage window, kiosk or other device at a location.

- A terminal has a name (unique in its location), a **terminal identifier** (used once across all locations, whatever its letter case), a terminal type the location supports, and for each service (credit, debit, check, ATM) an optional processor with the ids that processor issued (terminal ID and merchant ID; the ATM has a TID only). An id is refused when its processor is not chosen.
- A terminal belongs to one location. Its partner and client are the location's, so they are not stored again.
- The grid lists every terminal with **Edit** and **Deactivate** / **Activate**. **+ New terminal** above the grid opens the form. Nothing is removed: a deactivated terminal stays and can be activated again.
- Access is the **Terminals** row in Roles & permissions (View, Edit). Partner Admin and Client Admin start with Edit; every other role may hold View at most. A Super Admin is not held to levels.
- **Processors** is a new list under Master tables (`#/master/processors`), kept by a Super Admin like the other lists. It is not ticked per location, so Supported types does not show it.

The screen is `terminals.mjs`; the API is `src/Admin.Api/LoginConfigApi.Terminals.cs`; the tables and functions are in `src/Auth.Data/Migrations/Terminals.sql` (migration `20261211120000_Terminals`). Tests: `node ui/admin-shell/terminals.test.mjs`, and the source checks `Dec444.Checks --terminals-docs`.

## Transaction tables (owner request 2026-12-10)

No screen yet. Migration `20261217120000_TransactionTables` adds the tables the cash advance and check cashing screens will use, in a new `txn` schema:

- `txn.transaction_session`: one row per customer request, with the final status (open, approved, completed, declined, voided, abandoned).
- `txn.transaction`: one row per message to the processor, the sale and any void. A void has its own receipt number. A row is written as pending, updated once with the answer, and then never changes.
- `txn.session_payout`: how a session was paid out (cash, chip, ticket), one row per kind.
- `txn.customer`: the person, once per partner.
- `auth.payout_type`: a master list seeded with Cash, Chip and Ticket. It has no screen yet.

Only the first 6 to 8 and last 4 card digits are kept, and an ID number is kept as its last 4 plus a keyed hash. Nothing is deleted. Nothing reads or writes these tables yet. Source checks: `Dec444.Checks --transaction-tables-docs`.
