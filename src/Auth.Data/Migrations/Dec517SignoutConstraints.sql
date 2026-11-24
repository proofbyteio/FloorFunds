-- DEC-517 / 519 / 522–530 / 516 / 539: sign-out on role level save, location
-- country/region FKs (NOT VALID), assignment scope rules (NOT VALID), refuse
-- inactive-role assignment, begin_request access_changed, whitespace-collapsed
-- role-name uniqueness (DEC-516), and hold-check screen_level_for_wire for all
-- actors including SA (DEC-539). Idempotent where possible. Does not edit
-- Dec449 / Dec468 / Dec480 / Dec461 migration files.
--
-- setup.sh reclaim (exactly five): save_role_levels, location, screen_level_for_wire,
-- create_custom_role, rename_role. Non-reclaimed ALTER/REPLACE of login_cutoff,
-- admin_assignment, begin_request are ownership-gated so reclaimable pieces still
-- apply on e9cb3906 upgrade; skipped parts are documented in outputs/dec517/STOP.md.

-- ---------------------------------------------------------------------------
-- A) login_cutoff.reason (ownership-gated: not in reclaim list)
-- ---------------------------------------------------------------------------

DO $lc$
DECLARE
  owner_name text;
  tbl_owner text;
BEGIN
  IF to_regclass('auth.login_cutoff') IS NULL THEN
    RETURN;
  END IF;
  SELECT pg_get_userbyid(datdba)::text INTO owner_name
    FROM pg_database WHERE datname = current_database();
  SELECT pg_get_userbyid(c.relowner)::text INTO tbl_owner
    FROM pg_class c WHERE c.oid = 'auth.login_cutoff'::regclass;
  IF tbl_owner IS DISTINCT FROM owner_name THEN
    RAISE WARNING 'DEC-517 SKIP login_cutoff ALTER: owned by %, migrator is % (not in reclaim list)',
      tbl_owner, owner_name;
    RETURN;
  END IF;

  ALTER TABLE auth.login_cutoff ADD COLUMN IF NOT EXISTS reason text;

  IF NOT EXISTS (
    SELECT 1 FROM pg_constraint WHERE conname = 'login_cutoff_reason_check'
  ) THEN
    ALTER TABLE auth.login_cutoff
      ADD CONSTRAINT login_cutoff_reason_check
      CHECK (reason IS NULL OR reason = 'access_changed');
  END IF;
END
$lc$;

-- ---------------------------------------------------------------------------
-- B) auth._signout_role_holders (new on first apply; ownership-gated REPLACE)
-- ---------------------------------------------------------------------------

DO $so$
DECLARE
  owner_name text;
  fn_owner text;
  body text;
BEGIN
  SELECT pg_get_userbyid(datdba)::text INTO owner_name
    FROM pg_database WHERE datname = current_database();
  IF to_regprocedure('auth._signout_role_holders(text)') IS NOT NULL THEN
    SELECT pg_get_userbyid(p.proowner)::text INTO fn_owner
      FROM pg_proc p WHERE p.oid = 'auth._signout_role_holders(text)'::regprocedure;
    IF fn_owner IS DISTINCT FROM owner_name THEN
      RAISE WARNING 'DEC-517 SKIP _signout_role_holders REPLACE: owned by %, migrator is %',
        fn_owner, owner_name;
      RETURN;
    END IF;
  END IF;

  body := $fn$
DECLARE
  v_user uuid;
  v_n integer := 0;
  v_now timestamptz;
  v_has_reason boolean;
BEGIN
  IF p_role IS NULL THEN
    RETURN 0;
  END IF;
  SELECT EXISTS (
    SELECT 1 FROM information_schema.columns
     WHERE table_schema = 'auth' AND table_name = 'login_cutoff' AND column_name = 'reason'
  ) INTO v_has_reason;
  FOR v_user IN
    SELECT DISTINCT a.user_id
      FROM auth.admin_assignment a
     WHERE a.role_id = p_role
       AND a.status = 'active'
       AND a.revoked_at IS NULL
     ORDER BY a.user_id
  LOOP
    PERFORM auth._lock_login(v_user);
    v_now := clock_timestamp();
    IF v_has_reason THEN
      INSERT INTO auth.login_cutoff (user_id, revoked_before, reason)
      VALUES (v_user, v_now, 'access_changed')
      ON CONFLICT (user_id) DO UPDATE
        SET revoked_before = EXCLUDED.revoked_before,
            reason = EXCLUDED.reason;
    ELSE
      INSERT INTO auth.login_cutoff (user_id, revoked_before)
      VALUES (v_user, v_now)
      ON CONFLICT (user_id) DO UPDATE
        SET revoked_before = EXCLUDED.revoked_before;
    END IF;
    UPDATE auth.request_session
       SET revoked_at = v_now
     WHERE user_id = v_user
       AND revoked_at IS NULL;
    v_n := v_n + 1;
  END LOOP;
  RETURN v_n;
END
$fn$;

  EXECUTE format(
    'CREATE OR REPLACE FUNCTION auth._signout_role_holders(p_role text)
       RETURNS integer
       LANGUAGE plpgsql
       SECURITY DEFINER
       SET search_path = pg_catalog, auth
     AS %L', body);
  EXECUTE 'REVOKE ALL ON FUNCTION auth._signout_role_holders(text) FROM PUBLIC';
END
$so$;
-- Intentionally not GRANTed to admin_api; only save_role_levels (definer) calls it.

-- ---------------------------------------------------------------------------
-- C) save_role_levels: L3 role locks + sign-out every save (DEC-523) — reclaimed
-- ---------------------------------------------------------------------------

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
  v_n integer;
  v_lock text[];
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

  -- L3: lock compared role rows in role_id order before strength checks.
  SELECT coalesce(array_agg(DISTINCT x ORDER BY x), ARRAY[]::text[]) INTO v_lock
    FROM unnest(
      ARRAY[p_role, 'partner_admin', 'client_admin', 'supervisor', 'support']
      || coalesce((
           SELECT array_agg(c.role_id)
             FROM auth.role c
            WHERE c.kind = 'custom' AND c.active
              AND EXISTS (
                SELECT 1 FROM auth.admin_assignment a
                 WHERE a.role_id = c.role_id
                   AND a.status = 'active'
                   AND a.revoked_at IS NULL)
         ), ARRAY[]::text[])
    ) AS x;
  PERFORM r.role_id
    FROM auth.role r
   WHERE r.role_id = ANY (v_lock)
   ORDER BY r.role_id
   FOR UPDATE;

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

  -- DEC-517 / DEC-523: sign out every holder on every save (even no level change).
  -- Replaces the admin_assignment.version bump (kit definer cannot UPDATE assignments).
  v_n := auth._signout_role_holders(p_role);

  PERFORM auth._role_audit('auth.role.levels_saved', p_role,
    jsonb_build_object('reason', p_reason, 'levels', p_levels, 'version', v_version,
                       'signed_out_users', v_n));
  RETURN v_version;
END
$fn$;

REVOKE ALL ON FUNCTION auth.save_role_levels(text, integer, jsonb, text) FROM PUBLIC;

DO $gr$
DECLARE
  a text := current_database() || '_admin_api';
BEGIN
  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = a) THEN
    EXECUTE format(
      'GRANT EXECUTE ON FUNCTION auth.save_role_levels(text, integer, jsonb, text) TO %I', a);
  END IF;
END
$gr$;

-- ---------------------------------------------------------------------------
-- D) Location country / region FKs NOT VALID (DEC-519 / 526 / 527 / 528) — reclaimed
-- ---------------------------------------------------------------------------

DO $loc$
BEGIN
  IF to_regclass('auth.location') IS NULL THEN
    RETURN;
  END IF;

  IF EXISTS (
       SELECT 1 FROM information_schema.columns
        WHERE table_schema = 'auth' AND table_name = 'location' AND column_name = 'country'
     )
     AND to_regclass('auth.countries') IS NOT NULL
     AND NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'location_country_fk')
  THEN
    ALTER TABLE auth.location
      ADD CONSTRAINT location_country_fk
      FOREIGN KEY (country) REFERENCES auth.countries (iso_code) NOT VALID;
  END IF;

  IF EXISTS (
       SELECT 1 FROM information_schema.columns
        WHERE table_schema = 'auth' AND table_name = 'location' AND column_name = 'region'
     )
     AND EXISTS (
       SELECT 1 FROM information_schema.columns
        WHERE table_schema = 'auth' AND table_name = 'location' AND column_name = 'country'
     )
     AND to_regclass('auth.regions') IS NOT NULL
     AND NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'location_region_fk')
  THEN
    ALTER TABLE auth.location
      ADD CONSTRAINT location_region_fk
      FOREIGN KEY (country, region) REFERENCES auth.regions (country_iso, iso_3166_2) NOT VALID;
  END IF;
END
$loc$;

-- ---------------------------------------------------------------------------
-- E) Assignment rules NOT VALID + inactive-role trigger (DEC-529 / 530)
--     Ownership-gated: admin_assignment not in reclaim list.
-- ---------------------------------------------------------------------------

DO $asg$
DECLARE
  owner_name text;
  tbl_owner text;
  fn_owner text;
  body text;
BEGIN
  IF to_regclass('auth.admin_assignment') IS NULL THEN
    RETURN;
  END IF;
  SELECT pg_get_userbyid(datdba)::text INTO owner_name
    FROM pg_database WHERE datname = current_database();
  SELECT pg_get_userbyid(c.relowner)::text INTO tbl_owner
    FROM pg_class c WHERE c.oid = 'auth.admin_assignment'::regclass;
  IF tbl_owner IS DISTINCT FROM owner_name THEN
    RAISE WARNING 'DEC-517 SKIP admin_assignment ALTER/trigger: owned by %, migrator is % (not in reclaim list)',
      tbl_owner, owner_name;
    RETURN;
  END IF;

  ALTER TABLE auth.admin_assignment DROP CONSTRAINT IF EXISTS admin_assignment_global_sa_only;
  ALTER TABLE auth.admin_assignment
    ADD CONSTRAINT admin_assignment_global_sa_only
    CHECK (scope_kind <> 'global' OR role_id = 'super_admin') NOT VALID;

  ALTER TABLE auth.admin_assignment DROP CONSTRAINT IF EXISTS admin_assignment_supervisor_location;
  ALTER TABLE auth.admin_assignment
    ADD CONSTRAINT admin_assignment_supervisor_location
    CHECK (role_id <> 'supervisor' OR scope_kind = 'location') NOT VALID;

  body := $fn$
BEGIN
  IF NEW.status = 'active' AND NEW.revoked_at IS NULL THEN
    IF EXISTS (
      SELECT 1 FROM auth.role r
       WHERE r.role_id = NEW.role_id AND r.active IS NOT TRUE
    ) THEN
      RAISE EXCEPTION 'role_inactive' USING ERRCODE = '42501';
    END IF;
  END IF;
  RETURN NEW;
END
$fn$;

  IF to_regprocedure('auth.admin_assignment_refuse_inactive_role()') IS NOT NULL THEN
    SELECT pg_get_userbyid(p.proowner)::text INTO fn_owner
      FROM pg_proc p WHERE p.oid = 'auth.admin_assignment_refuse_inactive_role()'::regprocedure;
    IF fn_owner IS DISTINCT FROM owner_name THEN
      RAISE WARNING 'DEC-517 SKIP admin_assignment_refuse_inactive_role REPLACE: owned by %', fn_owner;
    ELSE
      EXECUTE format(
        'CREATE OR REPLACE FUNCTION auth.admin_assignment_refuse_inactive_role()
           RETURNS trigger
           LANGUAGE plpgsql
           SECURITY DEFINER
           SET search_path = pg_catalog, auth
         AS %L', body);
      EXECUTE 'REVOKE ALL ON FUNCTION auth.admin_assignment_refuse_inactive_role() FROM PUBLIC';
    END IF;
  ELSE
    EXECUTE format(
      'CREATE OR REPLACE FUNCTION auth.admin_assignment_refuse_inactive_role()
         RETURNS trigger
         LANGUAGE plpgsql
         SECURITY DEFINER
         SET search_path = pg_catalog, auth
       AS %L', body);
    EXECUTE 'REVOKE ALL ON FUNCTION auth.admin_assignment_refuse_inactive_role() FROM PUBLIC';
  END IF;

  DROP TRIGGER IF EXISTS admin_assignment_refuse_inactive_role ON auth.admin_assignment;
  CREATE TRIGGER admin_assignment_refuse_inactive_role
    BEFORE INSERT OR UPDATE OF role_id, status ON auth.admin_assignment
    FOR EACH ROW EXECUTE FUNCTION auth.admin_assignment_refuse_inactive_role();
END
$asg$;

-- ---------------------------------------------------------------------------
-- F) begin_request: access_changed (DEC-524) — ownership-gated, not in reclaim
-- ---------------------------------------------------------------------------

DO $br$
DECLARE
  owner_name text;
  fn_owner text;
  body text;
  a text := current_database() || '_admin_api';
BEGIN
  SELECT pg_get_userbyid(datdba)::text INTO owner_name
    FROM pg_database WHERE datname = current_database();
  IF to_regprocedure('auth.begin_request(text)') IS NOT NULL THEN
    SELECT pg_get_userbyid(p.proowner)::text INTO fn_owner
      FROM pg_proc p WHERE p.oid = 'auth.begin_request(text)'::regprocedure;
    IF fn_owner IS DISTINCT FROM owner_name THEN
      RAISE WARNING 'DEC-517 SKIP begin_request REPLACE: owned by %, migrator is % (not in reclaim list)',
        fn_owner, owner_name;
      RETURN;
    END IF;
  END IF;

  body := $fn$
DECLARE
  v_hash bytea := sha256(convert_to(p_token, 'UTF8'));
  v_user uuid;
BEGIN
  SELECT s.user_id INTO v_user
    FROM auth.request_session s
   WHERE s.token_hash = v_hash
     AND s.revoked_at IS NULL
     AND s.expires_at > clock_timestamp();
  IF v_user IS NULL THEN
    -- The row is still checked. Expired and not revoked is a distinct error
    -- so the host can return 401. Revoked and unknown stay session_denied,
    -- unless login_cutoff.reason marks an access_changed sign-out (DEC-524).
    IF EXISTS (
      SELECT 1 FROM auth.request_session s
       WHERE s.token_hash = v_hash
         AND s.revoked_at IS NULL
         AND s.expires_at <= clock_timestamp()
    ) THEN
      RAISE EXCEPTION 'session_expired' USING ERRCODE = '42501';
    END IF;
    IF EXISTS (
      SELECT 1
        FROM information_schema.columns
       WHERE table_schema = 'auth' AND table_name = 'login_cutoff' AND column_name = 'reason'
    ) AND EXISTS (
      SELECT 1
        FROM auth.request_session s
        JOIN auth.login_cutoff c ON c.user_id = s.user_id
       WHERE s.token_hash = v_hash
         AND s.revoked_at IS NOT NULL
         AND c.reason = 'access_changed'
    ) THEN
      RAISE EXCEPTION 'access_changed' USING ERRCODE = '42501';
    END IF;
    RAISE EXCEPTION 'session_denied' USING ERRCODE = '42501';
  END IF;
  BEGIN
    INSERT INTO auth.request_binding (backend_pid, xact_id, token_hash, user_id)
    VALUES (pg_backend_pid(), pg_current_xact_id(), v_hash, v_user);
  EXCEPTION WHEN unique_violation THEN
    RAISE EXCEPTION 'session_rebind' USING ERRCODE = '25001';
  END;
  DELETE FROM auth.request_binding b
   WHERE b.backend_pid = pg_backend_pid()
     AND b.xact_id IS DISTINCT FROM pg_current_xact_id();
  DELETE FROM auth.request_binding b
   WHERE NOT EXISTS (SELECT 1 FROM pg_stat_activity a WHERE a.pid = b.backend_pid);
  DELETE FROM auth.request_session s
   WHERE s.expires_at < clock_timestamp() - interval '1 hour';
END
$fn$;

  EXECUTE format(
    'CREATE OR REPLACE FUNCTION auth.begin_request(p_token text) RETURNS void
       LANGUAGE plpgsql
       SECURITY DEFINER
       SET search_path = pg_catalog, auth
     AS %L', body);
  EXECUTE 'REVOKE ALL ON FUNCTION auth.begin_request(text) FROM PUBLIC';
  EXECUTE 'GRANT EXECUTE ON FUNCTION auth.begin_request(text) TO CURRENT_USER';
  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = a) THEN
    EXECUTE format('GRANT EXECUTE ON FUNCTION auth.begin_request(text) TO %I', a);
  END IF;
END
$br$;

-- ---------------------------------------------------------------------------
-- G) DEC-516 / DEC-545: whitespace-collapsed role name uniqueness on create/rename
--    Bodies from Dec480RoleNameUnique.sql; ONLY the duplicate-name compare changed
--    (Dec480 :28 and :90) to lower(regexp_replace(btrim(x), '\s+', ' ', 'g')).
--    Stored name remains as typed. Reclaimed.
-- ---------------------------------------------------------------------------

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
   WHERE lower(regexp_replace(btrim(r.name), '\s+', ' ', 'g'))
       = lower(regexp_replace(btrim(p_name), '\s+', ' ', 'g'))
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
   WHERE lower(regexp_replace(btrim(r.name), '\s+', ' ', 'g'))
       = lower(regexp_replace(btrim(p_name), '\s+', ' ', 'g'))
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

-- ---------------------------------------------------------------------------
-- H) DEC-539 / DEC-540 / DEC-543: screen_level_for_wire hold-check for everyone
--    (including SA). Removes Dec461 actor_is_global() shortcut. Reclaimed.
-- ---------------------------------------------------------------------------

CREATE OR REPLACE FUNCTION auth.screen_level_for_wire(p_role text, p_screen text)
  RETURNS smallint
  LANGUAGE plpgsql
  STABLE
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  v_user uuid := auth._request_user();
BEGIN
  IF v_user IS NULL THEN
    RETURN 0;
  END IF;
  IF p_role IS NULL OR p_screen IS NULL THEN
    RETURN 0;
  END IF;
  -- DEC-539: hold-check applies to every actor (no actor_is_global any-role shortcut).
  IF NOT EXISTS (
    SELECT 1 FROM auth.admin_assignment a
     WHERE a.user_id = v_user
       AND a.role_id = p_role
       AND a.status = 'active'
       AND a.revoked_at IS NULL
  ) THEN
    RAISE EXCEPTION 'forbidden' USING ERRCODE = '42501';
  END IF;
  RETURN auth.role_level(p_role, p_screen);
END
$fn$;

REVOKE ALL ON FUNCTION auth.screen_level_for_wire(text, text) FROM PUBLIC;

DO $gr539$
DECLARE
  a text := current_database() || '_admin_api';
BEGIN
  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = a) THEN
    EXECUTE format('GRANT EXECUTE ON FUNCTION auth.screen_level_for_wire(text, text) TO %I', a);
  END IF;
END
$gr539$;

-- ---------------------------------------------------------------------------
-- I) DEC-555: revoke leftover EXECUTE on role_level / role_stronger_than
--    from admin_api (Dec449 grant). Same style as definer-owner.sql:406-411.
--    Does not edit the Dec449RolePermission migration block.
-- ---------------------------------------------------------------------------

DO $rev555$
DECLARE
  a text := current_database() || '_admin_api';
BEGIN
  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = a) THEN
    IF to_regprocedure('auth.role_level(text, text)') IS NOT NULL THEN
      EXECUTE format('REVOKE ALL ON FUNCTION auth.role_level(text, text) FROM %I', a);
    END IF;
    IF to_regprocedure('auth.role_stronger_than(text, text)') IS NOT NULL THEN
      EXECUTE format('REVOKE ALL ON FUNCTION auth.role_stronger_than(text, text) FROM %I', a);
    END IF;
  END IF;
END
$rev555$;

-- ---------------------------------------------------------------------------
-- J) DEC-554 / DEC-560 / DEC-561: NOT VALID NANP phone CHECKs alongside E.164.
--    Keep partner_phone_e164 / client_phone_e164 / location_phone_e164.
-- ---------------------------------------------------------------------------

DO $nanp554$
BEGIN
  IF to_regclass('auth.partner') IS NOT NULL
     AND NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'partner_phone_nanp')
  THEN
    ALTER TABLE auth.partner
      ADD CONSTRAINT partner_phone_nanp
      CHECK (phone ~ '^\+1[2-9][0-9]{2}[2-9][0-9]{6}$') NOT VALID;
  END IF;

  IF to_regclass('auth.client') IS NOT NULL
     AND NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'client_phone_nanp')
  THEN
    ALTER TABLE auth.client
      ADD CONSTRAINT client_phone_nanp
      CHECK (phone ~ '^\+1[2-9][0-9]{2}[2-9][0-9]{6}$') NOT VALID;
  END IF;

  IF to_regclass('auth.location') IS NOT NULL
     AND NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'location_phone_nanp')
  THEN
    ALTER TABLE auth.location
      ADD CONSTRAINT location_phone_nanp
      CHECK (phone IS NULL OR phone ~ '^\+1[2-9][0-9]{2}[2-9][0-9]{6}$') NOT VALID;
  END IF;
END
$nanp554$;
