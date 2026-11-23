-- DEC-449: auth.role_permission + DEC-371 seeds + SA-only grid definers.
-- No super_admin rows (SA level = screen max). Missing row = 0.
-- Support always counts in PA strength check (DEC-431).

CREATE TABLE IF NOT EXISTS auth.role_permission (
  role_id    text     NOT NULL,
  screen_key text     NOT NULL,
  level      smallint NOT NULL,
  CONSTRAINT role_permission_pkey PRIMARY KEY (role_id, screen_key),
  CONSTRAINT role_permission_role_fk FOREIGN KEY (role_id) REFERENCES auth.role (role_id),
  CONSTRAINT role_permission_screen_fk FOREIGN KEY (screen_key) REFERENCES auth.screen (screen_key),
  CONSTRAINT role_permission_level CHECK (level BETWEEN 0 AND 3),
  CONSTRAINT role_permission_no_sa CHECK (role_id <> 'super_admin')
);

ALTER TABLE auth.role_permission ENABLE ROW LEVEL SECURITY;
ALTER TABLE auth.role_permission FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS role_permission_owner ON auth.role_permission;
CREATE POLICY role_permission_owner ON auth.role_permission FOR ALL TO CURRENT_USER USING (true) WITH CHECK (true);

-- Level may not exceed the screen's max_level.
CREATE OR REPLACE FUNCTION auth._role_permission_max_guard() RETURNS trigger
  LANGUAGE plpgsql
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  v_max smallint;
BEGIN
  SELECT s.max_level INTO v_max FROM auth.screen s WHERE s.screen_key = NEW.screen_key;
  IF v_max IS NULL THEN
    RAISE EXCEPTION 'unknown_screen' USING ERRCODE = '23503';
  END IF;
  IF NEW.level > v_max THEN
    RAISE EXCEPTION 'level_above_max' USING ERRCODE = '23514';
  END IF;
  RETURN NEW;
END
$fn$;

DROP TRIGGER IF EXISTS role_permission_max_guard ON auth.role_permission;
CREATE TRIGGER role_permission_max_guard
  BEFORE INSERT OR UPDATE ON auth.role_permission
  FOR EACH ROW EXECUTE FUNCTION auth._role_permission_max_guard();

REVOKE ALL ON FUNCTION auth._role_permission_max_guard() FROM PUBLIC;

-- DEC-371 starting levels (PA / CA / Supervisor). Cashier/Auditor/Accounting/Support stay at 0.
INSERT INTO auth.role_permission (role_id, screen_key, level) VALUES
  ('partner_admin', 'my_partner',     1),
  ('partner_admin', 'clients',        3),
  ('partner_admin', 'locations',      3),
  ('partner_admin', 'catalog',        1),
  ('partner_admin', 'sign_in_config', 2),
  ('client_admin',  'my_client',      1),
  ('client_admin',  'locations',      1),
  ('supervisor',    'home',           1),
  ('supervisor',    'locations',      1)
ON CONFLICT (role_id, screen_key) DO NOTHING;

-- Effective level for a role × screen. Super Admin = screen max. Missing = 0.
CREATE OR REPLACE FUNCTION auth.role_level(p_role text, p_screen text) RETURNS smallint
  LANGUAGE sql
  STABLE
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
  SELECT CASE
    WHEN p_role = 'super_admin' THEN coalesce((SELECT s.max_level FROM auth.screen s WHERE s.screen_key = p_screen), 0::smallint)
    ELSE coalesce((
      SELECT rp.level FROM auth.role_permission rp
       WHERE rp.role_id = p_role AND rp.screen_key = p_screen
    ), 0::smallint)
  END
$fn$;

REVOKE ALL ON FUNCTION auth.role_level(text, text) FROM PUBLIC;

-- Screens that count in the Partner Admin strength check (DEC-389): exclude Home / My partner / My client.
CREATE OR REPLACE FUNCTION auth._strength_screen(p_screen text) RETURNS boolean
  LANGUAGE sql
  IMMUTABLE
AS $fn$
  SELECT p_screen IS NOT NULL AND p_screen NOT IN ('home', 'my_partner', 'my_client')
$fn$;

-- True when left is strictly stronger than right on any strength-checked screen.
CREATE OR REPLACE FUNCTION auth.role_stronger_than(p_left text, p_right text) RETURNS boolean
  LANGUAGE sql
  STABLE
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
  SELECT EXISTS (
    SELECT 1 FROM auth.screen s
     WHERE auth._strength_screen(s.screen_key)
       AND auth.role_level(p_left, s.screen_key) > auth.role_level(p_right, s.screen_key)
  )
$fn$;

REVOKE ALL ON FUNCTION auth.role_stronger_than(text, text) FROM PUBLIC;

-- DEC-365: deactivate Clients/Partners needs Delete on Locations too.
CREATE OR REPLACE FUNCTION auth.role_breaks_deactivate_children(p_role text) RETURNS boolean
  LANGUAGE sql
  STABLE
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
  SELECT (auth.role_level(p_role, 'clients') >= 3 OR auth.role_level(p_role, 'partners') >= 3)
     AND auth.role_level(p_role, 'locations') < 3
$fn$;

REVOKE ALL ON FUNCTION auth.role_breaks_deactivate_children(text) FROM PUBLIC;

CREATE OR REPLACE FUNCTION auth._role_audit(p_event_type text, p_role text, p_details jsonb, p_outcome text DEFAULT 'success')
  RETURNS void
  LANGUAGE plpgsql
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  v_id uuid := gen_random_uuid();
  v_at timestamptz := clock_timestamp();
  v_actor uuid := auth._request_user();
  v_env jsonb;
BEGIN
  v_env := jsonb_build_object(
    'event_id', v_id::text,
    'event_type', p_event_type,
    'occurred_at', to_char(v_at AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS.US"Z"'),
    'outcome', p_outcome,
    'actor', CASE WHEN v_actor IS NULL THEN jsonb_build_object()
                  ELSE jsonb_build_object('user_id', v_actor::text) END,
    'target', jsonb_build_object('type', 'role', 'id', p_role),
    'action', 'update',
    'details', coalesce(p_details, '{}'::jsonb)
  );
  INSERT INTO auth.audit_outbox (event_id, occurred_at, event_type, envelope)
  VALUES (v_id, v_at, p_event_type, v_env);
END
$fn$;

REVOKE ALL ON FUNCTION auth._role_audit(text, text, jsonb, text) FROM PUBLIC;

CREATE OR REPLACE FUNCTION auth._require_sa_grid() RETURNS uuid
  LANGUAGE plpgsql
  STABLE
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  v_actor uuid := auth._request_user();
BEGIN
  IF v_actor IS NULL OR NOT auth.actor_is_global() THEN
    RAISE EXCEPTION 'forbidden' USING ERRCODE = '42501';
  END IF;
  RETURN v_actor;
END
$fn$;

REVOKE ALL ON FUNCTION auth._require_sa_grid() FROM PUBLIC;

CREATE OR REPLACE FUNCTION auth._actor_holds_role(p_role text) RETURNS boolean
  LANGUAGE sql
  STABLE
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
  SELECT EXISTS (
    SELECT 1 FROM auth.admin_assignment a
     WHERE a.user_id = auth._request_user()
       AND a.role_id = p_role
       AND a.status = 'active'
       AND a.revoked_at IS NULL
  )
$fn$;

REVOKE ALL ON FUNCTION auth._actor_holds_role(text) FROM PUBLIC;

CREATE OR REPLACE FUNCTION auth._validate_reason(p_reason text) RETURNS void
  LANGUAGE plpgsql
  IMMUTABLE
AS $fn$
BEGIN
  IF p_reason IS NULL OR char_length(p_reason) < 10 OR char_length(p_reason) > 500 THEN
    RAISE EXCEPTION 'reason_length' USING ERRCODE = '22023';
  END IF;
END
$fn$;

REVOKE ALL ON FUNCTION auth._validate_reason(text) FROM PUBLIC;

-- List roles for the SA grid (DEC-390).
CREATE OR REPLACE FUNCTION auth.list_roles()
  RETURNS TABLE (
    role_id text,
    kind text,
    name text,
    active boolean,
    version integer,
    holder_count bigint,
    held_by_me boolean,
    fixed boolean
  )
  LANGUAGE plpgsql
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  v_actor uuid;
BEGIN
  v_actor := auth._require_sa_grid();
  RETURN QUERY
  SELECT r.role_id, r.kind, r.name, r.active, r.version,
         (SELECT count(DISTINCT a.user_id)
            FROM auth.admin_assignment a
           WHERE a.role_id = r.role_id AND a.status = 'active' AND a.revoked_at IS NULL),
         EXISTS (
           SELECT 1 FROM auth.admin_assignment a
            WHERE a.user_id = v_actor AND a.role_id = r.role_id
              AND a.status = 'active' AND a.revoked_at IS NULL),
         (r.kind = 'built_in')
    FROM auth.role r
   ORDER BY CASE r.kind WHEN 'built_in' THEN 0 WHEN 'legacy' THEN 1 ELSE 2 END, r.name;
END
$fn$;

REVOKE ALL ON FUNCTION auth.list_roles() FROM PUBLIC;

-- Holders: one line per person with places combined (DEC-434).
CREATE OR REPLACE FUNCTION auth.role_holders(p_role text)
  RETURNS TABLE (user_id uuid, display_name text, places text)
  LANGUAGE plpgsql
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
BEGIN
  PERFORM auth._require_sa_grid();
  IF NOT EXISTS (SELECT 1 FROM auth.role r WHERE r.role_id = p_role) THEN
    RAISE EXCEPTION 'not_found' USING ERRCODE = 'P0002';
  END IF;
  RETURN QUERY
  SELECT u.user_id,
         coalesce(
           (SELECT e.subject::text FROM auth.external_login e WHERE e.user_id = u.user_id ORDER BY e.linked_at LIMIT 1),
           u.user_id::text
         ) AS display_name,
         string_agg(
           CASE a.scope_kind
             WHEN 'global' THEN 'Global'
             WHEN 'partner' THEN coalesce(
               (SELECT p.name FROM auth.partner p WHERE p.partner_id = a.partner_id), 'Partner')
             WHEN 'client' THEN coalesce(
               (SELECT c.name FROM auth.client c WHERE c.client_id = a.client_id), 'Client')
             WHEN 'location' THEN coalesce(
               (SELECT l.name FROM auth.location l WHERE l.location_id = a.location_id), 'Location')
             ELSE a.scope_kind
           END, ', ' ORDER BY a.scope_kind, a.partner_id, a.client_id, a.location_id
         ) AS places
    FROM auth.admin_assignment a
    JOIN auth.app_user u ON u.user_id = a.user_id
   WHERE a.role_id = p_role
     AND a.status = 'active'
     AND a.revoked_at IS NULL
   GROUP BY u.user_id
   ORDER BY 2;
END
$fn$;

REVOKE ALL ON FUNCTION auth.role_holders(text) FROM PUBLIC;

CREATE OR REPLACE FUNCTION auth.get_role_permissions(p_role text)
  RETURNS TABLE (screen_key text, max_level smallint, self_view boolean, sort integer, level smallint)
  LANGUAGE plpgsql
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
BEGIN
  PERFORM auth._require_sa_grid();
  IF NOT EXISTS (SELECT 1 FROM auth.role r WHERE r.role_id = p_role) THEN
    RAISE EXCEPTION 'not_found' USING ERRCODE = 'P0002';
  END IF;
  RETURN QUERY
  SELECT s.screen_key, s.max_level, s.self_view, s.sort, auth.role_level(p_role, s.screen_key)
    FROM auth.screen s
   ORDER BY s.sort, s.screen_key;
END
$fn$;

REVOKE ALL ON FUNCTION auth.get_role_permissions(text) FROM PUBLIC;

-- Save levels. p_levels is jsonb object { screen_key: level, ... }.
CREATE OR REPLACE FUNCTION auth.save_role_levels(
  p_role text,
  p_expected_version integer,
  p_levels jsonb,
  p_reason text
) RETURNS integer
  LANGUAGE plpgsql
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  v_actor uuid;
  v_kind text;
  v_active boolean;
  v_version integer;
  v_key text;
  v_level integer;
  v_max smallint;
  v_cmp text;
BEGIN
  v_actor := auth._require_sa_grid();
  PERFORM auth._validate_reason(p_reason);

  SELECT r.kind, r.active, r.version INTO v_kind, v_active, v_version
    FROM auth.role r WHERE r.role_id = p_role FOR UPDATE;
  IF NOT FOUND THEN
    PERFORM auth._role_audit('auth.role.levels_denied', p_role,
      jsonb_build_object('reason_code', 'not_found', 'reason', p_reason), 'failure');
    RAISE EXCEPTION 'not_found' USING ERRCODE = 'P0002';
  END IF;
  IF p_role = 'super_admin' THEN
    PERFORM auth._role_audit('auth.role.levels_denied', p_role,
      jsonb_build_object('reason_code', 'sa_locked', 'reason', p_reason), 'failure');
    RAISE EXCEPTION 'sa_locked' USING ERRCODE = '42501';
  END IF;
  IF NOT v_active THEN
    PERFORM auth._role_audit('auth.role.levels_denied', p_role,
      jsonb_build_object('reason_code', 'role_inactive', 'reason', p_reason), 'failure');
    RAISE EXCEPTION 'role_inactive' USING ERRCODE = '42501';
  END IF;
  IF auth._actor_holds_role(p_role) THEN
    PERFORM auth._role_audit('auth.role.levels_denied', p_role,
      jsonb_build_object('reason_code', 'holds_role', 'reason', p_reason), 'failure');
    RAISE EXCEPTION 'holds_role' USING ERRCODE = '42501';
  END IF;
  IF v_version IS DISTINCT FROM p_expected_version THEN
    PERFORM auth._role_audit('auth.role.levels_denied', p_role,
      jsonb_build_object('reason_code', 'version_conflict', 'reason', p_reason,
                         'expected', p_expected_version, 'actual', v_version), 'failure');
    RAISE EXCEPTION 'version_conflict' USING ERRCODE = '40001';
  END IF;
  IF p_levels IS NULL OR jsonb_typeof(p_levels) <> 'object' THEN
    RAISE EXCEPTION 'bad_levels' USING ERRCODE = '22P02';
  END IF;

  -- Validate then apply. Level 0 deletes the row (missing = 0).
  FOR v_key, v_level IN SELECT key, (value#>>'{}')::integer FROM jsonb_each(p_levels)
  LOOP
    SELECT s.max_level INTO v_max FROM auth.screen s WHERE s.screen_key = v_key;
    IF v_max IS NULL THEN
      RAISE EXCEPTION 'unknown_screen' USING ERRCODE = '23503';
    END IF;
    IF v_level < 0 OR v_level > v_max THEN
      RAISE EXCEPTION 'level_above_max' USING ERRCODE = '23514';
    END IF;
  END LOOP;

  FOR v_key, v_level IN SELECT key, (value#>>'{}')::integer FROM jsonb_each(p_levels)
  LOOP
    IF v_level = 0 THEN
      DELETE FROM auth.role_permission rp
       WHERE rp.role_id = p_role AND rp.screen_key = v_key;
    ELSE
      INSERT INTO auth.role_permission (role_id, screen_key, level)
      VALUES (p_role, v_key, v_level::smallint)
      ON CONFLICT (role_id, screen_key) DO UPDATE SET level = EXCLUDED.level;
    END IF;
  END LOOP;

  IF auth.role_breaks_deactivate_children(p_role) THEN
    PERFORM auth._role_audit('auth.role.levels_denied', p_role,
      jsonb_build_object('reason_code', 'deactivate_children', 'reason', p_reason), 'failure');
    RAISE EXCEPTION 'deactivate_children' USING ERRCODE = '42501';
  END IF;

  -- Strength check: CA, Supervisor, Support always; custom once PA-assigned (DEC-409/431).
  FOREACH v_cmp IN ARRAY ARRAY['client_admin', 'supervisor', 'support']
  LOOP
    IF auth.role_stronger_than(v_cmp, 'partner_admin') THEN
      PERFORM auth._role_audit('auth.role.levels_denied', p_role,
        jsonb_build_object('reason_code', 'stronger_than_pa', 'compared', v_cmp, 'reason', p_reason), 'failure');
      RAISE EXCEPTION 'stronger_than_pa' USING ERRCODE = '42501';
    END IF;
  END LOOP;

  -- DEC-409: a custom role counts once it has any active holder (fail-safe without §2b granted_via).
  FOR v_cmp IN
    SELECT r.role_id FROM auth.role r
     WHERE r.kind = 'custom' AND r.active
       AND EXISTS (
         SELECT 1 FROM auth.admin_assignment a
          WHERE a.role_id = r.role_id AND a.status = 'active' AND a.revoked_at IS NULL)
  LOOP
    IF auth.role_stronger_than(v_cmp, 'partner_admin') THEN
      PERFORM auth._role_audit('auth.role.levels_denied', p_role,
        jsonb_build_object('reason_code', 'stronger_than_pa', 'compared', v_cmp, 'reason', p_reason), 'failure');
      RAISE EXCEPTION 'stronger_than_pa' USING ERRCODE = '42501';
    END IF;
  END LOOP;

  -- Editing a custom with no holders yet: still refuse if it would exceed PA.
  IF v_kind = 'custom' AND auth.role_stronger_than(p_role, 'partner_admin') THEN
    PERFORM auth._role_audit('auth.role.levels_denied', p_role,
      jsonb_build_object('reason_code', 'stronger_than_pa', 'compared', p_role, 'reason', p_reason), 'failure');
    RAISE EXCEPTION 'stronger_than_pa' USING ERRCODE = '42501';
  END IF;

  UPDATE auth.role SET version = version + 1 WHERE role_id = p_role
    RETURNING version INTO v_version;

  -- Bump perm_version for holders (max assignment.version drives resolve_grant).
  UPDATE auth.admin_assignment
     SET version = version + 1
   WHERE role_id = p_role AND status = 'active' AND revoked_at IS NULL;

  PERFORM auth._role_audit('auth.role.levels_saved', p_role,
    jsonb_build_object('reason', p_reason, 'levels', p_levels, 'version', v_version));
  RETURN v_version;
END
$fn$;

REVOKE ALL ON FUNCTION auth.save_role_levels(text, integer, jsonb, text) FROM PUBLIC;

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
  PERFORM auth._validate_reason(p_reason);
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
  -- New screens fail closed (DEC-354): no permission rows → level 0.
  PERFORM auth._role_audit('auth.role.created', v_id,
    jsonb_build_object('reason', p_reason, 'name', p_name));
  RETURN v_id;
END
$fn$;

REVOKE ALL ON FUNCTION auth.create_custom_role(text, text) FROM PUBLIC;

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
  PERFORM auth._validate_reason(p_reason);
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

REVOKE ALL ON FUNCTION auth.rename_role(text, text, integer, text) FROM PUBLIC;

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
  PERFORM auth._validate_reason(p_reason);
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

REVOKE ALL ON FUNCTION auth.set_role_active(text, boolean, integer, text) FROM PUBLIC;

-- DEC-403 release check: roles that break DEC-365 or DEC-388 until fixed.
CREATE OR REPLACE FUNCTION auth.release_check_findings()
  RETURNS TABLE (role_id text, role_name text, rule text, detail text)
  LANGUAGE plpgsql
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
BEGIN
  PERFORM auth._require_sa_grid();
  RETURN QUERY
  SELECT r.role_id, r.name, 'DEC-365'::text,
         'Delete on Partners/Clients without Delete on Locations'::text
    FROM auth.role r
   WHERE r.role_id <> 'super_admin'
     AND r.active
     AND auth.role_breaks_deactivate_children(r.role_id)
  UNION ALL
  SELECT r.role_id, r.name, 'DEC-388'::text,
         'Stronger than Partner Admin on a counted screen'::text
    FROM auth.role r
   WHERE r.role_id IN ('client_admin', 'supervisor', 'support')
     AND r.active
     AND auth.role_stronger_than(r.role_id, 'partner_admin')
  UNION ALL
  SELECT r.role_id, r.name, 'DEC-388'::text,
         'Custom role stronger than Partner Admin (PA-assigned)'::text
    FROM auth.role r
   WHERE r.kind = 'custom' AND r.active
     AND EXISTS (
       SELECT 1 FROM auth.admin_assignment a
        WHERE a.role_id = r.role_id AND a.status = 'active' AND a.revoked_at IS NULL)
     AND auth.role_stronger_than(r.role_id, 'partner_admin')
   ORDER BY 1, 3;
END
$fn$;

REVOKE ALL ON FUNCTION auth.release_check_findings() FROM PUBLIC;

DO $gr$
DECLARE
  a text := current_database() || '_admin_api';
  r text := current_database() || '_auth_definer';
BEGIN
  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = a) THEN
    EXECUTE format('REVOKE ALL ON TABLE auth.role_permission FROM %I', a);
    EXECUTE format(
      'GRANT EXECUTE ON FUNCTION auth.list_roles(), auth.role_holders(text), auth.get_role_permissions(text), auth.save_role_levels(text, integer, jsonb, text), auth.create_custom_role(text, text), auth.rename_role(text, text, integer, text), auth.set_role_active(text, boolean, integer, text), auth.release_check_findings(), auth.role_level(text, text), auth.role_stronger_than(text, text) TO %I',
      a);
  END IF;
  IF EXISTS (
    SELECT 1 FROM pg_roles
     WHERE rolname = r AND NOT rolcanlogin AND NOT rolsuper AND NOT rolbypassrls
  ) THEN
    EXECUTE format('GRANT SELECT, INSERT, UPDATE, DELETE ON auth.role_permission TO %I', r);
    EXECUTE format('GRANT SELECT, INSERT, UPDATE ON auth.role TO %I', r);
    EXECUTE format('GRANT SELECT ON auth.screen TO %I', r);
    EXECUTE format('GRANT SELECT, UPDATE ON auth.admin_assignment TO %I', r);
    EXECUTE format('GRANT SELECT ON auth.app_user, auth.external_login, auth.partner, auth.client, auth.location TO %I', r);
    EXECUTE format('GRANT INSERT ON auth.audit_outbox TO %I', r);
    EXECUTE 'DROP POLICY IF EXISTS role_permission_definer ON auth.role_permission';
    EXECUTE format('CREATE POLICY role_permission_definer ON auth.role_permission FOR ALL TO %I USING (true) WITH CHECK (true)', r);
  END IF;
END
$gr$;
