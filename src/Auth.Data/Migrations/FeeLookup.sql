-- Fee lookup and the tidy-up of replaced fees (owner request 2026-12-05).
--
-- One rule decides which fee is in effect, and three things use it: the lookup a transaction will
-- call, the job that marks replaced fees inactive, and (in its own words) the fee grid.
--
--   A fee is REPLACED when another active fee of the same location, transaction type, tier and
--   terminal type has an overlapping amount range and a later effective-from date that has arrived
--   (not after today on the location's calendar). A fee still waiting for its date replaces nothing.
--
-- The lookup never returns a replaced fee, whether or not the job has run yet, so the job only
-- tidies the stored status; nothing depends on when it runs.

-- The job has no signed-in user: it leaves updated_by empty and writes 'System' as the name.
ALTER TABLE auth.location_fee ALTER COLUMN updated_by DROP NOT NULL;

-- Today on the location's own calendar; UTC when its time zone is not one the database knows.
CREATE OR REPLACE FUNCTION auth._location_today(p_location uuid) RETURNS date
  LANGUAGE sql
  STABLE
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
  SELECT coalesce(
    (SELECT (now() AT TIME ZONE coalesce(
              (SELECT z.name FROM pg_catalog.pg_timezone_names z WHERE z.name = l.time_zone), 'UTC'))::date
       FROM auth.location l
      WHERE l.location_id = p_location),
    (now() AT TIME ZONE 'UTC')::date)
$fn$;

REVOKE ALL ON FUNCTION auth._location_today(uuid) FROM PUBLIC;

-- True when a newer fee has taken this one's place by p_today (the rule at the top of this file).
CREATE OR REPLACE FUNCTION auth._location_fee_replaced(p_fee uuid, p_today date) RETURNS boolean
  LANGUAGE sql
  STABLE
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
  SELECT EXISTS (
    SELECT 1
      FROM auth.location_fee o
      JOIN auth.location_fee n
        ON n.location_id = o.location_id
       AND n.fee_id <> o.fee_id
       AND n.is_active AND NOT n.is_deleted
       AND n.transaction_type_id = o.transaction_type_id
       AND n.tier_id IS NOT DISTINCT FROM o.tier_id
       AND n.terminal_type_id IS NOT DISTINCT FROM o.terminal_type_id
       AND n.effective_from > o.effective_from
       AND n.effective_from <= p_today
       AND (o.amount_to IS NULL OR n.amount_from <= o.amount_to)
       AND (n.amount_to IS NULL OR o.amount_from <= n.amount_to)
     WHERE o.fee_id = p_fee)
$fn$;

REVOKE ALL ON FUNCTION auth._location_fee_replaced(uuid, date) FROM PUBLIC;

-- The fee in effect for one transaction, or NULL when none applies. No access check: callers do that.
-- Among the active fees of the transaction type whose range holds the amount, whose date has arrived
-- and which no newer fee has replaced, the most specific wins, and only then the latest date:
--   1. the patron's tier and the terminal type together
--   2. the patron's tier with terminal type All
--   3. General with the terminal type
--   4. General with All
-- Tier wins over terminal type (owner decision 2026-12-03). p_tier NULL is a patron with no player card.
CREATE OR REPLACE FUNCTION auth._location_fee_for(
  p_location uuid,
  p_transaction_type uuid,
  p_tier uuid,
  p_terminal_type uuid,
  p_amount numeric,
  p_today date
) RETURNS uuid
  LANGUAGE sql
  STABLE
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
  SELECT f.fee_id
    FROM auth.location_fee f
   WHERE f.location_id = p_location
     AND f.is_active AND NOT f.is_deleted
     AND f.transaction_type_id = p_transaction_type
     AND (f.tier_id IS NULL OR f.tier_id = p_tier)
     AND (f.terminal_type_id IS NULL OR f.terminal_type_id = p_terminal_type)
     AND f.effective_from <= p_today
     AND f.amount_from <= p_amount
     AND (f.amount_to IS NULL OR p_amount <= f.amount_to)
     AND NOT auth._location_fee_replaced(f.fee_id, p_today)
   ORDER BY (f.tier_id IS NOT NULL) DESC, (f.terminal_type_id IS NOT NULL) DESC,
            f.effective_from DESC, f.updated_at DESC, f.fee_id
   LIMIT 1
$fn$;

REVOKE ALL ON FUNCTION auth._location_fee_for(uuid, uuid, uuid, uuid, numeric, date) FROM PUBLIC;

-- The fee for one transaction, worked out: base fee plus the percentage of the amount, rounded to the
-- cent, then raised to the minimum and capped at the maximum when the fee has them. The amount is taken
-- to the cent first. Returns the fee and the row it came from, or {"error": "bad_amount" | "no_fee"}.
-- Surge and the supervisor override are not part of this; they are separate work.
-- No access check and the day is given: quote_location_fee below is the one callers use.
CREATE OR REPLACE FUNCTION auth._quote_location_fee(
  p_location uuid,
  p_transaction_type uuid,
  p_tier uuid,
  p_terminal_type uuid,
  p_amount numeric,
  p_today date
) RETURNS jsonb
  LANGUAGE plpgsql
  STABLE
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  v_amount numeric(12,2);
  v_fee numeric(12,2);
  f auth.location_fee%ROWTYPE;
BEGIN
  IF p_amount IS NULL OR p_amount < 0 OR p_amount >= 10000000000 OR p_transaction_type IS NULL THEN
    RETURN jsonb_build_object('error', 'bad_amount');
  END IF;
  v_amount := round(p_amount, 2);
  SELECT * INTO f FROM auth.location_fee
   WHERE fee_id = auth._location_fee_for(p_location, p_transaction_type, p_tier, p_terminal_type, v_amount, p_today);
  IF NOT FOUND THEN
    RETURN jsonb_build_object('error', 'no_fee');
  END IF;
  v_fee := round(f.base_fee + v_amount * f.fee_percent / 100, 2);
  IF f.min_fee IS NOT NULL AND v_fee < f.min_fee THEN
    v_fee := f.min_fee;
  END IF;
  IF f.max_fee IS NOT NULL AND v_fee > f.max_fee THEN
    v_fee := f.max_fee;
  END IF;
  RETURN jsonb_build_object(
    'fee', v_fee, 'amount', v_amount, 'fee_id', f.fee_id,
    'tier_id', f.tier_id, 'terminal_type_id', f.terminal_type_id,
    'base_fee', f.base_fee, 'fee_percent', f.fee_percent, 'min_fee', f.min_fee, 'max_fee', f.max_fee,
    'effective_from', to_char(f.effective_from, 'YYYY-MM-DD'));
END
$fn$;

REVOKE ALL ON FUNCTION auth._quote_location_fee(uuid, uuid, uuid, uuid, numeric, date) FROM PUBLIC;

-- The quote a caller asks for: the signed-in user must be able to see the location, and the day is
-- today on the location's calendar.
CREATE OR REPLACE FUNCTION auth.quote_location_fee(
  p_location uuid,
  p_transaction_type uuid,
  p_tier uuid,
  p_terminal_type uuid,
  p_amount numeric
) RETURNS jsonb
  LANGUAGE plpgsql
  STABLE
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
BEGIN
  IF NOT auth._actor_views_location(p_location) THEN
    RAISE EXCEPTION 'forbidden' USING ERRCODE = '42501';
  END IF;
  RETURN auth._quote_location_fee(p_location, p_transaction_type, p_tier, p_terminal_type, p_amount, auth._location_today(p_location));
END
$fn$;

REVOKE ALL ON FUNCTION auth.quote_location_fee(uuid, uuid, uuid, uuid, numeric) FROM PUBLIC;

-- The tidy-up job: marks every replaced fee inactive, in every location, and returns how many.
-- Safe to run at any time and as often as wanted; a second run right after finds nothing.
-- It runs with no signed-in user, so there is no access check: it can only do what the rule allows.
-- Rows are stamped as changed by 'System'.
CREATE OR REPLACE FUNCTION auth.retire_replaced_fees() RETURNS integer
  LANGUAGE plpgsql
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  v_count integer;
BEGIN
  -- Time zones are read once, not once per location.
  WITH zone AS MATERIALIZED (
    SELECT z.name FROM pg_catalog.pg_timezone_names z
  ), day AS MATERIALIZED (
    SELECT l.location_id, (now() AT TIME ZONE coalesce(z.name, 'UTC'))::date AS today
      FROM auth.location l
      LEFT JOIN zone z ON z.name = l.time_zone
     WHERE EXISTS (SELECT 1 FROM auth.location_fee x
                    WHERE x.location_id = l.location_id AND x.is_active AND NOT x.is_deleted)
  ), gone AS MATERIALIZED (
    -- Decided for every fee before any row changes, so a chain of three dates retires the two older ones.
    SELECT f.fee_id
      FROM auth.location_fee f
      JOIN day d ON d.location_id = f.location_id
     WHERE f.is_active AND NOT f.is_deleted
       AND auth._location_fee_replaced(f.fee_id, d.today)
  )
  UPDATE auth.location_fee f
     SET is_active = false, updated_at = clock_timestamp(), updated_by = NULL, updated_by_name = 'System',
         row_version = f.row_version + 1
    FROM gone
   WHERE f.fee_id = gone.fee_id;
  GET DIAGNOSTICS v_count = ROW_COUNT;
  RETURN v_count;
END
$fn$;

REVOKE ALL ON FUNCTION auth.retire_replaced_fees() FROM PUBLIC;

-- Ownership moves to <db>_auth_definer in db/kit/definer-owner.sql. The Admin API may run the quote
-- and the job; the helpers are for the definer functions only.
DO $gr$
DECLARE
  a text := current_database() || '_admin_api';
BEGIN
  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = a) THEN
    EXECUTE format(
      'GRANT EXECUTE ON FUNCTION auth.quote_location_fee(uuid, uuid, uuid, uuid, numeric), auth.retire_replaced_fees() TO %I',
      a);
  END IF;
END
$gr$;
