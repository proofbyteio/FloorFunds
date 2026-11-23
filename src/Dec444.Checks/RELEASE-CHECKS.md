# DEC-450 release checks (scope v4 §2)

Status for this round. Source gates run via `Dec444.Checks --release-docs`.

## Runnable this round (§2, no assign/revoke)

| Id | Check | Status |
|---|---|---|
| (i) | Built-in role × endpoint/nav matches main | RUN — named UI exception DEC-452/456 for Client Admin location create/edit/activate/deactivate cells only. Endpoints still match main (`MayManageLocations` line unchanged; POST/PUT/deactivate/activate still `!IsAdmin`). |
| (ii) | Lowered level → 403 on next request | PARTIAL — grid save bumps assignment `version` (perm_version). Full HTTP matrix deferred until level-driven endpoint enforcement lands; resolver still uses role wires. |
| (iii) | SA tab writes refused + audited; last-SA guard | RUN — non-SA 403 on grid API; definers require `actor_is_global()`; `_last_sa_guard` untouched; refusals audited via `auth._role_audit`. |
| (iv) | Grid API refuses non-SA | RUN — every `/api/roles*` handler checks `who.IsSuper`; definers call `_require_sa_grid()`. |
| (v) | Sign-in rules as on main | RUN — no Sign-in rules page this round (DEC-395 deferred); LoginConfigApi gates for MFA/fallback unchanged. |
| (vi) | GAP-8 multi-role combine without mixing | PARTIAL — resolver still picks one role_wire (unchanged on main). Full custom multi-role matrix HOLD until levels drive grants. |
| (vii) | Save rules via API | RUN — source gates for holds_role, built_in_fixed, reason length, strength, deactivate-children in `save_role_levels`. |
| (viii) | Custom roles with no holders change nothing | RUN — missing permission rows = 0; create seeds no rows (DEC-354 fail-closed). §2b replacement (assigned custom applies) is HOLD(DEC-454). |
| (ix) | G-1 fixed or confirmed dev-only | RUN — no break-glass path in API or SQL (DEC-438). |
| (x) | Changes and refusals audited | RUN — `_role_audit` on save/create/rename/active and denial paths. |
| (xi) | Existing tests unchanged | RUN — `Req064Suite.cs` untouched; no assign/revoke routes (`/api/assign`, `/api/revoke` absent). |

## HOLD(DEC-454) — §2b assign/revoke only

| Id | Check | Why held |
|---|---|---|
| (xii) | PA direct API cannot assign outside partner / forbidden role | Needs assign API |
| (xiii) | Role stronger than PA refused at assign | Needs assign API |
| (xiv) | Self-assign/self-revoke refused; second-SA path | Needs assign/revoke |
| (xv) | Revoking last Super Admin refused (concurrent) | Needs revoke API |
| (xvi) | Assign/revoke/refusal audited | Needs assign/revoke |
| (xvii) | CA/LA/legacy/custom get 403 on assign/revoke | Needs those endpoints |
| (xviii) | Forged token admin_type with no assignment gets nothing | Covered in part by existing Req064; assign-path matrix HOLD |
| (xix) | Grid save vs PA-assignable raise race | Needs assign + granted_via |
| (xx) | Actor × role × scope × assign/revoke matrix | Needs assign/revoke |

Also HOLD(DEC-454): Assign roles page, menu item, give/remove UI, DEC-439..442.

## (i) Named UI exceptions (DEC-452 / DEC-456)

Client Admin location UI cells only (endpoints still match main):

- Create location button / nav create entry hidden
- Location edit form not painted for CA
- Activate location control hidden
- Deactivate location control hidden
