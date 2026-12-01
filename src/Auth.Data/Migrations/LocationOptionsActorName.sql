-- Location Options change history: record WHO by name (contract 8.16, v1.1 [Owner decision 2026-11-30]).
-- The /admin access token may now carry preferred_username. The Admin API passes it to the save function,
-- which stores it beside actor_user_id on each change row. It is for display only: the user id stays the
-- identity and every access decision is unchanged. Rows written before this migration keep a NULL name
-- (the screen then shows the user id).

ALTER TABLE auth.location_options_change ADD COLUMN IF NOT EXISTS actor_name text NULL;
ALTER TABLE auth.location_options_change DROP CONSTRAINT IF EXISTS location_options_change_actor_name;
ALTER TABLE auth.location_options_change ADD CONSTRAINT location_options_change_actor_name
  CHECK (actor_name IS NULL OR (char_length(actor_name) BETWEEN 1 AND 256 AND actor_name !~ '[[:cntrl:]]'));

-- The write takes one more argument, so the ten-argument function is replaced (not overloaded).
DROP FUNCTION IF EXISTS auth.save_location_options(uuid, bigint, text, integer, text, integer, integer, integer, jsonb, integer);

-- Write. Same rules as before (DEC-720, stale version returns 0, a save that changes nothing writes nothing).
CREATE OR REPLACE FUNCTION auth.save_location_options(
  p_location uuid,
  p_expected bigint,
  p_player_validation_url text,
  p_beginning_receipt_number integer,
  p_gaming_day_start text,
  p_mtl_threshold_amount integer,
  p_customer_age_limit integer,
  p_refund_hours integer,
  p_flags jsonb,
  p_maximum_transaction_amount integer,
  p_actor_name text
) RETURNS bigint
  LANGUAGE plpgsql
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  v_actor uuid := auth._request_user();
  v_now timestamptz := clock_timestamp();
  v_ver bigint;
  v_before jsonb;
  v_after jsonb;
  v_changed text[];
  v_new bigint;
  -- contract 8.16: the sign-in user name, display only. NULL when the token carried none.
  v_name text := nullif(btrim(p_actor_name), '');
  f_names text[] := ARRAY[
    'tier_based_fee_check', 'tier_based_fee_credit', 'tier_based_fee_debit',
    'print_accounting_receipt_ccca', 'print_merchant_copy_check', 'print_merchant_copy_ccca',
    'allow_player_card_track', 'allow_player_card_id', 'enable_dynamic_pricing',
    'print_decline_receipt_check', 'print_decline_receipt_ccca'];
  f boolean[];
  i integer;
BEGIN
  IF v_actor IS NULL OR NOT EXISTS (
    SELECT 1 FROM auth.location l
     WHERE l.location_id = p_location
       AND (auth.actor_is_global() OR auth.actor_can_partner(l.partner_id))
  ) THEN
    RAISE EXCEPTION 'forbidden' USING ERRCODE = '42501';
  END IF;
  IF p_flags IS NULL OR jsonb_typeof(p_flags) <> 'object' THEN
    RAISE EXCEPTION 'location_options_flags' USING ERRCODE = '22023';
  END IF;
  f := ARRAY[]::boolean[];
  FOR i IN 1 .. array_length(f_names, 1) LOOP
    IF jsonb_typeof(p_flags -> f_names[i]) IS DISTINCT FROM 'boolean' THEN
      RAISE EXCEPTION 'location_options_flags' USING ERRCODE = '22023';
    END IF;
    f := f || (p_flags ->> f_names[i])::boolean;
  END LOOP;

  SELECT o.row_version INTO v_ver FROM auth.location_options o WHERE o.location_id = p_location FOR UPDATE;
  IF NOT FOUND THEN
    IF p_expected <> 0 THEN
      RETURN 0;
    END IF;
    INSERT INTO auth.location_options (
      location_id, player_validation_url, beginning_receipt_number, gaming_day_start, mtl_threshold_amount,
      customer_age_limit, refund_hours,
      tier_based_fee_check, tier_based_fee_credit, tier_based_fee_debit,
      print_accounting_receipt_ccca, print_merchant_copy_check, print_merchant_copy_ccca,
      allow_player_card_track, allow_player_card_id, enable_dynamic_pricing,
      print_decline_receipt_check, print_decline_receipt_ccca,
      maximum_transaction_amount, created_by, created_at, updated_by, updated_at, row_version)
    VALUES (
      p_location, p_player_validation_url, p_beginning_receipt_number, p_gaming_day_start, p_mtl_threshold_amount,
      p_customer_age_limit, p_refund_hours,
      f[1], f[2], f[3], f[4], f[5], f[6], f[7], f[8], f[9], f[10], f[11],
      p_maximum_transaction_amount, v_actor, v_now, v_actor, v_now, 1)
    ON CONFLICT (location_id) DO NOTHING;
    IF NOT FOUND THEN
      RETURN 0;
    END IF;
    v_new := 1;
    v_after := auth._location_options_state(p_location);
    SELECT coalesce(array_agg(k ORDER BY k), ARRAY[]::text[]) INTO v_changed FROM jsonb_object_keys(v_after) k;
    INSERT INTO auth.location_options_change (change_id, location_id, at, actor_user_id, actor_name, change_kind, changed_fields, before, after, row_version)
    VALUES (gen_random_uuid(), p_location, v_now, v_actor, v_name, 'create', v_changed, NULL, v_after, v_new);
    RETURN v_new;
  END IF;

  IF v_ver <> p_expected THEN
    RETURN 0;
  END IF;
  v_before := auth._location_options_state(p_location);
  UPDATE auth.location_options SET
    player_validation_url = p_player_validation_url,
    beginning_receipt_number = p_beginning_receipt_number,
    gaming_day_start = p_gaming_day_start,
    mtl_threshold_amount = p_mtl_threshold_amount,
    customer_age_limit = p_customer_age_limit,
    refund_hours = p_refund_hours,
    tier_based_fee_check = f[1],
    tier_based_fee_credit = f[2],
    tier_based_fee_debit = f[3],
    print_accounting_receipt_ccca = f[4],
    print_merchant_copy_check = f[5],
    print_merchant_copy_ccca = f[6],
    allow_player_card_track = f[7],
    allow_player_card_id = f[8],
    enable_dynamic_pricing = f[9],
    print_decline_receipt_check = f[10],
    print_decline_receipt_ccca = f[11],
    maximum_transaction_amount = p_maximum_transaction_amount
  WHERE location_id = p_location;
  v_after := auth._location_options_state(p_location);
  SELECT coalesce(array_agg(a.key ORDER BY a.key), ARRAY[]::text[]) INTO v_changed
    FROM jsonb_each(v_after) a
   WHERE a.value IS DISTINCT FROM (v_before -> a.key);
  IF cardinality(v_changed) = 0 THEN
    RETURN v_ver;
  END IF;
  v_new := v_ver + 1;
  UPDATE auth.location_options SET updated_by = v_actor, updated_at = v_now, row_version = v_new
   WHERE location_id = p_location;
  INSERT INTO auth.location_options_change (change_id, location_id, at, actor_user_id, actor_name, change_kind, changed_fields, before, after, row_version)
  VALUES (gen_random_uuid(), p_location, v_now, v_actor, v_name, 'update', v_changed, v_before, v_after, v_new);
  RETURN v_new;
END
$fn$;

REVOKE ALL ON FUNCTION auth.save_location_options(uuid, bigint, text, integer, text, integer, integer, integer, jsonb, integer, text) FROM PUBLIC;

-- Change history, newest first (DEC-721), now with the name. The result shape changes, so drop and recreate.
DROP FUNCTION IF EXISTS auth.list_location_options_changes(uuid);
CREATE FUNCTION auth.list_location_options_changes(p_location uuid)
  RETURNS TABLE (
    change_id uuid,
    at timestamptz,
    actor_user_id uuid,
    actor_name text,
    change_kind text,
    changed_fields text[],
    before jsonb,
    after jsonb,
    row_version bigint)
  LANGUAGE plpgsql
  STABLE
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
BEGIN
  IF NOT auth._actor_views_location(p_location) THEN
    RAISE EXCEPTION 'forbidden' USING ERRCODE = '42501';
  END IF;
  RETURN QUERY
    SELECT ch.change_id, ch.at, ch.actor_user_id, ch.actor_name, ch.change_kind, ch.changed_fields, ch.before, ch.after, ch.row_version
      FROM auth.location_options_change ch
     WHERE ch.location_id = p_location
     ORDER BY ch.row_version DESC
     LIMIT 100;
END
$fn$;

REVOKE ALL ON FUNCTION auth.list_location_options_changes(uuid) FROM PUBLIC;

-- Ownership moves to <db>_auth_definer in db/kit/definer-owner.sql. Execute grants here when the role exists.
DO $gr$
DECLARE
  a text := current_database() || '_admin_api';
BEGIN
  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = a) THEN
    EXECUTE format(
      'GRANT EXECUTE ON FUNCTION auth.save_location_options(uuid, bigint, text, integer, text, integer, integer, integer, jsonb, integer, text), auth.list_location_options_changes(uuid) TO %I',
      a);
  END IF;
END
$gr$;
