-- DEC-468 / DEC-373 / DEC-378: reason optional for rename, create, and
-- deactivate-empty. Activate and save_role_levels still require 10–500.
-- Any non-empty reason still goes through auth._validate_reason.
-- CREATE OR REPLACE only — does not edit DEC-449 migration blocks.

CREATE OR REPLACE FUNCTION auth.create_custom_role(p_name text, p_reason text)
  RETURNS text
  LANGUAGE plpgsql
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  v_id text;
  v_slug text;
BEGIN
  PERFORM auth._require_sa_grid();
  -- DEC-468: null/empty reason allowed; non-empty still validated.
  IF p_reason IS NOT NULL AND char_length(btrim(p_reason)) > 0 THEN
    PERFORM auth._validate_reason(p_reason);
  END IF;
  IF p_name IS NULL OR char_length(p_name) < 2 OR char_length(p_name) > 100 THEN
    RAISE EXCEPTION 'name_length' USING ERRCODE = '22023';
  END IF;
  v_slug := lower(regexp_replace(p_name, '[^a-zA-Z0-9]+', '_', 'g'));
  v_slug := trim(both '_' from v_slug);
  IF v_slug = '' OR v_slug !~ '^[a-z][a-z0-9_]{1,62}$' THEN
    RAISE EXCEPTION 'bad_role_id' USING ERRCODE = '22023';
  END IF;
  IF v_slug IN ('super_admin','partner_admin','client_admin','supervisor','cashier','auditor','accounting','support')
     OR EXISTS (SELECT 1 FROM auth.role r WHERE r.role_id = v_slug) THEN
    v_id := v_slug || '_' || substr(replace(gen_random_uuid()::text, '-', ''), 1, 8);
  ELSE
    v_id := v_slug;
  END IF;
  INSERT INTO auth.role (role_id, kind, name, active, version)
  VALUES (v_id, 'custom', p_name, true, 1);
  PERFORM auth._role_audit('auth.role.created', v_id,
    jsonb_build_object('reason', p_reason, 'name', p_name));
  RETURN v_id;
END
$fn$;

CREATE OR REPLACE FUNCTION auth.rename_role(
  p_role text, p_name text, p_expected_version integer, p_reason text
) RETURNS integer
  LANGUAGE plpgsql
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  v_kind text;
  v_version integer;
BEGIN
  PERFORM auth._require_sa_grid();
  -- DEC-468 / DEC-373: null/empty reason allowed; non-empty still validated.
  IF p_reason IS NOT NULL AND char_length(btrim(p_reason)) > 0 THEN
    PERFORM auth._validate_reason(p_reason);
  END IF;
  IF p_name IS NULL OR char_length(p_name) < 2 OR char_length(p_name) > 100 THEN
    RAISE EXCEPTION 'name_length' USING ERRCODE = '22023';
  END IF;
  SELECT r.kind, r.version INTO v_kind, v_version FROM auth.role r WHERE r.role_id = p_role FOR UPDATE;
  IF NOT FOUND THEN RAISE EXCEPTION 'not_found' USING ERRCODE = 'P0002'; END IF;
  IF v_kind = 'built_in' THEN
    PERFORM auth._role_audit('auth.role.rename_denied', p_role,
      jsonb_build_object('reason_code', 'built_in_fixed', 'reason', p_reason), 'failure');
    RAISE EXCEPTION 'built_in_fixed' USING ERRCODE = '42501';
  END IF;
  IF auth._actor_holds_role(p_role) THEN
    PERFORM auth._role_audit('auth.role.rename_denied', p_role,
      jsonb_build_object('reason_code', 'holds_role', 'reason', p_reason), 'failure');
    RAISE EXCEPTION 'holds_role' USING ERRCODE = '42501';
  END IF;
  IF v_version IS DISTINCT FROM p_expected_version THEN
    RAISE EXCEPTION 'version_conflict' USING ERRCODE = '40001';
  END IF;
  UPDATE auth.role SET name = p_name, version = version + 1
   WHERE role_id = p_role RETURNING version INTO v_version;
  PERFORM auth._role_audit('auth.role.renamed', p_role,
    jsonb_build_object('reason', p_reason, 'name', p_name, 'version', v_version));
  RETURN v_version;
END
$fn$;

CREATE OR REPLACE FUNCTION auth.set_role_active(
  p_role text, p_active boolean, p_expected_version integer, p_reason text
) RETURNS integer
  LANGUAGE plpgsql
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  v_kind text;
  v_version integer;
  v_holders bigint;
BEGIN
  PERFORM auth._require_sa_grid();
  -- DEC-468 / DEC-378: activate still requires reason (DEC-407).
  -- Deactivate-empty allows null/empty; non-empty still validated.
  IF p_active THEN
    PERFORM auth._validate_reason(p_reason);
  ELSIF p_reason IS NOT NULL AND char_length(btrim(p_reason)) > 0 THEN
    PERFORM auth._validate_reason(p_reason);
  END IF;
  SELECT r.kind, r.version INTO v_kind, v_version FROM auth.role r WHERE r.role_id = p_role FOR UPDATE;
  IF NOT FOUND THEN RAISE EXCEPTION 'not_found' USING ERRCODE = 'P0002'; END IF;
  IF v_kind = 'built_in' THEN
    PERFORM auth._role_audit('auth.role.active_denied', p_role,
      jsonb_build_object('reason_code', 'built_in_fixed', 'reason', p_reason), 'failure');
    RAISE EXCEPTION 'built_in_fixed' USING ERRCODE = '42501';
  END IF;
  IF auth._actor_holds_role(p_role) THEN
    PERFORM auth._role_audit('auth.role.active_denied', p_role,
      jsonb_build_object('reason_code', 'holds_role', 'reason', p_reason), 'failure');
    RAISE EXCEPTION 'holds_role' USING ERRCODE = '42501';
  END IF;
  IF v_version IS DISTINCT FROM p_expected_version THEN
    RAISE EXCEPTION 'version_conflict' USING ERRCODE = '40001';
  END IF;
  IF NOT p_active THEN
    SELECT count(DISTINCT a.user_id) INTO v_holders
      FROM auth.admin_assignment a
     WHERE a.role_id = p_role AND a.status = 'active' AND a.revoked_at IS NULL;
    IF v_holders > 0 THEN
      PERFORM auth._role_audit('auth.role.active_denied', p_role,
        jsonb_build_object('reason_code', 'has_holders', 'holders', v_holders, 'reason', p_reason), 'failure');
      RAISE EXCEPTION 'has_holders' USING ERRCODE = '42501';
    END IF;
  END IF;
  UPDATE auth.role SET active = p_active, version = version + 1
   WHERE role_id = p_role RETURNING version INTO v_version;
  PERFORM auth._role_audit(
    CASE WHEN p_active THEN 'auth.role.activated' ELSE 'auth.role.deactivated' END,
    p_role, jsonb_build_object('reason', p_reason, 'version', v_version));
  UPDATE auth.admin_assignment SET version = version + 1
   WHERE role_id = p_role AND status = 'active' AND revoked_at IS NULL;
  RETURN v_version;
END
$fn$;

DO $own$
DECLARE
  r text := current_database() || '_auth_definer';
  a text := current_database() || '_admin_api';
BEGIN
  IF EXISTS (
    SELECT 1 FROM pg_roles
     WHERE rolname = r AND NOT rolcanlogin AND NOT rolsuper AND NOT rolbypassrls
  ) THEN
    -- Ownership may fail during migrations.sql if owner cannot SET ROLE; definer-owner re-asserts.
    BEGIN
      EXECUTE format('ALTER FUNCTION auth.create_custom_role(text, text) OWNER TO %I', r);
      EXECUTE format('ALTER FUNCTION auth.rename_role(text, text, integer, text) OWNER TO %I', r);
      EXECUTE format('ALTER FUNCTION auth.set_role_active(text, boolean, integer, text) OWNER TO %I', r);
    EXCEPTION WHEN insufficient_privilege THEN
      NULL;
    END;
  END IF;
  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = a) THEN
    EXECUTE format(
      'GRANT EXECUTE ON FUNCTION auth.create_custom_role(text, text), auth.rename_role(text, text, integer, text), auth.set_role_active(text, boolean, integer, text) TO %I',
      a);
  END IF;
END
$own$;
