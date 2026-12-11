-- Terminals (owner request 2026-12-10; no DEC numbers yet).
--
-- A terminal is one device or cage window at a location: a name, an identifier that is unique across
-- the whole system, a terminal type, and the processor used for each service (credit, debit, check,
-- ATM) with the ids that processor issued for it. A terminal belongs to one location; its partner and
-- client are the location's, so they can never disagree.
-- Nothing is removed: a terminal that is no longer used is deactivated and can be activated again.
--
-- Processors are a new master list a Super Admin maintains (name, optional code and description),
-- read and written through the same functions as the other master lists. They are not selected per
-- location, so they are not one of auth._master_kinds().
--
-- Access: the Terminals row in Roles & permissions (screen key terminals).
--   View  see the location's terminals.
--   Edit  add, change, deactivate and activate.
--   Partner Admin and Client Admin start with Edit; every other role may hold View at most.
--   A Super Admin is not held to levels.

INSERT INTO auth.screen (screen_key, max_level, self_view, sort) VALUES
  ('terminals', 2, false, 70)
ON CONFLICT (screen_key) DO NOTHING;

INSERT INTO auth.role_permission (role_id, screen_key, level)
SELECT rp.role_id, 'terminals', CASE WHEN rp.role_id IN ('partner_admin', 'client_admin') THEN 2 ELSE 1 END
  FROM auth.role_permission rp
 WHERE rp.screen_key = 'locations' AND rp.level >= 1
ON CONFLICT (role_id, screen_key) DO NOTHING;

-- Only Partner Admin and Client Admin may hold more than View on Fees, Dynamic pricing and Terminals.
ALTER TABLE auth.role_permission DROP CONSTRAINT IF EXISTS role_permission_fees_edit_roles;
ALTER TABLE auth.role_permission
  ADD CONSTRAINT role_permission_fees_edit_roles CHECK (
    screen_key NOT IN ('fees', 'dynamic_pricing', 'terminals') OR level <= 1 OR role_id IN ('partner_admin', 'client_admin'));

-- Processors
CREATE TABLE IF NOT EXISTS auth.processor (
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
  CONSTRAINT processor_pkey PRIMARY KEY (value_id),
  CONSTRAINT processor_name CHECK (char_length(name) BETWEEN 1 AND 100 AND name = btrim(name) AND name !~ '[[:cntrl:]]'),
  CONSTRAINT processor_code CHECK (code IS NULL OR code ~ '^[A-Za-z0-9_-]{1,20}$'),
  CONSTRAINT processor_description CHECK (
    description IS NULL OR (char_length(description) BETWEEN 1 AND 500 AND description = btrim(description))),
  CONSTRAINT processor_row_version CHECK (row_version >= 1)
);
CREATE UNIQUE INDEX IF NOT EXISTS processor_name_uq ON auth.processor (lower(name));
CREATE UNIQUE INDEX IF NOT EXISTS processor_code_uq ON auth.processor (lower(code)) WHERE code IS NOT NULL;

ALTER TABLE auth.processor ENABLE ROW LEVEL SECURITY;
ALTER TABLE auth.processor FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS processor_owner ON auth.processor;
CREATE POLICY processor_owner ON auth.processor FOR ALL TO CURRENT_USER USING (true) WITH CHECK (true);

-- The table for a list name, or NULL when the name is not a master list. Processors are added;
-- auth._master_kinds() stays as it was, because processors are not selected per location.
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
    WHEN 'processor' THEN 'processor'
  END
$fn$;

REVOKE ALL ON FUNCTION auth._master_table(text) FROM PUBLIC;

-- Terminals, per location. The identifier is unique across every location, whatever its letter case.
CREATE TABLE IF NOT EXISTS auth.terminal (
  terminal_id         uuid        NOT NULL,
  location_id         uuid        NOT NULL,
  name                text        NOT NULL,
  terminal_identifier text        NOT NULL,
  terminal_type_id    uuid        NOT NULL,
  credit_processor_id uuid        NULL,
  credit_tid          text        NULL,
  credit_mid          text        NULL,
  debit_processor_id  uuid        NULL,
  debit_tid           text        NULL,
  debit_mid           text        NULL,
  check_processor_id  uuid        NULL,
  check_tid           text        NULL,
  check_mid           text        NULL,
  atm_processor_id    uuid        NULL,
  atm_tid             text        NULL,
  is_active           boolean     NOT NULL DEFAULT true,
  created_at          timestamptz NOT NULL,
  created_by          uuid        NOT NULL,
  created_by_name     text        NULL,
  updated_at          timestamptz NOT NULL,
  updated_by          uuid        NOT NULL,
  updated_by_name     text        NULL,
  row_version         bigint      NOT NULL DEFAULT 1,
  CONSTRAINT terminal_pkey PRIMARY KEY (terminal_id),
  CONSTRAINT terminal_location_fk FOREIGN KEY (location_id) REFERENCES auth.location (location_id) ON DELETE RESTRICT,
  CONSTRAINT terminal_type_fk FOREIGN KEY (terminal_type_id) REFERENCES auth.terminal_type (value_id) ON DELETE RESTRICT,
  CONSTRAINT terminal_credit_processor_fk FOREIGN KEY (credit_processor_id) REFERENCES auth.processor (value_id) ON DELETE RESTRICT,
  CONSTRAINT terminal_debit_processor_fk FOREIGN KEY (debit_processor_id) REFERENCES auth.processor (value_id) ON DELETE RESTRICT,
  CONSTRAINT terminal_check_processor_fk FOREIGN KEY (check_processor_id) REFERENCES auth.processor (value_id) ON DELETE RESTRICT,
  CONSTRAINT terminal_atm_processor_fk FOREIGN KEY (atm_processor_id) REFERENCES auth.processor (value_id) ON DELETE RESTRICT,
  CONSTRAINT terminal_name CHECK (char_length(name) BETWEEN 1 AND 100 AND name = btrim(name) AND name !~ '[[:cntrl:]]'),
  CONSTRAINT terminal_identifier_format CHECK (terminal_identifier ~ '^[A-Za-z0-9][A-Za-z0-9_-]{0,39}$'),
  CONSTRAINT terminal_processor_ids CHECK (
    (credit_tid IS NULL OR credit_tid ~ '^[A-Za-z0-9_-]{1,40}$')
    AND (credit_mid IS NULL OR credit_mid ~ '^[A-Za-z0-9_-]{1,40}$')
    AND (debit_tid IS NULL OR debit_tid ~ '^[A-Za-z0-9_-]{1,40}$')
    AND (debit_mid IS NULL OR debit_mid ~ '^[A-Za-z0-9_-]{1,40}$')
    AND (check_tid IS NULL OR check_tid ~ '^[A-Za-z0-9_-]{1,40}$')
    AND (check_mid IS NULL OR check_mid ~ '^[A-Za-z0-9_-]{1,40}$')
    AND (atm_tid IS NULL OR atm_tid ~ '^[A-Za-z0-9_-]{1,40}$')),
  -- An id a processor issued is kept only with that processor.
  CONSTRAINT terminal_ids_need_processor CHECK (
    (credit_processor_id IS NOT NULL OR (credit_tid IS NULL AND credit_mid IS NULL))
    AND (debit_processor_id IS NOT NULL OR (debit_tid IS NULL AND debit_mid IS NULL))
    AND (check_processor_id IS NOT NULL OR (check_tid IS NULL AND check_mid IS NULL))
    AND (atm_processor_id IS NOT NULL OR atm_tid IS NULL)),
  CONSTRAINT terminal_row_version CHECK (row_version >= 1)
);
CREATE UNIQUE INDEX IF NOT EXISTS terminal_identifier_uq ON auth.terminal (lower(terminal_identifier));
CREATE UNIQUE INDEX IF NOT EXISTS terminal_location_name_uq ON auth.terminal (location_id, lower(name));

ALTER TABLE auth.terminal ENABLE ROW LEVEL SECURITY;
ALTER TABLE auth.terminal FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS terminal_owner ON auth.terminal;
CREATE POLICY terminal_owner ON auth.terminal FOR ALL TO CURRENT_USER USING (true) WITH CHECK (true);

-- A location's terminals, with the choices the form offers: the terminal types the location supports
-- and the active processors. Same view scope as Location options.
CREATE OR REPLACE FUNCTION auth.get_location_terminals(p_location uuid) RETURNS jsonb
  LANGUAGE plpgsql
  STABLE
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  v_terminals jsonb;
  v_types jsonb;
  v_processors jsonb;
BEGIN
  IF NOT auth._actor_views_location(p_location) THEN
    RAISE EXCEPTION 'forbidden' USING ERRCODE = '42501';
  END IF;
  SELECT coalesce(jsonb_agg(jsonb_build_object(
           'terminal_id', t.terminal_id, 'name', t.name, 'terminal_identifier', t.terminal_identifier,
           'terminal_type_id', t.terminal_type_id, 'terminal_type_name', tt.name,
           'credit_processor_id', t.credit_processor_id, 'credit_processor_name', pc.name,
           'credit_tid', t.credit_tid, 'credit_mid', t.credit_mid,
           'debit_processor_id', t.debit_processor_id, 'debit_processor_name', pd.name,
           'debit_tid', t.debit_tid, 'debit_mid', t.debit_mid,
           'check_processor_id', t.check_processor_id, 'check_processor_name', pk.name,
           'check_tid', t.check_tid, 'check_mid', t.check_mid,
           'atm_processor_id', t.atm_processor_id, 'atm_processor_name', pa.name,
           'atm_tid', t.atm_tid,
           'is_active', t.is_active,
           'updated_at', to_char(t.updated_at AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS.US"Z"'),
           'updated_by_name', t.updated_by_name,
           'row_version', t.row_version)
         ORDER BY lower(t.name)), '[]'::jsonb)
    INTO v_terminals
    FROM auth.terminal t
    JOIN auth.terminal_type tt ON tt.value_id = t.terminal_type_id
    LEFT JOIN auth.processor pc ON pc.value_id = t.credit_processor_id
    LEFT JOIN auth.processor pd ON pd.value_id = t.debit_processor_id
    LEFT JOIN auth.processor pk ON pk.value_id = t.check_processor_id
    LEFT JOIN auth.processor pa ON pa.value_id = t.atm_processor_id
   WHERE t.location_id = p_location;

  SELECT coalesce(jsonb_agg(jsonb_build_object('value_id', m.value_id, 'name', m.name) ORDER BY lower(m.name)), '[]'::jsonb)
    INTO v_types
    FROM auth.terminal_type m
    JOIN auth.location_terminal_type s ON s.value_id = m.value_id AND s.location_id = p_location AND s.is_selected
   WHERE m.is_active;
  SELECT coalesce(jsonb_agg(jsonb_build_object('value_id', m.value_id, 'name', m.name) ORDER BY lower(m.name)), '[]'::jsonb)
    INTO v_processors
    FROM auth.processor m
   WHERE m.is_active;

  RETURN jsonb_build_object('terminals', v_terminals, 'terminal_types', v_types, 'processors', v_processors);
END
$fn$;

REVOKE ALL ON FUNCTION auth.get_location_terminals(uuid) FROM PUBLIC;

-- Add a terminal (p_terminal NULL) or change one. p_body holds name, terminal_identifier,
-- terminal_type_id, the four processor ids and the ids they issued; the API has already checked
-- their shape. A terminal type must be active and supported by the location, and a processor must be
-- active, unless the terminal already had that value (so an old terminal can still be renamed after
-- its type or processor was retired).
-- Returns {"terminal_id", "row_version"} or {"error": "not_found" | "stale" | "name_taken" |
-- "identifier_taken" | "unknown_terminal_type" | "unknown_processor", "field": ...}.
CREATE OR REPLACE FUNCTION auth.save_location_terminal(
  p_location uuid,
  p_terminal uuid,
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
  v_id uuid := coalesce(p_terminal, gen_random_uuid());
  v_name text := btrim(p_body ->> 'name');
  v_ident text := btrim(p_body ->> 'terminal_identifier');
  v_type uuid := (p_body ->> 'terminal_type_id')::uuid;
  v_credit uuid := (p_body ->> 'credit_processor_id')::uuid;
  v_debit uuid := (p_body ->> 'debit_processor_id')::uuid;
  v_check uuid := (p_body ->> 'check_processor_id')::uuid;
  v_atm uuid := (p_body ->> 'atm_processor_id')::uuid;
  r auth.terminal%ROWTYPE;
  v_ver bigint := 0;
  v_field text;
  v_new uuid;
  v_old uuid;
  v_constraint text;
BEGIN
  IF NOT auth._actor_edits_location(p_location) THEN
    RAISE EXCEPTION 'forbidden' USING ERRCODE = '42501';
  END IF;
  IF v_name IS NULL OR v_ident IS NULL OR v_type IS NULL THEN
    RAISE EXCEPTION 'terminal_body' USING ERRCODE = '22023';
  END IF;
  IF p_terminal IS NOT NULL THEN
    SELECT * INTO r FROM auth.terminal WHERE terminal_id = p_terminal AND location_id = p_location FOR UPDATE;
    IF NOT FOUND THEN
      RETURN jsonb_build_object('error', 'not_found');
    END IF;
    IF r.row_version <> p_expected THEN
      RETURN jsonb_build_object('error', 'stale', 'row_version', r.row_version);
    END IF;
    v_ver := r.row_version;
  END IF;

  IF r.terminal_type_id IS DISTINCT FROM v_type AND NOT EXISTS (
    SELECT 1 FROM auth.terminal_type m
      JOIN auth.location_terminal_type s ON s.value_id = m.value_id AND s.location_id = p_location AND s.is_selected
     WHERE m.value_id = v_type AND m.is_active) THEN
    RETURN jsonb_build_object('error', 'unknown_terminal_type');
  END IF;
  FOR v_field, v_new, v_old IN
    SELECT * FROM (VALUES
      ('credit_processor_id', v_credit, r.credit_processor_id),
      ('debit_processor_id', v_debit, r.debit_processor_id),
      ('check_processor_id', v_check, r.check_processor_id),
      ('atm_processor_id', v_atm, r.atm_processor_id)) AS x(field, new_id, old_id)
  LOOP
    IF v_new IS NOT NULL AND v_new IS DISTINCT FROM v_old AND NOT EXISTS (
      SELECT 1 FROM auth.processor m WHERE m.value_id = v_new AND m.is_active) THEN
      RETURN jsonb_build_object('error', 'unknown_processor', 'field', v_field);
    END IF;
  END LOOP;

  IF EXISTS (SELECT 1 FROM auth.terminal
              WHERE lower(terminal_identifier) = lower(v_ident) AND terminal_id <> v_id) THEN
    RETURN jsonb_build_object('error', 'identifier_taken');
  END IF;
  IF EXISTS (SELECT 1 FROM auth.terminal
              WHERE location_id = p_location AND lower(name) = lower(v_name) AND terminal_id <> v_id) THEN
    RETURN jsonb_build_object('error', 'name_taken');
  END IF;

  BEGIN
    IF p_terminal IS NULL THEN
      INSERT INTO auth.terminal (
        terminal_id, location_id, name, terminal_identifier, terminal_type_id,
        credit_processor_id, credit_tid, credit_mid, debit_processor_id, debit_tid, debit_mid,
        check_processor_id, check_tid, check_mid, atm_processor_id, atm_tid,
        is_active, created_at, created_by, created_by_name, updated_at, updated_by, updated_by_name, row_version)
      VALUES (
        v_id, p_location, v_name, v_ident, v_type,
        v_credit, p_body ->> 'credit_tid', p_body ->> 'credit_mid', v_debit, p_body ->> 'debit_tid', p_body ->> 'debit_mid',
        v_check, p_body ->> 'check_tid', p_body ->> 'check_mid', v_atm, p_body ->> 'atm_tid',
        true, v_now, v_actor, v_who, v_now, v_actor, v_who, 1);
    ELSE
      UPDATE auth.terminal
         SET name = v_name, terminal_identifier = v_ident, terminal_type_id = v_type,
             credit_processor_id = v_credit, credit_tid = p_body ->> 'credit_tid', credit_mid = p_body ->> 'credit_mid',
             debit_processor_id = v_debit, debit_tid = p_body ->> 'debit_tid', debit_mid = p_body ->> 'debit_mid',
             check_processor_id = v_check, check_tid = p_body ->> 'check_tid', check_mid = p_body ->> 'check_mid',
             atm_processor_id = v_atm, atm_tid = p_body ->> 'atm_tid',
             updated_at = v_now, updated_by = v_actor, updated_by_name = v_who, row_version = row_version + 1
       WHERE terminal_id = p_terminal;
    END IF;
  EXCEPTION WHEN unique_violation THEN
    -- Two saves at the same moment: the index decides, and the loser is told which value clashed.
    GET STACKED DIAGNOSTICS v_constraint = CONSTRAINT_NAME;
    RETURN jsonb_build_object('error', CASE v_constraint WHEN 'terminal_identifier_uq' THEN 'identifier_taken' ELSE 'name_taken' END);
  END;
  RETURN jsonb_build_object('terminal_id', v_id, 'row_version', v_ver + 1);
END
$fn$;

REVOKE ALL ON FUNCTION auth.save_location_terminal(uuid, uuid, bigint, jsonb, text) FROM PUBLIC;

-- Activate or deactivate a terminal. Deactivate is the soft delete: the row stays, with everything
-- that points at it, and it can be activated again.
CREATE OR REPLACE FUNCTION auth.set_location_terminal_active(
  p_location uuid,
  p_terminal uuid,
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
  SELECT row_version, is_active INTO v_ver, o_active FROM auth.terminal
   WHERE terminal_id = p_terminal AND location_id = p_location FOR UPDATE;
  IF v_ver IS NULL THEN
    RETURN jsonb_build_object('error', 'not_found');
  END IF;
  IF v_ver <> p_expected THEN
    RETURN jsonb_build_object('error', 'stale', 'row_version', v_ver);
  END IF;
  IF o_active = p_active THEN
    RETURN jsonb_build_object('row_version', v_ver);
  END IF;
  UPDATE auth.terminal
     SET is_active = p_active, updated_at = clock_timestamp(), updated_by = v_actor, updated_by_name = v_who, row_version = row_version + 1
   WHERE terminal_id = p_terminal;
  RETURN jsonb_build_object('row_version', v_ver + 1);
END
$fn$;

REVOKE ALL ON FUNCTION auth.set_location_terminal_active(uuid, uuid, bigint, boolean, text) FROM PUBLIC;

-- Ownership moves to <db>_auth_definer in db/kit/definer-owner.sql. Grants and definer policies
-- here when the roles are present. No DELETE is granted to anyone: nothing here is ever removed.
DO $gr$
DECLARE
  a text := current_database() || '_admin_api';
  r text := current_database() || '_auth_definer';
  t text;
BEGIN
  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = a) THEN
    EXECUTE format('REVOKE ALL ON TABLE auth.processor, auth.terminal FROM %I', a);
    EXECUTE format(
      'GRANT EXECUTE ON FUNCTION auth.get_location_terminals(uuid), auth.save_location_terminal(uuid, uuid, bigint, jsonb, text), auth.set_location_terminal_active(uuid, uuid, bigint, boolean, text) TO %I',
      a);
  END IF;
  IF EXISTS (
    SELECT 1 FROM pg_roles
     WHERE rolname = r AND NOT rolcanlogin AND NOT rolsuper AND NOT rolbypassrls
  ) THEN
    FOREACH t IN ARRAY ARRAY['processor', 'terminal'] LOOP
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
