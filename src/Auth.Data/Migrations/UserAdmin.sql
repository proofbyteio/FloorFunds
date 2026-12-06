-- Database sign-in, stage 4: the Users screen. Listing the users an admin looks after, changing a
-- user's name, email and locations, deactivating, activating and deleting them, and giving a
-- database user a new temporary password.
--
-- Who looks after whom (the same lines as creating users):
--   a Super Admin     every Partner Admin, Client Admin and location user. Super Admins are listed
--                     for a Super Admin but are changed only by the server commands.
--   a Partner Admin   the Client Admins and location users under their partner.
--   a Client Admin    the location users under their client.
-- Nobody changes themself here.
--
-- Nothing is hard-deleted. Deleting a user disables the account and records the removal in
-- auth.user_removal; the user then never shows on the screen again and cannot sign in.
--
-- Access: screen key users in Roles & permissions, for the Partner Admin and Client Admin roles.
--   View    see the list and open a user.
--   Edit    create a user, change one, reset a password.
--   Delete  deactivate, activate and delete.
-- Both roles start with all three, which is what they could do before this screen had a row. A
-- Super Admin is not held to levels. The lines above still apply on top of the levels.
--
-- Ownership moves to the definer role in db/kit/definer-owner.sql, as for the earlier stages.

INSERT INTO auth.screen (screen_key, max_level, self_view, sort) VALUES
  ('users', 3, false, 67)
ON CONFLICT (screen_key) DO NOTHING;

INSERT INTO auth.role_permission (role_id, screen_key, level) VALUES
  ('partner_admin', 'users', 3),
  ('client_admin',  'users', 3)
ON CONFLICT (role_id, screen_key) DO NOTHING;

-- Only the two admin roles look after users, so no other role may hold a level on this screen.
ALTER TABLE auth.role_permission DROP CONSTRAINT IF EXISTS role_permission_users_admin_roles;
ALTER TABLE auth.role_permission
  ADD CONSTRAINT role_permission_users_admin_roles CHECK (
    screen_key <> 'users' OR role_id IN ('partner_admin', 'client_admin'));

CREATE TABLE IF NOT EXISTS auth.user_removal (
  user_id    uuid        NOT NULL,
  removed_at timestamptz NOT NULL,
  removed_by uuid        NOT NULL,
  CONSTRAINT user_removal_pkey PRIMARY KEY (user_id),
  CONSTRAINT user_removal_user_fk FOREIGN KEY (user_id) REFERENCES auth.app_user (user_id) ON DELETE RESTRICT,
  CONSTRAINT user_removal_by_fk FOREIGN KEY (removed_by) REFERENCES auth.app_user (user_id) ON DELETE RESTRICT
);
ALTER TABLE auth.user_removal ENABLE ROW LEVEL SECURITY;
ALTER TABLE auth.user_removal FORCE ROW LEVEL SECURITY;
REVOKE ALL ON TABLE auth.user_removal FROM PUBLIC;
DROP POLICY IF EXISTS user_removal_owner ON auth.user_removal;
CREATE POLICY user_removal_owner ON auth.user_removal FOR ALL TO CURRENT_USER USING (true) WITH CHECK (true);

-- Each user with an active role: the kind of user they are and where they sit. Someone with more
-- than one role is the highest of them. kind is the role id: super_admin, partner_admin,
-- client_admin, or supervisor for anyone whose role is at a location.
-- Only people who can sign in are users here: those with a user name and password, or a Microsoft
-- account. A role held by an account with neither is not listed.
CREATE OR REPLACE FUNCTION auth._user_scopes()
  RETURNS TABLE (user_id uuid, kind text, partner_id uuid, client_id uuid)
  LANGUAGE sql
  STABLE
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
  WITH a AS (
    SELECT * FROM auth.admin_assignment x WHERE x.status = 'active' AND x.revoked_at IS NULL)
  SELECT DISTINCT ON (q.user_id) q.user_id, q.kind, q.partner_id, q.client_id
    FROM (
      SELECT a.user_id, 'super_admin'::text AS kind, 1 AS rank, NULL::uuid AS partner_id, NULL::uuid AS client_id
        FROM a WHERE a.role_id = 'super_admin' AND a.scope_kind = 'global'
      UNION ALL
      SELECT a.user_id, 'partner_admin', 2, a.partner_id, NULL::uuid
        FROM a WHERE a.role_id = 'partner_admin' AND a.scope_kind = 'partner'
      UNION ALL
      SELECT a.user_id, 'client_admin', 3, c.partner_id, c.client_id
        FROM a JOIN auth.client c ON c.client_id = a.client_id
       WHERE a.role_id = 'client_admin' AND a.scope_kind = 'client'
      UNION ALL
      SELECT a.user_id, 'supervisor', 4, l.partner_id, l.client_id
        FROM a JOIN auth.location l ON l.location_id = a.location_id
       WHERE a.scope_kind = 'location') q
   WHERE EXISTS (SELECT 1 FROM auth.user_credential c WHERE c.user_id = q.user_id)
      OR EXISTS (SELECT 1 FROM auth.user_entra_login e WHERE e.user_id = q.user_id)
   ORDER BY q.user_id, q.rank, q.client_id
$fn$;

REVOKE ALL ON FUNCTION auth._user_scopes() FROM PUBLIC;

-- True when the caller looks after a user of this kind in this place. Never for the caller themself.
CREATE OR REPLACE FUNCTION auth._actor_manages_user(p_user uuid, p_kind text, p_partner uuid, p_client uuid) RETURNS boolean
  LANGUAGE sql
  STABLE
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
  SELECT auth._request_user() IS NOT NULL AND p_user IS DISTINCT FROM auth._request_user() AND CASE p_kind
    WHEN 'partner_admin' THEN auth.actor_is_global()
    WHEN 'client_admin' THEN auth.actor_can_partner(p_partner)
    WHEN 'supervisor' THEN auth.actor_can_partner(p_partner) OR auth.actor_can_client(p_client)
    ELSE false END
$fn$;

REVOKE ALL ON FUNCTION auth._actor_manages_user(uuid, text, uuid, uuid) FROM PUBLIC;

-- One user as the Users screen shows them, or NULL when p_user has no active role or was removed.
-- No permission check: the callers below decide who may see it.
CREATE OR REPLACE FUNCTION auth._user_view(p_user uuid) RETURNS jsonb
  LANGUAGE sql
  STABLE
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
  SELECT jsonb_build_object(
    'user_id', s.user_id,
    'username', coalesce(c.username, e.email),
    'first_name', p.first_name,
    'last_name', p.last_name,
    'email', coalesce(p.email, e.email),
    'role', s.kind,
    'method', CASE WHEN c.user_id IS NOT NULL THEN 'database' WHEN e.user_id IS NOT NULL THEN 'entra' END,
    -- The Microsoft account has signed in at least once, so its id is recorded.
    'microsoft_linked', (e.object_id IS NOT NULL),
    'status', CASE WHEN u.status = 'active' THEN 'active' ELSE 'inactive' END,
    'partner_id', s.partner_id,
    'partner_name', pa.name,
    'client_id', s.client_id,
    'client_name', cl.name,
    'locations', CASE WHEN s.kind = 'supervisor' THEN coalesce((
        SELECT jsonb_agg(jsonb_build_object('location_id', l.location_id, 'name', l.name) ORDER BY lower(l.name))
          FROM auth.admin_assignment a JOIN auth.location l ON l.location_id = a.location_id
         WHERE a.user_id = s.user_id AND a.scope_kind = 'location' AND a.status = 'active' AND a.revoked_at IS NULL), '[]'::jsonb)
      ELSE '[]'::jsonb END,
    'can_manage', auth._actor_manages_user(s.user_id, s.kind, s.partner_id, s.client_id))
    FROM auth._user_scopes() s
    JOIN auth.app_user u ON u.user_id = s.user_id
    LEFT JOIN auth.user_credential c ON c.user_id = s.user_id
    LEFT JOIN auth.user_entra_login e ON e.user_id = s.user_id
    LEFT JOIN auth.user_profile p ON p.user_id = s.user_id
    LEFT JOIN auth.partner pa ON pa.partner_id = s.partner_id
    LEFT JOIN auth.client cl ON cl.client_id = s.client_id
   WHERE s.user_id = p_user
     AND NOT EXISTS (SELECT 1 FROM auth.user_removal r WHERE r.user_id = s.user_id)
$fn$;

REVOKE ALL ON FUNCTION auth._user_view(uuid) FROM PUBLIC;

-- The users the caller looks after, by user name. Each filter is optional: a client, a location,
-- a kind of user (the role id), and 'active' or 'inactive'. At most 500 are returned.
CREATE OR REPLACE FUNCTION auth.list_users(p_client uuid, p_location uuid, p_role text, p_status text) RETURNS jsonb
  LANGUAGE plpgsql
  STABLE
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  v_actor uuid := auth._request_user();
  v_global boolean := auth.actor_is_global();
  v_out jsonb;
BEGIN
  IF v_actor IS NULL OR NOT (v_global OR EXISTS (
       SELECT 1 FROM auth.admin_assignment a
        WHERE a.user_id = v_actor AND a.role_id IN ('partner_admin', 'client_admin')
          AND a.status = 'active' AND a.revoked_at IS NULL)) THEN
    RAISE EXCEPTION 'forbidden' USING ERRCODE = '42501';
  END IF;
  SELECT coalesce(jsonb_agg(q.v ORDER BY q.sort, q.user_id), '[]'::jsonb) INTO v_out
    FROM (
      SELECT auth._user_view(s.user_id) AS v, s.user_id,
             lower(coalesce(c.username, e.email, '')) AS sort
        FROM auth._user_scopes() s
        JOIN auth.app_user u ON u.user_id = s.user_id
        LEFT JOIN auth.user_credential c ON c.user_id = s.user_id
        LEFT JOIN auth.user_entra_login e ON e.user_id = s.user_id
       WHERE NOT EXISTS (SELECT 1 FROM auth.user_removal r WHERE r.user_id = s.user_id)
         AND (v_global OR auth._actor_manages_user(s.user_id, s.kind, s.partner_id, s.client_id))
         AND (p_role IS NULL OR s.kind = p_role)
         AND (p_client IS NULL OR s.client_id = p_client)
         AND (p_location IS NULL OR EXISTS (
               SELECT 1 FROM auth.admin_assignment a
                WHERE a.user_id = s.user_id AND a.scope_kind = 'location' AND a.location_id = p_location
                  AND a.status = 'active' AND a.revoked_at IS NULL))
         AND (p_status IS NULL OR (u.status = 'active') = (p_status = 'active'))
       ORDER BY sort, s.user_id
       LIMIT 500) q
   WHERE q.v IS NOT NULL;
  RETURN v_out;
END
$fn$;

REVOKE ALL ON FUNCTION auth.list_users(uuid, uuid, text, text) FROM PUBLIC;

-- One user, for the Edit user page. NULL when there is no such user; forbidden when the caller
-- does not look after them (a Super Admin may read any).
CREATE OR REPLACE FUNCTION auth.get_user(p_user uuid) RETURNS jsonb
  LANGUAGE plpgsql
  STABLE
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  v jsonb := auth._user_view(p_user);
BEGIN
  IF auth._request_user() IS NULL THEN
    RAISE EXCEPTION 'forbidden' USING ERRCODE = '42501';
  END IF;
  IF v IS NULL THEN
    RETURN NULL;
  END IF;
  IF NOT (auth.actor_is_global() OR (v ->> 'can_manage')::boolean) THEN
    RAISE EXCEPTION 'forbidden' USING ERRCODE = '42501';
  END IF;
  RETURN v;
END
$fn$;

REVOKE ALL ON FUNCTION auth.get_user(uuid) FROM PUBLIC;

-- Changes a user's first name, last name and email, and for a location user the locations they
-- work at (p_locations NULL leaves them as they are). The locations stay within the user's client
-- and must sign in the way the user does. Returns the user as auth.get_user does.
-- For a Microsoft user who has not signed in yet, the email is also the account they will sign in
-- with, so it changes too; once they have signed in, the account is fixed and only the contact
-- email changes.
CREATE OR REPLACE FUNCTION auth.update_user(p_user uuid, p_first_name text, p_last_name text, p_email text, p_locations uuid[]) RETURNS jsonb
  LANGUAGE plpgsql
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  v_actor uuid := auth._request_user();
  v_first text := btrim(regexp_replace(coalesce(p_first_name, ''), '\s+', ' ', 'g'));
  v_last text := btrim(regexp_replace(coalesce(p_last_name, ''), '\s+', ' ', 'g'));
  v_email text := lower(btrim(coalesce(p_email, '')));
  v_at timestamptz := clock_timestamp();
  s record;
  e auth.user_entra_login%ROWTYPE;
  v_is_entra boolean;
  v_locs uuid[];
  v_n integer;
  v_method text;
  v_tenant uuid;
  l uuid;
BEGIN
  SELECT * INTO s FROM auth._user_scopes() x WHERE x.user_id = p_user;
  IF NOT FOUND OR EXISTS (SELECT 1 FROM auth.user_removal r WHERE r.user_id = p_user) THEN
    RAISE EXCEPTION 'user_not_found' USING ERRCODE = '22023';
  END IF;
  IF NOT auth._actor_manages_user(p_user, s.kind, s.partner_id, s.client_id) THEN
    RAISE EXCEPTION 'forbidden' USING ERRCODE = '42501';
  END IF;
  IF char_length(v_first) NOT BETWEEN 1 AND 50 OR v_first ~ '[[:cntrl:]]' THEN
    RAISE EXCEPTION 'bad_first_name' USING ERRCODE = '22023';
  END IF;
  IF char_length(v_last) NOT BETWEEN 1 AND 50 OR v_last ~ '[[:cntrl:]]' THEN
    RAISE EXCEPTION 'bad_last_name' USING ERRCODE = '22023';
  END IF;
  IF v_email !~ '^[^@[:space:]]+@[^@[:space:]]+\.[^@[:space:]]+$' OR char_length(v_email) > 254 THEN
    RAISE EXCEPTION 'bad_email' USING ERRCODE = '22023';
  END IF;

  SELECT * INTO e FROM auth.user_entra_login x WHERE x.user_id = p_user FOR UPDATE;
  v_is_entra := FOUND;
  IF v_is_entra AND e.object_id IS NULL AND e.email <> v_email THEN
    IF EXISTS (SELECT 1 FROM auth.user_entra_login x WHERE x.tenant_id = e.tenant_id AND x.email = v_email AND x.user_id <> p_user) THEN
      RAISE EXCEPTION 'email_taken' USING ERRCODE = '23505';
    END IF;
    UPDATE auth.user_entra_login SET email = v_email WHERE user_id = p_user;
  END IF;

  IF s.kind = 'supervisor' AND p_locations IS NOT NULL THEN
    SELECT coalesce(array_agg(DISTINCT x), ARRAY[]::uuid[]) INTO v_locs FROM unnest(p_locations) x;
    IF cardinality(v_locs) NOT BETWEEN 1 AND 50 THEN
      RAISE EXCEPTION 'location_required' USING ERRCODE = '22023';
    END IF;
    -- A location the user already has may have gone inactive since; it may stay. A new one must be active.
    SELECT count(*) INTO v_n FROM auth.location lo
     WHERE lo.location_id = ANY (v_locs) AND lo.client_id = s.client_id
       AND (lo.status = 'active' OR EXISTS (
             SELECT 1 FROM auth.admin_assignment a
              WHERE a.user_id = p_user AND a.scope_kind = 'location' AND a.location_id = lo.location_id
                AND a.status = 'active' AND a.revoked_at IS NULL));
    IF v_n <> cardinality(v_locs) THEN
      RAISE EXCEPTION 'location_not_available' USING ERRCODE = '22023';
    END IF;
    SELECT count(DISTINCT (coalesce(r.method, 'database'), r.entra_tenant_id)),
           min(coalesce(r.method, 'database')), min(r.entra_tenant_id::text)::uuid
      INTO v_n, v_method, v_tenant
      FROM unnest(v_locs) x LEFT JOIN auth.location_sign_in_rule r ON r.location_id = x;
    IF v_n <> 1 OR v_method <> (CASE WHEN v_is_entra THEN 'entra' ELSE 'database' END)
       OR (v_is_entra AND v_tenant IS DISTINCT FROM e.tenant_id) THEN
      RAISE EXCEPTION 'mixed_sign_in_methods' USING ERRCODE = '22023';
    END IF;
    UPDATE auth.admin_assignment a
       SET status = 'revoked', revoked_at = v_at, version = a.version + 1
     WHERE a.user_id = p_user AND a.scope_kind = 'location' AND a.status = 'active' AND a.revoked_at IS NULL
       AND NOT (a.location_id = ANY (v_locs));
    FOREACH l IN ARRAY v_locs LOOP
      IF NOT EXISTS (SELECT 1 FROM auth.admin_assignment a
                      WHERE a.user_id = p_user AND a.scope_kind = 'location' AND a.location_id = l
                        AND a.status = 'active' AND a.revoked_at IS NULL) THEN
        INSERT INTO auth.admin_assignment (assignment_id, user_id, role_id, scope_kind, location_id, status, version, granted_by, granted_at)
        VALUES (gen_random_uuid(), p_user, 'supervisor', 'location', l, 'active', 1, v_actor, v_at);
      END IF;
    END LOOP;
  END IF;

  INSERT INTO auth.user_profile (user_id, first_name, last_name, email, created_at)
  VALUES (p_user, v_first, v_last, v_email, v_at)
  ON CONFLICT (user_id) DO UPDATE SET first_name = EXCLUDED.first_name, last_name = EXCLUDED.last_name, email = EXCLUDED.email;
  RETURN auth._user_view(p_user);
END
$fn$;

REVOKE ALL ON FUNCTION auth.update_user(uuid, text, text, text, uuid[]) FROM PUBLIC;

-- p_action: 'deactivate' (cannot sign in, still listed, can be activated again), 'activate', or
-- 'delete' (cannot sign in and is never listed again; the rows stay). Disabling the account closes
-- the person's open sessions (trigger on auth.app_user). Returns the user, or NULL after a delete.
CREATE OR REPLACE FUNCTION auth.set_user_status(p_user uuid, p_action text) RETURNS jsonb
  LANGUAGE plpgsql
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  v_actor uuid := auth._request_user();
  s record;
BEGIN
  IF p_action IS NULL OR p_action NOT IN ('deactivate', 'activate', 'delete') THEN
    RAISE EXCEPTION 'bad_action' USING ERRCODE = '22023';
  END IF;
  SELECT * INTO s FROM auth._user_scopes() x WHERE x.user_id = p_user;
  IF NOT FOUND OR EXISTS (SELECT 1 FROM auth.user_removal r WHERE r.user_id = p_user) THEN
    RAISE EXCEPTION 'user_not_found' USING ERRCODE = '22023';
  END IF;
  IF NOT auth._actor_manages_user(p_user, s.kind, s.partner_id, s.client_id) THEN
    RAISE EXCEPTION 'forbidden' USING ERRCODE = '42501';
  END IF;
  UPDATE auth.app_user SET status = CASE WHEN p_action = 'activate' THEN 'active' ELSE 'disabled' END
   WHERE user_id = p_user AND status IS DISTINCT FROM CASE WHEN p_action = 'activate' THEN 'active' ELSE 'disabled' END;
  IF p_action = 'delete' THEN
    INSERT INTO auth.user_removal (user_id, removed_at, removed_by) VALUES (p_user, clock_timestamp(), v_actor);
    RETURN NULL;
  END IF;
  RETURN auth._user_view(p_user);
END
$fn$;

REVOKE ALL ON FUNCTION auth.set_user_status(uuid, text) FROM PUBLIC;

-- A new temporary password for a user who signs in with the database: a forgotten password or a
-- lost phone. The authenticator is removed so the person sets one up again, the wrong-try lock is
-- cleared and their open sessions are closed. Returns {"username"}.
CREATE OR REPLACE FUNCTION auth.reset_user_password(p_user uuid, p_salt bytea, p_hash bytea, p_iterations integer, p_valid_hours integer) RETURNS jsonb
  LANGUAGE plpgsql
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  v_actor uuid := auth._request_user();
  v_at timestamptz := clock_timestamp();
  v_name text;
  s record;
BEGIN
  SELECT * INTO s FROM auth._user_scopes() x WHERE x.user_id = p_user;
  IF NOT FOUND OR EXISTS (SELECT 1 FROM auth.user_removal r WHERE r.user_id = p_user) THEN
    RAISE EXCEPTION 'user_not_found' USING ERRCODE = '22023';
  END IF;
  IF NOT auth._actor_manages_user(p_user, s.kind, s.partner_id, s.client_id) THEN
    RAISE EXCEPTION 'forbidden' USING ERRCODE = '42501';
  END IF;
  IF p_salt IS NULL OR p_hash IS NULL OR p_iterations IS NULL OR p_iterations < 100000
     OR p_valid_hours IS NULL OR p_valid_hours NOT BETWEEN 1 AND 168 THEN
    RAISE EXCEPTION 'bad_password_input' USING ERRCODE = '22023';
  END IF;
  UPDATE auth.user_credential
     SET password_salt = p_salt, password_hash = p_hash, password_iterations = p_iterations,
         password_set_at = v_at, must_change = true,
         temp_expires_at = v_at + make_interval(hours => p_valid_hours),
         failed_count = 0, locked_until = NULL,
         totp_secret = NULL, totp_confirmed_at = NULL, totp_last_step = NULL, updated_at = v_at
   WHERE user_id = p_user
   RETURNING username INTO v_name;
  IF v_name IS NULL THEN
    RAISE EXCEPTION 'not_a_database_user' USING ERRCODE = '22023';
  END IF;
  UPDATE auth.request_session SET revoked_at = v_at WHERE user_id = p_user AND revoked_at IS NULL;
  PERFORM auth.login_event('auth.password.reset', 'success', p_user,
    jsonb_build_object('by', 'admin', 'by_user_id', v_actor, 'authenticator_removed', true), NULL, NULL);
  RETURN jsonb_build_object('username', v_name);
END
$fn$;

REVOKE ALL ON FUNCTION auth.reset_user_password(uuid, bytea, bytea, integer, integer) FROM PUBLIC;

DO $user_admin_grants$
DECLARE
  api text := current_database() || '_admin_api';
BEGIN
  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = api) THEN
    EXECUTE format('REVOKE ALL ON TABLE auth.user_removal FROM %I', api);
    EXECUTE format(
      'GRANT EXECUTE ON FUNCTION auth.list_users(uuid, uuid, text, text), auth.get_user(uuid), '
      || 'auth.update_user(uuid, text, text, text, uuid[]), auth.set_user_status(uuid, text), '
      || 'auth.reset_user_password(uuid, bytea, bytea, integer, integer) TO %I', api);
  END IF;
END
$user_admin_grants$;
