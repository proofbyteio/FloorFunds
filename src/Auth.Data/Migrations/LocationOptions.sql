-- Location Options screen (design doc v1.4 section 11; DEC-697, DEC-702..DEC-738).
-- Per-location settings kept for the later transaction and fee screens (DEC-719).
-- Access: new screen key location_options (View / Edit). Edit is Super Admin and
-- Partner Admin only (DEC-720): starting levels below, a CHECK on auth.role_permission,
-- and the write function's own scope test. Credentials for the validation URL are NOT
-- stored here: that column waits for the DEC-722 encryption mechanism.
-- admin_api gets no table grants; it reads and writes through the definer functions.

INSERT INTO auth.screen (screen_key, max_level, self_view, sort) VALUES
  ('location_options', 2, false, 65)
ON CONFLICT (screen_key) DO NOTHING;

INSERT INTO auth.role_permission (role_id, screen_key, level) VALUES
  ('partner_admin', 'location_options', 2),
  ('client_admin',  'location_options', 1),
  ('supervisor',    'location_options', 1)
ON CONFLICT (role_id, screen_key) DO NOTHING;

-- DEC-720: no role other than Partner Admin may hold Edit on this screen (Super Admin has no rows).
ALTER TABLE auth.role_permission DROP CONSTRAINT IF EXISTS role_permission_location_options_edit;
ALTER TABLE auth.role_permission
  ADD CONSTRAINT role_permission_location_options_edit CHECK (
    screen_key <> 'location_options' OR level <= 1 OR role_id = 'partner_admin');

CREATE TABLE IF NOT EXISTS auth.location_options (
  location_id                   uuid        NOT NULL,
  player_validation_url         text        NULL,
  beginning_receipt_number      integer     NOT NULL DEFAULT 1,
  gaming_day_start              text        NOT NULL,
  mtl_threshold_amount          integer     NOT NULL DEFAULT 2999,
  customer_age_limit            smallint    NOT NULL DEFAULT 18,
  refund_hours                  smallint    NULL,
  tier_based_fee_check          boolean     NOT NULL DEFAULT false,
  tier_based_fee_credit         boolean     NOT NULL DEFAULT false,
  tier_based_fee_debit          boolean     NOT NULL DEFAULT false,
  print_accounting_receipt_ccca boolean     NOT NULL DEFAULT false,
  print_merchant_copy_check     boolean     NOT NULL DEFAULT false,
  print_merchant_copy_ccca      boolean     NOT NULL DEFAULT false,
  allow_player_card_track       boolean     NOT NULL DEFAULT false,
  allow_player_card_id          boolean     NOT NULL DEFAULT false,
  enable_dynamic_pricing        boolean     NOT NULL DEFAULT false,
  print_decline_receipt_check   boolean     NOT NULL DEFAULT false,
  print_decline_receipt_ccca    boolean     NOT NULL DEFAULT false,
  maximum_transaction_amount    integer     NOT NULL DEFAULT 50000,
  created_by                    uuid        NOT NULL,
  created_at                    timestamptz NOT NULL,
  updated_by                    uuid        NOT NULL,
  updated_at                    timestamptz NOT NULL,
  row_version                   bigint      NOT NULL DEFAULT 1,
  CONSTRAINT location_options_pkey PRIMARY KEY (location_id),
  CONSTRAINT location_options_location_fk FOREIGN KEY (location_id) REFERENCES auth.location (location_id) ON DELETE RESTRICT,
  CONSTRAINT location_options_url CHECK (
    player_validation_url IS NULL
    OR (char_length(player_validation_url) BETWEEN 8 AND 500 AND player_validation_url ~ '^https?://[^[:space:]]+$')),
  CONSTRAINT location_options_receipt CHECK (beginning_receipt_number BETWEEN 1 AND 9999),
  CONSTRAINT location_options_gaming_day CHECK (gaming_day_start ~ '^([01][0-9]|2[0-3]):[0-5][0-9]$'),
  CONSTRAINT location_options_mtl CHECK (mtl_threshold_amount BETWEEN 1 AND 99999),
  CONSTRAINT location_options_age CHECK (customer_age_limit BETWEEN 18 AND 99),
  CONSTRAINT location_options_refund CHECK (refund_hours IS NULL OR refund_hours BETWEEN 1 AND 99),
  CONSTRAINT location_options_max_amount CHECK (maximum_transaction_amount BETWEEN 1 AND 999999),
  CONSTRAINT location_options_row_version CHECK (row_version >= 1)
);

-- DEC-721: every change is kept. Append-only (no UPDATE / DELETE grant or policy for anyone but the owner).
CREATE TABLE IF NOT EXISTS auth.location_options_change (
  change_id      uuid        NOT NULL,
  location_id    uuid        NOT NULL,
  at             timestamptz NOT NULL,
  actor_user_id  uuid        NOT NULL,
  change_kind    text        NOT NULL,
  changed_fields text[]      NOT NULL,
  before         jsonb       NULL,
  after          jsonb       NOT NULL,
  row_version    bigint      NOT NULL,
  CONSTRAINT location_options_change_pkey PRIMARY KEY (change_id),
  CONSTRAINT location_options_change_location_fk FOREIGN KEY (location_id) REFERENCES auth.location (location_id) ON DELETE RESTRICT,
  CONSTRAINT location_options_change_kind CHECK (change_kind IN ('create', 'update')),
  CONSTRAINT location_options_change_before CHECK ((change_kind = 'create') = (before IS NULL)),
  CONSTRAINT location_options_change_version UNIQUE (location_id, row_version)
);

ALTER TABLE auth.location_options ENABLE ROW LEVEL SECURITY;
ALTER TABLE auth.location_options FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS location_options_owner ON auth.location_options;
CREATE POLICY location_options_owner ON auth.location_options FOR ALL TO CURRENT_USER USING (true) WITH CHECK (true);

ALTER TABLE auth.location_options_change ENABLE ROW LEVEL SECURITY;
ALTER TABLE auth.location_options_change FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS location_options_change_owner ON auth.location_options_change;
CREATE POLICY location_options_change_owner ON auth.location_options_change FOR ALL TO CURRENT_USER USING (true) WITH CHECK (true);

-- Who may see a location's options: Super Admin, the partner's Partner Admin, the client's
-- Client Admin, or a user assigned to the location (DEC-720 view roles; scope as for Locations).
CREATE OR REPLACE FUNCTION auth._actor_views_location(p_location uuid) RETURNS boolean
  LANGUAGE sql
  STABLE
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
  SELECT auth._request_user() IS NOT NULL AND EXISTS (
    SELECT 1 FROM auth.location l
     WHERE l.location_id = p_location
       AND (auth.actor_is_global()
            OR auth.actor_can_partner(l.partner_id)
            OR (l.client_id IS NOT NULL AND auth.actor_can_client(l.client_id))
            OR auth.actor_has_location(l.location_id)))
$fn$;

REVOKE ALL ON FUNCTION auth._actor_views_location(uuid) FROM PUBLIC;

-- The settings as one JSON object (no keys, timestamps, or version). Used for before / after.
CREATE OR REPLACE FUNCTION auth._location_options_state(p_location uuid) RETURNS jsonb
  LANGUAGE sql
  STABLE
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
  SELECT to_jsonb(o) - ARRAY['location_id', 'created_by', 'created_at', 'updated_by', 'updated_at', 'row_version']
    FROM auth.location_options o
   WHERE o.location_id = p_location
$fn$;

REVOKE ALL ON FUNCTION auth._location_options_state(uuid) FROM PUBLIC;

-- Read. NULL when the location has no saved options yet (the screen then shows the defaults).
CREATE OR REPLACE FUNCTION auth.get_location_options(p_location uuid) RETURNS jsonb
  LANGUAGE plpgsql
  STABLE
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  v jsonb;
BEGIN
  IF NOT auth._actor_views_location(p_location) THEN
    RAISE EXCEPTION 'forbidden' USING ERRCODE = '42501';
  END IF;
  SELECT auth._location_options_state(p_location)
         || jsonb_build_object(
              'row_version', o.row_version,
              'updated_by', o.updated_by::text,
              'updated_at', to_char(o.updated_at AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS.US"Z"'))
    INTO v
    FROM auth.location_options o
   WHERE o.location_id = p_location;
  RETURN v;
END
$fn$;

REVOKE ALL ON FUNCTION auth.get_location_options(uuid) FROM PUBLIC;

-- Write. Returns the new row_version, or 0 when p_expected is stale (the API answers 409).
-- p_expected = 0 means "no options saved yet". A save that changes nothing writes nothing.
-- Only Super Admin and the partner's Partner Admin may write (DEC-720), whatever the grid says.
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
  p_maximum_transaction_amount integer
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
    INSERT INTO auth.location_options_change (change_id, location_id, at, actor_user_id, change_kind, changed_fields, before, after, row_version)
    VALUES (gen_random_uuid(), p_location, v_now, v_actor, 'create', v_changed, NULL, v_after, v_new);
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
  INSERT INTO auth.location_options_change (change_id, location_id, at, actor_user_id, change_kind, changed_fields, before, after, row_version)
  VALUES (gen_random_uuid(), p_location, v_now, v_actor, 'update', v_changed, v_before, v_after, v_new);
  RETURN v_new;
END
$fn$;

REVOKE ALL ON FUNCTION auth.save_location_options(uuid, bigint, text, integer, text, integer, integer, integer, jsonb, integer) FROM PUBLIC;

-- Change history, newest first (DEC-721). Same view scope as the read.
CREATE OR REPLACE FUNCTION auth.list_location_options_changes(p_location uuid)
  RETURNS TABLE (
    change_id uuid,
    at timestamptz,
    actor_user_id uuid,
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
    SELECT ch.change_id, ch.at, ch.actor_user_id, ch.change_kind, ch.changed_fields, ch.before, ch.after, ch.row_version
      FROM auth.location_options_change ch
     WHERE ch.location_id = p_location
     ORDER BY ch.row_version DESC
     LIMIT 100;
END
$fn$;

REVOKE ALL ON FUNCTION auth.list_location_options_changes(uuid) FROM PUBLIC;

-- Ownership moves to <db>_auth_definer in db/kit/definer-owner.sql (owner may not SET ROLE
-- during migrations.sql). Grants and definer policies here when the roles are present.
DO $gr$
DECLARE
  a text := current_database() || '_admin_api';
  r text := current_database() || '_auth_definer';
BEGIN
  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = a) THEN
    EXECUTE format('REVOKE ALL ON TABLE auth.location_options, auth.location_options_change FROM %I', a);
    EXECUTE format(
      'GRANT EXECUTE ON FUNCTION auth.get_location_options(uuid), auth.save_location_options(uuid, bigint, text, integer, text, integer, integer, integer, jsonb, integer), auth.list_location_options_changes(uuid) TO %I',
      a);
  END IF;
  IF EXISTS (
    SELECT 1 FROM pg_roles
     WHERE rolname = r AND NOT rolcanlogin AND NOT rolsuper AND NOT rolbypassrls
  ) THEN
    EXECUTE format('GRANT SELECT, INSERT, UPDATE ON auth.location_options TO %I', r);
    EXECUTE format('GRANT SELECT, INSERT ON auth.location_options_change TO %I', r);
    EXECUTE format('GRANT SELECT ON auth.location, auth.admin_assignment TO %I', r);
    EXECUTE 'DROP POLICY IF EXISTS location_options_definer_select ON auth.location_options';
    EXECUTE 'DROP POLICY IF EXISTS location_options_definer_insert ON auth.location_options';
    EXECUTE 'DROP POLICY IF EXISTS location_options_definer_update ON auth.location_options';
    EXECUTE format('CREATE POLICY location_options_definer_select ON auth.location_options FOR SELECT TO %I USING (true)', r);
    EXECUTE format('CREATE POLICY location_options_definer_insert ON auth.location_options FOR INSERT TO %I WITH CHECK (true)', r);
    EXECUTE format('CREATE POLICY location_options_definer_update ON auth.location_options FOR UPDATE TO %I USING (true) WITH CHECK (true)', r);
    EXECUTE 'DROP POLICY IF EXISTS location_options_change_definer_select ON auth.location_options_change';
    EXECUTE 'DROP POLICY IF EXISTS location_options_change_definer_insert ON auth.location_options_change';
    EXECUTE format('CREATE POLICY location_options_change_definer_select ON auth.location_options_change FOR SELECT TO %I USING (true)', r);
    EXECUTE format('CREATE POLICY location_options_change_definer_insert ON auth.location_options_change FOR INSERT TO %I WITH CHECK (true)', r);
  END IF;
END
$gr$;
