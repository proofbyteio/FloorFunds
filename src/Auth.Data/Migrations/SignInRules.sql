-- Database sign-in, stage 2: the sign-in rules people set on screens.
--
-- 1. One rule for Super Admins, Partner Admins and Client Admins: how many days a password lasts
--    (never, or 1 to 365). Kept in auth.login_setting (stage 1). Only a Super Admin reads or changes it.
--    These three roles always use an authenticator; that is not a setting.
-- 2. Sign-in settings for each location, shown on the Location options page: how its people sign
--    in (database or Microsoft Entra). For database: whether an authenticator is required, and how
--    many days a password lasts (never, or 1 to 365). For Entra: the tenant.
--    A location with nothing saved uses the database, requires an authenticator and never expires a password.
--    The method cannot change while the location has people with a sign-in.
--    Read: whoever may see the location. Change: Super Admin and the partner's Partner Admin,
--    the same people who change Location options.
-- 3. auth.create_user_login: an admin creates a Partner Admin, a Client Admin or a location user.
--    Partner and Client Admins always use the database. A location user uses the method of the
--    locations chosen, which must all agree. And auth.login_find now signs these people in.
-- Every change to the rules is kept in auth.sign_in_rule_change. admin_api gets no table grants; it reads and
-- writes through the functions below.

ALTER TABLE auth.login_setting ADD COLUMN IF NOT EXISTS row_version bigint NOT NULL DEFAULT 1;
ALTER TABLE auth.login_setting ADD COLUMN IF NOT EXISTS updated_by uuid NULL;
ALTER TABLE auth.login_setting ADD COLUMN IF NOT EXISTS updated_by_name text NULL;
ALTER TABLE auth.login_setting ADD COLUMN IF NOT EXISTS updated_at timestamptz NULL;

CREATE TABLE IF NOT EXISTS auth.location_sign_in_rule (
  location_id            uuid        NOT NULL,
  method                 text        NOT NULL DEFAULT 'database',
  entra_tenant_id        uuid        NULL,
  authenticator_required boolean     NOT NULL DEFAULT true,
  password_expiry_days   integer     NULL,
  created_by             uuid        NOT NULL,
  created_at             timestamptz NOT NULL,
  updated_by             uuid        NOT NULL,
  updated_by_name        text        NULL,
  updated_at             timestamptz NOT NULL,
  row_version            bigint      NOT NULL DEFAULT 1,
  CONSTRAINT location_sign_in_rule_pkey PRIMARY KEY (location_id),
  CONSTRAINT location_sign_in_rule_location_fk FOREIGN KEY (location_id) REFERENCES auth.location (location_id) ON DELETE RESTRICT,
  CONSTRAINT location_sign_in_rule_method CHECK (method IN ('database', 'entra')),
  CONSTRAINT location_sign_in_rule_tenant CHECK ((method = 'entra') = (entra_tenant_id IS NOT NULL)),
  CONSTRAINT location_sign_in_rule_expiry CHECK (password_expiry_days IS NULL OR password_expiry_days BETWEEN 1 AND 365),
  CONSTRAINT location_sign_in_rule_row_version CHECK (row_version >= 1)
);

-- Append-only. location_id NULL marks a change to the rule for Super, Partner and Client Admins.
CREATE TABLE IF NOT EXISTS auth.sign_in_rule_change (
  change_id     uuid        NOT NULL,
  location_id   uuid        NULL,
  at            timestamptz NOT NULL,
  actor_user_id uuid        NOT NULL,
  actor_name    text        NULL,
  before        jsonb       NULL,
  after         jsonb       NOT NULL,
  row_version   bigint      NOT NULL,
  CONSTRAINT sign_in_rule_change_pkey PRIMARY KEY (change_id),
  CONSTRAINT sign_in_rule_change_location_fk FOREIGN KEY (location_id) REFERENCES auth.location (location_id) ON DELETE RESTRICT
);
CREATE INDEX IF NOT EXISTS sign_in_rule_change_by_location ON auth.sign_in_rule_change (location_id, at DESC);

ALTER TABLE auth.location_sign_in_rule ENABLE ROW LEVEL SECURITY;
ALTER TABLE auth.location_sign_in_rule FORCE ROW LEVEL SECURITY;
REVOKE ALL ON TABLE auth.location_sign_in_rule FROM PUBLIC;
DROP POLICY IF EXISTS location_sign_in_rule_owner ON auth.location_sign_in_rule;
CREATE POLICY location_sign_in_rule_owner ON auth.location_sign_in_rule FOR ALL TO CURRENT_USER USING (true) WITH CHECK (true);

ALTER TABLE auth.sign_in_rule_change ENABLE ROW LEVEL SECURITY;
ALTER TABLE auth.sign_in_rule_change FORCE ROW LEVEL SECURITY;
REVOKE ALL ON TABLE auth.sign_in_rule_change FROM PUBLIC;
DROP POLICY IF EXISTS sign_in_rule_change_owner ON auth.sign_in_rule_change;
CREATE POLICY sign_in_rule_change_owner ON auth.sign_in_rule_change FOR ALL TO CURRENT_USER USING (true) WITH CHECK (true);

-- A person who signs in with Microsoft Entra: the tenant and the account's email. No password is kept.
CREATE TABLE IF NOT EXISTS auth.user_entra_login (
  user_id    uuid        NOT NULL,
  tenant_id  uuid        NOT NULL,
  email      text        NOT NULL,
  created_at timestamptz NOT NULL,
  CONSTRAINT user_entra_login_pkey PRIMARY KEY (user_id),
  CONSTRAINT user_entra_login_user_fk FOREIGN KEY (user_id) REFERENCES auth.app_user (user_id) ON DELETE RESTRICT,
  CONSTRAINT user_entra_login_email CHECK (email = lower(email) AND char_length(email) BETWEEN 3 AND 254),
  CONSTRAINT user_entra_login_account UNIQUE (tenant_id, email)
);
ALTER TABLE auth.user_entra_login ENABLE ROW LEVEL SECURITY;
ALTER TABLE auth.user_entra_login FORCE ROW LEVEL SECURITY;
REVOKE ALL ON TABLE auth.user_entra_login FROM PUBLIC;
DROP POLICY IF EXISTS user_entra_login_owner ON auth.user_entra_login;
CREATE POLICY user_entra_login_owner ON auth.user_entra_login FOR ALL TO CURRENT_USER USING (true) WITH CHECK (true);

-- A display name for the change history: trimmed, no control characters, at most 256 characters.
CREATE OR REPLACE FUNCTION auth._sign_in_actor_name(p_name text) RETURNS text
  LANGUAGE sql
  IMMUTABLE
  SET search_path = pg_catalog
AS $fn$
  SELECT nullif(left(btrim(regexp_replace(coalesce(p_name, ''), '[[:cntrl:]]', '', 'g')), 256), '')
$fn$;

REVOKE ALL ON FUNCTION auth._sign_in_actor_name(text) FROM PUBLIC;

-- ---------- The rule for Super, Partner and Client Admins ----------

CREATE OR REPLACE FUNCTION auth.get_admin_sign_in_rule() RETURNS jsonb
  LANGUAGE plpgsql
  STABLE
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  v jsonb;
BEGIN
  IF auth._request_user() IS NULL OR NOT auth.actor_is_global() THEN
    RAISE EXCEPTION 'forbidden' USING ERRCODE = '42501';
  END IF;
  SELECT jsonb_build_object(
           'password_expiry_days', s.admin_password_expiry_days,
           'row_version', s.row_version,
           'updated_by_name', s.updated_by_name,
           'updated_at', CASE WHEN s.updated_at IS NULL THEN NULL
                              ELSE to_char(s.updated_at AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS.US"Z"') END)
    INTO v
    FROM auth.login_setting s;
  RETURN v;
END
$fn$;

REVOKE ALL ON FUNCTION auth.get_admin_sign_in_rule() FROM PUBLIC;

-- Returns the new row_version, or 0 when p_expected is stale. A save that changes nothing writes nothing.
CREATE OR REPLACE FUNCTION auth.save_admin_sign_in_rule(p_expected bigint, p_expiry_days integer, p_actor_name text) RETURNS bigint
  LANGUAGE plpgsql
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  v_actor uuid := auth._request_user();
  v_now timestamptz := clock_timestamp();
  v_ver bigint;
  v_old integer;
BEGIN
  IF v_actor IS NULL OR NOT auth.actor_is_global() THEN
    RAISE EXCEPTION 'forbidden' USING ERRCODE = '42501';
  END IF;
  IF p_expiry_days IS NOT NULL AND p_expiry_days NOT BETWEEN 1 AND 365 THEN
    RAISE EXCEPTION 'sign_in_rule_expiry' USING ERRCODE = '22023';
  END IF;
  SELECT s.row_version, s.admin_password_expiry_days INTO v_ver, v_old FROM auth.login_setting s FOR UPDATE;
  IF NOT FOUND OR v_ver <> p_expected THEN
    RETURN 0;
  END IF;
  IF v_old IS NOT DISTINCT FROM p_expiry_days THEN
    RETURN v_ver;
  END IF;
  UPDATE auth.login_setting
     SET admin_password_expiry_days = p_expiry_days, row_version = v_ver + 1,
         updated_by = v_actor, updated_by_name = auth._sign_in_actor_name(p_actor_name), updated_at = v_now;
  INSERT INTO auth.sign_in_rule_change (change_id, location_id, at, actor_user_id, actor_name, before, after, row_version)
  VALUES (gen_random_uuid(), NULL, v_now, v_actor, auth._sign_in_actor_name(p_actor_name),
          jsonb_build_object('password_expiry_days', v_old), jsonb_build_object('password_expiry_days', p_expiry_days), v_ver + 1);
  RETURN v_ver + 1;
END
$fn$;

REVOKE ALL ON FUNCTION auth.save_admin_sign_in_rule(bigint, integer, text) FROM PUBLIC;

-- ---------- The rules for one location ----------

-- NULL when the location has no saved rules yet (the screen then shows the starting values).
CREATE OR REPLACE FUNCTION auth.get_location_sign_in_rule(p_location uuid) RETURNS jsonb
  LANGUAGE plpgsql
  STABLE
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  v jsonb;
BEGIN
  IF NOT auth._actor_views_location(p_location) THEN
    RAISE EXCEPTION 'forbidden' USING ERRCODE = '42501';
  END IF;
  SELECT jsonb_build_object(
           'method', o.method,
           'entra_tenant_id', o.entra_tenant_id,
           'authenticator_required', o.authenticator_required,
           'password_expiry_days', o.password_expiry_days,
           'row_version', o.row_version,
           'updated_by_name', o.updated_by_name,
           'updated_at', to_char(o.updated_at AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS.US"Z"'))
    INTO v
    FROM auth.location_sign_in_rule o
   WHERE o.location_id = p_location;
  RETURN v;
END
$fn$;

REVOKE ALL ON FUNCTION auth.get_location_sign_in_rule(uuid) FROM PUBLIC;

-- Returns the new row_version, or 0 when p_expected is stale. p_expected = 0 means "nothing saved yet".
CREATE OR REPLACE FUNCTION auth.save_location_sign_in_rule(
  p_location uuid,
  p_expected bigint,
  p_method text,
  p_entra_tenant uuid,
  p_authenticator_required boolean,
  p_expiry_days integer,
  p_actor_name text
) RETURNS bigint
  LANGUAGE plpgsql
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  v_actor uuid := auth._request_user();
  v_now timestamptz := clock_timestamp();
  v_name text := auth._sign_in_actor_name(p_actor_name);
  v_ver bigint;
  v_before jsonb;
  v_after jsonb := jsonb_build_object('method', p_method, 'entra_tenant_id', p_entra_tenant,
                                      'authenticator_required', p_authenticator_required, 'password_expiry_days', p_expiry_days);
  v_old_method text;
  v_old_tenant uuid;
BEGIN
  IF v_actor IS NULL OR NOT EXISTS (
    SELECT 1 FROM auth.location l
     WHERE l.location_id = p_location
       AND (auth.actor_is_global() OR auth.actor_can_partner(l.partner_id))
  ) THEN
    RAISE EXCEPTION 'forbidden' USING ERRCODE = '42501';
  END IF;
  IF p_authenticator_required IS NULL OR (p_expiry_days IS NOT NULL AND p_expiry_days NOT BETWEEN 1 AND 365)
     OR p_method IS NULL OR p_method NOT IN ('database', 'entra') OR (p_method = 'entra') <> (p_entra_tenant IS NOT NULL) THEN
    RAISE EXCEPTION 'sign_in_rule_value' USING ERRCODE = '22023';
  END IF;

  SELECT o.row_version, o.method, o.entra_tenant_id,
         jsonb_build_object('method', o.method, 'entra_tenant_id', o.entra_tenant_id,
                            'authenticator_required', o.authenticator_required, 'password_expiry_days', o.password_expiry_days)
    INTO v_ver, v_old_method, v_old_tenant, v_before
    FROM auth.location_sign_in_rule o WHERE o.location_id = p_location FOR UPDATE;
  -- People already sign in to this location one way; changing the way would lock them out.
  IF (coalesce(v_old_method, 'database') <> p_method OR v_old_tenant IS DISTINCT FROM p_entra_tenant)
     AND ((v_ver IS NULL AND p_expected = 0) OR v_ver = p_expected)
     AND EXISTS (
       SELECT 1 FROM auth.admin_assignment a
        WHERE a.location_id = p_location AND a.scope_kind = 'location' AND a.status = 'active' AND a.revoked_at IS NULL
          AND (EXISTS (SELECT 1 FROM auth.user_credential c WHERE c.user_id = a.user_id)
               OR EXISTS (SELECT 1 FROM auth.user_entra_login e WHERE e.user_id = a.user_id))) THEN
    RAISE EXCEPTION 'sign_in_method_in_use' USING ERRCODE = '55000';
  END IF;
  IF v_ver IS NULL THEN
    IF p_expected <> 0 THEN
      RETURN 0;
    END IF;
    INSERT INTO auth.location_sign_in_rule (
      location_id, method, entra_tenant_id, authenticator_required, password_expiry_days, created_by, created_at, updated_by, updated_by_name, updated_at, row_version)
    VALUES (p_location, p_method, p_entra_tenant, p_authenticator_required, p_expiry_days, v_actor, v_now, v_actor, v_name, v_now, 1)
    ON CONFLICT (location_id) DO NOTHING;
    IF NOT FOUND THEN
      RETURN 0;
    END IF;
    INSERT INTO auth.sign_in_rule_change (change_id, location_id, at, actor_user_id, actor_name, before, after, row_version)
    VALUES (gen_random_uuid(), p_location, v_now, v_actor, v_name, NULL, v_after, 1);
    RETURN 1;
  END IF;

  IF v_ver <> p_expected THEN
    RETURN 0;
  END IF;
  IF v_before = v_after THEN
    RETURN v_ver;
  END IF;
  UPDATE auth.location_sign_in_rule
     SET method = p_method, entra_tenant_id = p_entra_tenant,
         authenticator_required = p_authenticator_required, password_expiry_days = p_expiry_days,
         updated_by = v_actor, updated_by_name = v_name, updated_at = v_now, row_version = v_ver + 1
   WHERE location_id = p_location;
  INSERT INTO auth.sign_in_rule_change (change_id, location_id, at, actor_user_id, actor_name, before, after, row_version)
  VALUES (gen_random_uuid(), p_location, v_now, v_actor, v_name, v_before, v_after, v_ver + 1);
  RETURN v_ver + 1;
END
$fn$;

REVOKE ALL ON FUNCTION auth.save_location_sign_in_rule(uuid, bigint, text, uuid, boolean, integer, text) FROM PUBLIC;

-- ---------- Creating a person's sign-in ----------

-- Returns {"user_id": ..., "method": "database" | "entra"}. Who may create whom:
--   Partner Admin   a Super Admin.
--   Client Admin    a Super Admin, or the Partner Admin of the client's partner.
--   location user   those two, or the Client Admin of the client. One or more locations of one client.
-- For the database the caller passes the hash of a temporary password, which the person replaces at
-- the first sign-in. For Entra the caller passes the person's Microsoft account email.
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
  p_valid_hours integer
) RETURNS jsonb
  LANGUAGE plpgsql
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  v_actor uuid := auth._request_user();
  v_name text := lower(btrim(coalesce(p_username, '')));
  v_email text := lower(btrim(coalesce(p_email, '')));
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

  -- One at a time, so two requests cannot both take the same name.
  PERFORM pg_advisory_xact_lock(hashtext('auth.create_super_admin_login'));
  IF v_method = 'database' THEN
    IF v_name !~ '^[a-z0-9][a-z0-9._@-]{2,63}$' THEN
      RAISE EXCEPTION 'bad_username' USING ERRCODE = '22023';
    END IF;
    IF p_issuer IS NULL OR char_length(p_issuer) NOT BETWEEN 1 AND 500 OR p_salt IS NULL OR p_hash IS NULL
       OR p_iterations IS NULL OR p_iterations < 100000 OR p_valid_hours IS NULL OR p_valid_hours NOT BETWEEN 1 AND 168 THEN
      RAISE EXCEPTION 'bad_password_input' USING ERRCODE = '22023';
    END IF;
    IF EXISTS (SELECT 1 FROM auth.user_credential c WHERE c.username = v_name) THEN
      RAISE EXCEPTION 'username_taken' USING ERRCODE = '23505';
    END IF;
  ELSE
    IF v_email !~ '^[^@[:space:]]+@[^@[:space:]]+\.[^@[:space:]]+$' OR char_length(v_email) > 254 THEN
      RAISE EXCEPTION 'bad_email' USING ERRCODE = '22023';
    END IF;
    IF EXISTS (SELECT 1 FROM auth.user_entra_login e WHERE e.tenant_id = v_tenant AND e.email = v_email) THEN
      RAISE EXCEPTION 'email_taken' USING ERRCODE = '23505';
    END IF;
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
  IF v_method = 'database' THEN
    INSERT INTO auth.user_issuer (user_id, issuer) VALUES (v_user, p_issuer);
    INSERT INTO auth.user_credential (
      user_id, username, password_salt, password_hash, password_iterations, password_set_at, must_change, temp_expires_at)
    VALUES (v_user, v_name, p_salt, p_hash, p_iterations, v_at, true, v_at + make_interval(hours => p_valid_hours));
  ELSE
    INSERT INTO auth.user_entra_login (user_id, tenant_id, email, created_at) VALUES (v_user, v_tenant, v_email, v_at);
  END IF;
  RETURN jsonb_build_object('user_id', v_user, 'method', v_method,
                            'username', CASE WHEN v_method = 'database' THEN v_name END,
                            'email', CASE WHEN v_method = 'entra' THEN v_email END);
END
$fn$;

REVOKE ALL ON FUNCTION auth.create_user_login(text, uuid, uuid, uuid[], text, text, text, bytea, bytea, integer, integer) FROM PUBLIC;

-- Replaces the stage 1 function: it now also finds Partner Admins, Client Admins and location users.
-- admin_type is 'super' for a Super Admin and 'partner' for the others, with the partner they work
-- under; who the person is and what they may do still comes from their assignments. admin_type is
-- absent for someone with no active role, or whose locations do not use the database.
-- Super, Partner and Client Admins always need an authenticator and follow the admins' expiry rule.
-- A location user follows the strictest of their locations: an authenticator if any requires one,
-- and the shortest expiry.
CREATE OR REPLACE FUNCTION auth.login_find(p_username text) RETURNS jsonb
  LANGUAGE sql
  STABLE
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
  WITH c AS (
    SELECT c.*, u.status AS user_status, u.locked_until AS user_locked
      FROM auth.user_credential c
      JOIN auth.app_user u ON u.user_id = c.user_id
     WHERE c.username = lower(btrim(p_username))),
  a AS (
    SELECT a.role_id, a.scope_kind, a.partner_id, a.client_id, a.location_id
      FROM auth.admin_assignment a
      JOIN c ON c.user_id = a.user_id
     WHERE a.status = 'active' AND a.revoked_at IS NULL),
  loc AS (
    SELECT l.partner_id, coalesce(r.method, 'database') AS method,
           coalesce(r.authenticator_required, true) AS required, r.password_expiry_days AS days
      FROM a
      JOIN auth.location l ON l.location_id = a.location_id AND l.status = 'active'
      LEFT JOIN auth.location_sign_in_rule r ON r.location_id = l.location_id
     WHERE a.scope_kind = 'location'),
  kind AS (
    SELECT CASE
      WHEN EXISTS (SELECT 1 FROM a WHERE a.role_id = 'super_admin' AND a.scope_kind = 'global') THEN 'super'
      WHEN EXISTS (SELECT 1 FROM a WHERE a.role_id = 'partner_admin' AND a.scope_kind = 'partner') THEN 'partner_admin'
      WHEN EXISTS (SELECT 1 FROM a WHERE a.role_id = 'client_admin' AND a.scope_kind = 'client') THEN 'client_admin'
      WHEN EXISTS (SELECT 1 FROM loc) THEN 'location'
    END AS k),
  pol AS (
    SELECT kind.k,
      CASE kind.k
        WHEN 'partner_admin' THEN (SELECT a.partner_id FROM a WHERE a.role_id = 'partner_admin' AND a.scope_kind = 'partner' ORDER BY a.partner_id LIMIT 1)
        WHEN 'client_admin' THEN (SELECT cl.partner_id FROM a JOIN auth.client cl ON cl.client_id = a.client_id
                                   WHERE a.role_id = 'client_admin' AND a.scope_kind = 'client' ORDER BY cl.partner_id LIMIT 1)
        WHEN 'location' THEN (SELECT loc.partner_id FROM loc ORDER BY loc.partner_id LIMIT 1)
      END AS partner_id,
      CASE WHEN kind.k = 'location' THEN coalesce((SELECT bool_or(loc.required) FROM loc), true) ELSE true END AS required,
      CASE WHEN kind.k = 'location' THEN (SELECT min(loc.days) FROM loc)
           ELSE (SELECT s.admin_password_expiry_days FROM auth.login_setting s) END AS days,
      (kind.k = 'location' AND EXISTS (SELECT 1 FROM loc WHERE loc.method <> 'database')) AS other_method
      FROM kind)
  SELECT jsonb_build_object(
    'user_id', c.user_id,
    'username', c.username,
    'active', (c.user_status = 'active' AND (c.user_locked IS NULL OR c.user_locked <= now())),
    'locked', (c.locked_until IS NOT NULL AND c.locked_until > now()),
    'salt', encode(c.password_salt, 'hex'),
    'hash', encode(c.password_hash, 'hex'),
    'iterations', c.password_iterations,
    'must_change', c.must_change,
    'temp_expired', (c.must_change AND c.temp_expires_at IS NOT NULL AND c.temp_expires_at <= now()),
    'password_expired', (NOT c.must_change AND pol.days IS NOT NULL
                         AND c.password_set_at + make_interval(days => pol.days) <= now()),
    'totp_secret', CASE WHEN c.totp_secret IS NULL THEN NULL ELSE encode(c.totp_secret, 'hex') END,
    'authenticator_required', pol.required,
    'admin_type', CASE WHEN pol.k = 'super' THEN 'super'
                       WHEN pol.k IS NOT NULL AND NOT pol.other_method AND pol.partner_id IS NOT NULL THEN 'partner' END,
    'partner_id', CASE WHEN pol.k <> 'super' THEN pol.partner_id END)
    FROM c CROSS JOIN pol
$fn$;

REVOKE ALL ON FUNCTION auth.login_find(text) FROM PUBLIC;

-- Change history, newest first. p_location NULL lists the changes to the admins' rule (Super Admin only).
CREATE OR REPLACE FUNCTION auth.list_sign_in_rule_changes(p_location uuid)
  RETURNS TABLE (change_id uuid, at timestamptz, actor_user_id uuid, actor_name text, before jsonb, after jsonb, row_version bigint)
  LANGUAGE plpgsql
  STABLE
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
BEGIN
  IF p_location IS NULL THEN
    IF auth._request_user() IS NULL OR NOT auth.actor_is_global() THEN
      RAISE EXCEPTION 'forbidden' USING ERRCODE = '42501';
    END IF;
  ELSIF NOT auth._actor_views_location(p_location) THEN
    RAISE EXCEPTION 'forbidden' USING ERRCODE = '42501';
  END IF;
  RETURN QUERY
    SELECT ch.change_id, ch.at, ch.actor_user_id, ch.actor_name, ch.before, ch.after, ch.row_version
      FROM auth.sign_in_rule_change ch
     WHERE ch.location_id IS NOT DISTINCT FROM p_location
     ORDER BY ch.at DESC, ch.row_version DESC
     LIMIT 100;
END
$fn$;

REVOKE ALL ON FUNCTION auth.list_sign_in_rule_changes(uuid) FROM PUBLIC;

-- Ownership moves to <db>_auth_definer in db/kit/definer-owner.sql, with the table access the
-- functions need. The API role may only run the six functions; it never runs auth.login_find.
DO $gr$
DECLARE
  a text := current_database() || '_admin_api';
BEGIN
  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = a) THEN
    EXECUTE format('REVOKE ALL ON TABLE auth.location_sign_in_rule, auth.sign_in_rule_change, auth.login_setting, auth.user_entra_login FROM %I', a);
    EXECUTE format(
      'GRANT EXECUTE ON FUNCTION auth.get_admin_sign_in_rule(), auth.save_admin_sign_in_rule(bigint, integer, text), '
      || 'auth.get_location_sign_in_rule(uuid), auth.save_location_sign_in_rule(uuid, bigint, text, uuid, boolean, integer, text), '
      || 'auth.list_sign_in_rule_changes(uuid), '
      || 'auth.create_user_login(text, uuid, uuid, uuid[], text, text, text, bytea, bytea, integer, integer) TO %I', a);
  END IF;
END
$gr$;
