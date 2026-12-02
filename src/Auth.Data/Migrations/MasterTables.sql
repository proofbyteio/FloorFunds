-- Master tables (owner request 2026-12-01; no DEC numbers yet).
-- Four simple lists a Super Admin maintains: transaction types, check types, card types, ID types.
-- Each value has a name, an optional short code, an optional description and a status.
-- Nothing is ever deleted: a value that is no longer wanted is made inactive (soft delete).
-- Under a location, the supported values of each list are selected (auth.location_<list>);
-- unselecting keeps the row and clears is_selected.
-- These are separate from the catalog schema, which is not used by these screens.
-- Access: every admin role reads the lists; only a Super Admin writes them. A location's selection
-- is read by whoever may see the location and written by Super Admin and the partner's Partner Admin.
-- admin_api gets no table grants; it reads and writes through the definer functions.

-- Transaction Types
CREATE TABLE IF NOT EXISTS auth.transaction_type (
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
  CONSTRAINT transaction_type_pkey PRIMARY KEY (value_id),
  CONSTRAINT transaction_type_name CHECK (char_length(name) BETWEEN 1 AND 100 AND name = btrim(name) AND name !~ '[[:cntrl:]]'),
  CONSTRAINT transaction_type_code CHECK (code IS NULL OR code ~ '^[A-Za-z0-9_-]{1,20}$'),
  CONSTRAINT transaction_type_description CHECK (
    description IS NULL OR (char_length(description) BETWEEN 1 AND 500 AND description = btrim(description))),
  CONSTRAINT transaction_type_row_version CHECK (row_version >= 1)
);
CREATE UNIQUE INDEX IF NOT EXISTS transaction_type_name_uq ON auth.transaction_type (lower(name));
CREATE UNIQUE INDEX IF NOT EXISTS transaction_type_code_uq ON auth.transaction_type (lower(code)) WHERE code IS NOT NULL;

CREATE TABLE IF NOT EXISTS auth.location_transaction_type (
  location_id     uuid        NOT NULL,
  value_id        uuid        NOT NULL,
  is_selected     boolean     NOT NULL DEFAULT true,
  created_at      timestamptz NOT NULL,
  created_by      uuid        NOT NULL,
  created_by_name text        NULL,
  updated_at      timestamptz NOT NULL,
  updated_by      uuid        NOT NULL,
  updated_by_name text        NULL,
  CONSTRAINT location_transaction_type_pkey PRIMARY KEY (location_id, value_id),
  CONSTRAINT location_transaction_type_location_fk FOREIGN KEY (location_id) REFERENCES auth.location (location_id) ON DELETE RESTRICT,
  CONSTRAINT location_transaction_type_value_fk FOREIGN KEY (value_id) REFERENCES auth.transaction_type (value_id) ON DELETE RESTRICT
);

ALTER TABLE auth.transaction_type ENABLE ROW LEVEL SECURITY;
ALTER TABLE auth.transaction_type FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS transaction_type_owner ON auth.transaction_type;
CREATE POLICY transaction_type_owner ON auth.transaction_type FOR ALL TO CURRENT_USER USING (true) WITH CHECK (true);
ALTER TABLE auth.location_transaction_type ENABLE ROW LEVEL SECURITY;
ALTER TABLE auth.location_transaction_type FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS location_transaction_type_owner ON auth.location_transaction_type;
CREATE POLICY location_transaction_type_owner ON auth.location_transaction_type FOR ALL TO CURRENT_USER USING (true) WITH CHECK (true);

-- Check Types
CREATE TABLE IF NOT EXISTS auth.check_type (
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
  CONSTRAINT check_type_pkey PRIMARY KEY (value_id),
  CONSTRAINT check_type_name CHECK (char_length(name) BETWEEN 1 AND 100 AND name = btrim(name) AND name !~ '[[:cntrl:]]'),
  CONSTRAINT check_type_code CHECK (code IS NULL OR code ~ '^[A-Za-z0-9_-]{1,20}$'),
  CONSTRAINT check_type_description CHECK (
    description IS NULL OR (char_length(description) BETWEEN 1 AND 500 AND description = btrim(description))),
  CONSTRAINT check_type_row_version CHECK (row_version >= 1)
);
CREATE UNIQUE INDEX IF NOT EXISTS check_type_name_uq ON auth.check_type (lower(name));
CREATE UNIQUE INDEX IF NOT EXISTS check_type_code_uq ON auth.check_type (lower(code)) WHERE code IS NOT NULL;

CREATE TABLE IF NOT EXISTS auth.location_check_type (
  location_id     uuid        NOT NULL,
  value_id        uuid        NOT NULL,
  is_selected     boolean     NOT NULL DEFAULT true,
  created_at      timestamptz NOT NULL,
  created_by      uuid        NOT NULL,
  created_by_name text        NULL,
  updated_at      timestamptz NOT NULL,
  updated_by      uuid        NOT NULL,
  updated_by_name text        NULL,
  CONSTRAINT location_check_type_pkey PRIMARY KEY (location_id, value_id),
  CONSTRAINT location_check_type_location_fk FOREIGN KEY (location_id) REFERENCES auth.location (location_id) ON DELETE RESTRICT,
  CONSTRAINT location_check_type_value_fk FOREIGN KEY (value_id) REFERENCES auth.check_type (value_id) ON DELETE RESTRICT
);

ALTER TABLE auth.check_type ENABLE ROW LEVEL SECURITY;
ALTER TABLE auth.check_type FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS check_type_owner ON auth.check_type;
CREATE POLICY check_type_owner ON auth.check_type FOR ALL TO CURRENT_USER USING (true) WITH CHECK (true);
ALTER TABLE auth.location_check_type ENABLE ROW LEVEL SECURITY;
ALTER TABLE auth.location_check_type FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS location_check_type_owner ON auth.location_check_type;
CREATE POLICY location_check_type_owner ON auth.location_check_type FOR ALL TO CURRENT_USER USING (true) WITH CHECK (true);

-- Card Types
CREATE TABLE IF NOT EXISTS auth.card_type (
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
  CONSTRAINT card_type_pkey PRIMARY KEY (value_id),
  CONSTRAINT card_type_name CHECK (char_length(name) BETWEEN 1 AND 100 AND name = btrim(name) AND name !~ '[[:cntrl:]]'),
  CONSTRAINT card_type_code CHECK (code IS NULL OR code ~ '^[A-Za-z0-9_-]{1,20}$'),
  CONSTRAINT card_type_description CHECK (
    description IS NULL OR (char_length(description) BETWEEN 1 AND 500 AND description = btrim(description))),
  CONSTRAINT card_type_row_version CHECK (row_version >= 1)
);
CREATE UNIQUE INDEX IF NOT EXISTS card_type_name_uq ON auth.card_type (lower(name));
CREATE UNIQUE INDEX IF NOT EXISTS card_type_code_uq ON auth.card_type (lower(code)) WHERE code IS NOT NULL;

CREATE TABLE IF NOT EXISTS auth.location_card_type (
  location_id     uuid        NOT NULL,
  value_id        uuid        NOT NULL,
  is_selected     boolean     NOT NULL DEFAULT true,
  created_at      timestamptz NOT NULL,
  created_by      uuid        NOT NULL,
  created_by_name text        NULL,
  updated_at      timestamptz NOT NULL,
  updated_by      uuid        NOT NULL,
  updated_by_name text        NULL,
  CONSTRAINT location_card_type_pkey PRIMARY KEY (location_id, value_id),
  CONSTRAINT location_card_type_location_fk FOREIGN KEY (location_id) REFERENCES auth.location (location_id) ON DELETE RESTRICT,
  CONSTRAINT location_card_type_value_fk FOREIGN KEY (value_id) REFERENCES auth.card_type (value_id) ON DELETE RESTRICT
);

ALTER TABLE auth.card_type ENABLE ROW LEVEL SECURITY;
ALTER TABLE auth.card_type FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS card_type_owner ON auth.card_type;
CREATE POLICY card_type_owner ON auth.card_type FOR ALL TO CURRENT_USER USING (true) WITH CHECK (true);
ALTER TABLE auth.location_card_type ENABLE ROW LEVEL SECURITY;
ALTER TABLE auth.location_card_type FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS location_card_type_owner ON auth.location_card_type;
CREATE POLICY location_card_type_owner ON auth.location_card_type FOR ALL TO CURRENT_USER USING (true) WITH CHECK (true);

-- ID Types
CREATE TABLE IF NOT EXISTS auth.id_type (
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
  CONSTRAINT id_type_pkey PRIMARY KEY (value_id),
  CONSTRAINT id_type_name CHECK (char_length(name) BETWEEN 1 AND 100 AND name = btrim(name) AND name !~ '[[:cntrl:]]'),
  CONSTRAINT id_type_code CHECK (code IS NULL OR code ~ '^[A-Za-z0-9_-]{1,20}$'),
  CONSTRAINT id_type_description CHECK (
    description IS NULL OR (char_length(description) BETWEEN 1 AND 500 AND description = btrim(description))),
  CONSTRAINT id_type_row_version CHECK (row_version >= 1)
);
CREATE UNIQUE INDEX IF NOT EXISTS id_type_name_uq ON auth.id_type (lower(name));
CREATE UNIQUE INDEX IF NOT EXISTS id_type_code_uq ON auth.id_type (lower(code)) WHERE code IS NOT NULL;

CREATE TABLE IF NOT EXISTS auth.location_id_type (
  location_id     uuid        NOT NULL,
  value_id        uuid        NOT NULL,
  is_selected     boolean     NOT NULL DEFAULT true,
  created_at      timestamptz NOT NULL,
  created_by      uuid        NOT NULL,
  created_by_name text        NULL,
  updated_at      timestamptz NOT NULL,
  updated_by      uuid        NOT NULL,
  updated_by_name text        NULL,
  CONSTRAINT location_id_type_pkey PRIMARY KEY (location_id, value_id),
  CONSTRAINT location_id_type_location_fk FOREIGN KEY (location_id) REFERENCES auth.location (location_id) ON DELETE RESTRICT,
  CONSTRAINT location_id_type_value_fk FOREIGN KEY (value_id) REFERENCES auth.id_type (value_id) ON DELETE RESTRICT
);

ALTER TABLE auth.id_type ENABLE ROW LEVEL SECURITY;
ALTER TABLE auth.id_type FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS id_type_owner ON auth.id_type;
CREATE POLICY id_type_owner ON auth.id_type FOR ALL TO CURRENT_USER USING (true) WITH CHECK (true);
ALTER TABLE auth.location_id_type ENABLE ROW LEVEL SECURITY;
ALTER TABLE auth.location_id_type FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS location_id_type_owner ON auth.location_id_type;
CREATE POLICY location_id_type_owner ON auth.location_id_type FOR ALL TO CURRENT_USER USING (true) WITH CHECK (true);

-- Starting values (owner list, 2026-12-01). Added once; a Super Admin may rename or deactivate them.
-- created_by is NULL for these: no person added them.
INSERT INTO auth.transaction_type (value_id, name, code, created_at, created_by_name, updated_at, updated_by_name) VALUES
  (gen_random_uuid(), 'Check', NULL, now(), 'System', now(), 'System'),
  (gen_random_uuid(), 'Credit', NULL, now(), 'System', now(), 'System'),
  (gen_random_uuid(), 'Debit', NULL, now(), 'System', now(), 'System'),
  (gen_random_uuid(), 'ATM', NULL, now(), 'System', now(), 'System')
ON CONFLICT DO NOTHING;
INSERT INTO auth.check_type (value_id, name, code, created_at, created_by_name, updated_at, updated_by_name) VALUES
  (gen_random_uuid(), 'Personal', NULL, now(), 'System', now(), 'System'),
  (gen_random_uuid(), 'Payroll', NULL, now(), 'System', now(), 'System')
ON CONFLICT DO NOTHING;
INSERT INTO auth.card_type (value_id, name, code, created_at, created_by_name, updated_at, updated_by_name) VALUES
  (gen_random_uuid(), 'Visa', NULL, now(), 'System', now(), 'System'),
  (gen_random_uuid(), 'Mastercard', NULL, now(), 'System', now(), 'System'),
  (gen_random_uuid(), 'American Express', 'AMEX', now(), 'System', now(), 'System'),
  (gen_random_uuid(), 'UnionPay', NULL, now(), 'System', now(), 'System')
ON CONFLICT DO NOTHING;
INSERT INTO auth.id_type (value_id, name, code, created_at, created_by_name, updated_at, updated_by_name) VALUES
  (gen_random_uuid(), 'Driver''s License', 'DL', now(), 'System', now(), 'System'),
  (gen_random_uuid(), 'State ID', NULL, now(), 'System', now(), 'System'),
  (gen_random_uuid(), 'Passport', NULL, now(), 'System', now(), 'System'),
  (gen_random_uuid(), 'Government ID', NULL, now(), 'System', now(), 'System')
ON CONFLICT DO NOTHING;

-- The table for a list name, or NULL when the name is not one of the four. Every dynamic statement
-- below takes its table name from here, never from the caller's text.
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
  END
$fn$;

REVOKE ALL ON FUNCTION auth._master_table(text) FROM PUBLIC;

-- Read one list, by name. Any signed-in admin; the API decides which roles reach it.
CREATE OR REPLACE FUNCTION auth.list_master_values(p_kind text) RETURNS jsonb
  LANGUAGE plpgsql
  STABLE
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  t text := auth._master_table(p_kind);
  v jsonb;
BEGIN
  IF auth._request_user() IS NULL THEN
    RAISE EXCEPTION 'forbidden' USING ERRCODE = '42501';
  END IF;
  IF t IS NULL THEN
    RAISE EXCEPTION 'master_kind' USING ERRCODE = '22023';
  END IF;
  EXECUTE format($q$
    SELECT coalesce(jsonb_agg(jsonb_build_object(
             'value_id', m.value_id, 'name', m.name, 'code', m.code, 'description', m.description,
             'is_active', m.is_active,
             'created_at', to_char(m.created_at AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS.US"Z"'),
             'created_by_name', m.created_by_name,
             'updated_at', to_char(m.updated_at AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS.US"Z"'),
             'updated_by_name', m.updated_by_name,
             'row_version', m.row_version)
           ORDER BY lower(m.name)), '[]'::jsonb)
      FROM auth.%I m$q$, t)
    INTO v;
  RETURN v;
END
$fn$;

REVOKE ALL ON FUNCTION auth.list_master_values(text) FROM PUBLIC;

-- Add a value. Super Admin only. Returns {"value_id": ...} or {"error": "name_taken" | "code_taken"}.
CREATE OR REPLACE FUNCTION auth.add_master_value(
  p_kind text,
  p_name text,
  p_code text,
  p_description text,
  p_actor_name text
) RETURNS jsonb
  LANGUAGE plpgsql
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  t text := auth._master_table(p_kind);
  v_actor uuid := auth._request_user();
  v_who text := nullif(btrim(p_actor_name), '');
  v_now timestamptz := clock_timestamp();
  v_id uuid := gen_random_uuid();
  v_name text := btrim(p_name);
  v_code text := nullif(btrim(p_code), '');
  v_desc text := nullif(btrim(p_description), '');
  v_hit boolean;
BEGIN
  IF v_actor IS NULL OR NOT auth.actor_is_global() THEN
    RAISE EXCEPTION 'forbidden' USING ERRCODE = '42501';
  END IF;
  IF t IS NULL THEN
    RAISE EXCEPTION 'master_kind' USING ERRCODE = '22023';
  END IF;
  EXECUTE format('SELECT EXISTS (SELECT 1 FROM auth.%I WHERE lower(name) = lower($1))', t) INTO v_hit USING v_name;
  IF v_hit THEN
    RETURN jsonb_build_object('error', 'name_taken');
  END IF;
  IF v_code IS NOT NULL THEN
    EXECUTE format('SELECT EXISTS (SELECT 1 FROM auth.%I WHERE lower(code) = lower($1))', t) INTO v_hit USING v_code;
    IF v_hit THEN
      RETURN jsonb_build_object('error', 'code_taken');
    END IF;
  END IF;
  BEGIN
    EXECUTE format(
      'INSERT INTO auth.%I (value_id, name, code, description, is_active, created_at, created_by, created_by_name, updated_at, updated_by, updated_by_name, row_version)
       VALUES ($1, $2, $3, $4, true, $5, $6, $7, $5, $6, $7, 1)', t)
      USING v_id, v_name, v_code, v_desc, v_now, v_actor, v_who;
  EXCEPTION WHEN unique_violation THEN
    -- Two people added the same value at the same moment.
    RETURN jsonb_build_object('error', 'name_taken');
  END;
  RETURN jsonb_build_object('value_id', v_id);
END
$fn$;

REVOKE ALL ON FUNCTION auth.add_master_value(text, text, text, text, text) FROM PUBLIC;

-- Change a value's name, code or description. Super Admin only.
-- Returns {"row_version": n} or {"error": "not_found" | "stale" | "name_taken" | "code_taken"}.
-- A save that changes nothing writes nothing.
CREATE OR REPLACE FUNCTION auth.update_master_value(
  p_kind text,
  p_value uuid,
  p_expected bigint,
  p_name text,
  p_code text,
  p_description text,
  p_actor_name text
) RETURNS jsonb
  LANGUAGE plpgsql
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  t text := auth._master_table(p_kind);
  v_actor uuid := auth._request_user();
  v_who text := nullif(btrim(p_actor_name), '');
  v_now timestamptz := clock_timestamp();
  v_name text := btrim(p_name);
  v_code text := nullif(btrim(p_code), '');
  v_desc text := nullif(btrim(p_description), '');
  v_ver bigint;
  o_name text;
  o_code text;
  o_desc text;
  v_hit boolean;
BEGIN
  IF v_actor IS NULL OR NOT auth.actor_is_global() THEN
    RAISE EXCEPTION 'forbidden' USING ERRCODE = '42501';
  END IF;
  IF t IS NULL THEN
    RAISE EXCEPTION 'master_kind' USING ERRCODE = '22023';
  END IF;
  EXECUTE format('SELECT row_version, name, code, description FROM auth.%I WHERE value_id = $1 FOR UPDATE', t)
    INTO v_ver, o_name, o_code, o_desc USING p_value;
  IF v_ver IS NULL THEN
    RETURN jsonb_build_object('error', 'not_found');
  END IF;
  IF v_ver <> p_expected THEN
    RETURN jsonb_build_object('error', 'stale', 'row_version', v_ver);
  END IF;
  IF o_name = v_name AND o_code IS NOT DISTINCT FROM v_code AND o_desc IS NOT DISTINCT FROM v_desc THEN
    RETURN jsonb_build_object('row_version', v_ver);
  END IF;
  EXECUTE format('SELECT EXISTS (SELECT 1 FROM auth.%I WHERE lower(name) = lower($1) AND value_id <> $2)', t)
    INTO v_hit USING v_name, p_value;
  IF v_hit THEN
    RETURN jsonb_build_object('error', 'name_taken');
  END IF;
  IF v_code IS NOT NULL THEN
    EXECUTE format('SELECT EXISTS (SELECT 1 FROM auth.%I WHERE lower(code) = lower($1) AND value_id <> $2)', t)
      INTO v_hit USING v_code, p_value;
    IF v_hit THEN
      RETURN jsonb_build_object('error', 'code_taken');
    END IF;
  END IF;
  BEGIN
    EXECUTE format(
      'UPDATE auth.%I SET name = $2, code = $3, description = $4, updated_at = $5, updated_by = $6, updated_by_name = $7, row_version = row_version + 1
        WHERE value_id = $1', t)
      USING p_value, v_name, v_code, v_desc, v_now, v_actor, v_who;
  EXCEPTION WHEN unique_violation THEN
    RETURN jsonb_build_object('error', 'name_taken');
  END;
  RETURN jsonb_build_object('row_version', v_ver + 1);
END
$fn$;

REVOKE ALL ON FUNCTION auth.update_master_value(text, uuid, bigint, text, text, text, text) FROM PUBLIC;

-- Activate or deactivate a value. Super Admin only. Deactivate is the soft delete: the row stays.
-- Returns {"row_version": n} or {"error": "not_found" | "stale"}.
CREATE OR REPLACE FUNCTION auth.set_master_value_active(
  p_kind text,
  p_value uuid,
  p_expected bigint,
  p_active boolean,
  p_actor_name text
) RETURNS jsonb
  LANGUAGE plpgsql
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  t text := auth._master_table(p_kind);
  v_actor uuid := auth._request_user();
  v_who text := nullif(btrim(p_actor_name), '');
  v_now timestamptz := clock_timestamp();
  v_ver bigint;
  o_active boolean;
BEGIN
  IF v_actor IS NULL OR NOT auth.actor_is_global() THEN
    RAISE EXCEPTION 'forbidden' USING ERRCODE = '42501';
  END IF;
  IF t IS NULL OR p_active IS NULL THEN
    RAISE EXCEPTION 'master_kind' USING ERRCODE = '22023';
  END IF;
  EXECUTE format('SELECT row_version, is_active FROM auth.%I WHERE value_id = $1 FOR UPDATE', t)
    INTO v_ver, o_active USING p_value;
  IF v_ver IS NULL THEN
    RETURN jsonb_build_object('error', 'not_found');
  END IF;
  IF v_ver <> p_expected THEN
    RETURN jsonb_build_object('error', 'stale', 'row_version', v_ver);
  END IF;
  IF o_active = p_active THEN
    RETURN jsonb_build_object('row_version', v_ver);
  END IF;
  EXECUTE format(
    'UPDATE auth.%I SET is_active = $2, updated_at = $3, updated_by = $4, updated_by_name = $5, row_version = row_version + 1
      WHERE value_id = $1', t)
    USING p_value, p_active, v_now, v_actor, v_who;
  RETURN jsonb_build_object('row_version', v_ver + 1);
END
$fn$;

REVOKE ALL ON FUNCTION auth.set_master_value_active(text, uuid, bigint, boolean, text) FROM PUBLIC;

-- The version of a location's selection: the time of its latest change in microseconds, or 0 when
-- nothing has ever been selected. Used to refuse a save made from an out-of-date screen.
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
  FOREACH k IN ARRAY ARRAY['transaction_type', 'check_type', 'card_type', 'id_type'] LOOP
    EXECUTE format('SELECT max(updated_at) FROM auth.%I WHERE location_id = $1', 'location_' || k) INTO v_at USING p_location;
    IF v_at IS NOT NULL AND (v_max IS NULL OR v_at > v_max) THEN
      v_max := v_at;
    END IF;
  END LOOP;
  RETURN coalesce((extract(epoch FROM v_max) * 1000000)::bigint, 0);
END
$fn$;

REVOKE ALL ON FUNCTION auth._location_supported_version(uuid) FROM PUBLIC;

-- A location's supported values, per list. Each list holds its active values, plus any inactive value
-- the location still has selected, with "selected" on each. Same view scope as Location options.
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
  FOREACH k IN ARRAY ARRAY['transaction_type', 'check_type', 'card_type', 'id_type'] LOOP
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
    -- Who changed the selection last, across the four lists.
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

-- Save a location's selection. p_selected holds one array of value ids per list; all four lists must
-- be present, so a save can never silently clear one. Super Admin and the partner's Partner Admin only.
-- An inactive value cannot be newly selected; one already selected may stay or be unselected.
-- Returns {"row_version": n, "changed": n} or {"error": "stale" | "unknown_value" | "inactive_value", ...}.
-- Everything is checked before anything is written.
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
  FOREACH k IN ARRAY ARRAY['transaction_type', 'check_type', 'card_type', 'id_type'] LOOP
    IF jsonb_typeof(p_selected -> k) IS DISTINCT FROM 'array' THEN
      RAISE EXCEPTION 'supported_types_body' USING ERRCODE = '22023';
    END IF;
  END LOOP;

  -- One save at a time per location.
  PERFORM pg_advisory_xact_lock(hashtextextended('location_supported_types:' || p_location::text, 0));
  v_cur := auth._location_supported_version(p_location);
  IF v_cur <> p_expected THEN
    RETURN jsonb_build_object('error', 'stale', 'row_version', v_cur);
  END IF;

  FOREACH k IN ARRAY ARRAY['transaction_type', 'check_type', 'card_type', 'id_type'] LOOP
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

  FOREACH k IN ARRAY ARRAY['transaction_type', 'check_type', 'card_type', 'id_type'] LOOP
    ids := ARRAY(SELECT DISTINCT x::uuid FROM jsonb_array_elements_text(p_selected -> k) x);
    -- Unselect: the row stays (soft delete).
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

-- Ownership moves to <db>_auth_definer in db/kit/definer-owner.sql (owner may not SET ROLE
-- during migrations.sql). Grants and definer policies here when the roles are present.
-- No DELETE is granted to anyone: nothing in these tables is ever removed.
DO $gr$
DECLARE
  a text := current_database() || '_admin_api';
  r text := current_database() || '_auth_definer';
  k text;
  t text;
BEGIN
  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = a) THEN
    FOREACH k IN ARRAY ARRAY['transaction_type', 'check_type', 'card_type', 'id_type'] LOOP
      EXECUTE format('REVOKE ALL ON TABLE auth.%I, auth.%I FROM %I', k, 'location_' || k, a);
    END LOOP;
    EXECUTE format(
      'GRANT EXECUTE ON FUNCTION auth.list_master_values(text), auth.add_master_value(text, text, text, text, text), auth.update_master_value(text, uuid, bigint, text, text, text, text), auth.set_master_value_active(text, uuid, bigint, boolean, text), auth.get_location_supported_types(uuid), auth.save_location_supported_types(uuid, bigint, jsonb, text) TO %I',
      a);
  END IF;
  IF EXISTS (
    SELECT 1 FROM pg_roles
     WHERE rolname = r AND NOT rolcanlogin AND NOT rolsuper AND NOT rolbypassrls
  ) THEN
    EXECUTE format('GRANT SELECT ON auth.location, auth.admin_assignment TO %I', r);
    FOREACH k IN ARRAY ARRAY['transaction_type', 'check_type', 'card_type', 'id_type'] LOOP
      FOREACH t IN ARRAY ARRAY[k, 'location_' || k] LOOP
        EXECUTE format('GRANT SELECT, INSERT, UPDATE ON auth.%I TO %I', t, r);
        EXECUTE format('DROP POLICY IF EXISTS %I ON auth.%I', t || '_definer_select', t);
        EXECUTE format('DROP POLICY IF EXISTS %I ON auth.%I', t || '_definer_insert', t);
        EXECUTE format('DROP POLICY IF EXISTS %I ON auth.%I', t || '_definer_update', t);
        EXECUTE format('CREATE POLICY %I ON auth.%I FOR SELECT TO %I USING (true)', t || '_definer_select', t, r);
        EXECUTE format('CREATE POLICY %I ON auth.%I FOR INSERT TO %I WITH CHECK (true)', t || '_definer_insert', t, r);
        EXECUTE format('CREATE POLICY %I ON auth.%I FOR UPDATE TO %I USING (true) WITH CHECK (true)', t || '_definer_update', t, r);
      END LOOP;
    END LOOP;
  END IF;
END
$gr$;
