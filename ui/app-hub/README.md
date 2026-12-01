# Application hub (dev only)

The page an admin lands on after sign-in: one tile per application. Clicking a tile opens that application.

| Tile | State today | Opens |
|---|---|---|
| Payments | Live | The admin shell (`ui/admin-shell`), at the landing screen for the signed-in role |
| Reports | Coming soon | Nothing |
| Back office | Coming soon | Nothing |

Owner decisions (Mohanraj, working session 2026-11-30; no DEC numbers yet):

- Payments is today's admin shell. Reports and Back office are shown as "Coming soon".
- A tile the user cannot open is shown greyed out. It is not hidden.
- Each application is a separate application with its own address. They share the one sign-in.
- Admin roles (Super Admin, Partner Admin, Client Admin, Location Admin) always see the hub.
- A role that has only one application (for example cashier, auditor, accounting) skips the hub and goes straight to
  that application. No such role exists yet, so nothing skips the hub today and this rule is **not built**.

## How it works

- `apps.mjs` holds the tile list (`APPS`) and the rule for each tile's state. It has no DOM code.
- `GET /hub/api/apps` (in `ui/admin-shell/server.mjs`) asks each live application whether the signed-in user may open
  it, then returns the tiles with a state: `open`, `no_access`, `coming_soon`, or `unavailable` (the application did not
  answer). Only an open tile carries an address. For Payments the question is `GET /api/nav` on Admin.Api: an admin
  role means access.
- `hub.mjs` draws the tiles. `index.html` and `hub.css` are the page. Colours come from the theme tokens only.
- After sign-in the dev server sends the browser to `/hub/`. A sign-in the admin shell asked for again (expired
  session, access changed) returns to the shell instead. The shell's sidebar has an "All applications" link back.

## Adding an application

1. Add a row to `APPS` in `apps.mjs` with the application's own `url` and `status: "live"`.
2. In the `/hub/api/apps` handler, add how that application is asked whether the user may open it, and pass the answer
   in `access`.
3. Add an icon in `icons/` and its line in `hub.css`.

## Limits

- **One address in local dev.** The dev server is a single origin, so the hub is served at `/hub/` beside the shell at
  `/`. Each tile already carries its own address, so a second application on another address needs no change here.
  Sharing the sign-in across addresses is not built; it is needed when the second application exists.
- **This is not the contract's hub.** Contract v1 (4.9, 5.1 to 5.13) defines a `hub` client and tiles for location
  users, with a `hub_launch` hand-off to Cash Advance. The stand-in serves that at `/standin/apps`. An admin session is
  refused there (5.12). This hub is for admin sessions and does not issue `hub_launch`. Bringing the two together is an
  open design question.

## Test

`node ui/app-hub/apps.test.mjs` covers the tile rules, the tile markup, and the server routes against a fake API. It
uses its own secret file and does not touch the shared dev-shell secret.
