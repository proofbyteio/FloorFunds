-- Fee configuration (owner request 2026-12-02; no DEC numbers yet).
-- Three parts:
--   1. Terminal types: a fifth master list (Cage, Kiosk, Mobile, Kiosk NFC), with the same per-location
--      selection as the other four.
--   2. Player tiers: a list kept per location. The code is what the player card lookup returns.
--   3. Fees: per location, one row per transaction type, tier, terminal type and amount range, with a
--      base fee, a percentage, optional minimum and maximum, a status and an effective-from date.
--      A NULL tier is the general fee (no player card). A NULL terminal type means all terminal types.
-- Nothing is ever deleted: a tier is made inactive; a fee is made inactive or marked deleted (the row stays).
-- Access: whoever may see the location reads; Super Admin and the partner's Partner Admin write.
-- admin_api gets no table grants; it reads and writes through the definer functions.

-- Terminal Types
CREATE TABLE IF NOT EXISTS auth.terminal_type (
  value_id        uuid        NOT NULL,
  name            text        NOT NULL,
  code            text        NULL,
  description     text        NULL,
  is_active       boolean     NOT NULL DEFAULT true,
  created_at      timestamptz NOT NULL,
  created_by      uuid        NULL,
  created_by_name text        NULL,
  updated_at      timestamptz NOT NULL,
  updated_by      uuid        NULL,
  updated_by_name text        NULL,
  row_version     bigint      NOT NULL DEFAULT 1,
  CONSTRAINT terminal_type_pkey PRIMARY KEY (value_id),
  CONSTRAINT terminal_type_name CHECK (char_length(name) BETWEEN 1 AND 100 AND name = btrim(name) AND name !~ '[[:cntrl:]]'),
  CONSTRAINT terminal_type_code CHECK (code IS NULL OR code ~ '^[A-Za-z0-9_-]{1,20}$'),
  CONSTRAINT terminal_type_description CHECK (
    description IS NULL OR (char_length(description) BETWEEN 1 AND 500 AND description = btrim(description))),
  CONSTRAINT terminal_type_row_version CHECK (row_version >= 1)
);
CREATE UNIQUE INDEX IF NOT EXISTS terminal_type_name_uq ON auth.terminal_type (lower(name));
CREATE UNIQUE INDEX IF NOT EXISTS terminal_type_code_uq ON auth.terminal_type (lower(code)) WHERE code IS NOT NULL;

CREATE TABLE IF NOT EXISTS auth.location_terminal_type (
  location_id     uuid        NOT NULL,
  value_id        uuid        NOT NULL,
  is_selected     boolean     NOT NULL DEFAULT true,
  created_at      timestamptz NOT NULL,
  created_by      uuid        NOT NULL,
  created_by_name text        NULL,
  updated_at      timestamptz NOT NULL,
  updated_by      uuid        NOT NULL,
  updated_by_name text        NULL,
  CONSTRAINT location_terminal_type_pkey PRIMARY KEY (location_id, value_id),
  CONSTRAINT location_terminal_type_location_fk FOREIGN KEY (location_id) REFERENCES auth.location (location_id) ON DELETE RESTRICT,
  CONSTRAINT location_terminal_type_value_fk FOREIGN KEY (value_id) REFERENCES auth.terminal_type (value_id) ON DELETE RESTRICT
);

ALTER TABLE auth.terminal_type ENABLE ROW LEVEL SECURITY;
ALTER TABLE auth.terminal_type FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS terminal_type_owner ON auth.terminal_type;
CREATE POLICY terminal_type_owner ON auth.terminal_type FOR ALL TO CURRENT_USER USING (true) WITH CHECK (true);
ALTER TABLE auth.location_terminal_type ENABLE ROW LEVEL SECURITY;
ALTER TABLE auth.location_terminal_type FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS location_terminal_type_owner ON auth.location_terminal_type;
CREATE POLICY location_terminal_type_owner ON auth.location_terminal_type FOR ALL TO CURRENT_USER USING (true) WITH CHECK (true);

-- Starting values (owner list, 2026-12-03). Added once; a Super Admin may rename or deactivate them.
INSERT INTO auth.terminal_type (value_id, name, code, created_at, created_by_name, updated_at, updated_by_name) VALUES
  (gen_random_uuid(), 'Cage', 'CAGE', now(), 'System', now(), 'System'),
  (gen_random_uuid(), 'Kiosk', 'KIOSK', now(), 'System', now(), 'System'),
  (gen_random_uuid(), 'Mobile', 'MOBILE', now(), 'System', now(), 'System'),
  (gen_random_uuid(), 'Kiosk NFC', 'KIOSKNFC', now(), 'System', now(), 'System')
ON CONFLICT DO NOTHING;

-- The master lists, in one place. The functions below loop over this instead of repeating the names.
CREATE OR REPLACE FUNCTION auth._master_kinds() RETURNS text[]
  LANGUAGE sql
  IMMUTABLE
  SET search_path = pg_catalog
AS $fn$
  SELECT ARRAY['transaction_type', 'check_type', 'card_type', 'id_type', 'terminal_type']
$fn$;

REVOKE ALL ON FUNCTION auth._master_kinds() FROM PUBLIC;

-- The table for a list name, or NULL when the name is not a master list. Replaces the four-list version.
CREATE OR REPLACE FUNCTION auth._master_table(p_kind text) RETURNS text
  LANGUAGE sql
  IMMUTABLE
  SET search_path = pg_catalog
AS $fn$
  SELECT CASE p_kind
    WHEN 'transaction_type' THEN 'transaction_type'
    WHEN 'check_type' THEN 'check_type'
    WHEN 'card_type' THEN 'card_type'
    WHEN 'id_type' THEN 'id_type'
    WHEN 'terminal_type' THEN 'terminal_type'
  END
$fn$;

REVOKE ALL ON FUNCTION auth._master_table(text) FROM PUBLIC;

-- Same as before, over five lists.
CREATE OR REPLACE FUNCTION auth._location_supported_version(p_location uuid) RETURNS bigint
  LANGUAGE plpgsql
  STABLE
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  k text;
  v_at timestamptz;
  v_max timestamptz;
BEGIN
  FOREACH k IN ARRAY auth._master_kinds() LOOP
    EXECUTE format('SELECT max(updated_at) FROM auth.%I WHERE location_id = $1', 'location_' || k) INTO v_at USING p_location;
    IF v_at IS NOT NULL AND (v_max IS NULL OR v_at > v_max) THEN
      v_max := v_at;
    END IF;
  END LOOP;
  RETURN coalesce((extract(epoch FROM v_max) * 1000000)::bigint, 0);
END
$fn$;

REVOKE ALL ON FUNCTION auth._location_supported_version(uuid) FROM PUBLIC;

-- Same as before, over five lists.
CREATE OR REPLACE FUNCTION auth.get_location_supported_types(p_location uuid) RETURNS jsonb
  LANGUAGE plpgsql
  STABLE
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  k text;
  v_items jsonb;
  v_lists jsonb := '{}'::jsonb;
  v_at timestamptz;
  v_who text;
  r_at timestamptz;
  r_who text;
BEGIN
  IF NOT auth._actor_views_location(p_location) THEN
    RAISE EXCEPTION 'forbidden' USING ERRCODE = '42501';
  END IF;
  FOREACH k IN ARRAY auth._master_kinds() LOOP
    EXECUTE format($q$
      SELECT coalesce(jsonb_agg(jsonb_build_object(
               'value_id', m.value_id, 'name', m.name, 'code', m.code, 'is_active', m.is_active,
               'selected', coalesce(s.is_selected, false))
             ORDER BY lower(m.name)), '[]'::jsonb)
        FROM auth.%1$I m
        LEFT JOIN auth.%2$I s ON s.value_id = m.value_id AND s.location_id = $1
       WHERE m.is_active OR coalesce(s.is_selected, false)$q$, k, 'location_' || k)
      INTO v_items USING p_location;
    v_lists := v_lists || jsonb_build_object(k, v_items);
    EXECUTE format('SELECT s.updated_at, s.updated_by_name FROM auth.%I s WHERE s.location_id = $1 ORDER BY s.updated_at DESC LIMIT 1', 'location_' || k)
      INTO r_at, r_who USING p_location;
    IF r_at IS NOT NULL AND (v_at IS NULL OR r_at > v_at) THEN
      v_at := r_at;
      v_who := r_who;
    END IF;
  END LOOP;
  RETURN jsonb_build_object(
    'lists', v_lists,
    'row_version', auth._location_supported_version(p_location),
    'updated_at', to_char(v_at AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS.US"Z"'),
    'updated_by_name', v_who);
END
$fn$;

REVOKE ALL ON FUNCTION auth.get_location_supported_types(uuid) FROM PUBLIC;

-- Same as before, over five lists: every list must be present, and everything is checked before anything is written.
CREATE OR REPLACE FUNCTION auth.save_location_supported_types(
  p_location uuid,
  p_expected bigint,
  p_selected jsonb,
  p_actor_name text
) RETURNS jsonb
  LANGUAGE plpgsql
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  v_actor uuid := auth._request_user();
  v_who text := nullif(btrim(p_actor_name), '');
  v_now timestamptz := clock_timestamp();
  v_cur bigint;
  k text;
  ids uuid[];
  n bigint;
  v_changed bigint := 0;
BEGIN
  IF v_actor IS NULL OR NOT EXISTS (
    SELECT 1 FROM auth.location l
     WHERE l.location_id = p_location
       AND (auth.actor_is_global() OR auth.actor_can_partner(l.partner_id))
  ) THEN
    RAISE EXCEPTION 'forbidden' USING ERRCODE = '42501';
  END IF;
  IF p_selected IS NULL OR jsonb_typeof(p_selected) <> 'object' THEN
    RAISE EXCEPTION 'supported_types_body' USING ERRCODE = '22023';
  END IF;
  FOREACH k IN ARRAY auth._master_kinds() LOOP
    IF jsonb_typeof(p_selected -> k) IS DISTINCT FROM 'array' THEN
      RAISE EXCEPTION 'supported_types_body' USING ERRCODE = '22023';
    END IF;
  END LOOP;

  PERFORM pg_advisory_xact_lock(hashtextextended('location_supported_types:' || p_location::text, 0));
  v_cur := auth._location_supported_version(p_location);
  IF v_cur <> p_expected THEN
    RETURN jsonb_build_object('error', 'stale', 'row_version', v_cur);
  END IF;

  FOREACH k IN ARRAY auth._master_kinds() LOOP
    ids := ARRAY(SELECT DISTINCT x::uuid FROM jsonb_array_elements_text(p_selected -> k) x);
    EXECUTE format('SELECT count(*) FROM auth.%I WHERE value_id = ANY($1)', k) INTO n USING ids;
    IF n <> cardinality(ids) THEN
      RETURN jsonb_build_object('error', 'unknown_value', 'list', k);
    END IF;
    EXECUTE format($q$
      SELECT count(*) FROM auth.%1$I m
       WHERE m.value_id = ANY($1) AND NOT m.is_active
         AND NOT EXISTS (SELECT 1 FROM auth.%2$I s
                          WHERE s.location_id = $2 AND s.value_id = m.value_id AND s.is_selected)$q$, k, 'location_' || k)
      INTO n USING ids, p_location;
    IF n > 0 THEN
      RETURN jsonb_build_object('error', 'inactive_value', 'list', k);
    END IF;
  END LOOP;

  FOREACH k IN ARRAY auth._master_kinds() LOOP
    ids := ARRAY(SELECT DISTINCT x::uuid FROM jsonb_array_elements_text(p_selected -> k) x);
    EXECUTE format(
      'UPDATE auth.%I SET is_selected = false, updated_at = $3, updated_by = $4, updated_by_name = $5
        WHERE location_id = $1 AND is_selected AND NOT (value_id = ANY($2))', 'location_' || k)
      USING p_location, ids, v_now, v_actor, v_who;
    GET DIAGNOSTICS n = ROW_COUNT;
    v_changed := v_changed + n;
    EXECUTE format(
      'INSERT INTO auth.%I AS s (location_id, value_id, is_selected, created_at, created_by, created_by_name, updated_at, updated_by, updated_by_name)
       SELECT $1, v, true, $3, $4, $5, $3, $4, $5 FROM unnest($2) v
       ON CONFLICT (location_id, value_id) DO UPDATE
         SET is_selected = true, updated_at = $3, updated_by = $4, updated_by_name = $5
       WHERE NOT s.is_selected', 'location_' || k)
      USING p_location, ids, v_now, v_actor, v_who;
    GET DIAGNOSTICS n = ROW_COUNT;
    v_changed := v_changed + n;
  END LOOP;
  RETURN jsonb_build_object('row_version', auth._location_supported_version(p_location), 'changed', v_changed);
END
$fn$;

REVOKE ALL ON FUNCTION auth.save_location_supported_types(uuid, bigint, jsonb, text) FROM PUBLIC;

-- Player tiers, per location.
CREATE TABLE IF NOT EXISTS auth.location_player_tier (
  tier_id         uuid        NOT NULL,
  location_id     uuid        NOT NULL,
  name            text        NOT NULL,
  code            text        NULL,
  is_active       boolean     NOT NULL DEFAULT true,
  created_at      timestamptz NOT NULL,
  created_by      uuid        NOT NULL,
  created_by_name text        NULL,
  updated_at      timestamptz NOT NULL,
  updated_by      uuid        NOT NULL,
  updated_by_name text        NULL,
  row_version     bigint      NOT NULL DEFAULT 1,
  CONSTRAINT location_player_tier_pkey PRIMARY KEY (tier_id),
  CONSTRAINT location_player_tier_location_fk FOREIGN KEY (location_id) REFERENCES auth.location (location_id) ON DELETE RESTRICT,
  CONSTRAINT location_player_tier_name CHECK (char_length(name) BETWEEN 1 AND 100 AND name = btrim(name) AND name !~ '[[:cntrl:]]'),
  CONSTRAINT location_player_tier_code CHECK (code IS NULL OR code ~ '^[A-Za-z0-9_-]{1,20}$'),
  CONSTRAINT location_player_tier_row_version CHECK (row_version >= 1)
);
CREATE UNIQUE INDEX IF NOT EXISTS location_player_tier_name_uq ON auth.location_player_tier (location_id, lower(name));
CREATE UNIQUE INDEX IF NOT EXISTS location_player_tier_code_uq ON auth.location_player_tier (location_id, lower(code)) WHERE code IS NOT NULL;

ALTER TABLE auth.location_player_tier ENABLE ROW LEVEL SECURITY;
ALTER TABLE auth.location_player_tier FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS location_player_tier_owner ON auth.location_player_tier;
CREATE POLICY location_player_tier_owner ON auth.location_player_tier FOR ALL TO CURRENT_USER USING (true) WITH CHECK (true);

-- Fees, per location.
CREATE TABLE IF NOT EXISTS auth.location_fee (
  fee_id              uuid          NOT NULL,
  location_id         uuid          NOT NULL,
  transaction_type_id uuid          NOT NULL,
  tier_id             uuid          NULL,
  terminal_type_id    uuid          NULL,
  amount_from         numeric(12,2) NOT NULL,
  amount_to           numeric(12,2) NULL,
  base_fee            numeric(12,2) NOT NULL DEFAULT 0,
  fee_percent         numeric(6,3)  NOT NULL DEFAULT 0,
  min_fee             numeric(12,2) NULL,
  max_fee             numeric(12,2) NULL,
  effective_from      date          NOT NULL,
  is_active           boolean       NOT NULL DEFAULT true,
  is_deleted          boolean       NOT NULL DEFAULT false,
  created_at          timestamptz   NOT NULL,
  created_by          uuid          NOT NULL,
  created_by_name     text          NULL,
  updated_at          timestamptz   NOT NULL,
  updated_by          uuid          NOT NULL,
  updated_by_name     text          NULL,
  row_version         bigint        NOT NULL DEFAULT 1,
  CONSTRAINT location_fee_pkey PRIMARY KEY (fee_id),
  CONSTRAINT location_fee_location_fk FOREIGN KEY (location_id) REFERENCES auth.location (location_id) ON DELETE RESTRICT,
  CONSTRAINT location_fee_transaction_type_fk FOREIGN KEY (transaction_type_id) REFERENCES auth.transaction_type (value_id) ON DELETE RESTRICT,
  CONSTRAINT location_fee_tier_fk FOREIGN KEY (tier_id) REFERENCES auth.location_player_tier (tier_id) ON DELETE RESTRICT,
  CONSTRAINT location_fee_terminal_type_fk FOREIGN KEY (terminal_type_id) REFERENCES auth.terminal_type (value_id) ON DELETE RESTRICT,
  CONSTRAINT location_fee_amounts CHECK (amount_from >= 0 AND (amount_to IS NULL OR amount_to >= amount_from)),
  CONSTRAINT location_fee_base CHECK (base_fee >= 0),
  CONSTRAINT location_fee_percent CHECK (fee_percent >= 0 AND fee_percent <= 100),
  CONSTRAINT location_fee_limits CHECK (
    (min_fee IS NULL OR min_fee >= 0) AND (max_fee IS NULL OR max_fee >= 0)
    AND (min_fee IS NULL OR max_fee IS NULL OR max_fee >= min_fee)),
  CONSTRAINT location_fee_row_version CHECK (row_version >= 1)
);
CREATE INDEX IF NOT EXISTS location_fee_lookup_ix
  ON auth.location_fee (location_id, transaction_type_id, effective_from) WHERE NOT is_deleted;

ALTER TABLE auth.location_fee ENABLE ROW LEVEL SECURITY;
ALTER TABLE auth.location_fee FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS location_fee_owner ON auth.location_fee;
CREATE POLICY location_fee_owner ON auth.location_fee FOR ALL TO CURRENT_USER USING (true) WITH CHECK (true);

-- Who may change a location's tiers and fees: Super Admin and the partner's Partner Admin.
CREATE OR REPLACE FUNCTION auth._actor_edits_location(p_location uuid) RETURNS boolean
  LANGUAGE sql
  STABLE
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
  SELECT auth._request_user() IS NOT NULL AND EXISTS (
    SELECT 1 FROM auth.location l
     WHERE l.location_id = p_location
       AND (auth.actor_is_global() OR auth.actor_can_partner(l.partner_id)))
$fn$;

REVOKE ALL ON FUNCTION auth._actor_edits_location(uuid) FROM PUBLIC;

-- A location's player tiers. Same view scope as Location options.
CREATE OR REPLACE FUNCTION auth.list_location_player_tiers(p_location uuid) RETURNS jsonb
  LANGUAGE plpgsql
  STABLE
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
BEGIN
  IF NOT auth._actor_views_location(p_location) THEN
    RAISE EXCEPTION 'forbidden' USING ERRCODE = '42501';
  END IF;
  RETURN (
    SELECT coalesce(jsonb_agg(jsonb_build_object(
             'tier_id', t.tier_id, 'name', t.name, 'code', t.code, 'is_active', t.is_active,
             'updated_at', to_char(t.updated_at AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS.US"Z"'),
             'updated_by_name', t.updated_by_name,
             'row_version', t.row_version)
           ORDER BY lower(t.name)), '[]'::jsonb)
      FROM auth.location_player_tier t
     WHERE t.location_id = p_location);
END
$fn$;

REVOKE ALL ON FUNCTION auth.list_location_player_tiers(uuid) FROM PUBLIC;

-- Add a tier (p_tier NULL) or change one. Returns {"tier_id", "row_version"} or
-- {"error": "not_found" | "stale" | "name_taken" | "code_taken"}.
CREATE OR REPLACE FUNCTION auth.save_location_player_tier(
  p_location uuid,
  p_tier uuid,
  p_expected bigint,
  p_name text,
  p_code text,
  p_actor_name text
) RETURNS jsonb
  LANGUAGE plpgsql
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  v_actor uuid := auth._request_user();
  v_who text := nullif(btrim(p_actor_name), '');
  v_now timestamptz := clock_timestamp();
  v_name text := btrim(p_name);
  v_code text := nullif(btrim(p_code), '');
  v_id uuid := coalesce(p_tier, gen_random_uuid());
  v_ver bigint;
BEGIN
  IF NOT auth._actor_edits_location(p_location) THEN
    RAISE EXCEPTION 'forbidden' USING ERRCODE = '42501';
  END IF;
  IF p_tier IS NOT NULL THEN
    SELECT row_version INTO v_ver FROM auth.location_player_tier
     WHERE tier_id = p_tier AND location_id = p_location FOR UPDATE;
    IF v_ver IS NULL THEN
      RETURN jsonb_build_object('error', 'not_found');
    END IF;
    IF v_ver <> p_expected THEN
      RETURN jsonb_build_object('error', 'stale', 'row_version', v_ver);
    END IF;
  END IF;
  IF EXISTS (SELECT 1 FROM auth.location_player_tier
              WHERE location_id = p_location AND lower(name) = lower(v_name) AND tier_id <> v_id) THEN
    RETURN jsonb_build_object('error', 'name_taken');
  END IF;
  IF v_code IS NOT NULL AND EXISTS (SELECT 1 FROM auth.location_player_tier
              WHERE location_id = p_location AND lower(code) = lower(v_code) AND tier_id <> v_id) THEN
    RETURN jsonb_build_object('error', 'code_taken');
  END IF;
  BEGIN
    IF p_tier IS NULL THEN
      INSERT INTO auth.location_player_tier (tier_id, location_id, name, code, is_active, created_at, created_by, created_by_name, updated_at, updated_by, updated_by_name, row_version)
      VALUES (v_id, p_location, v_name, v_code, true, v_now, v_actor, v_who, v_now, v_actor, v_who, 1);
      v_ver := 0;
    ELSE
      UPDATE auth.location_player_tier
         SET name = v_name, code = v_code, updated_at = v_now, updated_by = v_actor, updated_by_name = v_who, row_version = row_version + 1
       WHERE tier_id = p_tier;
    END IF;
  EXCEPTION WHEN unique_violation THEN
    RETURN jsonb_build_object('error', 'name_taken');
  END;
  RETURN jsonb_build_object('tier_id', v_id, 'row_version', v_ver + 1);
END
$fn$;

REVOKE ALL ON FUNCTION auth.save_location_player_tier(uuid, uuid, bigint, text, text, text) FROM PUBLIC;

-- Activate or deactivate a tier. Deactivate is the soft delete: the row and the fees that use it stay.
CREATE OR REPLACE FUNCTION auth.set_location_player_tier_active(
  p_location uuid,
  p_tier uuid,
  p_expected bigint,
  p_active boolean,
  p_actor_name text
) RETURNS jsonb
  LANGUAGE plpgsql
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  v_actor uuid := auth._request_user();
  v_who text := nullif(btrim(p_actor_name), '');
  v_ver bigint;
  o_active boolean;
BEGIN
  IF NOT auth._actor_edits_location(p_location) OR p_active IS NULL THEN
    RAISE EXCEPTION 'forbidden' USING ERRCODE = '42501';
  END IF;
  SELECT row_version, is_active INTO v_ver, o_active FROM auth.location_player_tier
   WHERE tier_id = p_tier AND location_id = p_location FOR UPDATE;
  IF v_ver IS NULL THEN
    RETURN jsonb_build_object('error', 'not_found');
  END IF;
  IF v_ver <> p_expected THEN
    RETURN jsonb_build_object('error', 'stale', 'row_version', v_ver);
  END IF;
  IF o_active = p_active THEN
    RETURN jsonb_build_object('row_version', v_ver);
  END IF;
  UPDATE auth.location_player_tier
     SET is_active = p_active, updated_at = clock_timestamp(), updated_by = v_actor, updated_by_name = v_who, row_version = row_version + 1
   WHERE tier_id = p_tier;
  RETURN jsonb_build_object('row_version', v_ver + 1);
END
$fn$;

REVOKE ALL ON FUNCTION auth.set_location_player_tier_active(uuid, uuid, bigint, boolean, text) FROM PUBLIC;

-- The fee that clashes with a range, or NULL. Two fees clash when they are for the same transaction type,
-- tier, terminal type and effective-from date, both active and not deleted, and their amount ranges meet.
CREATE OR REPLACE FUNCTION auth._location_fee_clash(
  p_location uuid,
  p_except uuid,
  p_type uuid,
  p_tier uuid,
  p_terminal uuid,
  p_effective date,
  p_from numeric,
  p_to numeric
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
     AND (p_except IS NULL OR f.fee_id <> p_except)
     AND f.transaction_type_id = p_type
     AND f.tier_id IS NOT DISTINCT FROM p_tier
     AND f.terminal_type_id IS NOT DISTINCT FROM p_terminal
     AND f.effective_from = p_effective
     AND (p_to IS NULL OR f.amount_from <= p_to)
     AND (f.amount_to IS NULL OR p_from <= f.amount_to)
   ORDER BY f.amount_from
   LIMIT 1
$fn$;

REVOKE ALL ON FUNCTION auth._location_fee_clash(uuid, uuid, uuid, uuid, uuid, date, numeric, numeric) FROM PUBLIC;

-- A location's fees, with the choices the form offers: the transaction types and terminal types the
-- location supports, and its active tiers. Deleted fees are not returned.
CREATE OR REPLACE FUNCTION auth.get_location_fees(p_location uuid) RETURNS jsonb
  LANGUAGE plpgsql
  STABLE
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  v_fees jsonb;
  v_types jsonb;
  v_tiers jsonb;
  v_terminals jsonb;
  v_today date;
BEGIN
  IF NOT auth._actor_views_location(p_location) THEN
    RAISE EXCEPTION 'forbidden' USING ERRCODE = '42501';
  END IF;
  -- Today on the location's own calendar; UTC when its time zone is not one the database knows.
  SELECT (now() AT TIME ZONE coalesce(
           (SELECT z.name FROM pg_catalog.pg_timezone_names z WHERE z.name = l.time_zone), 'UTC'))::date
    INTO v_today
    FROM auth.location l
   WHERE l.location_id = p_location;
  SELECT coalesce(jsonb_agg(jsonb_build_object(
           'fee_id', f.fee_id,
           'transaction_type_id', f.transaction_type_id, 'transaction_type_name', tt.name,
           'tier_id', f.tier_id, 'tier_name', pt.name,
           'terminal_type_id', f.terminal_type_id, 'terminal_type_name', tm.name,
           'amount_from', f.amount_from, 'amount_to', f.amount_to,
           'base_fee', f.base_fee, 'fee_percent', f.fee_percent,
           'min_fee', f.min_fee, 'max_fee', f.max_fee,
           'effective_from', to_char(f.effective_from, 'YYYY-MM-DD'),
           'is_active', f.is_active,
           'updated_at', to_char(f.updated_at AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS.US"Z"'),
           'updated_by_name', f.updated_by_name,
           'row_version', f.row_version)
         ORDER BY lower(tt.name), lower(coalesce(pt.name, '')), lower(coalesce(tm.name, '')), f.effective_from DESC, f.amount_from), '[]'::jsonb)
    INTO v_fees
    FROM auth.location_fee f
    JOIN auth.transaction_type tt ON tt.value_id = f.transaction_type_id
    LEFT JOIN auth.location_player_tier pt ON pt.tier_id = f.tier_id
    LEFT JOIN auth.terminal_type tm ON tm.value_id = f.terminal_type_id
   WHERE f.location_id = p_location AND NOT f.is_deleted;

  SELECT coalesce(jsonb_agg(jsonb_build_object('value_id', m.value_id, 'name', m.name) ORDER BY lower(m.name)), '[]'::jsonb)
    INTO v_types
    FROM auth.transaction_type m
    JOIN auth.location_transaction_type s ON s.value_id = m.value_id AND s.location_id = p_location AND s.is_selected
   WHERE m.is_active;
  SELECT coalesce(jsonb_agg(jsonb_build_object('value_id', m.value_id, 'name', m.name) ORDER BY lower(m.name)), '[]'::jsonb)
    INTO v_terminals
    FROM auth.terminal_type m
    JOIN auth.location_terminal_type s ON s.value_id = m.value_id AND s.location_id = p_location AND s.is_selected
   WHERE m.is_active;
  SELECT coalesce(jsonb_agg(jsonb_build_object('tier_id', t.tier_id, 'name', t.name) ORDER BY lower(t.name)), '[]'::jsonb)
    INTO v_tiers
    FROM auth.location_player_tier t
   WHERE t.location_id = p_location AND t.is_active;

  RETURN jsonb_build_object('fees', v_fees, 'transaction_types', v_types, 'tiers', v_tiers, 'terminal_types', v_terminals,
                            'today', to_char(coalesce(v_today, (now() AT TIME ZONE 'UTC')::date), 'YYYY-MM-DD'));
END
$fn$;

REVOKE ALL ON FUNCTION auth.get_location_fees(uuid) FROM PUBLIC;

-- Add a fee (p_fee NULL) or change one. p_body holds transaction_type_id, tier_id, terminal_type_id,
-- amount_from, amount_to, base_fee, fee_percent, min_fee, max_fee and effective_from; the API has
-- already checked their shape. Returns {"fee_id", "row_version"} or
-- {"error": "not_found" | "stale" | "unknown_type" | "unknown_tier" | "unknown_terminal" | "past_date" | "overlap"}.
-- A choice must be one the form offers, unless the fee already had it. Everything is checked before the write.
-- The effective-from date may not be before today on the location's calendar: not on a new fee, and not
-- when a change moves it. A fee that already took effect keeps its date while its other values change.
CREATE OR REPLACE FUNCTION auth.save_location_fee(
  p_location uuid,
  p_fee uuid,
  p_expected bigint,
  p_body jsonb,
  p_actor_name text
) RETURNS jsonb
  LANGUAGE plpgsql
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  v_actor uuid := auth._request_user();
  v_who text := nullif(btrim(p_actor_name), '');
  v_now timestamptz := clock_timestamp();
  v_id uuid := coalesce(p_fee, gen_random_uuid());
  v_type uuid := (p_body ->> 'transaction_type_id')::uuid;
  v_tier uuid := (p_body ->> 'tier_id')::uuid;
  v_term uuid := (p_body ->> 'terminal_type_id')::uuid;
  v_from numeric(12,2) := (p_body ->> 'amount_from')::numeric;
  v_to numeric(12,2) := (p_body ->> 'amount_to')::numeric;
  v_base numeric(12,2) := (p_body ->> 'base_fee')::numeric;
  v_pct numeric(6,3) := (p_body ->> 'fee_percent')::numeric;
  v_min numeric(12,2) := (p_body ->> 'min_fee')::numeric;
  v_max numeric(12,2) := (p_body ->> 'max_fee')::numeric;
  v_eff date := (p_body ->> 'effective_from')::date;
  v_ver bigint := 0;
  o_type uuid;
  o_tier uuid;
  o_term uuid;
  o_active boolean := true;
  o_eff date;
  v_today date;
  v_clash uuid;
BEGIN
  IF NOT auth._actor_edits_location(p_location) THEN
    RAISE EXCEPTION 'forbidden' USING ERRCODE = '42501';
  END IF;
  IF v_type IS NULL OR v_from IS NULL OR v_base IS NULL OR v_pct IS NULL OR v_eff IS NULL THEN
    RAISE EXCEPTION 'fee_body' USING ERRCODE = '22023';
  END IF;

  -- One fee change at a time per location, so two saves cannot both pass the overlap check.
  PERFORM pg_advisory_xact_lock(hashtextextended('location_fee:' || p_location::text, 0));
  IF p_fee IS NOT NULL THEN
    SELECT row_version, transaction_type_id, tier_id, terminal_type_id, is_active, effective_from
      INTO v_ver, o_type, o_tier, o_term, o_active, o_eff
      FROM auth.location_fee
     WHERE fee_id = p_fee AND location_id = p_location AND NOT is_deleted FOR UPDATE;
    IF NOT FOUND THEN
      RETURN jsonb_build_object('error', 'not_found');
    END IF;
    IF v_ver <> p_expected THEN
      RETURN jsonb_build_object('error', 'stale', 'row_version', v_ver);
    END IF;
  END IF;

  IF NOT (p_fee IS NOT NULL AND o_type = v_type) AND NOT EXISTS (
    SELECT 1 FROM auth.transaction_type m
      JOIN auth.location_transaction_type s ON s.value_id = m.value_id AND s.location_id = p_location AND s.is_selected
     WHERE m.value_id = v_type AND m.is_active) THEN
    RETURN jsonb_build_object('error', 'unknown_type');
  END IF;
  IF v_tier IS NOT NULL AND NOT (p_fee IS NOT NULL AND o_tier IS NOT DISTINCT FROM v_tier) AND NOT EXISTS (
    SELECT 1 FROM auth.location_player_tier t
     WHERE t.tier_id = v_tier AND t.location_id = p_location AND t.is_active) THEN
    RETURN jsonb_build_object('error', 'unknown_tier');
  END IF;
  IF v_term IS NOT NULL AND NOT (p_fee IS NOT NULL AND o_term IS NOT DISTINCT FROM v_term) AND NOT EXISTS (
    SELECT 1 FROM auth.terminal_type m
      JOIN auth.location_terminal_type s ON s.value_id = m.value_id AND s.location_id = p_location AND s.is_selected
     WHERE m.value_id = v_term AND m.is_active) THEN
    RETURN jsonb_build_object('error', 'unknown_terminal');
  END IF;

  -- Today on the location's own calendar; UTC when its time zone is not one the database knows.
  SELECT (now() AT TIME ZONE coalesce(
           (SELECT z.name FROM pg_catalog.pg_timezone_names z WHERE z.name = l.time_zone), 'UTC'))::date
    INTO v_today
    FROM auth.location l
   WHERE l.location_id = p_location;
  IF v_eff IS DISTINCT FROM o_eff AND v_eff < coalesce(v_today, (now() AT TIME ZONE 'UTC')::date) THEN
    RETURN jsonb_build_object('error', 'past_date');
  END IF;

  -- An inactive fee may overlap; it is checked when it is activated.
  IF o_active THEN
    v_clash := auth._location_fee_clash(p_location, p_fee, v_type, v_tier, v_term, v_eff, v_from, v_to);
    IF v_clash IS NOT NULL THEN
      RETURN jsonb_build_object('error', 'overlap', 'fee_id', v_clash);
    END IF;
  END IF;

  IF p_fee IS NULL THEN
    INSERT INTO auth.location_fee (
      fee_id, location_id, transaction_type_id, tier_id, terminal_type_id, amount_from, amount_to,
      base_fee, fee_percent, min_fee, max_fee, effective_from, is_active, is_deleted,
      created_at, created_by, created_by_name, updated_at, updated_by, updated_by_name, row_version)
    VALUES (
      v_id, p_location, v_type, v_tier, v_term, v_from, v_to,
      v_base, v_pct, v_min, v_max, v_eff, true, false,
      v_now, v_actor, v_who, v_now, v_actor, v_who, 1);
  ELSE
    UPDATE auth.location_fee
       SET transaction_type_id = v_type, tier_id = v_tier, terminal_type_id = v_term,
           amount_from = v_from, amount_to = v_to, base_fee = v_base, fee_percent = v_pct,
           min_fee = v_min, max_fee = v_max, effective_from = v_eff,
           updated_at = v_now, updated_by = v_actor, updated_by_name = v_who, row_version = row_version + 1
     WHERE fee_id = p_fee;
  END IF;
  RETURN jsonb_build_object('fee_id', v_id, 'row_version', v_ver + 1);
END
$fn$;

REVOKE ALL ON FUNCTION auth.save_location_fee(uuid, uuid, bigint, jsonb, text) FROM PUBLIC;

-- Activate, deactivate or delete a fee. p_action is 'activate', 'deactivate' or 'delete'.
-- Delete is a soft delete: the row stays with is_deleted set, and no screen shows it again.
-- Returns {"row_version": n} or {"error": "not_found" | "stale" | "overlap"}.
CREATE OR REPLACE FUNCTION auth.set_location_fee_state(
  p_location uuid,
  p_fee uuid,
  p_expected bigint,
  p_action text,
  p_actor_name text
) RETURNS jsonb
  LANGUAGE plpgsql
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  v_actor uuid := auth._request_user();
  v_who text := nullif(btrim(p_actor_name), '');
  f auth.location_fee%ROWTYPE;
  v_clash uuid;
BEGIN
  IF NOT auth._actor_edits_location(p_location) THEN
    RAISE EXCEPTION 'forbidden' USING ERRCODE = '42501';
  END IF;
  IF p_action IS NULL OR p_action NOT IN ('activate', 'deactivate', 'delete') THEN
    RAISE EXCEPTION 'fee_action' USING ERRCODE = '22023';
  END IF;
  PERFORM pg_advisory_xact_lock(hashtextextended('location_fee:' || p_location::text, 0));
  SELECT * INTO f FROM auth.location_fee
   WHERE fee_id = p_fee AND location_id = p_location AND NOT is_deleted FOR UPDATE;
  IF NOT FOUND THEN
    RETURN jsonb_build_object('error', 'not_found');
  END IF;
  IF f.row_version <> p_expected THEN
    RETURN jsonb_build_object('error', 'stale', 'row_version', f.row_version);
  END IF;
  IF (p_action = 'activate' AND f.is_active) OR (p_action = 'deactivate' AND NOT f.is_active) THEN
    RETURN jsonb_build_object('row_version', f.row_version);
  END IF;
  IF p_action = 'activate' THEN
    v_clash := auth._location_fee_clash(p_location, p_fee, f.transaction_type_id, f.tier_id, f.terminal_type_id, f.effective_from, f.amount_from, f.amount_to);
    IF v_clash IS NOT NULL THEN
      RETURN jsonb_build_object('error', 'overlap', 'fee_id', v_clash);
    END IF;
  END IF;
  UPDATE auth.location_fee
     SET is_active = CASE p_action WHEN 'activate' THEN true WHEN 'deactivate' THEN false ELSE is_active END,
         is_deleted = (p_action = 'delete'),
         updated_at = clock_timestamp(), updated_by = v_actor, updated_by_name = v_who, row_version = row_version + 1
   WHERE fee_id = p_fee;
  RETURN jsonb_build_object('row_version', f.row_version + 1);
END
$fn$;

REVOKE ALL ON FUNCTION auth.set_location_fee_state(uuid, uuid, bigint, text, text) FROM PUBLIC;

-- Ownership moves to <db>_auth_definer in db/kit/definer-owner.sql (owner may not SET ROLE
-- during migrations.sql). Grants and definer policies here when the roles are present.
-- No DELETE is granted to anyone: nothing in these tables is ever removed.
DO $gr$
DECLARE
  a text := current_database() || '_admin_api';
  r text := current_database() || '_auth_definer';
  t text;
BEGIN
  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = a) THEN
    FOREACH t IN ARRAY ARRAY['terminal_type', 'location_terminal_type', 'location_player_tier', 'location_fee'] LOOP
      EXECUTE format('REVOKE ALL ON TABLE auth.%I FROM %I', t, a);
    END LOOP;
    EXECUTE format(
      'GRANT EXECUTE ON FUNCTION auth.list_location_player_tiers(uuid), auth.save_location_player_tier(uuid, uuid, bigint, text, text, text), auth.set_location_player_tier_active(uuid, uuid, bigint, boolean, text), auth.get_location_fees(uuid), auth.save_location_fee(uuid, uuid, bigint, jsonb, text), auth.set_location_fee_state(uuid, uuid, bigint, text, text) TO %I',
      a);
  END IF;
  IF EXISTS (
    SELECT 1 FROM pg_roles
     WHERE rolname = r AND NOT rolcanlogin AND NOT rolsuper AND NOT rolbypassrls
  ) THEN
    FOREACH t IN ARRAY ARRAY['terminal_type', 'location_terminal_type', 'location_player_tier', 'location_fee'] LOOP
      EXECUTE format('GRANT SELECT, INSERT, UPDATE ON auth.%I TO %I', t, r);
      EXECUTE format('DROP POLICY IF EXISTS %I ON auth.%I', t || '_definer_select', t);
      EXECUTE format('DROP POLICY IF EXISTS %I ON auth.%I', t || '_definer_insert', t);
      EXECUTE format('DROP POLICY IF EXISTS %I ON auth.%I', t || '_definer_update', t);
      EXECUTE format('CREATE POLICY %I ON auth.%I FOR SELECT TO %I USING (true)', t || '_definer_select', t, r);
      EXECUTE format('CREATE POLICY %I ON auth.%I FOR INSERT TO %I WITH CHECK (true)', t || '_definer_insert', t, r);
      EXECUTE format('CREATE POLICY %I ON auth.%I FOR UPDATE TO %I USING (true) WITH CHECK (true)', t || '_definer_update', t, r);
    END LOOP;
  END IF;
END
$gr$;
