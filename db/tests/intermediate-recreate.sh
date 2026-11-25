#!/usr/bin/env bash
# DEC-618: older / intermediate / newer history under --force or --force --no-migrate
# must refuse (DEC-608/615: non-zero rc, DB state unchanged). --force --drop rebuilds.
# A database the kit did not create is still refused. TEST-ONLY.
# Port: PGPORT, otherwise 5432 (the same default as db/setup.sh).
set -euo pipefail
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
PORT="${PGPORT:-5432}"
export PGPORT="$PORT"
KEEP=ff_kit_r12keep
INT=ff_kit_r12int
FOREIGN=ff_kit_r12nokit
: "${FF_DB_PASSWORD:?}" "${FF_ADMIN_API_PASSWORD:?}" "${FF_LOGIN_PASSWORD:?}" "${FF_ISSUER_PASSWORD:?}"

# Keep this list identical to the req064-intermediate-id-list block in database.sql.
IDS=(
  20261110160000_Req064AssignmentResolver
  20261110200000_Req064RoleScope
  20261110210000_Req064HistoryPartner
  20261110220000_Req064Issuer
  20261110230000_Req064Principal
  20261110240000_Req064ReasonRead
  20261110250000_Req064Definer
  20261110260000_Req064RlsPrincipal
  20261110270000_Req064LocationSave
  20261110280000_Req064RevokeTemp
  20261110290000_Req064Session
  20261110300000_Req064RevokeLogin
  20261110310000_Req064Actor
)

psql_owner() {
  # ${@:2}: do not repeat $1 as a positional dbname (psql warns / mis-parses).
  PGPASSWORD="$FF_DB_PASSWORD" PGOPTIONS='-c client_min_messages=warning' \
    psql -X -q -v ON_ERROR_STOP=1 -h 127.0.0.1 -p "$PORT" -U "$1" -d "$1" "${@:2}"
}
# Superuser DDL/DML for history + sentinels (after migrate, history is auth_owner-owned).
psql_su() {
  sudo -u postgres env PGOPTIONS='-c client_min_messages=warning' \
    psql -X -q -v ON_ERROR_STOP=1 -p "$PORT" -d "$1" "${@:2}"
}
exists() {
  sudo -u postgres psql -X -tA -p "$PORT" -d postgres -c "SELECT 1 FROM pg_database WHERE datname='$1'" | grep -q 1
}
# Fingerprint: history ids + sentinel presence + owner rolpassword md5 (state, not message).
state_fp() {
  local db="$1"
  local hist sent role
  hist=$(psql_su "$db" -tA -c "SELECT coalesce(string_agg(\"MigrationId\", ',' ORDER BY 1),'') FROM public.\"__EFMigrationsHistory\"" 2>/dev/null || echo missing)
  sent=$(psql_su "$db" -tA -c "SELECT coalesce(string_agg(c, ',' ORDER BY 1),'') FROM (SELECT to_regclass('public.main_sentinel')::text AS c UNION ALL SELECT to_regclass('public.future_sentinel')::text UNION ALL SELECT to_regclass('public.intermediate_sentinel')::text) s" 2>/dev/null || echo missing)
  role=$(sudo -u postgres psql -X -tA -p "$PORT" -d postgres -c "SELECT md5(coalesce(rolpassword,'')) FROM pg_authid WHERE rolname='$db'" 2>/dev/null || echo missing)
  printf 'hist=%s;sent=%s;role=%s' "$hist" "$sent" "$role"
}
# Run setup into SETUP_RC. Never abort the suite under set -e (DEC-618).
run_setup() {
  set +e
  bash "$HERE/setup.sh" --db "$1" --role "$1" --port "$PORT" "${@:2}" >/tmp/req064-r12-setup.log 2>&1
  SETUP_RC=$?
  set -e
}
drop_if() {
  if exists "$1"; then
    set +e
    bash "$HERE/setup.sh" --db "$1" --role "$1" --port "$PORT" --force --drop --no-migrate >/dev/null 2>&1
    set -e
  fi
}
fresh() {
  drop_if "$1"
  set +e
  bash "$HERE/setup.sh" --db "$1" --role "$1" --port "$PORT" --force --no-migrate >/dev/null 2>&1
  local rc=$?
  set -e
  if [[ "$rc" -ne 0 ]]; then
    echo "FAIL fresh-setup :: rc $rc for $1" >&2
    exit 1
  fi
}

cleanup() {
  drop_if "$KEEP" || true
  drop_if "$INT" || true
  sudo -u postgres env PGOPTIONS='-c client_min_messages=warning' psql -X -q -p "$PORT" -d postgres -c "DROP DATABASE IF EXISTS $FOREIGN WITH (FORCE)" >/dev/null || true
}
trap cleanup EXIT

fail=0
main_ok=0
SETUP_RC=0

# --- older "main" history: --force --no-migrate must refuse; state unchanged ---
fresh "$KEEP"
psql_su "$KEEP" -c "
DROP TABLE IF EXISTS public.\"__EFMigrationsHistory\";
CREATE TABLE public.\"__EFMigrationsHistory\" (\"MigrationId\" varchar(150) PRIMARY KEY, \"ProductVersion\" varchar(32) NOT NULL);
INSERT INTO public.\"__EFMigrationsHistory\" (\"MigrationId\", \"ProductVersion\") VALUES
  ('20261104160000_S2aInitial', '10.0.14'),
  ('20261104170000_S2aLlcColumnUpdate', '10.0.14'),
  ('20261105080000_S2aPartnerReasonBounds', '10.0.14'),
  ('20261108190000_CatalogMasterData', '10.0.14');
DROP TABLE IF EXISTS public.main_sentinel;
CREATE TABLE public.main_sentinel (id int);"
before=$(state_fp "$KEEP")
run_setup "$KEEP" --force --no-migrate
after=$(state_fp "$KEEP")
kept=$(psql_su "$KEEP" -tA -c "SELECT to_regclass('public.main_sentinel') IS NOT NULL")
if [[ "$SETUP_RC" -ne 0 && "$kept" == t && "$before" == "$after" ]]; then
  main_ok=1
else
  echo "FAIL force-recreates-an-intermediate-req064-database :: older --force --no-migrate want refuse+unchanged rc=$SETUP_RC kept=$kept"
  fail=1
fi
# Same older DB under --force (with migrate) must also refuse and leave state unchanged.
before=$(state_fp "$KEEP")
run_setup "$KEEP" --force
after=$(state_fp "$KEEP")
if [[ "$SETUP_RC" -eq 0 || "$before" != "$after" ]]; then
  echo "FAIL older-force-refuses :: rc=$SETUP_RC state_changed=$([[ "$before" != "$after" ]] && echo 1 || echo 0)"
  fail=1
else
  echo "PASS older-force-refuses"
fi

# --- future/newer id: --force --no-migrate refuses; future sentinel kept (state unchanged) ---
psql_su "$KEEP" -c "
INSERT INTO public.\"__EFMigrationsHistory\" (\"MigrationId\", \"ProductVersion\")
VALUES ('20261201000000_FutureMain', '10.0.14');
DROP TABLE IF EXISTS public.future_sentinel;
CREATE TABLE public.future_sentinel (id int);"
before=$(state_fp "$KEEP")
run_setup "$KEEP" --force --no-migrate
after=$(state_fp "$KEEP")
future=$(psql_su "$KEEP" -tA -c "SELECT to_regclass('public.future_sentinel') IS NOT NULL")
if [[ "$SETUP_RC" -ne 0 && "$future" == t && "$before" == "$after" ]]; then
  echo "PASS future-main-id-is-kept"
else
  echo "FAIL future-main-id-is-kept :: rc=$SETUP_RC future=$future (want refuse + future sentinel kept)"
  fail=1
fi

# --- each intermediate id: --force --no-migrate refuses (unchanged); --force --drop rebuilds ---
fresh "$INT"
missed_refuse=""
missed_drop=""
for id in "${IDS[@]}"; do
  psql_su "$INT" -c "
DROP TABLE IF EXISTS public.\"__EFMigrationsHistory\";
CREATE TABLE public.\"__EFMigrationsHistory\" (\"MigrationId\" varchar(150) PRIMARY KEY, \"ProductVersion\" varchar(32) NOT NULL);
INSERT INTO public.\"__EFMigrationsHistory\" (\"MigrationId\", \"ProductVersion\") VALUES ('$id', '10.0.14');
DROP TABLE IF EXISTS public.intermediate_sentinel;
CREATE TABLE public.intermediate_sentinel (id int);"
  before=$(state_fp "$INT")
  run_setup "$INT" --force --no-migrate
  after=$(state_fp "$INT")
  still=$(psql_su "$INT" -tA -c "SELECT to_regclass('public.intermediate_sentinel') IS NOT NULL")
  if [[ "$SETUP_RC" -eq 0 || "$still" != t || "$before" != "$after" ]]; then
    missed_refuse="$missed_refuse $id(rc=$SETUP_RC)"
  fi
  # Rebuild route: --force --drop must recreate (sentinel gone).
  run_setup "$INT" --force --drop
  drop_rc=$SETUP_RC
  gone=$(psql_su "$INT" -tA -c "SELECT to_regclass('public.intermediate_sentinel') IS NULL")
  if [[ "$drop_rc" -ne 0 || "$gone" != t ]]; then
    missed_drop="$missed_drop $id(drop_rc=$drop_rc,gone=$gone)"
  fi
done
if [[ -z "$missed_refuse" && -z "$missed_drop" && "$main_ok" -eq 1 ]]; then
  echo "PASS each-intermediate-req064-id-is-recreated"
  echo "PASS force-recreates-an-intermediate-req064-database"
elif [[ -z "$missed_refuse" && -z "$missed_drop" ]]; then
  echo "PASS each-intermediate-req064-id-is-recreated"
else
  echo "FAIL each-intermediate-req064-id-is-recreated :: refuse:$missed_refuse drop:$missed_drop"
  echo "FAIL force-recreates-an-intermediate-req064-database :: refuse:$missed_refuse drop:$missed_drop"
  fail=1
fi

# --- non-kit DB still refused ---
sudo -u postgres env PGOPTIONS='-c client_min_messages=warning' psql -X -q -v ON_ERROR_STOP=1 -p "$PORT" -d postgres -c "DROP DATABASE IF EXISTS $FOREIGN WITH (FORCE)" >/dev/null
sudo -u postgres env PGOPTIONS='-c client_min_messages=warning' psql -X -q -v ON_ERROR_STOP=1 -p "$PORT" -d postgres -c "CREATE DATABASE $FOREIGN OWNER postgres" >/dev/null
set +e
bash "$HERE/setup.sh" --db "$FOREIGN" --role "$FOREIGN" --port "$PORT" --force --no-migrate >/tmp/req064-r12-nokit.log 2>&1
nokit_rc=$?
set -e
if [[ "$nokit_rc" -ne 0 ]] && exists "$FOREIGN"; then
  echo "PASS non-kit-database-is-refused"
else
  echo "FAIL non-kit-database-is-refused :: rc $nokit_rc"
  fail=1
fi

exit "$fail"
