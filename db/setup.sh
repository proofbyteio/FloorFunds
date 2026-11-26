#!/usr/bin/env bash
# FloorFunds dev DB setup (see db/README.md). Never prints a password. Exit: 0 ok, 2 bad args, 3 psql missing,
# 4 migrations failed, 5 refused (nothing changed) or a kit SQL guard aborted (earlier steps may have completed; see db/README.md, I-1).
#   0. read-only preflight (db/kit/preflight.sql) BEFORE any change: refuses postgres/template DBs, superusers,
#      and any existing role or DB the kit did not create (no 'floorfunds-kit' marker); --force never overrides
#      that; nor kit roles with BYPASSRLS/CREATEROLE/CREATEDB/REPLICATION or any role membership outside the kit
#      (KF1); output without the preflight's end marker is a refusal (KF3). Re-running on the kit's own (marked) objects needs --force (K1, TL 8:32).
#   1. owner login role + a database it owns (superuser step; created objects are marked 'floorfunds-kit').
#      DEC-608/615: before any role/DB change (even with --no-migrate), history must equal this tip's
#      migrations.sql id set (or be empty/fresh). Older / newer / mixed refuse (point to --force --drop).
#      DEC-611: equal tip history is current — re-run reapplies kit pieces, migrate no-ops, rc 0.
#   2. the S2a app roles <db>_admin_api and <db>_login, plus <db>_issuer (superuser step; spec §8.2).
#      <db>_issuer is a LOGIN role with no membership. Its password is only for the issuer process.
#   3. db/migrations.sql applied AS THE OWNER (idempotent script from the EF runner;
#      the only way schema/tables are created) — skip with --no-migrate
#   4. optional TEST-ONLY seed db/seed/*.sql (--seed; SSE2-FAKE-TEST-ONLY data)
set -euo pipefail

DB="${FF_DB_NAME:-floorfunds_dev}"
ROLE="${FF_DB_ROLE:-${FF_DB_NAME:-floorfunds_dev}}"
PASSWORD="${FF_DB_PASSWORD:-}"
ADMIN_API_PASSWORD="${FF_ADMIN_API_PASSWORD:-}"
LOGIN_PASSWORD="${FF_LOGIN_PASSWORD:-}"
ISSUER_PASSWORD="${FF_ISSUER_PASSWORD:-}"
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
MIGRATIONS="$HERE/migrations.sql"
MIGRATE=1
SEED=0
HOST="${FF_DB_HOST:-127.0.0.1}"
PORT="${FF_DB_PORT:-5432}"
ADMIN_HOST=""   # empty = local Unix socket (peer auth for sudo -u postgres)
DROP=0
FORCE=0
SUPERUSER_CMD_DEFAULT="sudo -u postgres psql"
SUPERUSER_CMD="$SUPERUSER_CMD_DEFAULT"

usage() {
  cat <<USAGE
Usage: db/setup.sh [--db NAME] [--role NAME] [--password PW] [--host H] [--port P] [--admin-host H]
                   [--superuser-cmd "CMD"] [--force] [--drop] [--no-migrate] [--migrations FILE] [--seed]
  Owner password: --password, else env FF_DB_PASSWORD, else prompted (hidden).
  WARNING (I-3): --password PW puts the password in this process's argv, visible in the process list (ps)
  and in your shell history. Prefer the hidden prompt, or env FF_DB_PASSWORD.
  App-role passwords (<db>_admin_api, <db>_login, <db>_issuer): env FF_ADMIN_API_PASSWORD,
                   FF_LOGIN_PASSWORD, and FF_ISSUER_PASSWORD, else prompted (hidden).
                   FF_ISSUER_PASSWORD is for the issuer process only. It is not an Admin.Api setting.
  --superuser-cmd  command that runs psql as a Postgres superuser
                   (default: "$SUPERUSER_CMD_DEFAULT"; macOS Homebrew: "psql").
  --host           host written into the connection string (default 127.0.0.1)
  --admin-host     host the superuser psql connects to (default: local socket)
  --force          proceed when the kit's own (marked) DB/roles already exist: re-set their
                   passwords and grants. Never acts on objects the kit did not create.
                   A marked database whose migration history contains a listed
                   intermediate REQ-064 id (db/kit/database.sql) is dropped and recreated.
                   That is the only supported path for an intermediate REQ-064 database.
                   A future main id is not on that list and is left in place.
  --drop           drop and recreate ONLY the named database; needs --force, and only a
                   kit-marked DB owned by --role is ever dropped.
  Always refused (even with --force): --db postgres/template0/template1 or any template DB,
  any superuser role, any existing role or DB without the kit marker, a DB owned by
  another role, a kit role that owns another DB, a kit role with BYPASSRLS/CREATEROLE/CREATEDB/
  REPLICATION or a member of any role outside the kit, or a preflight without its end marker.
  Exit 5, before anything is changed.
  --no-migrate     stop after the roles; do not apply db/migrations.sql
  --migrations F   script to apply (default: db/migrations.sql next to this file)
  --seed           also load db/seed/*.sql (TEST-ONLY fake data; never on a real DB)
USAGE
}

while [[ $# -gt 0 ]]; do
  case "$1" in
    --db) DB="$2"; shift 2 ;;
    --role) ROLE="$2"; shift 2 ;;
    --password) PASSWORD="$2"; shift 2 ;;
    --host) HOST="$2"; shift 2 ;;
    --port) PORT="$2"; shift 2 ;;
    --admin-host) ADMIN_HOST="$2"; shift 2 ;;
    --superuser-cmd) SUPERUSER_CMD="$2"; shift 2 ;;
    --drop) DROP=1; shift ;;
    --force) FORCE=1; shift ;;
    --no-migrate) MIGRATE=0; shift ;;
    --migrations) MIGRATIONS="$2"; shift 2 ;;
    --seed) SEED=1; shift ;;
    -h|--help) usage; exit 0 ;;
    *) echo "Unknown argument: $1" >&2; usage >&2; exit 2 ;;
  esac
done

NAME_RE='^[a-z_][a-z0-9_]{0,62}$'
[[ "$DB" =~ $NAME_RE ]]   || { echo "Invalid --db name: must match $NAME_RE" >&2; exit 2; }
[[ "$ROLE" =~ $NAME_RE ]] || { echo "Invalid --role name: must match $NAME_RE" >&2; exit 2; }
[[ "$PORT" =~ ^[0-9]{1,5}$ ]] || { echo "Invalid --port" >&2; exit 2; }
# <db>_admin_api must still fit in 63 bytes.
(( ${#DB} <= 53 )) || { echo "Invalid --db name: at most 53 characters (app role <db>_admin_api must fit)" >&2; exit 2; }
ADMIN_API_ROLE="${DB}_admin_api"; LOGIN_ROLE="${DB}_login"; ISSUER_ROLE="${DB}_issuer"
[[ "$ROLE" != "$ADMIN_API_ROLE" && "$ROLE" != "$LOGIN_ROLE" && "$ROLE" != "$ISSUER_ROLE" ]] || { echo "Invalid --role: must not be an app role name" >&2; exit 2; }
if [[ "$MIGRATE" -eq 1 ]]; then
  [[ -r "$MIGRATIONS" ]] || { echo "Migrations script not found: $MIGRATIONS" >&2; exit 2; }
  command -v psql >/dev/null || { echo "psql not found on PATH (needed to apply migrations as the owner)" >&2; exit 3; }
fi
[[ "$SEED" -eq 0 || "$MIGRATE" -eq 1 ]] || { echo "--seed needs the migrations (drop --no-migrate)" >&2; exit 2; }
[[ "$DROP" -eq 0 || "$FORCE" -eq 1 ]] || { echo "Refused: --drop needs --force (and drops only a kit-marked DB owned by --role). Nothing was changed." >&2; exit 2; }
KIT="$HERE/kit"
for f in preflight.sql role.sql database.sql; do [[ -r "$KIT/$f" ]] || { echo "Kit SQL not found: $KIT/$f" >&2; exit 2; }; done
# K1 hard refusals by name (no SQL at all): --force never overrides these.
refuse() { echo "Refused: $1. Nothing was changed." >&2; exit 5; }
case "$DB" in postgres|template0|template1) refuse "--db $DB is a system database" ;; esac
for r in "$ROLE" "$ADMIN_API_ROLE" "$LOGIN_ROLE" "$ISSUER_ROLE"; do
  [[ "$r" != postgres ]] || refuse "role postgres is the bootstrap superuser"
  [[ "$r" != pg_* ]] || refuse "role $r: the pg_ prefix is reserved"
done

ask() { # ask VAR "prompt": hidden prompt if VAR is empty
  local __v="$1"
  if [[ -z "${!__v}" ]]; then
    local __in; read -r -s -p "$2: " __in; echo >&2
    [[ -n "$__in" ]] || { echo "Empty password refused" >&2; exit 2; }
    printf -v "$__v" '%s' "$__in"
  fi
  # K5: a newline/CR would break the psql \set the password travels in.
  [[ "${!__v}" != *$'\n'* && "${!__v}" != *$'\r'* ]] || { echo "Refused: the password for $3 contains a newline or carriage return. Nothing was changed." >&2; exit 2; }
  # KF-A: the kit sends Postgres a SCRAM-SHA-256 verifier, never the password. SASLprep (RFC 4013) is the identity
  # only for printable ASCII, so other characters are refused rather than hashed differently from libpq at login.
  local LC_ALL=C; [[ "${!__v}" =~ ^[\ -~]+$ ]] || { echo "Refused: the password for $3 must be printable ASCII (space to ~). Nothing was changed." >&2; exit 2; }
}
ask PASSWORD "Password for role $ROLE" "role $ROLE"
ask ADMIN_API_PASSWORD "Password for app role $ADMIN_API_ROLE" "app role $ADMIN_API_ROLE"
ask LOGIN_PASSWORD "Password for app role $LOGIN_ROLE" "app role $LOGIN_ROLE"
ask ISSUER_PASSWORD "Password for app role $ISSUER_ROLE" "app role $ISSUER_ROLE"

# shellcheck disable=SC2206
PSQL=($SUPERUSER_CMD)
run_psql() {
  # Values are passed as psql variables; SQL uses format(%I/%L) + \gexec.
  # The password travels on stdin (not argv) so it is not visible in ps.
  local hostarg=()
  [[ -n "$ADMIN_HOST" ]] && hostarg=(-h "$ADMIN_HOST")
  "${PSQL[@]}" -X -q -v ON_ERROR_STOP=1 "${hostarg[@]}" -p "$PORT" -d postgres \
    -v db="$DB" -v role="$ROLE" "$@"
}

command -v perl >/dev/null || { echo "perl not found on PATH (needed to hash the passwords client-side)" >&2; exit 3; }
scram() { # KF-A: password on stdin -> SCRAM-SHA-256 verifier (RFC 5802/7677, 4096 iterations, 16-byte random salt),
  # the same format libpq's PQencryptPasswordConn produces. Only the verifier is ever sent to the server.
  perl -MDigest::SHA=hmac_sha256,sha256 -MMIME::Base64=encode_base64 -e '
    local $/; my $pw = <STDIN>; open(my $r, "<:raw", "/dev/urandom") or die; read($r, my $salt, 16) == 16 or die;
    my $u = hmac_sha256($salt . pack("N", 1), $pw); my $h = $u;
    for (2 .. 4096) { $u = hmac_sha256($u, $pw); $h ^= $u; }
    my $b = sub { encode_base64($_[0], "") };
    print "SCRAM-SHA-256\$4096:", $b->($salt), "\$", $b->(sha256(hmac_sha256("Client Key", $h))), ":", $b->(hmac_sha256("Server Key", $h));'
}
pw_set() { # \set NAME 'verifier' (base64 + $ : only, so no psql escaping is needed)
  local v; v="$(printf '%s' "$2" | scram)" || { echo "Password hashing failed. Nothing more was changed." >&2; exit 5; }
  printf '\\set %s %s\n' "$1" "'$v'"
}

# 0. K1 preflight: read-only, before anything is changed.
echo "Preflight (read-only): $DB, $ROLE, $ADMIN_API_ROLE, $LOGIN_ROLE, $ISSUER_ROLE..."
PRE="$(run_psql -tA -v api_role="$ADMIN_API_ROLE" -v login_role="$LOGIN_ROLE" -v issuer_role="$ISSUER_ROLE" -f - <"$KIT/preflight.sql")" \
  || { echo "Preflight failed (see the psql error above). Nothing was changed." >&2; exit 5; }
# KF3: fail closed. The preflight always ends with this line; empty or truncated output is a refusal.
if [[ "$(tail -n 1 <<<"$PRE")" != "END floorfunds-kit-preflight" ]]; then
  echo "Refused: the preflight returned no end marker (empty or incomplete output), so the catalog could not be checked. Nothing was changed." >&2; exit 5
fi
if grep -q '^REFUSE ' <<<"$PRE"; then
  sed -n 's/^REFUSE /Refused: /p' <<<"$PRE" >&2
  echo "Refused (--force never overrides this). Nothing was changed." >&2; exit 5
fi
if grep -q '^EXISTS ' <<<"$PRE" && [[ "$FORCE" -eq 0 ]]; then
  sed -n 's/^EXISTS /Already exists (created by the kit): /p' <<<"$PRE" >&2
  # DEC-661 / DEC-630: K1 --force/--drop hint carries the same WARNING (byte for byte).
  echo "Refused: re-run with --force to update the kit's own objects (add --drop to recreate the DB). WARNING: this permanently deletes the database and all its data. Nothing was changed." >&2; exit 5
fi

# DEC-608 rebuild hint: full command shape; --superuser-cmd is a fixed placeholder (never the real value).
dec608_rebuild_cmd() {
  printf 'db/setup.sh --host %s --port %s --superuser-cmd %s --db %s --role %s --force --drop' \
    "$HOST" "$PORT" "'<your-superuser-command>'" "$DB" "$ROLE"
}

# DEC-629 / DEC-630: every --force --drop rebuild suggestion carries this WARNING exactly.
dec608_rebuild_msg() {
  printf 'WARNING: this permanently deletes the database and all its data. Rebuild: %s' "$(dec608_rebuild_cmd)"
}

# DEC-608 / F4 / DEC-615: before ANY role password reset, role change, or DB step, compare
# history to this tip's migrations.sql id set (not --migrations override). Runs even with
# --no-migrate (with or without --force). Superuser read only — nothing is changed on refuse.
# Empty/missing history = fresh → allow. Equal = current (DEC-611) → allow.
# Unreadable history → refuse (F3 part 1), never treat as fresh. Skipped only when --drop
# will rebuild (--force --drop is the rebuild route).
TIP_MIGRATIONS="$HERE/migrations.sql"
if [[ "$DROP" -eq 0 ]]; then
  tip_ids_file="$(mktemp "${TMPDIR:-/tmp}/ff-tip-ids-XXXXXX.txt")"
  hist_ids_file="$(mktemp "${TMPDIR:-/tmp}/ff-hist-ids-XXXXXX.txt")"
  hist_err_file="$(mktemp "${TMPDIR:-/tmp}/ff-hist-err-XXXXXX.txt")"
  grep -oE 'MigrationId" = '\''[^'\'']+'\' "$TIP_MIGRATIONS" \
    | sed "s/MigrationId\" = '\\(.*\\)'/\\1/" | sort -u > "$tip_ids_file"
  tip_n="$(wc -l < "$tip_ids_file" | tr -d ' ')"
  : > "$hist_ids_file"
  hist_n=0
  db_exists=0
  if run_psql -tA -c "SELECT 1 FROM pg_database WHERE datname = '$DB'" 2>/dev/null | grep -q 1; then
    db_exists=1
  fi
  if [[ "$db_exists" -eq 1 ]]; then
    set +e
    have_hist="$(run_psql -d "$DB" -tA -c "SELECT to_regclass('public.\"__EFMigrationsHistory\"') IS NOT NULL" 2>"$hist_err_file")"
    have_rc=$?
    set -e
    if [[ "$have_rc" -ne 0 ]]; then
      rm -f "$tip_ids_file" "$hist_ids_file" "$hist_err_file"
      echo "This database's migration history could not be read (DEC-608). Refusing rather than treating it as fresh. Nothing was changed. $(dec608_rebuild_msg)" >&2
      exit 5
    fi
    if [[ "$(tr -d '[:space:]' <<<"$have_hist")" == "t" ]]; then
      set +e
      run_psql -d "$DB" -tA -c 'SELECT "MigrationId" FROM public."__EFMigrationsHistory" ORDER BY 1' \
        >"$hist_ids_file" 2>"$hist_err_file"
      hist_rc=$?
      set -e
      if [[ "$hist_rc" -ne 0 ]]; then
        rm -f "$tip_ids_file" "$hist_ids_file" "$hist_err_file"
        echo "This database's migration history could not be read (DEC-608). Refusing rather than treating it as fresh. Nothing was changed. $(dec608_rebuild_msg)" >&2
        exit 5
      fi
      # Unexpected non-id output → refuse (do not treat as fresh).
      if grep -qvE '^[A-Za-z0-9_]+$' "$hist_ids_file" 2>/dev/null; then
        rm -f "$tip_ids_file" "$hist_ids_file" "$hist_err_file"
        echo "This database's migration history could not be read (unexpected output) (DEC-608). Refusing rather than treating it as fresh. Nothing was changed. $(dec608_rebuild_msg)" >&2
        exit 5
      fi
      sed -i '/^$/d' "$hist_ids_file"
      sort -u -o "$hist_ids_file" "$hist_ids_file"
      hist_n="$(wc -l < "$hist_ids_file" | tr -d ' ')"
    fi
  fi
  if [[ "$hist_n" -gt 0 ]]; then
    missing_n="$(comm -23 "$tip_ids_file" "$hist_ids_file" | wc -l | tr -d ' ')"
    unknown_n="$(comm -13 "$tip_ids_file" "$hist_ids_file" | wc -l | tr -d ' ')"
    if [[ "$missing_n" -gt 0 && "$unknown_n" -gt 0 ]]; then
      rm -f "$tip_ids_file" "$hist_ids_file" "$hist_err_file"
      echo "This database has a mixed migration history (it is missing some of this version's migrations and has others this version doesn't know). In-place upgrade or downgrade is not supported (DEC-608). Nothing was changed. $(dec608_rebuild_msg)" >&2
      exit 5
    elif [[ "$unknown_n" -gt 0 ]]; then
      rm -f "$tip_ids_file" "$hist_ids_file" "$hist_err_file"
      echo "This database was built by a newer version. In-place downgrade is not supported (DEC-608). Nothing was changed. $(dec608_rebuild_msg)" >&2
      exit 5
    elif [[ "$missing_n" -gt 0 ]]; then
      rm -f "$tip_ids_file" "$hist_ids_file" "$hist_err_file"
      echo "This database was built by an older version. Upgrading in place is not supported (DEC-608). Nothing was changed. $(dec608_rebuild_msg)" >&2
      exit 5
    fi
    echo "DEC-608/611: history equals tip ($tip_n ids); kit pieces may reapply."
  else
    echo "DEC-608: empty/fresh history; setup allowed (tip has $tip_n ids)."
  fi
  rm -f "$tip_ids_file" "$hist_ids_file" "$hist_err_file"
fi

# upsert_role ROLE PASSWORD: plain login role (no superuser, no BYPASSRLS, no CREATEDB/CREATEROLE/REPLICATION);
# creates + marks it, or updates it only if it carries the kit marker (db/kit/role.sql).
upsert_role() {
  echo "Role $1: create or update (kit-marked only)..."
  { printf '\\set r %s\n' "'$1'"; pw_set p "$2"; cat "$KIT/role.sql"; } | run_psql -f - \
    || { echo "Role $1: kit SQL step aborted (see the psql error above)." >&2; exit 5; }
}
upsert_role "$ROLE" "$PASSWORD"

if [[ "$DROP" -eq 1 ]]; then echo "Dropping database $DB (only this database, only if kit-marked)..."; fi
echo "Database $DB: create if missing (kit-marked only)..."
run_psql -v drop="$DROP" -f - <"$KIT/database.sql" \
  || { echo "Database $DB: kit SQL step aborted (see the psql error above)." >&2; exit 5; }

# S2a app roles (spec §8.2). The migration grants CONNECT/USAGE/table rights to them and
# RAISEs if either is missing or privileged.
upsert_role "$ADMIN_API_ROLE" "$ADMIN_API_PASSWORD"
upsert_role "$LOGIN_ROLE" "$LOGIN_PASSWORD"
upsert_role "$ISSUER_ROLE" "$ISSUER_PASSWORD"

owner_psql() { # as the owner over TCP; the password goes in the child's env, never argv
  PGPASSWORD="$PASSWORD" psql -X -q -v ON_ERROR_STOP=1 -h "$HOST" -p "$PORT" -U "$ROLE" -d "$DB" "$@"
}

# DEC-504 / SA option 2: before owner migrate, superuser reclaims role writers so the
# owner can CREATE OR REPLACE them. Definer-owner always re-runs afterwards (even on
# migrate failure). Migrations run all-or-nothing via psql -1 (single transaction).
MIGRATE_RC=0
if [[ "$MIGRATE" -eq 1 ]]; then
  echo "DEC-504/517 reclaim: role writers + B1 refuse_inactive_role; location/partner/client for FKs and DEC-554 NANP CHECKs..."
  { printf '\\c %s\n' "$DB"; cat <<'RECLAIM'
DO $reclaim$
DECLARE
  owner_name text;
  fn text;
  -- DEC-517 writers + B1 refuse_inactive_role so Dec517 can REPLACE.
  names text[] := ARRAY[
    'auth.save_role_levels(text, integer, jsonb, text)',
    'auth.screen_level_for_wire(text, text)',
    'auth.create_custom_role(text, text)',
    'auth.rename_role(text, text, integer, text)',
    'auth.admin_assignment_refuse_inactive_role()'
  ];
  t text;
BEGIN
  SELECT pg_get_userbyid(datdba)::text INTO owner_name
    FROM pg_database WHERE datname = current_database();
  FOREACH fn IN ARRAY names LOOP
    IF to_regprocedure(fn) IS NOT NULL THEN
      EXECUTE format('ALTER FUNCTION %s OWNER TO %I', fn, owner_name);
    END IF;
  END LOOP;
  -- location: FKs (DEC-519/522). partner+client: DEC-554 NANP CHECKs on upgrade.
  FOREACH t IN ARRAY ARRAY['auth.location', 'auth.partner', 'auth.client'] LOOP
    IF to_regclass(t) IS NOT NULL THEN
      EXECUTE format('ALTER TABLE %s OWNER TO %I', t, owner_name);
    END IF;
  END LOOP;
END
$reclaim$;
RECLAIM
  } | run_psql -f - \
    || { echo "DEC-504 reclaim failed (see the psql error above)" >&2; exit 4; }

  echo "Migrations: applying $(basename "$MIGRATIONS") as $ROLE in one transaction (DEC-504 atomic)..."
  # Strip top-level START TRANSACTION / COMMIT. We open one TX, apply, then COMMIT or
  # ROLLBACK in this shell so DEC-604 can refuse before commit (psql -1 would commit on
  # WARNING-only success and make "rolled back" false).
  # DO-block BEGIN/END lines are left alone. client_min_messages=warning hides the
  # expected "__EFMigrationsHistory already exists" NOTICE on re-runs.
  atomic_mig="$(mktemp "${TMPDIR:-/tmp}/ff-mig-XXXXXX.sql")"
  migrate_log="$(mktemp "${TMPDIR:-/tmp}/ff-mig-log-XXXXXX.txt")"
  grep -v -E '^(START TRANSACTION|COMMIT);[[:space:]]*$' "$MIGRATIONS" > "$atomic_mig" \
    || { rm -f "$atomic_mig" "$migrate_log"; echo "Failed to prepare atomic migrations script" >&2; exit 4; }
  dec604_rollback_on_skip=0
  # DEC-604: any DEC-517 SKIP warning means setup must fail (ownership-gated reclaim gap).
  # Roll back BEFORE commit so the refuse is real and a re-run still sees SKIP.
  dec604_rollback_on_skip=1
  # DEC-604-end
  set +e
  # Capture stdout+stderr (PG WARNING/NOTICE). Do not use owner_psql: its -q hides WARNINGs.
  # One psql session with concurrent read (avoids pipe deadlock on large migrate output).
  # Password via PGPASSWORD env only (N2) — never argv. COMMIT result checked (N1).
  # \\echo boundary runs even when ON_ERROR_STOP aborted the TX mid-\\i.
  PGPASSWORD="$PASSWORD" python3 - "$HOST" "$PORT" "$ROLE" "$DB" "$atomic_mig" "$migrate_log" "$dec604_rollback_on_skip" <<'PY'
import os, sys, subprocess, threading, time
host, port, role, db, atomic, log_path, roll_skip = sys.argv[1:8]
roll_skip = roll_skip == "1"
password = os.environ.get("PGPASSWORD") or ""
if not password:
    open(log_path, "w", encoding="utf-8").write("ERROR: PGPASSWORD missing for migrate\n")
    sys.exit(3)
env = os.environ.copy()
env["PGPASSWORD"] = password
env["PGOPTIONS"] = "-c client_min_messages=warning"
p = subprocess.Popen(
    ["psql", "-X", "-v", "ON_ERROR_STOP=1", "-h", host, "-p", str(port), "-U", role, "-d", db],
    stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
    env=env, text=True, bufsize=1,
)
lines: list[str] = []
boundary = threading.Event()

def reader() -> None:
    assert p.stdout is not None
    for line in p.stdout:
        lines.append(line)
        if line.rstrip("\n") == "FF_MIGRATE_BOUNDARY":
            boundary.set()

t = threading.Thread(target=reader, daemon=True)
t.start()
assert p.stdin is not None
p.stdin.write("BEGIN;\n")
p.stdin.write(f"\\i {atomic}\n")
p.stdin.write("\\echo FF_MIGRATE_BOUNDARY\n")
p.stdin.flush()
deadline = time.time() + 600
while time.time() < deadline:
    if boundary.is_set() or p.poll() is not None:
        break
    time.sleep(0.05)
else:
    try:
        p.stdin.write("ROLLBACK;\n\\q\n")
        p.stdin.close()
    except BrokenPipeError:
        pass
    t.join(timeout=5)
    open(log_path, "w", encoding="utf-8").write("".join(lines) + "\nERROR: migrate boundary timeout\n")
    sys.exit(3)
t.join(timeout=5)
# Match live WARNING lines only — ERROR context can reprint migration source
# containing the RAISE WARNING 'DEC-517 SKIP …' string without a real SKIP.
skip = any(
    ("WARNING:" in ln) and ("DEC-517 SKIP" in ln)
    for ln in lines
)
err = any("ERROR:" in ln for ln in lines)
alive = p.poll() is None

def rollback_quit() -> None:
    if p.poll() is not None:
        return
    try:
        p.stdin.write("ROLLBACK;\n\\q\n")
        p.stdin.close()
    except BrokenPipeError:
        pass

if roll_skip and skip:
    rollback_quit()
    rc = 4
elif err:
    rollback_quit()
    rc = 3
elif alive:
    # N1: check COMMIT outcome (deferred constraints, lost connection).
    n_before = len(lines)
    try:
        p.stdin.write("COMMIT;\n")
        p.stdin.write("\\echo FF_COMMIT_DONE\n")
        p.stdin.flush()
    except BrokenPipeError:
        lines.append("ERROR: COMMIT write failed — connection lost\n")
        rc = 4
    else:
        deadline2 = time.time() + 120
        commit_done = False
        while time.time() < deadline2:
            if any(ln.rstrip("\n") == "FF_COMMIT_DONE" for ln in lines[n_before:]):
                commit_done = True
                break
            if p.poll() is not None:
                break
            time.sleep(0.02)
        after = lines[n_before:]
        commit_err = any("ERROR:" in ln for ln in after)
        if commit_err or not commit_done:
            rollback_quit()
            if not any("ERROR:" in ln for ln in after):
                lines.append("ERROR: COMMIT failed or connection lost before FF_COMMIT_DONE\n")
            rc = 4
        else:
            try:
                p.stdin.write("\\q\n")
                p.stdin.close()
            except BrokenPipeError:
                pass
            rc = 0
else:
    rc = 3
t.join(timeout=60)
try:
    p.wait(timeout=60)
except subprocess.TimeoutExpired:
    p.kill()
open(log_path, "w", encoding="utf-8").write("".join(lines))
sys.exit(rc)
PY
  MIGRATE_RC=$?
  set -e
  # Always surface migrate output to the operator.
  cat "$migrate_log" || true
  skip_only=0
  if [[ "$MIGRATE_RC" -eq 4 ]] && grep -qE 'WARNING:.*DEC-517 SKIP' "$migrate_log" 2>/dev/null; then
    skip_only=1
  fi
  if [[ "$MIGRATE_RC" -eq 4 ]]; then
    if [[ "$skip_only" -eq 1 ]]; then
      echo "DEC-604: refusing setup — migrate output contains DEC-517 SKIP warning (ownership-gated Dec517 piece was skipped; see WARNING lines above)." >&2
    else
      echo "Migrations: COMMIT failed (deferred constraint violation or connection lost); nothing committed." >&2
    fi
  fi
  if [[ "$MIGRATE_RC" -eq 0 ]]; then
    echo "Applied migrations: $(owner_psql -tA -c 'SELECT string_agg("MigrationId", '"', '"' ORDER BY "MigrationId") FROM public."__EFMigrationsHistory"')"
  else
    # N5: SKIP-only refusals must not claim a psql error.
    if [[ "$skip_only" -eq 1 ]]; then
      echo "Migrations failed (rolled back; DEC-517 SKIP — see WARNING lines above). Continuing to definer-owner re-run (DEC-504)..." >&2
    elif [[ "$MIGRATE_RC" -eq 4 ]]; then
      echo "Migrations failed (rolled back; COMMIT did not succeed). Continuing to definer-owner re-run (DEC-504)..." >&2
    else
      echo "Migrations failed (rolled back; see the psql error above). Continuing to definer-owner re-run (DEC-504)..." >&2
    fi
  fi
  rm -f "$atomic_mig" "$migrate_log"
fi
have_history=0
if owner_psql -tA -c "SELECT to_regclass('public.\"__EFMigrationsHistory\"') IS NOT NULL" 2>/dev/null | grep -q t; then
  have_history=1
fi
# Kit SQL transfers ownership of functions the migrator has already installed.
# A history stub, or a main schema from before those functions, is kept by
# database.sql and is not a failure here. The migrator runs, then kit SQL.
# DEC-504: always attempt definer-owner when auth is present, including after a failed migrate.
auth_ready=0
catalog_ready=0
if [[ "$have_history" -eq 1 ]]; then
  # Schema must exist. A history-only stub (future main id) has no auth objects;
  # to_regprocedure alone is not enough to decide the kit SQL step.
  if owner_psql -tA -c "SELECT to_regnamespace('auth') IS NOT NULL AND to_regprocedure('auth._request_user()') IS NOT NULL" 2>/dev/null | grep -qx t; then
    auth_ready=1
  fi
  if owner_psql -tA -c "SELECT to_regnamespace('catalog') IS NOT NULL" 2>/dev/null | grep -qx t; then
    catalog_ready=1
  fi
fi
if [[ "$auth_ready" -eq 1 ]]; then
  echo "Definer owner: NOLOGIN role (superuser step; always after migrate attempt, DEC-504)..."
  { printf '\\c %s\n' "$DB"; cat "$KIT/definer-owner.sql"; } | run_psql -f - \
    || { echo "Definer owner step failed (see the psql error above)" >&2; exit 4; }
else
  echo "Definer owner: skipped, auth._request_user is not installed yet."
fi
if [[ "$catalog_ready" -eq 1 ]]; then
  echo "Catalog definer owner: NOLOGIN role (superuser step)..."
  { printf '\\c %s\n' "$DB"; cat "$KIT/catalog-definer-owner.sql"; } | run_psql -f - \
    || { echo "Catalog definer owner step failed (see the psql error above)" >&2; exit 4; }
else
  echo "Catalog definer owner: skipped, schema catalog is not installed yet."
fi
if [[ "$MIGRATE" -eq 1 && "$MIGRATE_RC" -ne 0 ]]; then
  echo "Migrations failed after definer-owner re-run (DEC-504). Exit 4." >&2
  exit 4
fi
if [[ "$SEED" -eq 1 ]]; then
  # TEST-ONLY role. The password stays in a mode-0600 file and is not printed.
  install -d -m 1733 /tmp/ff-db
  seed_env="/tmp/ff-db/${DB}_test_seed.env"
  if [[ -f "$seed_env" ]]; then
    test_seed_password="$(sed -n 's/^TEST_SEED_PASSWORD=//p' "$seed_env")"
  else
    test_seed_password="$(openssl rand -hex 24)"
    umask 077
    printf 'TEST_SEED_PASSWORD=%s\n' "$test_seed_password" > "${seed_env}.tmp"
    chmod 0600 "${seed_env}.tmp"
    mv "${seed_env}.tmp" "$seed_env"
  fi
  echo "Test seed role: LOGIN, no memberships (superuser step, test mode only)..."
  { printf '\\set test_seed_password %s\n' "'$test_seed_password'"; printf '\\c %s\n' "$DB"; cat "$KIT/test-seed-role.sql"; } | run_psql -f - \
    || { echo "Test seed role step failed (see the psql error above)" >&2; exit 4; }
  # DEC-327: SSE2 fake partners as DB owner (partner_owner_write). After migrations/FK,
  # before db/seed/*.sql and before Admin.Api.Checks Seed() which references Pa/Pb.
  if [[ -r "$KIT/sse2-fake-partners.sql" ]]; then
    echo "SSE2 fake partners (TEST-ONLY) as $ROLE..."
    owner_psql -f "$KIT/sse2-fake-partners.sql" \
      || { echo "SSE2 fake partners step failed (see the psql error above)" >&2; exit 4; }
  fi
  # A2: seed SQL runs as _test_seed. The migrator has no INSERT on these tables.
  seed_pw="$(sed -n 's/^TEST_SEED_PASSWORD=//p' "$seed_env")"
  for f in "$HERE"/seed/*.sql; do
    echo "Seed (TEST-ONLY): $(basename "$f") as ${DB}_test_seed..."
    PGPASSWORD="$seed_pw" psql -X -q -v ON_ERROR_STOP=1 -h "$HOST" -p "$PORT" -U "${DB}_test_seed" -d "$DB" -f "$f"
  done
  unset test_seed_password seed_pw
fi

cat <<DONE

Done. Migrations: $([[ $MIGRATE -eq 1 ]] && echo applied || echo "NOT applied (--no-migrate)"). Seed: $([[ $SEED -eq 1 ]] && echo "loaded (TEST-ONLY)" || echo "not loaded").

Connection string templates (Npgsql); passwords are the ones you entered:
  owner:     Host=$HOST;Port=$PORT;Database=$DB;Username=$ROLE;Password=<password>
  admin API: Host=$HOST;Port=$PORT;Database=$DB;Username=$ADMIN_API_ROLE;Password=<password>
  login:     Host=$HOST;Port=$PORT;Database=$DB;Username=$LOGIN_ROLE;Password=<password>

Set them outside the repo, as env vars (see db/README.md, "Run and test"):
  CONNECTION_STRING (owner), ADMIN_API_CONNECTION_STRING, LOGIN_CONNECTION_STRING

The issuer role $ISSUER_ROLE is LOGIN and a member of nothing. Its password is
FF_ISSUER_PASSWORD, read only by the issuer process. Do not put it in the admin
host's config, environment, pool, or connection strings.
DONE
