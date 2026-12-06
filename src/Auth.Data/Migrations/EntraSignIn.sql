-- Database sign-in, stage 3: signing in with Microsoft Entra, and who each created user is.
--
-- 1. auth.user_profile: first name, last name and email of a user made on the Create user page.
-- 2. auth.user_entra_login gains object_id: the Microsoft account's id inside its tenant, recorded
--    at the person's first sign-in. From then on the id decides, not the email.
-- 3. auth.create_user_login takes the names, and an email for every user. For the database the
--    email is where the person can be reached; for Entra it is also the Microsoft account.
--    An Entra user is now bound to the login service too, which issues their token.
-- 4. auth.login_entra: the login service's lookup after Microsoft has signed the person in.
--
-- Ownership moves to the definer role in db/kit/definer-owner.sql, as for the earlier stages.

CREATE TABLE IF NOT EXISTS auth.user_profile (
  user_id    uuid        NOT NULL,
  first_name text        NOT NULL,
  last_name  text        NOT NULL,
  email      text        NOT NULL,
  created_at timestamptz NOT NULL,
  CONSTRAINT user_profile_pkey PRIMARY KEY (user_id),
  CONSTRAINT user_profile_user_fk FOREIGN KEY (user_id) REFERENCES auth.app_user (user_id) ON DELETE RESTRICT,
  CONSTRAINT user_profile_first_name CHECK (char_length(first_name) BETWEEN 1 AND 50 AND first_name = btrim(first_name)),
  CONSTRAINT user_profile_last_name CHECK (char_length(last_name) BETWEEN 1 AND 50 AND last_name = btrim(last_name)),
  CONSTRAINT user_profile_email CHECK (email = lower(email) AND char_length(email) BETWEEN 3 AND 254)
);
ALTER TABLE auth.user_profile ENABLE ROW LEVEL SECURITY;
ALTER TABLE auth.user_profile FORCE ROW LEVEL SECURITY;
REVOKE ALL ON TABLE auth.user_profile FROM PUBLIC;
DROP POLICY IF EXISTS user_profile_owner ON auth.user_profile;
CREATE POLICY user_profile_owner ON auth.user_profile FOR ALL TO CURRENT_USER USING (true) WITH CHECK (true);

ALTER TABLE auth.user_entra_login ADD COLUMN IF NOT EXISTS object_id uuid NULL;
ALTER TABLE auth.user_entra_login ADD COLUMN IF NOT EXISTS linked_at timestamptz NULL;
CREATE UNIQUE INDEX IF NOT EXISTS user_entra_login_object_ux
  ON auth.user_entra_login (tenant_id, object_id) WHERE object_id IS NOT NULL;

-- Entra users made before this stage were not bound to the login service. They share its issuer
-- with every database user, so take it from one of those.
INSERT INTO auth.user_issuer (user_id, issuer)
SELECT e.user_id, i.issuer
  FROM auth.user_entra_login e
  CROSS JOIN LATERAL (
    SELECT ui.issuer FROM auth.user_issuer ui JOIN auth.user_credential c ON c.user_id = ui.user_id
     ORDER BY c.created_at LIMIT 1) i
 WHERE NOT EXISTS (SELECT 1 FROM auth.user_issuer x WHERE x.user_id = e.user_id);

DROP FUNCTION IF EXISTS auth.create_user_login(text, uuid, uuid, uuid[], text, text, text, bytea, bytea, integer, integer);

-- Returns {"user_id", "method": "database" | "entra", "username", "email", "first_name", "last_name"}.
-- Who may create whom:
--   Partner Admin   a Super Admin.
--   Client Admin    a Super Admin, or the Partner Admin of the client's partner.
--   location user   those two, or the Client Admin of the client. One or more locations of one client.
-- For the database the caller passes a user name and the hash of a temporary password, which the
-- person replaces at the first sign-in. For Entra the email is the person's Microsoft account.
CREATE OR REPLACE FUNCTION auth.create_user_login(
  p_role text,
  p_partner uuid,
  p_client uuid,
  p_locations uuid[],
  p_username text,
  p_email text,
  p_issuer text,
  p_salt bytea,
  p_hash bytea,
  p_iterations integer,
  p_valid_hours integer,
  p_first_name text,
  p_last_name text
) RETURNS jsonb
  LANGUAGE plpgsql
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  v_actor uuid := auth._request_user();
  v_name text := lower(btrim(coalesce(p_username, '')));
  v_email text := lower(btrim(coalesce(p_email, '')));
  v_first text := btrim(regexp_replace(coalesce(p_first_name, ''), '\s+', ' ', 'g'));
  v_last text := btrim(regexp_replace(coalesce(p_last_name, ''), '\s+', ' ', 'g'));
  v_user uuid := gen_random_uuid();
  v_at timestamptz := clock_timestamp();
  v_partner uuid;
  v_method text := 'database';
  v_tenant uuid;
  v_locs uuid[];
  v_n integer;
  l uuid;
BEGIN
  IF v_actor IS NULL THEN
    RAISE EXCEPTION 'forbidden' USING ERRCODE = '42501';
  END IF;
  IF p_role = 'partner_admin' THEN
    IF NOT auth.actor_is_global() THEN
      RAISE EXCEPTION 'forbidden' USING ERRCODE = '42501';
    END IF;
    SELECT p.partner_id INTO v_partner FROM auth.partner p WHERE p.partner_id = p_partner AND p.status = 'active';
    IF v_partner IS NULL THEN
      RAISE EXCEPTION 'partner_not_available' USING ERRCODE = '22023';
    END IF;
  ELSIF p_role IN ('client_admin', 'supervisor') THEN
    SELECT c.partner_id INTO v_partner
      FROM auth.client c JOIN auth.partner p ON p.partner_id = c.partner_id
     WHERE c.client_id = p_client AND c.status = 'active' AND p.status = 'active';
    IF v_partner IS NULL THEN
      -- Also the answer for a client the caller may not see.
      RAISE EXCEPTION 'client_not_available' USING ERRCODE = '22023';
    END IF;
    IF NOT (auth.actor_is_global() OR auth.actor_can_partner(v_partner)
            OR (p_role = 'supervisor' AND auth.actor_can_client(p_client))) THEN
      RAISE EXCEPTION 'forbidden' USING ERRCODE = '42501';
    END IF;
  ELSE
    RAISE EXCEPTION 'bad_role' USING ERRCODE = '22023';
  END IF;

  IF p_role = 'supervisor' THEN
    SELECT coalesce(array_agg(DISTINCT x), ARRAY[]::uuid[]) INTO v_locs FROM unnest(coalesce(p_locations, ARRAY[]::uuid[])) x;
    IF cardinality(v_locs) NOT BETWEEN 1 AND 50 THEN
      RAISE EXCEPTION 'location_required' USING ERRCODE = '22023';
    END IF;
    SELECT count(*) INTO v_n FROM auth.location lo
     WHERE lo.location_id = ANY (v_locs) AND lo.client_id = p_client AND lo.status = 'active';
    IF v_n <> cardinality(v_locs) THEN
      RAISE EXCEPTION 'location_not_available' USING ERRCODE = '22023';
    END IF;
    -- Every chosen location must sign in the same way (and, for Entra, with the same tenant).
    SELECT count(DISTINCT (coalesce(r.method, 'database'), r.entra_tenant_id)),
           min(coalesce(r.method, 'database')), min(r.entra_tenant_id::text)::uuid
      INTO v_n, v_method, v_tenant
      FROM unnest(v_locs) x LEFT JOIN auth.location_sign_in_rule r ON r.location_id = x;
    IF v_n <> 1 THEN
      RAISE EXCEPTION 'mixed_sign_in_methods' USING ERRCODE = '22023';
    END IF;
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
  IF p_issuer IS NULL OR char_length(p_issuer) NOT BETWEEN 1 AND 500 THEN
    RAISE EXCEPTION 'bad_password_input' USING ERRCODE = '22023';
  END IF;

  -- One at a time, so two requests cannot both take the same name.
  PERFORM pg_advisory_xact_lock(hashtext('auth.create_super_admin_login'));
  IF v_method = 'database' THEN
    IF v_name !~ '^[a-z0-9][a-z0-9._@-]{2,63}$' THEN
      RAISE EXCEPTION 'bad_username' USING ERRCODE = '22023';
    END IF;
    IF p_salt IS NULL OR p_hash IS NULL
       OR p_iterations IS NULL OR p_iterations < 100000 OR p_valid_hours IS NULL OR p_valid_hours NOT BETWEEN 1 AND 168 THEN
      RAISE EXCEPTION 'bad_password_input' USING ERRCODE = '22023';
    END IF;
    IF EXISTS (SELECT 1 FROM auth.user_credential c WHERE c.username = v_name) THEN
      RAISE EXCEPTION 'username_taken' USING ERRCODE = '23505';
    END IF;
  ELSIF EXISTS (SELECT 1 FROM auth.user_entra_login e WHERE e.tenant_id = v_tenant AND e.email = v_email) THEN
    RAISE EXCEPTION 'email_taken' USING ERRCODE = '23505';
  END IF;

  INSERT INTO auth.app_user (user_id, partner_id, status, locked_until)
  VALUES (v_user, CASE WHEN p_role = 'partner_admin' THEN v_partner END, 'active', NULL);
  IF p_role = 'partner_admin' THEN
    INSERT INTO auth.admin_assignment (assignment_id, user_id, role_id, scope_kind, partner_id, status, version, granted_by, granted_at)
    VALUES (gen_random_uuid(), v_user, 'partner_admin', 'partner', v_partner, 'active', 1, v_actor, v_at);
  ELSIF p_role = 'client_admin' THEN
    INSERT INTO auth.admin_assignment (assignment_id, user_id, role_id, scope_kind, client_id, status, version, granted_by, granted_at)
    VALUES (gen_random_uuid(), v_user, 'client_admin', 'client', p_client, 'active', 1, v_actor, v_at);
  ELSE
    FOREACH l IN ARRAY v_locs LOOP
      INSERT INTO auth.admin_assignment (assignment_id, user_id, role_id, scope_kind, location_id, status, version, granted_by, granted_at)
      VALUES (gen_random_uuid(), v_user, 'supervisor', 'location', l, 'active', 1, v_actor, v_at);
    END LOOP;
  END IF;
  -- Either way the login service issues this person's token.
  INSERT INTO auth.user_issuer (user_id, issuer) VALUES (v_user, p_issuer);
  INSERT INTO auth.user_profile (user_id, first_name, last_name, email, created_at) VALUES (v_user, v_first, v_last, v_email, v_at);
  IF v_method = 'database' THEN
    INSERT INTO auth.user_credential (
      user_id, username, password_salt, password_hash, password_iterations, password_set_at, must_change, temp_expires_at)
    VALUES (v_user, v_name, p_salt, p_hash, p_iterations, v_at, true, v_at + make_interval(hours => p_valid_hours));
  ELSE
    INSERT INTO auth.user_entra_login (user_id, tenant_id, email, created_at) VALUES (v_user, v_tenant, v_email, v_at);
  END IF;
  RETURN jsonb_build_object('user_id', v_user, 'method', v_method,
                            'username', CASE WHEN v_method = 'database' THEN v_name END,
                            'email', v_email, 'first_name', v_first, 'last_name', v_last);
END
$fn$;

REVOKE ALL ON FUNCTION auth.create_user_login(text, uuid, uuid, uuid[], text, text, text, bytea, bytea, integer, integer, text, text) FROM PUBLIC;

-- After Microsoft has signed someone in, the login service asks who that is here. p_tenant and
-- p_object are the tenant and the account's id from Microsoft's token, p_account its sign-in name.
-- The first sign-in matches the email the admin entered and records the account's id; later
-- sign-ins match the id, so a renamed or reassigned address cannot take over the user.
-- Returns NULL when nobody matches. admin_type is 'partner' with the partner the person works
-- under, and absent when the person has no active location that signs in with this tenant, or has
-- one that signs in another way.
CREATE OR REPLACE FUNCTION auth.login_entra(p_tenant uuid, p_account text, p_object uuid) RETURNS jsonb
  LANGUAGE plpgsql
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  v_account text := lower(btrim(coalesce(p_account, '')));
  e auth.user_entra_login%ROWTYPE;
  v_status text;
  v_locked timestamptz;
  v_partner uuid;
  v_ok boolean;
BEGIN
  IF p_tenant IS NULL OR p_object IS NULL THEN
    RETURN NULL;
  END IF;
  SELECT * INTO e FROM auth.user_entra_login x WHERE x.tenant_id = p_tenant AND x.object_id = p_object;
  IF NOT FOUND THEN
    SELECT * INTO e FROM auth.user_entra_login x
     WHERE x.tenant_id = p_tenant AND x.email = v_account AND x.object_id IS NULL
       FOR UPDATE;
    IF NOT FOUND THEN
      RETURN NULL;
    END IF;
    UPDATE auth.user_entra_login SET object_id = p_object, linked_at = clock_timestamp() WHERE user_id = e.user_id;
  END IF;

  SELECT u.status, u.locked_until INTO v_status, v_locked FROM auth.app_user u WHERE u.user_id = e.user_id;
  SELECT min(l.partner_id::text)::uuid,
         count(*) > 0 AND bool_and(coalesce(r.method, 'database') = 'entra' AND r.entra_tenant_id = p_tenant)
    INTO v_partner, v_ok
    FROM auth.admin_assignment a
    JOIN auth.location l ON l.location_id = a.location_id AND l.status = 'active'
    LEFT JOIN auth.location_sign_in_rule r ON r.location_id = l.location_id
   WHERE a.user_id = e.user_id AND a.status = 'active' AND a.revoked_at IS NULL AND a.scope_kind = 'location';

  RETURN jsonb_build_object(
    'user_id', e.user_id,
    'email', e.email,
    'active', (v_status = 'active' AND (v_locked IS NULL OR v_locked <= now())),
    'admin_type', CASE WHEN coalesce(v_ok, false) AND v_partner IS NOT NULL THEN 'partner' END,
    'partner_id', v_partner);
END
$fn$;

REVOKE ALL ON FUNCTION auth.login_entra(uuid, text, uuid) FROM PUBLIC;

DO $entra_sign_in_grants$
DECLARE
  l text := current_database() || '_login';
  api text := current_database() || '_admin_api';
BEGIN
  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = l) THEN
    EXECUTE format('GRANT EXECUTE ON FUNCTION auth.login_entra(uuid, text, uuid) TO %I', l);
  END IF;
  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = api) THEN
    EXECUTE format('REVOKE ALL ON TABLE auth.user_profile FROM %I', api);
    EXECUTE format(
      'GRANT EXECUTE ON FUNCTION auth.create_user_login(text, uuid, uuid, uuid[], text, text, text, bytea, bytea, integer, integer, text, text) TO %I', api);
  END IF;
END
$entra_sign_in_grants$;
