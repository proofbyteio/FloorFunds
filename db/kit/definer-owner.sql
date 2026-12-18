-- Runs as a superuser, connected to the kit database. The migration user is NOCREATEROLE
-- and is not a member of this role, so it cannot ALTER FUNCTION OWNER. No membership is granted.
DO $own$
DECLARE
  r text := current_database() || '_auth_definer';
  fn text;
  owner_name text;
  names text[] := ARRAY[
    'auth._request_user()',
    'auth.actor_is_global()',
    'auth.actor_is_any_admin()',
    'auth.actor_has_any_location()',
    'auth.actor_can_partner(uuid)',
    'auth.actor_location_sees_partner(uuid)',
    'auth.actor_has_location(uuid)',
    'auth.actor_can_location(uuid, uuid)',
    'auth.actor_sees_change(uuid, text, uuid, uuid)',
    'auth.list_existing_partners()',
    'auth.resolve_grant(text, uuid)',
    'auth.read_partner_bounds(uuid)',
    'auth.save_partner_bounds(uuid, bigint, integer, integer, uuid, timestamptz)',
    'auth.record_login_write(text, uuid)',
    'auth.save_location_login_config(uuid, bigint, text, text, uuid[], text, text, boolean, text, boolean, boolean, uuid, timestamptz)',
    'auth.open_session(text, text, uuid, timestamptz, timestamptz)',
    'auth._lock_login(uuid)',
    'auth.begin_request(text)',
    'auth.current_principal()',
    'auth.session_issuer()',
    'auth.session_subject()',
    'auth.revoke_session(text)',
    'auth.revoke_on_principal_change()',
    'auth.revoke_login(text, text)',
    'auth.session_still_open(text, timestamptz)',
    'auth._last_sa_guard()',
    'auth._last_sa_truncate_guard()',
    'auth.location_partner(uuid)',
    'auth.tenant_bound_elsewhere(uuid, uuid)'
  ];
BEGIN
  IF NOT EXISTS (
    SELECT 1 FROM pg_roles
     WHERE rolname = r AND NOT rolcanlogin AND NOT rolsuper AND NOT rolbypassrls AND NOT rolinherit
  ) THEN
    RAISE EXCEPTION 'auth definer role % must exist, NOLOGIN, NOINHERIT, and not a superuser', r;
  END IF;
  FOREACH fn IN ARRAY names LOOP
    EXECUTE format('ALTER FUNCTION %s OWNER TO %I', fn, r);
  END LOOP;
  -- ALTER OWNER drops the migration user's implicit execute right. open_session stays
  -- with the issuer role only. The owner keeps the read and revoke functions.
  SELECT pg_get_userbyid(datdba)::text INTO owner_name
    FROM pg_database WHERE datname = current_database();
  EXECUTE format('GRANT EXECUTE ON FUNCTION auth.begin_request(text), auth.current_principal(), auth.session_issuer(), auth.session_subject(), auth.revoke_session(text) TO %I', owner_name);
  EXECUTE format('REVOKE ALL ON FUNCTION auth.open_session(text, text, uuid, timestamptz, timestamptz) FROM %I', owner_name);
  -- The migration user keeps SELECT on login_cutoff. Writes stay on the definer,
  -- which owns revoke_login after this step. Scratch databases skip this file,
  -- so their owner-run functions still have the table privileges.
  EXECUTE format('REVOKE INSERT, UPDATE, DELETE, TRUNCATE ON TABLE auth.login_cutoff FROM %I', owner_name);
  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = current_database() || '_issuer') THEN
    EXECUTE format('GRANT EXECUTE ON FUNCTION auth.session_still_open(text, timestamptz) TO %I', current_database() || '_issuer');
  END IF;
  -- The last-SA triggers stay on app_user and admin_assignment. The migrator
  -- does not keep TRUNCATE on those tables (A2 / no-TRUNCATE override). EXECUTE
  -- on the guard functions lets the trigger fire; it does not allow CREATE OR
  -- REPLACE or ALTER OWNER.
  EXECUTE format('GRANT EXECUTE ON FUNCTION auth._last_sa_guard(), auth._last_sa_truncate_guard() TO %I', owner_name);
  -- LoginConfigApi calls these as admin_api. ALTER OWNER keeps an explicit GRANT.
  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = current_database() || '_admin_api') THEN
    EXECUTE format(
      'GRANT EXECUTE ON FUNCTION auth.location_partner(uuid), auth.tenant_bound_elsewhere(uuid, uuid) TO %I',
      current_database() || '_admin_api');
  END IF;
  EXECUTE format('ALTER FUNCTION auth._login_cutoff_user_delete() OWNER TO %I', r);
  EXECUTE format('GRANT EXECUTE ON FUNCTION auth._login_cutoff_user_delete() TO %I', owner_name);
  EXECUTE format('GRANT DELETE ON TABLE auth.login_cutoff TO %I', r);
  EXECUTE 'DROP POLICY IF EXISTS login_cutoff_owner ON auth.login_cutoff';
  EXECUTE format(
    'CREATE POLICY login_cutoff_owner ON auth.login_cutoff FOR SELECT TO %I USING (true)',
    owner_name);
  -- catalog._actor calls resolve_grant while the registry trigger runs as the owner.
  EXECUTE format('GRANT EXECUTE ON FUNCTION auth.resolve_grant(text, uuid) TO %I', owner_name);
  -- DEC-525 (after cite lines :54/:58/:78/:81): reclaim login_cutoff_reason + issuer EXECUTE.
  IF to_regprocedure('auth.login_cutoff_reason(uuid, timestamptz)') IS NOT NULL THEN
    EXECUTE format('ALTER FUNCTION auth.login_cutoff_reason(uuid, timestamptz) OWNER TO %I', r);
  END IF;
  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = current_database() || '_issuer')
     AND to_regprocedure('auth.login_cutoff_reason(uuid, timestamptz)') IS NOT NULL THEN
    EXECUTE format('GRANT EXECUTE ON FUNCTION auth.login_cutoff_reason(uuid, timestamptz) TO %I', current_database() || '_issuer');
  END IF;
  -- The login-config UPDATE reads the kept columns. The definer needs SELECT as well as UPDATE.
  -- RLS also needs a SELECT policy: an UPDATE policy alone matches zero rows.
  EXECUTE format('GRANT SELECT, UPDATE ON auth.location_login_config TO %I', r);
  EXECUTE 'DROP POLICY IF EXISTS llc_definer_read ON auth.location_login_config';
  EXECUTE format(
    'CREATE POLICY llc_definer_read ON auth.location_login_config FOR SELECT TO %I USING (true)',
    r);
END
$own$;


-- REQ-068: own status helpers + DML policies without shifting cite lines above.
DO $req068_own$
DECLARE
  r text := current_database() || '_auth_definer';
  fn text;
  owner_name text;
  names text[] := ARRAY[
    'auth.actor_can_client(uuid)',
    'auth.location_signin_allowed(uuid)',
    'auth.assert_location_signin(uuid)',
    'auth._org_audit(text, text, uuid, jsonb)',
    'auth.deactivate_partner(uuid)',
    'auth.deactivate_client(uuid)',
    'auth.deactivate_location(uuid)',
    'auth.activate_partner(uuid)',
    'auth.activate_client(uuid)',
    'auth.activate_location(uuid)',
    'auth.partner_reject_inactive_business_upd()',
    'auth.client_reject_inactive_business_upd()',
    'auth.location_reject_inactive_business_upd()'
  ];
BEGIN
  SELECT pg_get_userbyid(datdba)::text INTO owner_name
    FROM pg_database WHERE datname = current_database();
  FOREACH fn IN ARRAY names LOOP
    IF to_regprocedure(fn) IS NULL THEN
      CONTINUE;
    END IF;
    EXECUTE format('ALTER FUNCTION %s OWNER TO %I', fn, r);
  END LOOP;
  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = current_database() || '_admin_api')
     AND to_regprocedure('auth.deactivate_partner(uuid)') IS NOT NULL THEN
    EXECUTE format(
      'GRANT EXECUTE ON FUNCTION auth.deactivate_partner(uuid), auth.deactivate_client(uuid), auth.deactivate_location(uuid), auth.activate_partner(uuid), auth.activate_client(uuid), auth.activate_location(uuid), auth.location_signin_allowed(uuid), auth.assert_location_signin(uuid), auth.actor_can_client(uuid) TO %I',
      current_database() || '_admin_api');
  END IF;
  IF to_regprocedure('auth.deactivate_partner(uuid)') IS NOT NULL THEN
    EXECUTE format('GRANT SELECT, UPDATE ON auth.partner, auth.client TO %I', r);
    EXECUTE format('GRANT SELECT, UPDATE ON auth.location TO %I', r);
    EXECUTE format('GRANT INSERT ON auth.audit_outbox TO %I', r);
    EXECUTE 'DROP POLICY IF EXISTS partner_definer_select ON auth.partner';
    EXECUTE 'DROP POLICY IF EXISTS partner_definer_update ON auth.partner';
    EXECUTE format('CREATE POLICY partner_definer_select ON auth.partner FOR SELECT TO %I USING (true)', r);
    EXECUTE format('CREATE POLICY partner_definer_update ON auth.partner FOR UPDATE TO %I USING (true) WITH CHECK (true)', r);
    EXECUTE 'DROP POLICY IF EXISTS client_definer_select ON auth.client';
    EXECUTE 'DROP POLICY IF EXISTS client_definer_update ON auth.client';
    EXECUTE format('CREATE POLICY client_definer_select ON auth.client FOR SELECT TO %I USING (true)', r);
    EXECUTE format('CREATE POLICY client_definer_update ON auth.client FOR UPDATE TO %I USING (true) WITH CHECK (true)', r);
    EXECUTE 'DROP POLICY IF EXISTS location_definer_update ON auth.location';
    EXECUTE format('CREATE POLICY location_definer_update ON auth.location FOR UPDATE TO %I USING (true) WITH CHECK (true)', r);
    EXECUTE 'DROP POLICY IF EXISTS audit_outbox_definer_insert ON auth.audit_outbox';
    EXECUTE format('CREATE POLICY audit_outbox_definer_insert ON auth.audit_outbox FOR INSERT TO %I WITH CHECK (true)', r);
  END IF;
END
$req068_own$;

-- A2 plus the two TL overrides. <db>_auth_owner owns every auth table, schemas
-- auth and public, auth.resolver_read_seq, and public.__EFMigrationsHistory.
-- The migrator keeps SELECT on auth tables and DML (not TRUNCATE) on the history
-- table. It has no INSERT, UPDATE, DELETE, or TRUNCATE on auth or catalog.
-- DEC-229 / A2 line 110's TRUNCATE exception is overridden: no TRUNCATE grant.
DO $auth_owner$
DECLARE
  o text := current_database() || '_auth_owner';
  d text := current_database() || '_auth_definer';
  api text := current_database() || '_admin_api';
  login_role text := current_database() || '_login';
  owner_name text;
  t text;
  auth_tables text[] := ARRAY[
    'admin_assignment', 'app_user', 'audit_outbox', 'external_login', 'location',
    'location_login_config', 'location_login_config_change', 'login_cutoff',
    'login_write_principal', 'oidc_replay', 'partner_reason_bounds',
    'request_binding', 'request_session', 'session', 'user_issuer', 'user_location'
  ];
  -- DEC-449 tables (present after 20261123130000+).
  dec449_tables text[] := ARRAY['role', 'screen', 'role_permission'];
  pol text;
BEGIN
  IF NOT EXISTS (
    SELECT 1 FROM pg_roles
     WHERE rolname = o AND NOT rolcanlogin AND NOT rolinherit AND NOT rolsuper
       AND NOT rolbypassrls AND NOT rolcreatedb AND NOT rolcreaterole AND NOT rolreplication
  ) THEN
    RAISE EXCEPTION 'auth owner role % must exist, NOLOGIN NOINHERIT, and not a superuser', o;
  END IF;
  IF EXISTS (SELECT 1 FROM pg_auth_members m JOIN pg_roles r ON r.oid IN (m.roleid, m.member) WHERE r.rolname = o) THEN
    RAISE EXCEPTION 'auth owner role % must have no memberships', o;
  END IF;
  SELECT pg_get_userbyid(datdba)::text INTO owner_name
    FROM pg_database WHERE datname = current_database();
  EXECUTE format('ALTER SCHEMA auth OWNER TO %I', o);
  EXECUTE format('ALTER SCHEMA public OWNER TO %I', o);
  EXECUTE format('GRANT USAGE, CREATE ON SCHEMA auth, public TO %I', owner_name);
  EXECUTE format('ALTER SEQUENCE auth.resolver_read_seq OWNER TO %I', o);
  EXECUTE format('GRANT USAGE, SELECT ON SEQUENCE auth.resolver_read_seq TO %I', d);
  EXECUTE format('ALTER TABLE public."__EFMigrationsHistory" OWNER TO %I', o);
  EXECUTE 'ALTER TABLE public."__EFMigrationsHistory" ENABLE ROW LEVEL SECURITY';
  EXECUTE 'ALTER TABLE public."__EFMigrationsHistory" FORCE ROW LEVEL SECURITY';
  EXECUTE format('REVOKE ALL ON TABLE public."__EFMigrationsHistory" FROM PUBLIC, %I', owner_name);
  EXECUTE format('GRANT SELECT, INSERT, UPDATE, DELETE ON TABLE public."__EFMigrationsHistory" TO %I', owner_name);
  FOREACH pol IN ARRAY ARRAY['select','insert','update','delete'] LOOP
    EXECUTE format('DROP POLICY IF EXISTS %I ON public."__EFMigrationsHistory"', 'ef_history_migrator_' || pol);
  END LOOP;
  EXECUTE format('CREATE POLICY ef_history_migrator_select ON public."__EFMigrationsHistory" FOR SELECT TO %I USING (true)', owner_name);
  EXECUTE format('CREATE POLICY ef_history_migrator_insert ON public."__EFMigrationsHistory" FOR INSERT TO %I WITH CHECK (true)', owner_name);
  EXECUTE format('CREATE POLICY ef_history_migrator_update ON public."__EFMigrationsHistory" FOR UPDATE TO %I USING (true) WITH CHECK (true)', owner_name);
  EXECUTE format('CREATE POLICY ef_history_migrator_delete ON public."__EFMigrationsHistory" FOR DELETE TO %I USING (true)', owner_name);
  FOREACH t IN ARRAY (auth_tables || dec449_tables) LOOP
    IF to_regclass(format('auth.%I', t)) IS NULL THEN
      CONTINUE;
    END IF;
    EXECUTE format('ALTER TABLE auth.%I OWNER TO %I', t, o);
    EXECUTE format('ALTER TABLE auth.%I ENABLE ROW LEVEL SECURITY', t);
    EXECUTE format('ALTER TABLE auth.%I FORCE ROW LEVEL SECURITY', t);
    EXECUTE format('REVOKE ALL ON TABLE auth.%I FROM PUBLIC', t);
    EXECUTE format('REVOKE ALL ON TABLE auth.%I FROM %I', t, owner_name);
    EXECUTE format('GRANT SELECT ON TABLE auth.%I TO %I', t, owner_name);
    EXECUTE format('DROP POLICY IF EXISTS %I ON auth.%I', t || '_owner', t);
    EXECUTE 'DROP POLICY IF EXISTS llc_owner ON auth.location_login_config';
    EXECUTE 'DROP POLICY IF EXISTS llcc_owner ON auth.location_login_config_change';
    EXECUTE 'DROP POLICY IF EXISTS prb_owner ON auth.partner_reason_bounds';
    EXECUTE format('DROP POLICY IF EXISTS %I ON auth.%I', t || '_owner_select', t);
    EXECUTE format('DROP POLICY IF EXISTS %I ON auth.%I', t || '_owner_insert', t);
    EXECUTE format('DROP POLICY IF EXISTS %I ON auth.%I', t || '_owner_update', t);
    EXECUTE format('DROP POLICY IF EXISTS %I ON auth.%I', t || '_owner_delete', t);
    EXECUTE format('CREATE POLICY %I ON auth.%I FOR SELECT TO %I USING (true)', t || '_owner', t, owner_name);
  END LOOP;
  -- Definer grants, re-asserted after ALTER OWNER. Per-command policies replace FOR ALL.
  EXECUTE format('GRANT SELECT ON auth.app_user, auth.user_issuer, auth.external_login, auth.admin_assignment, auth.location TO %I', d);
  EXECUTE format('GRANT SELECT, INSERT, UPDATE, DELETE ON auth.login_cutoff, auth.request_session, auth.request_binding TO %I', d);
  EXECUTE format('GRANT SELECT, INSERT, UPDATE ON auth.partner_reason_bounds TO %I', d);
  EXECUTE format('GRANT SELECT, INSERT ON auth.login_write_principal TO %I', d);
  EXECUTE format('GRANT SELECT, UPDATE ON auth.location_login_config TO %I', d);
  EXECUTE format('GRANT EXECUTE ON FUNCTION auth._last_sa_guard(), auth._last_sa_truncate_guard() TO %I', owner_name);
  PERFORM 1;
  -- Split the definer FOR ALL policies into the commands the functions use.
  EXECUTE 'DROP POLICY IF EXISTS login_cutoff_definer ON auth.login_cutoff';
  EXECUTE format('DROP POLICY IF EXISTS login_cutoff_definer_select ON auth.login_cutoff');
  EXECUTE format('DROP POLICY IF EXISTS login_cutoff_definer_insert ON auth.login_cutoff');
  EXECUTE format('DROP POLICY IF EXISTS login_cutoff_definer_update ON auth.login_cutoff');
  EXECUTE format('DROP POLICY IF EXISTS login_cutoff_definer_delete ON auth.login_cutoff');
  EXECUTE format('CREATE POLICY login_cutoff_definer_select ON auth.login_cutoff FOR SELECT TO %I USING (true)', d);
  EXECUTE format('CREATE POLICY login_cutoff_definer_insert ON auth.login_cutoff FOR INSERT TO %I WITH CHECK (true)', d);
  EXECUTE format('CREATE POLICY login_cutoff_definer_update ON auth.login_cutoff FOR UPDATE TO %I USING (true) WITH CHECK (true)', d);
  EXECUTE format('CREATE POLICY login_cutoff_definer_delete ON auth.login_cutoff FOR DELETE TO %I USING (true)', d);
  EXECUTE 'DROP POLICY IF EXISTS request_session_definer ON auth.request_session';
  EXECUTE format('DROP POLICY IF EXISTS request_session_definer_select ON auth.request_session');
  EXECUTE format('DROP POLICY IF EXISTS request_session_definer_insert ON auth.request_session');
  EXECUTE format('DROP POLICY IF EXISTS request_session_definer_update ON auth.request_session');
  EXECUTE format('DROP POLICY IF EXISTS request_session_definer_delete ON auth.request_session');
  EXECUTE format('CREATE POLICY request_session_definer_select ON auth.request_session FOR SELECT TO %I USING (true)', d);
  EXECUTE format('CREATE POLICY request_session_definer_insert ON auth.request_session FOR INSERT TO %I WITH CHECK (true)', d);
  EXECUTE format('CREATE POLICY request_session_definer_update ON auth.request_session FOR UPDATE TO %I USING (true) WITH CHECK (true)', d);
  EXECUTE format('CREATE POLICY request_session_definer_delete ON auth.request_session FOR DELETE TO %I USING (true)', d);
  EXECUTE 'DROP POLICY IF EXISTS request_binding_definer ON auth.request_binding';
  EXECUTE format('DROP POLICY IF EXISTS request_binding_definer_select ON auth.request_binding');
  EXECUTE format('DROP POLICY IF EXISTS request_binding_definer_insert ON auth.request_binding');
  EXECUTE format('DROP POLICY IF EXISTS request_binding_definer_update ON auth.request_binding');
  EXECUTE format('DROP POLICY IF EXISTS request_binding_definer_delete ON auth.request_binding');
  EXECUTE format('CREATE POLICY request_binding_definer_select ON auth.request_binding FOR SELECT TO %I USING (true)', d);
  EXECUTE format('CREATE POLICY request_binding_definer_insert ON auth.request_binding FOR INSERT TO %I WITH CHECK (true)', d);
  EXECUTE format('CREATE POLICY request_binding_definer_update ON auth.request_binding FOR UPDATE TO %I USING (true) WITH CHECK (true)', d);
  EXECUTE format('CREATE POLICY request_binding_definer_delete ON auth.request_binding FOR DELETE TO %I USING (true)', d);
  EXECUTE 'DROP POLICY IF EXISTS prb_definer ON auth.partner_reason_bounds';
  EXECUTE 'DROP POLICY IF EXISTS prb_definer_select ON auth.partner_reason_bounds';
  EXECUTE 'DROP POLICY IF EXISTS prb_definer_insert ON auth.partner_reason_bounds';
  EXECUTE 'DROP POLICY IF EXISTS prb_definer_update ON auth.partner_reason_bounds';
  EXECUTE format('CREATE POLICY prb_definer_select ON auth.partner_reason_bounds FOR SELECT TO %I USING (true)', d);
  EXECUTE format('CREATE POLICY prb_definer_insert ON auth.partner_reason_bounds FOR INSERT TO %I WITH CHECK (true)', d);
  EXECUTE format('CREATE POLICY prb_definer_update ON auth.partner_reason_bounds FOR UPDATE TO %I USING (true) WITH CHECK (true)', d);
  EXECUTE 'DROP POLICY IF EXISTS login_write_principal_definer ON auth.login_write_principal';
  EXECUTE 'DROP POLICY IF EXISTS login_write_principal_definer_select ON auth.login_write_principal';
  EXECUTE 'DROP POLICY IF EXISTS login_write_principal_definer_insert ON auth.login_write_principal';
  EXECUTE format('CREATE POLICY login_write_principal_definer_select ON auth.login_write_principal FOR SELECT TO %I USING (true)', d);
  EXECUTE format('CREATE POLICY login_write_principal_definer_insert ON auth.login_write_principal FOR INSERT TO %I WITH CHECK (true)', d);
  EXECUTE 'DROP POLICY IF EXISTS app_user_definer ON auth.app_user';
  EXECUTE format('CREATE POLICY app_user_definer ON auth.app_user FOR SELECT TO %I USING (true)', d);
  EXECUTE 'DROP POLICY IF EXISTS external_login_definer ON auth.external_login';
  EXECUTE format('CREATE POLICY external_login_definer ON auth.external_login FOR SELECT TO %I USING (true)', d);
  -- admin_api: split FOR ALL, keep the predicates and the grants.
  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = api) THEN
    EXECUTE format('GRANT SELECT, INSERT ON auth.location TO %I', api);
    EXECUTE format('GRANT UPDATE (name) ON auth.location TO %I', api);
    EXECUTE format('REVOKE UPDATE ON TABLE auth.location_login_config FROM %I', api);
    EXECUTE format('GRANT SELECT, INSERT ON auth.location_login_config TO %I', api);
    EXECUTE format('GRANT SELECT, INSERT ON auth.location_login_config_change TO %I', api);
    EXECUTE format('GRANT SELECT, INSERT ON auth.partner_reason_bounds TO %I', api);
    EXECUTE format('GRANT UPDATE (reason_min_length, reason_max_length, updated_by, updated_at, row_version) ON auth.partner_reason_bounds TO %I', api);
    EXECUTE format('GRANT INSERT ON auth.audit_outbox TO %I', api);
    EXECUTE 'DROP POLICY IF EXISTS location_admin ON auth.location';
    EXECUTE 'DROP POLICY IF EXISTS location_admin_select ON auth.location';
    EXECUTE 'DROP POLICY IF EXISTS location_admin_insert ON auth.location';
    EXECUTE 'DROP POLICY IF EXISTS location_admin_update ON auth.location';
    EXECUTE format('CREATE POLICY location_admin_select ON auth.location FOR SELECT TO %I USING (auth.actor_can_location(partner_id, location_id))', api);
    EXECUTE format('CREATE POLICY location_admin_insert ON auth.location FOR INSERT TO %I WITH CHECK (auth.actor_can_location(partner_id, location_id))', api);
    EXECUTE format('CREATE POLICY location_admin_update ON auth.location FOR UPDATE TO %I USING (auth.actor_can_location(partner_id, location_id)) WITH CHECK (auth.actor_can_location(partner_id, location_id))', api);
    EXECUTE 'DROP POLICY IF EXISTS llc_admin ON auth.location_login_config';
    EXECUTE 'DROP POLICY IF EXISTS llc_admin_select ON auth.location_login_config';
    EXECUTE 'DROP POLICY IF EXISTS llc_admin_insert ON auth.location_login_config';
    EXECUTE format($p$CREATE POLICY llc_admin_select ON auth.location_login_config FOR SELECT TO %I USING (EXISTS (SELECT 1 FROM auth.location l WHERE l.location_id = location_login_config.location_id))$p$, api);
    EXECUTE format($p$CREATE POLICY llc_admin_insert ON auth.location_login_config FOR INSERT TO %I WITH CHECK (EXISTS (SELECT 1 FROM auth.location l WHERE l.location_id = location_login_config.location_id))$p$, api);
    EXECUTE 'DROP POLICY IF EXISTS llcc_admin ON auth.location_login_config_change';
    EXECUTE 'DROP POLICY IF EXISTS llcc_admin_select ON auth.location_login_config_change';
    EXECUTE 'DROP POLICY IF EXISTS llcc_admin_insert ON auth.location_login_config_change';
    EXECUTE format($p$CREATE POLICY llcc_admin_select ON auth.location_login_config_change FOR SELECT TO %I USING (EXISTS (SELECT 1 FROM auth.location l WHERE l.location_id = location_login_config_change.location_id))$p$, api);
    EXECUTE format($p$CREATE POLICY llcc_admin_insert ON auth.location_login_config_change FOR INSERT TO %I WITH CHECK (EXISTS (SELECT 1 FROM auth.location l WHERE l.location_id = location_login_config_change.location_id))$p$, api);
    EXECUTE 'DROP POLICY IF EXISTS audit_outbox_admin ON auth.audit_outbox';
    EXECUTE format('CREATE POLICY audit_outbox_admin ON auth.audit_outbox FOR INSERT TO %I WITH CHECK (true)', api);
  END IF;
  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = login_role) THEN
    EXECUTE format('GRANT SELECT ON auth.location, auth.location_login_config TO %I', login_role);
    EXECUTE format('GRANT SELECT ON auth.app_user, auth.external_login, auth.user_location TO %I', login_role);
    EXECUTE format('GRANT INSERT ON auth.audit_outbox TO %I', login_role);
    EXECUTE format('GRANT SELECT, INSERT, DELETE ON auth.oidc_replay TO %I', login_role);
    EXECUTE format('GRANT SELECT, INSERT, DELETE ON auth.session TO %I', login_role);
    EXECUTE format('GRANT UPDATE (last_seen_at, revoked_at, revoked_reason, interactive_used_at, handoff_used_at, cage_consumed_at, code_issued) ON auth.session TO %I', login_role);
    EXECUTE 'DROP POLICY IF EXISTS app_user_login ON auth.app_user';
    EXECUTE format('CREATE POLICY app_user_login ON auth.app_user FOR SELECT TO %I USING (true)', login_role);
    EXECUTE 'DROP POLICY IF EXISTS external_login_login ON auth.external_login';
    EXECUTE format('CREATE POLICY external_login_login ON auth.external_login FOR SELECT TO %I USING (true)', login_role);
    EXECUTE 'DROP POLICY IF EXISTS user_location_login ON auth.user_location';
    EXECUTE format('CREATE POLICY user_location_login ON auth.user_location FOR SELECT TO %I USING (true)', login_role);
    EXECUTE 'DROP POLICY IF EXISTS audit_outbox_login ON auth.audit_outbox';
    EXECUTE format('CREATE POLICY audit_outbox_login ON auth.audit_outbox FOR INSERT TO %I WITH CHECK (true)', login_role);
    EXECUTE 'DROP POLICY IF EXISTS oidc_replay_login_select ON auth.oidc_replay';
    EXECUTE 'DROP POLICY IF EXISTS oidc_replay_login_insert ON auth.oidc_replay';
    EXECUTE 'DROP POLICY IF EXISTS oidc_replay_login_delete ON auth.oidc_replay';
    EXECUTE format('CREATE POLICY oidc_replay_login_select ON auth.oidc_replay FOR SELECT TO %I USING (true)', login_role);
    EXECUTE format('CREATE POLICY oidc_replay_login_insert ON auth.oidc_replay FOR INSERT TO %I WITH CHECK (true)', login_role);
    EXECUTE format('CREATE POLICY oidc_replay_login_delete ON auth.oidc_replay FOR DELETE TO %I USING (true)', login_role);
    EXECUTE 'DROP POLICY IF EXISTS session_login_select ON auth.session';
    EXECUTE 'DROP POLICY IF EXISTS session_login_insert ON auth.session';
    EXECUTE 'DROP POLICY IF EXISTS session_login_delete ON auth.session';
    EXECUTE 'DROP POLICY IF EXISTS session_login_update ON auth.session';
    EXECUTE format('CREATE POLICY session_login_select ON auth.session FOR SELECT TO %I USING (true)', login_role);
    EXECUTE format('CREATE POLICY session_login_insert ON auth.session FOR INSERT TO %I WITH CHECK (true)', login_role);
    EXECUTE format('CREATE POLICY session_login_delete ON auth.session FOR DELETE TO %I USING (true)', login_role);
    EXECUTE format('CREATE POLICY session_login_update ON auth.session FOR UPDATE TO %I USING (true) WITH CHECK (true)', login_role);
  END IF;
END
$auth_owner$;

-- DEC-449 / DEC-390: SA roles grid definers + table ownership.
DO $dec449_own$
DECLARE
  r text := current_database() || '_auth_definer';
  api text := current_database() || '_admin_api';
  owner_name text;
  fn text;
  names text[] := ARRAY[
    'auth._role_permission_max_guard()',
    'auth.role_level(text, text)',
    'auth._strength_screen(text)',
    'auth.role_stronger_than(text, text)',
    'auth.role_breaks_deactivate_children(text)',
    'auth._role_audit(text, text, jsonb, text)',
    'auth._require_sa_grid()',
    'auth._actor_holds_role(text)',
    'auth._validate_reason(text)',
    'auth.list_roles()',
    'auth.role_holders(text)',
    'auth.get_role_permissions(text)',
    'auth.save_role_levels(text, integer, jsonb, text)',
    'auth._signout_role_holders(text)',
    'auth.create_custom_role(text, text)',
    'auth.rename_role(text, text, integer, text)',
    'auth.set_role_active(text, boolean, integer, text)',
    'auth.release_check_findings()',
    'auth.screen_level_for_wire(text, text)',
    -- B1 / DEC-444 fix1: DEC-529 trigger body must be owned by definer (not migrator).
    'auth.admin_assignment_refuse_inactive_role()'
  ];
BEGIN
  SELECT pg_get_userbyid(datdba)::text INTO owner_name
    FROM pg_database WHERE datname = current_database();
  FOREACH fn IN ARRAY names LOOP
    IF to_regprocedure(fn) IS NULL THEN
      CONTINUE;
    END IF;
    EXECUTE format('ALTER FUNCTION %s OWNER TO %I', fn, r);
  END LOOP;
  IF to_regclass('auth.role') IS NOT NULL THEN
    EXECUTE format('GRANT SELECT, INSERT, UPDATE ON auth.role TO %I', r);
    EXECUTE format('GRANT SELECT ON auth.screen TO %I', r);
    EXECUTE format('GRANT SELECT, INSERT, UPDATE, DELETE ON auth.role_permission TO %I', r);
    EXECUTE format('GRANT SELECT, UPDATE ON auth.admin_assignment TO %I', r);
    EXECUTE format('GRANT SELECT ON auth.app_user, auth.external_login, auth.partner, auth.client, auth.location TO %I', r);
    EXECUTE format('GRANT INSERT ON auth.audit_outbox TO %I', r);
    -- DEC-460 / SA I1: per-command policies (match :221); no FOR ALL.
    EXECUTE 'DROP POLICY IF EXISTS role_definer ON auth.role';
    EXECUTE 'DROP POLICY IF EXISTS role_definer_select ON auth.role';
    EXECUTE 'DROP POLICY IF EXISTS role_definer_insert ON auth.role';
    EXECUTE 'DROP POLICY IF EXISTS role_definer_update ON auth.role';
    EXECUTE format('CREATE POLICY role_definer_select ON auth.role FOR SELECT TO %I USING (true)', r);
    EXECUTE format('CREATE POLICY role_definer_insert ON auth.role FOR INSERT TO %I WITH CHECK (true)', r);
    EXECUTE format('CREATE POLICY role_definer_update ON auth.role FOR UPDATE TO %I USING (true) WITH CHECK (true)', r);
    EXECUTE 'DROP POLICY IF EXISTS screen_definer ON auth.screen';
    EXECUTE 'DROP POLICY IF EXISTS screen_definer_select ON auth.screen';
    EXECUTE format('CREATE POLICY screen_definer_select ON auth.screen FOR SELECT TO %I USING (true)', r);
    EXECUTE 'DROP POLICY IF EXISTS role_permission_definer ON auth.role_permission';
    EXECUTE 'DROP POLICY IF EXISTS role_permission_definer_select ON auth.role_permission';
    EXECUTE 'DROP POLICY IF EXISTS role_permission_definer_insert ON auth.role_permission';
    EXECUTE 'DROP POLICY IF EXISTS role_permission_definer_update ON auth.role_permission';
    EXECUTE 'DROP POLICY IF EXISTS role_permission_definer_delete ON auth.role_permission';
    EXECUTE format('CREATE POLICY role_permission_definer_select ON auth.role_permission FOR SELECT TO %I USING (true)', r);
    EXECUTE format('CREATE POLICY role_permission_definer_insert ON auth.role_permission FOR INSERT TO %I WITH CHECK (true)', r);
    EXECUTE format('CREATE POLICY role_permission_definer_update ON auth.role_permission FOR UPDATE TO %I USING (true) WITH CHECK (true)', r);
    EXECUTE format('CREATE POLICY role_permission_definer_delete ON auth.role_permission FOR DELETE TO %I USING (true)', r);
  END IF;
  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = api)
     AND to_regprocedure('auth.list_roles()') IS NOT NULL THEN
    -- DEC-460 / SA I1: no EXECUTE on role_level / role_stronger_than (no SA check in those functions).
    EXECUTE format(
      'GRANT EXECUTE ON FUNCTION auth.list_roles(), auth.role_holders(text), auth.get_role_permissions(text), auth.save_role_levels(text, integer, jsonb, text), auth.create_custom_role(text, text), auth.rename_role(text, text, integer, text), auth.set_role_active(text, boolean, integer, text), auth.release_check_findings() TO %I',
      api);
    IF to_regprocedure('auth.role_level(text, text)') IS NOT NULL THEN
      EXECUTE format('REVOKE ALL ON FUNCTION auth.role_level(text, text) FROM %I', api);
    END IF;
    IF to_regprocedure('auth.role_stronger_than(text, text)') IS NOT NULL THEN
      EXECUTE format('REVOKE ALL ON FUNCTION auth.role_stronger_than(text, text) FROM %I', api);
    END IF;
    IF to_regprocedure('auth.screen_level_for_wire(text, text)') IS NOT NULL THEN
      EXECUTE format('GRANT EXECUTE ON FUNCTION auth.screen_level_for_wire(text, text) TO %I', api);
    END IF;
    -- No table grants for admin_api on role/screen/role_permission.
    EXECUTE format('REVOKE ALL ON TABLE auth.role, auth.screen, auth.role_permission FROM %I', api);
  END IF;
END
$dec449_own$;

-- Location Options screen (migrations 20261130120000_LocationOptions and 20261201120000_LocationOptionsActorName,
-- which gave the write function its eleventh argument): definers + table access.
DO $location_options_own$
DECLARE
  r text := current_database() || '_auth_definer';
  api text := current_database() || '_admin_api';
  fn text;
  names text[] := ARRAY[
    'auth._actor_views_location(uuid)',
    'auth._location_options_state(uuid)',
    'auth.get_location_options(uuid)',
    'auth.save_location_options(uuid, bigint, text, integer, text, integer, integer, integer, jsonb, integer, text)',
    'auth.list_location_options_changes(uuid)'
  ];
BEGIN
  FOREACH fn IN ARRAY names LOOP
    IF to_regprocedure(fn) IS NULL THEN
      CONTINUE;
    END IF;
    EXECUTE format('ALTER FUNCTION %s OWNER TO %I', fn, r);
  END LOOP;
  IF to_regclass('auth.location_options') IS NOT NULL THEN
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
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = api) THEN
      -- No table grants for admin_api: it reads and writes through the three functions only.
      EXECUTE format('REVOKE ALL ON TABLE auth.location_options, auth.location_options_change FROM %I', api);
      EXECUTE format(
        'GRANT EXECUTE ON FUNCTION auth.get_location_options(uuid), auth.save_location_options(uuid, bigint, text, integer, text, integer, integer, integer, jsonb, integer, text), auth.list_location_options_changes(uuid) TO %I',
        api);
    END IF;
  END IF;
END
$location_options_own$;

-- Master tables (migration 20261202120000_MasterTables): definers + table access. No DELETE for anyone.
DO $master_tables_own$
DECLARE
  r text := current_database() || '_auth_definer';
  api text := current_database() || '_admin_api';
  fn text;
  k text;
  t text;
  names text[] := ARRAY[
    'auth._master_table(text)',
    'auth.list_master_values(text)',
    'auth.add_master_value(text, text, text, text, text)',
    'auth.update_master_value(text, uuid, bigint, text, text, text, text)',
    'auth.set_master_value_active(text, uuid, bigint, boolean, text)',
    'auth._location_supported_version(uuid)',
    'auth.get_location_supported_types(uuid)',
    'auth.save_location_supported_types(uuid, bigint, jsonb, text)'
  ];
BEGIN
  FOREACH fn IN ARRAY names LOOP
    IF to_regprocedure(fn) IS NULL THEN
      CONTINUE;
    END IF;
    EXECUTE format('ALTER FUNCTION %s OWNER TO %I', fn, r);
  END LOOP;
  IF to_regclass('auth.transaction_type') IS NOT NULL THEN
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
        IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = api) THEN
          -- No table grants for admin_api: it reads and writes through the functions only.
          EXECUTE format('REVOKE ALL ON TABLE auth.%I FROM %I', t, api);
        END IF;
      END LOOP;
    END LOOP;
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = api) THEN
      EXECUTE format(
        'GRANT EXECUTE ON FUNCTION auth.list_master_values(text), auth.add_master_value(text, text, text, text, text), auth.update_master_value(text, uuid, bigint, text, text, text, text), auth.set_master_value_active(text, uuid, bigint, boolean, text), auth.get_location_supported_types(uuid), auth.save_location_supported_types(uuid, bigint, jsonb, text) TO %I',
        api);
    END IF;
  END IF;
END
$master_tables_own$;

-- Fee configuration (migration 20261203120000_FeeConfiguration): definers + table access. No DELETE for anyone.
DO $fee_configuration_own$
DECLARE
  r text := current_database() || '_auth_definer';
  api text := current_database() || '_admin_api';
  fn text;
  t text;
  names text[] := ARRAY[
    'auth._master_kinds()',
    'auth._actor_edits_location(uuid)',
    'auth.list_location_player_tiers(uuid)',
    'auth.save_location_player_tier(uuid, uuid, bigint, text, text, text)',
    'auth.set_location_player_tier_active(uuid, uuid, bigint, boolean, text)',
    'auth._location_fee_clash(uuid, uuid, uuid, uuid, uuid, date, numeric, numeric)',
    'auth.get_location_fees(uuid)',
    'auth.save_location_fee(uuid, uuid, bigint, jsonb, text)',
    'auth.set_location_fee_state(uuid, uuid, bigint, text, text)'
  ];
BEGIN
  FOREACH fn IN ARRAY names LOOP
    IF to_regprocedure(fn) IS NULL THEN
      CONTINUE;
    END IF;
    EXECUTE format('ALTER FUNCTION %s OWNER TO %I', fn, r);
  END LOOP;
  IF to_regclass('auth.location_fee') IS NOT NULL THEN
    FOREACH t IN ARRAY ARRAY['terminal_type', 'location_terminal_type', 'location_player_tier', 'location_fee'] LOOP
      EXECUTE format('GRANT SELECT, INSERT, UPDATE ON auth.%I TO %I', t, r);
      EXECUTE format('DROP POLICY IF EXISTS %I ON auth.%I', t || '_definer_select', t);
      EXECUTE format('DROP POLICY IF EXISTS %I ON auth.%I', t || '_definer_insert', t);
      EXECUTE format('DROP POLICY IF EXISTS %I ON auth.%I', t || '_definer_update', t);
      EXECUTE format('CREATE POLICY %I ON auth.%I FOR SELECT TO %I USING (true)', t || '_definer_select', t, r);
      EXECUTE format('CREATE POLICY %I ON auth.%I FOR INSERT TO %I WITH CHECK (true)', t || '_definer_insert', t, r);
      EXECUTE format('CREATE POLICY %I ON auth.%I FOR UPDATE TO %I USING (true) WITH CHECK (true)', t || '_definer_update', t, r);
      IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = api) THEN
        -- No table grants for admin_api: it reads and writes through the functions only.
        EXECUTE format('REVOKE ALL ON TABLE auth.%I FROM %I', t, api);
      END IF;
    END LOOP;
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = api) THEN
      EXECUTE format(
        'GRANT EXECUTE ON FUNCTION auth.list_location_player_tiers(uuid), auth.save_location_player_tier(uuid, uuid, bigint, text, text, text), auth.set_location_player_tier_active(uuid, uuid, bigint, boolean, text), auth.get_location_fees(uuid), auth.save_location_fee(uuid, uuid, bigint, jsonb, text), auth.set_location_fee_state(uuid, uuid, bigint, text, text) TO %I',
        api);
    END IF;
  END IF;
END
$fee_configuration_own$;

-- Fee lookup (migration 20261205120000_FeeLookup): the definer role owns the lookup, the quote and the
-- tidy-up job. The Admin API may run the quote and the job; the helpers are for the functions only.
DO $fee_lookup_own$
DECLARE
  r text := current_database() || '_auth_definer';
  api text := current_database() || '_admin_api';
  fn text;
  names text[] := ARRAY[
    'auth._location_today(uuid)',
    'auth._location_fee_replaced(uuid, date)',
    'auth._location_fee_for(uuid, uuid, uuid, uuid, numeric, date)',
    'auth._quote_location_fee(uuid, uuid, uuid, uuid, numeric, date)',
    'auth.quote_location_fee(uuid, uuid, uuid, uuid, numeric)',
    'auth.retire_replaced_fees()'
  ];
BEGIN
  FOREACH fn IN ARRAY names LOOP
    IF to_regprocedure(fn) IS NULL THEN
      CONTINUE;
    END IF;
    EXECUTE format('ALTER FUNCTION %s OWNER TO %I', fn, r);
  END LOOP;
  IF to_regprocedure('auth.retire_replaced_fees()') IS NOT NULL
     AND EXISTS (SELECT 1 FROM pg_roles WHERE rolname = api) THEN
    EXECUTE format(
      'GRANT EXECUTE ON FUNCTION auth.quote_location_fee(uuid, uuid, uuid, uuid, numeric), auth.retire_replaced_fees() TO %I',
      api);
  END IF;
END
$fee_lookup_own$;

-- Database sign-in (migration 20261206120000_DbLogin). The definer role owns the functions and is
-- the only role that can touch the credential tables: the migration user loses its own access here,
-- so a password hash or an authenticator secret is read only inside a function. The login service
-- runs the sign-in functions; the two server commands stay with the database owner.
DO $db_login_own$
DECLARE
  r text := current_database() || '_auth_definer';
  l text := current_database() || '_login';
  owner_name text;
  fn text;
  t text;
  names text[] := ARRAY[
    'auth.login_event(text, text, uuid, jsonb, text, text)',
    'auth.login_find(text)',
    'auth.login_failed(uuid, integer, integer)',
    'auth.login_code_used(uuid, bigint)',
    'auth.login_completed(uuid)',
    'auth.login_password_history(uuid)',
    'auth.login_set_password(uuid, bytea, bytea, integer)',
    'auth.login_set_authenticator(uuid, bytea, bigint)',
    'auth.create_super_admin_login(text, text, bytea, bytea, integer, integer, boolean)',
    'auth.reset_super_admin_login(text, bytea, bytea, integer, integer)'
  ];
BEGIN
  IF to_regclass('auth.user_credential') IS NULL THEN
    RETURN;
  END IF;
  SELECT pg_get_userbyid(datdba)::text INTO owner_name
    FROM pg_database WHERE datname = current_database();
  FOREACH fn IN ARRAY names LOOP
    IF to_regprocedure(fn) IS NULL THEN
      CONTINUE;
    END IF;
    EXECUTE format('ALTER FUNCTION %s OWNER TO %I', fn, r);
    EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC, %I', fn, owner_name);
  END LOOP;
  FOREACH t IN ARRAY ARRAY['user_credential', 'user_password_history', 'login_setting'] LOOP
    EXECUTE format('DROP POLICY IF EXISTS %I ON auth.%I', t || '_owner', t);
    EXECUTE format('REVOKE ALL ON TABLE auth.%I FROM PUBLIC', t);
    EXECUTE format('DROP POLICY IF EXISTS %I ON auth.%I', t || '_definer_select', t);
    EXECUTE format('DROP POLICY IF EXISTS %I ON auth.%I', t || '_definer_insert', t);
    EXECUTE format('DROP POLICY IF EXISTS %I ON auth.%I', t || '_definer_update', t);
    EXECUTE format('DROP POLICY IF EXISTS %I ON auth.%I', t || '_definer_delete', t);
    EXECUTE format('CREATE POLICY %I ON auth.%I FOR SELECT TO %I USING (true)', t || '_definer_select', t, r);
  END LOOP;
  EXECUTE format('GRANT SELECT, INSERT, UPDATE ON auth.user_credential TO %I', r);
  EXECUTE format('CREATE POLICY user_credential_definer_insert ON auth.user_credential FOR INSERT TO %I WITH CHECK (true)', r);
  EXECUTE format('CREATE POLICY user_credential_definer_update ON auth.user_credential FOR UPDATE TO %I USING (true) WITH CHECK (true)', r);
  EXECUTE format('GRANT SELECT, INSERT, DELETE ON auth.user_password_history TO %I', r);
  EXECUTE format('CREATE POLICY user_password_history_definer_insert ON auth.user_password_history FOR INSERT TO %I WITH CHECK (true)', r);
  EXECUTE format('CREATE POLICY user_password_history_definer_delete ON auth.user_password_history FOR DELETE TO %I USING (true)', r);
  EXECUTE format('GRANT SELECT ON auth.login_setting TO %I', r);
  -- The server command makes a user, binds it to the login service and gives it the Super Admin
  -- role. Nothing else in the definer role inserts into these three tables.
  FOREACH t IN ARRAY ARRAY['app_user', 'user_issuer', 'admin_assignment'] LOOP
    EXECUTE format('GRANT INSERT ON auth.%I TO %I', t, r);
    EXECUTE format('DROP POLICY IF EXISTS %I ON auth.%I', t || '_definer_insert', t);
    EXECUTE format('CREATE POLICY %I ON auth.%I FOR INSERT TO %I WITH CHECK (true)', t || '_definer_insert', t, r);
  END LOOP;
  EXECUTE format(
    'GRANT EXECUTE ON FUNCTION auth.create_super_admin_login(text, text, bytea, bytea, integer, integer, boolean), '
    || 'auth.reset_super_admin_login(text, bytea, bytea, integer, integer) TO %I', owner_name);
  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = l) THEN
    EXECUTE format('REVOKE ALL ON TABLE auth.user_credential, auth.user_password_history, auth.login_setting FROM %I', l);
    EXECUTE format(
      'GRANT EXECUTE ON FUNCTION auth.login_event(text, text, uuid, jsonb, text, text), auth.login_find(text), '
      || 'auth.login_failed(uuid, integer, integer), auth.login_code_used(uuid, bigint), auth.login_completed(uuid), '
      || 'auth.login_password_history(uuid), auth.login_set_password(uuid, bytea, bytea, integer), '
      || 'auth.login_set_authenticator(uuid, bytea, bigint) TO %I', l);
  END IF;
END
$db_login_own$;

-- Sign-in rules (migration 20261207120000_SignInRules): definers + table access. The admins' rule
-- lives in auth.login_setting, which the definer role could only read until now.
DO $sign_in_rules_own$
DECLARE
  r text := current_database() || '_auth_definer';
  api text := current_database() || '_admin_api';
  owner_name text := (SELECT pg_get_userbyid(d.datdba) FROM pg_database d WHERE d.datname = current_database());
  fn text;
  t text;
  names text[] := ARRAY[
    'auth._sign_in_actor_name(text)',
    'auth.get_admin_sign_in_rule()',
    'auth.save_admin_sign_in_rule(bigint, integer, text)',
    'auth.get_location_sign_in_rule(uuid)',
    'auth.save_location_sign_in_rule(uuid, bigint, text, uuid, boolean, integer, text)',
    'auth.list_sign_in_rule_changes(uuid)'
  ];
BEGIN
  IF to_regclass('auth.location_sign_in_rule') IS NULL THEN
    RETURN;
  END IF;
  FOREACH fn IN ARRAY names LOOP
    IF to_regprocedure(fn) IS NULL THEN
      CONTINUE;
    END IF;
    EXECUTE format('ALTER FUNCTION %s OWNER TO %I', fn, r);
    EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC', fn);
  END LOOP;
  FOREACH t IN ARRAY ARRAY['location_sign_in_rule', 'sign_in_rule_change', 'user_entra_login'] LOOP
    EXECUTE format('REVOKE ALL ON TABLE auth.%I FROM PUBLIC', t);
    EXECUTE format('DROP POLICY IF EXISTS %I ON auth.%I', t || '_definer_select', t);
    EXECUTE format('DROP POLICY IF EXISTS %I ON auth.%I', t || '_definer_insert', t);
    EXECUTE format('DROP POLICY IF EXISTS %I ON auth.%I', t || '_definer_update', t);
    EXECUTE format('CREATE POLICY %I ON auth.%I FOR SELECT TO %I USING (true)', t || '_definer_select', t, r);
    EXECUTE format('CREATE POLICY %I ON auth.%I FOR INSERT TO %I WITH CHECK (true)', t || '_definer_insert', t, r);
  END LOOP;
  EXECUTE format('GRANT SELECT, INSERT, UPDATE ON auth.location_sign_in_rule TO %I', r);
  EXECUTE format('CREATE POLICY location_sign_in_rule_definer_update ON auth.location_sign_in_rule FOR UPDATE TO %I USING (true) WITH CHECK (true)', r);
  EXECUTE format('GRANT SELECT, INSERT ON auth.sign_in_rule_change TO %I', r);
  EXECUTE format('GRANT SELECT, INSERT ON auth.user_entra_login TO %I', r);
  EXECUTE format('GRANT SELECT ON auth.partner, auth.client TO %I', r);
  EXECUTE format('GRANT SELECT, UPDATE ON auth.login_setting TO %I', r);
  EXECUTE 'DROP POLICY IF EXISTS login_setting_definer_update ON auth.login_setting';
  EXECUTE format('CREATE POLICY login_setting_definer_update ON auth.login_setting FOR UPDATE TO %I USING (true) WITH CHECK (true)', r);
  EXECUTE format('GRANT SELECT ON auth.location, auth.admin_assignment TO %I', r);
  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = api) THEN
    EXECUTE format('REVOKE ALL ON TABLE auth.location_sign_in_rule, auth.sign_in_rule_change, auth.login_setting, auth.user_entra_login FROM %I', api);
    EXECUTE format(
      'GRANT EXECUTE ON FUNCTION auth.get_admin_sign_in_rule(), auth.save_admin_sign_in_rule(bigint, integer, text), '
      || 'auth.get_location_sign_in_rule(uuid), auth.save_location_sign_in_rule(uuid, bigint, text, uuid, boolean, integer, text), '
      || 'auth.list_sign_in_rule_changes(uuid) TO %I', api);
  END IF;
END
$sign_in_rules_own$;

-- Entra sign-in and user profiles (migration 20261208120000_EntraSignIn). auth.create_user_login is
-- owned here: this migration replaced the stage 2 function with one that takes the person's names.
DO $entra_sign_in_own$
DECLARE
  r text := current_database() || '_auth_definer';
  api text := current_database() || '_admin_api';
  l text := current_database() || '_login';
  owner_name text := (SELECT pg_get_userbyid(d.datdba) FROM pg_database d WHERE d.datname = current_database());
  fn text;
  create_fn text;
BEGIN
  IF to_regclass('auth.location_sign_in_rule') IS NULL THEN
    RETURN;
  END IF;
  -- The stage 3 signature when that migration has run, else the stage 2 one.
  create_fn := CASE
    WHEN to_regprocedure('auth.create_user_login(text, uuid, uuid, uuid[], text, text, text, bytea, bytea, integer, integer, text, text)') IS NOT NULL
      THEN 'auth.create_user_login(text, uuid, uuid, uuid[], text, text, text, bytea, bytea, integer, integer, text, text)'
    WHEN to_regprocedure('auth.create_user_login(text, uuid, uuid, uuid[], text, text, text, bytea, bytea, integer, integer)') IS NOT NULL
      THEN 'auth.create_user_login(text, uuid, uuid, uuid[], text, text, text, bytea, bytea, integer, integer)'
  END;
  IF create_fn IS NOT NULL THEN
    EXECUTE format('ALTER FUNCTION %s OWNER TO %I', create_fn, r);
    EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC', create_fn);
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = api) THEN
      EXECUTE format('GRANT EXECUTE ON FUNCTION %s TO %I', create_fn, api);
    END IF;
  END IF;
  IF to_regclass('auth.user_profile') IS NULL THEN
    RETURN;
  END IF;
  fn := 'auth.login_entra(uuid, text, uuid)';
  EXECUTE format('ALTER FUNCTION %s OWNER TO %I', fn, r);
  EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC, %I', fn, owner_name);
  EXECUTE 'REVOKE ALL ON TABLE auth.user_profile FROM PUBLIC';
  EXECUTE 'DROP POLICY IF EXISTS user_profile_definer_select ON auth.user_profile';
  EXECUTE 'DROP POLICY IF EXISTS user_profile_definer_insert ON auth.user_profile';
  EXECUTE format('CREATE POLICY user_profile_definer_select ON auth.user_profile FOR SELECT TO %I USING (true)', r);
  EXECUTE format('CREATE POLICY user_profile_definer_insert ON auth.user_profile FOR INSERT TO %I WITH CHECK (true)', r);
  EXECUTE format('GRANT SELECT, INSERT ON auth.user_profile TO %I', r);
  -- The first Microsoft sign-in records the account's id on the person's row.
  EXECUTE format('GRANT UPDATE ON auth.user_entra_login TO %I', r);
  EXECUTE 'DROP POLICY IF EXISTS user_entra_login_definer_update ON auth.user_entra_login';
  EXECUTE format('CREATE POLICY user_entra_login_definer_update ON auth.user_entra_login FOR UPDATE TO %I USING (true) WITH CHECK (true)', r);
  EXECUTE format('GRANT SELECT ON auth.app_user TO %I', r);
  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = api) THEN
    EXECUTE format('REVOKE ALL ON TABLE auth.user_profile FROM %I', api);
  END IF;
  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = l) THEN
    EXECUTE format('REVOKE ALL ON TABLE auth.user_profile, auth.user_entra_login FROM %I', l);
    EXECUTE format('GRANT EXECUTE ON FUNCTION %s TO %I', fn, l);
  END IF;
END
$entra_sign_in_own$;

-- The Users screen (migration 20261209120000_UserAdmin): definers + the table access they need.
-- Until now the definer role could not change auth.app_user or auth.user_profile.
DO $user_admin_own$
DECLARE
  r text := current_database() || '_auth_definer';
  api text := current_database() || '_admin_api';
  l text := current_database() || '_login';
  owner_name text := (SELECT pg_get_userbyid(d.datdba) FROM pg_database d WHERE d.datname = current_database());
  fn text;
  names text[] := ARRAY[
    'auth._user_scopes()',
    'auth._actor_manages_user(uuid, text, uuid, uuid)',
    'auth._user_view(uuid)',
    'auth.list_users(uuid, uuid, text, text)',
    'auth.get_user(uuid)',
    'auth.update_user(uuid, text, text, text, uuid[])',
    'auth.set_user_status(uuid, text)',
    'auth.reset_user_password(uuid, bytea, bytea, integer, integer)'
  ];
BEGIN
  IF to_regclass('auth.user_removal') IS NULL THEN
    RETURN;
  END IF;
  FOREACH fn IN ARRAY names LOOP
    EXECUTE format('ALTER FUNCTION %s OWNER TO %I', fn, r);
    EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC, %I', fn, owner_name);
  END LOOP;
  EXECUTE 'REVOKE ALL ON TABLE auth.user_removal FROM PUBLIC';
  EXECUTE 'DROP POLICY IF EXISTS user_removal_definer_select ON auth.user_removal';
  EXECUTE 'DROP POLICY IF EXISTS user_removal_definer_insert ON auth.user_removal';
  EXECUTE format('CREATE POLICY user_removal_definer_select ON auth.user_removal FOR SELECT TO %I USING (true)', r);
  EXECUTE format('CREATE POLICY user_removal_definer_insert ON auth.user_removal FOR INSERT TO %I WITH CHECK (true)', r);
  EXECUTE format('GRANT SELECT, INSERT ON auth.user_removal TO %I', r);
  -- Deactivating, activating and deleting set the account's status.
  EXECUTE format('GRANT UPDATE ON auth.app_user TO %I', r);
  EXECUTE 'DROP POLICY IF EXISTS app_user_definer_update ON auth.app_user';
  EXECUTE format('CREATE POLICY app_user_definer_update ON auth.app_user FOR UPDATE TO %I USING (true) WITH CHECK (true)', r);
  EXECUTE format('GRANT UPDATE ON auth.user_profile TO %I', r);
  EXECUTE 'DROP POLICY IF EXISTS user_profile_definer_update ON auth.user_profile';
  EXECUTE format('CREATE POLICY user_profile_definer_update ON auth.user_profile FOR UPDATE TO %I USING (true) WITH CHECK (true)', r);
  -- Changing a location user's locations revokes and adds assignments.
  EXECUTE format('GRANT SELECT, INSERT, UPDATE ON auth.admin_assignment TO %I', r);
  EXECUTE 'DROP POLICY IF EXISTS admin_assignment_user_admin_update ON auth.admin_assignment';
  EXECUTE format('CREATE POLICY admin_assignment_user_admin_update ON auth.admin_assignment FOR UPDATE TO %I USING (true) WITH CHECK (true)', r);
  EXECUTE format('GRANT SELECT ON auth.partner, auth.client, auth.location TO %I', r);
  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = api) THEN
    EXECUTE format('REVOKE ALL ON TABLE auth.user_removal FROM %I', api);
    EXECUTE format(
      'GRANT EXECUTE ON FUNCTION auth.list_users(uuid, uuid, text, text), auth.get_user(uuid), '
      || 'auth.update_user(uuid, text, text, text, uuid[]), auth.set_user_status(uuid, text), '
      || 'auth.reset_user_password(uuid, bytea, bytea, integer, integer) TO %I', api);
  END IF;
  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = l) THEN
    EXECUTE format('REVOKE ALL ON TABLE auth.user_removal FROM %I', l);
  END IF;
END
$user_admin_own$;

-- Fees and Dynamic pricing (migration 20261210120000_DynamicPricing): the definer role owns the
-- pricing rule functions and the changed quote and edit rule. No DELETE for anyone.
DO $dynamic_pricing_own$
DECLARE
  r text := current_database() || '_auth_definer';
  api text := current_database() || '_admin_api';
  fn text;
  names text[] := ARRAY[
    'auth._actor_edits_location(uuid)',
    'auth._location_now(uuid)',
    'auth._location_pricing_rule_clash(uuid, text, uuid, uuid, uuid, smallint[], smallint, smallint, timestamp, timestamp)',
    'auth._location_pricing_rule_for(uuid, uuid, uuid, uuid, timestamp)',
    'auth._price_location_fee(uuid, uuid, uuid, uuid, numeric, timestamp)',
    'auth.quote_location_fee(uuid, uuid, uuid, uuid, numeric)',
    'auth.test_location_price(uuid, uuid, uuid, uuid, numeric, timestamp)',
    'auth.get_location_pricing_rules(uuid)',
    'auth.add_location_pricing_rule(uuid, jsonb, text)',
    'auth.set_location_pricing_rule_state(uuid, uuid, bigint, text, text)'
  ];
BEGIN
  IF to_regclass('auth.location_pricing_rule') IS NULL THEN
    RETURN;
  END IF;
  FOREACH fn IN ARRAY names LOOP
    EXECUTE format('ALTER FUNCTION %s OWNER TO %I', fn, r);
  END LOOP;
  EXECUTE format('GRANT SELECT, INSERT, UPDATE ON auth.location_pricing_rule TO %I', r);
  EXECUTE 'DROP POLICY IF EXISTS location_pricing_rule_definer_select ON auth.location_pricing_rule';
  EXECUTE 'DROP POLICY IF EXISTS location_pricing_rule_definer_insert ON auth.location_pricing_rule';
  EXECUTE 'DROP POLICY IF EXISTS location_pricing_rule_definer_update ON auth.location_pricing_rule';
  EXECUTE format('CREATE POLICY location_pricing_rule_definer_select ON auth.location_pricing_rule FOR SELECT TO %I USING (true)', r);
  EXECUTE format('CREATE POLICY location_pricing_rule_definer_insert ON auth.location_pricing_rule FOR INSERT TO %I WITH CHECK (true)', r);
  EXECUTE format('CREATE POLICY location_pricing_rule_definer_update ON auth.location_pricing_rule FOR UPDATE TO %I USING (true) WITH CHECK (true)', r);
  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = api) THEN
    -- No table grants for admin_api: it reads and writes through the functions only.
    EXECUTE format('REVOKE ALL ON TABLE auth.location_pricing_rule FROM %I', api);
    EXECUTE format(
      'GRANT EXECUTE ON FUNCTION auth.quote_location_fee(uuid, uuid, uuid, uuid, numeric), '
      || 'auth.test_location_price(uuid, uuid, uuid, uuid, numeric, timestamp), auth.get_location_pricing_rules(uuid), '
      || 'auth.add_location_pricing_rule(uuid, jsonb, text), auth.set_location_pricing_rule_state(uuid, uuid, bigint, text, text) TO %I', api);
  END IF;
END
$dynamic_pricing_own$;

-- Terminals and Processors (migration 20261211120000_Terminals): the definer role owns the terminal
-- functions and may read and write the two tables. No DELETE for anyone.
DO $terminals_own$
DECLARE
  r text := current_database() || '_auth_definer';
  api text := current_database() || '_admin_api';
  fn text;
  t text;
  names text[] := ARRAY[
    'auth._master_table(text)',
    'auth.get_location_terminals(uuid)',
    'auth.save_location_terminal(uuid, uuid, bigint, jsonb, text)',
    'auth.set_location_terminal_active(uuid, uuid, bigint, boolean, text)'
  ];
BEGIN
  IF to_regclass('auth.terminal') IS NULL THEN
    RETURN;
  END IF;
  FOREACH fn IN ARRAY names LOOP
    EXECUTE format('ALTER FUNCTION %s OWNER TO %I', fn, r);
  END LOOP;
  FOREACH t IN ARRAY ARRAY['processor', 'terminal'] LOOP
    EXECUTE format('GRANT SELECT, INSERT, UPDATE ON auth.%I TO %I', t, r);
    EXECUTE format('DROP POLICY IF EXISTS %I ON auth.%I', t || '_definer_select', t);
    EXECUTE format('DROP POLICY IF EXISTS %I ON auth.%I', t || '_definer_insert', t);
    EXECUTE format('DROP POLICY IF EXISTS %I ON auth.%I', t || '_definer_update', t);
    EXECUTE format('CREATE POLICY %I ON auth.%I FOR SELECT TO %I USING (true)', t || '_definer_select', t, r);
    EXECUTE format('CREATE POLICY %I ON auth.%I FOR INSERT TO %I WITH CHECK (true)', t || '_definer_insert', t, r);
    EXECUTE format('CREATE POLICY %I ON auth.%I FOR UPDATE TO %I USING (true) WITH CHECK (true)', t || '_definer_update', t, r);
  END LOOP;
  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = api) THEN
    -- No table grants for admin_api: it reads and writes through the functions only.
    EXECUTE format('REVOKE ALL ON TABLE auth.processor, auth.terminal FROM %I', api);
    EXECUTE format(
      'GRANT EXECUTE ON FUNCTION auth.get_location_terminals(uuid), '
      || 'auth.save_location_terminal(uuid, uuid, bigint, jsonb, text), '
      || 'auth.set_location_terminal_active(uuid, uuid, bigint, boolean, text) TO %I', api);
  END IF;
END
$terminals_own$;

-- Transaction tables (20261217120000_TransactionTables): the definer may read, add and change rows in
-- the txn tables and the payout type list; nobody may delete. The Admin API gets nothing on them.
DO $transaction_tables_own$
DECLARE
  r text := current_database() || '_auth_definer';
  api text := current_database() || '_admin_api';
  t text;
BEGIN
  IF to_regclass('txn.transaction_session') IS NULL THEN
    RETURN;
  END IF;
  EXECUTE format('GRANT USAGE ON SCHEMA txn TO %I', r);
  EXECUTE format('GRANT EXECUTE ON FUNCTION txn._emv_tags_ok(jsonb) TO %I', r);
  FOREACH t IN ARRAY ARRAY['auth.payout_type', 'txn.customer', 'txn.transaction_session', 'txn.transaction', 'txn.session_payout'] LOOP
    EXECUTE format('GRANT SELECT, INSERT, UPDATE ON %s TO %I', t, r);
    EXECUTE format('DROP POLICY IF EXISTS %I ON %s', split_part(t, '.', 2) || '_definer_select', t);
    EXECUTE format('DROP POLICY IF EXISTS %I ON %s', split_part(t, '.', 2) || '_definer_insert', t);
    EXECUTE format('DROP POLICY IF EXISTS %I ON %s', split_part(t, '.', 2) || '_definer_update', t);
    EXECUTE format('CREATE POLICY %I ON %s FOR SELECT TO %I USING (true)', split_part(t, '.', 2) || '_definer_select', t, r);
    EXECUTE format('CREATE POLICY %I ON %s FOR INSERT TO %I WITH CHECK (true)', split_part(t, '.', 2) || '_definer_insert', t, r);
    EXECUTE format('CREATE POLICY %I ON %s FOR UPDATE TO %I USING (true) WITH CHECK (true)', split_part(t, '.', 2) || '_definer_update', t, r);
  END LOOP;
  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = api) THEN
    EXECUTE format('REVOKE ALL ON TABLE auth.payout_type, txn.customer, txn.transaction_session, txn.transaction, txn.session_payout FROM %I', api);
    EXECUTE format('REVOKE ALL ON SCHEMA txn FROM %I', api);
  END IF;
END
$transaction_tables_own$;
