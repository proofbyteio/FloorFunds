-- DEC-480: case-insensitive unique role names (built-in + custom) on create/rename.
-- No schema change: pg_advisory_xact_lock serializes writers through these SECURITY DEFINER
-- functions (the only writers of auth.role.name). Race-safe for concurrent create/rename.
-- CREATE OR REPLACE only — does not edit DEC-449 / DEC-468 migration blocks.

CREATE OR REPLACE FUNCTION auth.create_custom_role(p_name text, p_reason text)
  RETURNS text
  LANGUAGE plpgsql
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  v_id text;
  v_slug text;
  v_existing text;
BEGIN
  PERFORM auth._require_sa_grid();
  IF p_reason IS NOT NULL AND char_length(btrim(p_reason)) > 0 THEN
    PERFORM auth._validate_reason(p_reason);
  END IF;
  IF p_name IS NULL OR char_length(p_name) < 2 OR char_length(p_name) > 100 THEN
    RAISE EXCEPTION 'name_length' USING ERRCODE = '22023';
  END IF;
  -- DEC-480: one lock key for all role-name CI checks (create + rename).
  PERFORM pg_advisory_xact_lock(87201480, 480);
  SELECT r.name INTO v_existing
    FROM auth.role r
   WHERE lower(btrim(r.name)) = lower(btrim(p_name))
   LIMIT 1;
  IF FOUND THEN
    RAISE EXCEPTION 'name_taken' USING ERRCODE = '22023', DETAIL = v_existing;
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
  v_existing text;
BEGIN
  PERFORM auth._require_sa_grid();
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
  -- DEC-480: same advisory lock as create (after row lock so we don't hold name lock while waiting on row).
  PERFORM pg_advisory_xact_lock(87201480, 480);
  SELECT r.name INTO v_existing
    FROM auth.role r
   WHERE lower(btrim(r.name)) = lower(btrim(p_name))
     AND r.role_id IS DISTINCT FROM p_role
   LIMIT 1;
  IF FOUND THEN
    RAISE EXCEPTION 'name_taken' USING ERRCODE = '22023', DETAIL = v_existing;
  END IF;
  UPDATE auth.role SET name = p_name, version = version + 1
   WHERE role_id = p_role RETURNING version INTO v_version;
  PERFORM auth._role_audit('auth.role.renamed', p_role,
    jsonb_build_object('reason', p_reason, 'name', p_name, 'version', v_version));
  RETURN v_version;
END
$fn$;

DO $own$
DECLARE
  a text := current_database() || '_admin_api';
  r text := current_database() || '_auth_definer';
BEGIN
  IF EXISTS (
    SELECT 1 FROM pg_roles
     WHERE rolname = r AND NOT rolcanlogin AND NOT rolsuper AND NOT rolbypassrls
  ) THEN
    BEGIN
      EXECUTE format('ALTER FUNCTION auth.create_custom_role(text, text) OWNER TO %I', r);
      EXECUTE format('ALTER FUNCTION auth.rename_role(text, text, integer, text) OWNER TO %I', r);
    EXCEPTION WHEN insufficient_privilege THEN
      NULL;
    END;
  END IF;
  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = a) THEN
    EXECUTE format(
      'GRANT EXECUTE ON FUNCTION auth.create_custom_role(text, text), auth.rename_role(text, text, integer, text) TO %I',
      a);
  END IF;
END
$own$;
