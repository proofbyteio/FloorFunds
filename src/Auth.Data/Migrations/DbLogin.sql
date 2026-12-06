-- Database sign-in, stage 1 (owner request 2026-12-05): a user name, a password and an authenticator
-- for a user, and the command that makes the first Super Admin.
--
-- The login service (role <db>_login) reads and writes these tables only through the functions below.
-- It never sees a table directly. Passwords are stored as PBKDF2 hashes made by the login service;
-- authenticator secrets are stored encrypted with a key only the login service holds, so a copy of
-- the database alone gives neither a password nor a working authenticator.
--
-- Two locks exist and they are different things:
--   auth.app_user.locked_until         an administrator's lock on the account (closes open sessions)
--   auth.user_credential.locked_until  too many wrong sign-in attempts; it only stops new sign-ins
-- The second one is kept off app_user on purpose: the last-Super-Admin guard refuses a lock on the
-- only Super Admin, and wrong guesses by a stranger must not be able to close a signed-in session.

CREATE TABLE IF NOT EXISTS auth.user_credential (
  user_id             uuid        NOT NULL,
  username            text        NOT NULL,
  password_salt       bytea       NOT NULL,
  password_hash       bytea       NOT NULL,
  password_iterations integer     NOT NULL,
  password_set_at     timestamptz NOT NULL DEFAULT now(),
  -- true for a temporary password an administrator or the server command issued: it can only be used
  -- to choose a new one, and only until temp_expires_at.
  must_change         boolean     NOT NULL DEFAULT false,
  temp_expires_at     timestamptz NULL,
  failed_count        integer     NOT NULL DEFAULT 0,
  locked_until        timestamptz NULL,
  totp_secret         bytea       NULL,
  totp_confirmed_at   timestamptz NULL,
  -- The last 30-second step a code was accepted for; a code works once.
  totp_last_step      bigint      NULL,
  created_at          timestamptz NOT NULL DEFAULT now(),
  updated_at          timestamptz NOT NULL DEFAULT now(),
  CONSTRAINT user_credential_pkey PRIMARY KEY (user_id),
  CONSTRAINT user_credential_user_fk FOREIGN KEY (user_id) REFERENCES auth.app_user (user_id),
  CONSTRAINT user_credential_username_uq UNIQUE (username),
  CONSTRAINT user_credential_username CHECK (username ~ '^[a-z0-9][a-z0-9._@-]{2,63}$'),
  CONSTRAINT user_credential_salt CHECK (octet_length(password_salt) BETWEEN 16 AND 64),
  CONSTRAINT user_credential_hash CHECK (octet_length(password_hash) = 32),
  CONSTRAINT user_credential_iterations CHECK (password_iterations BETWEEN 100000 AND 10000000),
  CONSTRAINT user_credential_temp CHECK (must_change OR temp_expires_at IS NULL),
  CONSTRAINT user_credential_failed CHECK (failed_count >= 0),
  CONSTRAINT user_credential_totp_pair CHECK ((totp_secret IS NULL) = (totp_confirmed_at IS NULL)),
  CONSTRAINT user_credential_totp_len CHECK (totp_secret IS NULL OR octet_length(totp_secret) BETWEEN 29 AND 256)
);

-- Passwords the user chose, newest first by set_at. The newest four are kept, so one of the last four
-- cannot be chosen again. Temporary passwords are not recorded here.
CREATE TABLE IF NOT EXISTS auth.user_password_history (
  user_id             uuid        NOT NULL,
  set_at              timestamptz NOT NULL,
  password_salt       bytea       NOT NULL,
  password_hash       bytea       NOT NULL,
  password_iterations integer     NOT NULL,
  CONSTRAINT user_password_history_pkey PRIMARY KEY (user_id, set_at),
  CONSTRAINT user_password_history_user_fk FOREIGN KEY (user_id) REFERENCES auth.user_credential (user_id)
);

-- One row of settings for sign-in. admin_password_expiry_days applies to Super, Partner and Client
-- Admins, who have no location to take the setting from: NULL is never, otherwise 1 to 365 days.
CREATE TABLE IF NOT EXISTS auth.login_setting (
  only_row                   boolean     NOT NULL DEFAULT true,
  admin_password_expiry_days integer     NULL,
  updated_at                 timestamptz NOT NULL DEFAULT now(),
  updated_by                 uuid        NULL,
  CONSTRAINT login_setting_pkey PRIMARY KEY (only_row),
  CONSTRAINT login_setting_one CHECK (only_row),
  CONSTRAINT login_setting_expiry CHECK (admin_password_expiry_days IS NULL OR admin_password_expiry_days BETWEEN 1 AND 365)
);
INSERT INTO auth.login_setting (only_row) VALUES (true) ON CONFLICT (only_row) DO NOTHING;

ALTER TABLE auth.user_credential ENABLE ROW LEVEL SECURITY;
ALTER TABLE auth.user_credential FORCE ROW LEVEL SECURITY;
REVOKE ALL ON TABLE auth.user_credential FROM PUBLIC;
DROP POLICY IF EXISTS user_credential_owner ON auth.user_credential;
CREATE POLICY user_credential_owner ON auth.user_credential FOR ALL TO CURRENT_USER USING (true) WITH CHECK (true);
ALTER TABLE auth.user_password_history ENABLE ROW LEVEL SECURITY;
ALTER TABLE auth.user_password_history FORCE ROW LEVEL SECURITY;
REVOKE ALL ON TABLE auth.user_password_history FROM PUBLIC;
DROP POLICY IF EXISTS user_password_history_owner ON auth.user_password_history;
CREATE POLICY user_password_history_owner ON auth.user_password_history FOR ALL TO CURRENT_USER USING (true) WITH CHECK (true);
ALTER TABLE auth.login_setting ENABLE ROW LEVEL SECURITY;
ALTER TABLE auth.login_setting FORCE ROW LEVEL SECURITY;
REVOKE ALL ON TABLE auth.login_setting FROM PUBLIC;
DROP POLICY IF EXISTS login_setting_owner ON auth.login_setting;
CREATE POLICY login_setting_owner ON auth.login_setting FOR ALL TO CURRENT_USER USING (true) WITH CHECK (true);

-- One audit event from the login service or from the server command. The envelope has the same
-- shape the rest of the login contract uses (contract/audit-events.schema.json).
CREATE OR REPLACE FUNCTION auth.login_event(
  p_event_type text,
  p_outcome text,
  p_user uuid,
  p_details jsonb,
  p_ip text,
  p_user_agent text
) RETURNS void
  LANGUAGE plpgsql
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  v_id uuid := gen_random_uuid();
  v_at timestamptz := clock_timestamp();
  v_source jsonb := jsonb_build_object('service', 'login');
BEGIN
  IF p_event_type IS NULL OR p_event_type NOT IN (
       'auth.login.succeeded', 'auth.login.failed', 'auth.account.locked',
       'auth.mfa.succeeded', 'auth.mfa.failed', 'auth.mfa.enrolled', 'auth.mfa.reset',
       'auth.password.changed', 'auth.password.reset', 'auth.bootstrap.completed', 'auth.session.revoked')
     OR p_outcome IS NULL OR p_outcome NOT IN ('success', 'failure') THEN
    RAISE EXCEPTION 'bad_event' USING ERRCODE = '22023';
  END IF;
  IF p_ip IS NOT NULL AND char_length(p_ip) BETWEEN 1 AND 64 THEN
    v_source := v_source || jsonb_build_object('ip', p_ip);
  END IF;
  IF p_user_agent IS NOT NULL AND char_length(p_user_agent) > 0 THEN
    v_source := v_source || jsonb_build_object('user_agent', left(p_user_agent, 512));
  END IF;
  INSERT INTO auth.audit_outbox (event_id, occurred_at, event_type, envelope)
  VALUES (v_id, v_at, p_event_type, jsonb_build_object(
    'event_id', v_id::text,
    'schema', 'cachd.log',
    'schema_version', '1.0.0',
    'category', 'event',
    'event_type', p_event_type,
    'occurred_at', to_char(v_at AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS.MS"Z"'),
    'outcome', p_outcome,
    'is_audit', true,
    'actor', jsonb_build_object('user_id', p_user),
    'source', v_source,
    'details', coalesce(p_details, '{}'::jsonb)));
END
$fn$;

REVOKE ALL ON FUNCTION auth.login_event(text, text, uuid, jsonb, text, text) FROM PUBLIC;

-- Everything the login service needs to check one sign-in, or NULL when no user has that name.
-- admin_type is 'super' for an active Super Admin and absent for everyone else; stage 1 signs in
-- Super Admins only, so the service refuses a user with no admin_type.
CREATE OR REPLACE FUNCTION auth.login_find(p_username text) RETURNS jsonb
  LANGUAGE sql
  STABLE
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
  SELECT jsonb_build_object(
    'user_id', c.user_id,
    'username', c.username,
    'active', (u.status = 'active' AND (u.locked_until IS NULL OR u.locked_until <= now())),
    'locked', (c.locked_until IS NOT NULL AND c.locked_until > now()),
    'salt', encode(c.password_salt, 'hex'),
    'hash', encode(c.password_hash, 'hex'),
    'iterations', c.password_iterations,
    'must_change', c.must_change,
    'temp_expired', (c.must_change AND c.temp_expires_at IS NOT NULL AND c.temp_expires_at <= now()),
    'password_expired', (NOT c.must_change AND EXISTS (
        SELECT 1 FROM auth.login_setting s
         WHERE s.admin_password_expiry_days IS NOT NULL
           AND c.password_set_at + make_interval(days => s.admin_password_expiry_days) <= now())),
    'totp_secret', CASE WHEN c.totp_secret IS NULL THEN NULL ELSE encode(c.totp_secret, 'hex') END,
    'admin_type', CASE WHEN EXISTS (
        SELECT 1 FROM auth.admin_assignment a
         WHERE a.user_id = c.user_id AND a.role_id = 'super_admin' AND a.scope_kind = 'global'
           AND a.status = 'active' AND a.revoked_at IS NULL) THEN 'super' END)
    FROM auth.user_credential c
    JOIN auth.app_user u ON u.user_id = c.user_id
   WHERE c.username = lower(btrim(p_username))
$fn$;

REVOKE ALL ON FUNCTION auth.login_find(text) FROM PUBLIC;

-- One wrong password or wrong code. At p_limit wrong tries in a row the sign-in is locked for
-- p_minutes and the count starts again. Returns true when this try caused the lock.
CREATE OR REPLACE FUNCTION auth.login_failed(p_user uuid, p_limit integer, p_minutes integer) RETURNS boolean
  LANGUAGE plpgsql
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  v_count integer;
BEGIN
  IF p_limit IS NULL OR p_limit NOT BETWEEN 1 AND 100 OR p_minutes IS NULL OR p_minutes NOT BETWEEN 1 AND 1440 THEN
    RAISE EXCEPTION 'bad_limit' USING ERRCODE = '22023';
  END IF;
  UPDATE auth.user_credential
     SET failed_count = failed_count + 1, updated_at = clock_timestamp()
   WHERE user_id = p_user
  RETURNING failed_count INTO v_count;
  IF v_count IS NULL OR v_count < p_limit THEN
    RETURN false;
  END IF;
  UPDATE auth.user_credential
     SET failed_count = 0, locked_until = clock_timestamp() + make_interval(mins => p_minutes),
         updated_at = clock_timestamp()
   WHERE user_id = p_user;
  RETURN true;
END
$fn$;

REVOKE ALL ON FUNCTION auth.login_failed(uuid, integer, integer) FROM PUBLIC;

-- Marks an authenticator code as used. Returns false when that 30-second step, or a later one, was
-- already used, so the same code cannot be sent twice.
CREATE OR REPLACE FUNCTION auth.login_code_used(p_user uuid, p_step bigint) RETURNS boolean
  LANGUAGE plpgsql
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
BEGIN
  UPDATE auth.user_credential
     SET totp_last_step = p_step, updated_at = clock_timestamp()
   WHERE user_id = p_user AND p_step IS NOT NULL
     AND totp_secret IS NOT NULL
     AND (totp_last_step IS NULL OR totp_last_step < p_step);
  RETURN FOUND;
END
$fn$;

REVOKE ALL ON FUNCTION auth.login_code_used(uuid, bigint) FROM PUBLIC;

-- A whole sign-in finished: the wrong-try count starts again from zero.
CREATE OR REPLACE FUNCTION auth.login_completed(p_user uuid) RETURNS void
  LANGUAGE sql
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
  UPDATE auth.user_credential
     SET failed_count = 0, updated_at = clock_timestamp()
   WHERE user_id = p_user
$fn$;

REVOKE ALL ON FUNCTION auth.login_completed(uuid) FROM PUBLIC;

-- The user's last four chosen passwords, newest first, for the "not one of your last four" rule.
CREATE OR REPLACE FUNCTION auth.login_password_history(p_user uuid) RETURNS jsonb
  LANGUAGE sql
  STABLE
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
  SELECT coalesce(jsonb_agg(jsonb_build_object(
           'salt', encode(h.password_salt, 'hex'),
           'hash', encode(h.password_hash, 'hex'),
           'iterations', h.password_iterations) ORDER BY h.set_at DESC), '[]'::jsonb)
    FROM (SELECT * FROM auth.user_password_history x
           WHERE x.user_id = p_user ORDER BY x.set_at DESC LIMIT 4) h
$fn$;

REVOKE ALL ON FUNCTION auth.login_password_history(uuid) FROM PUBLIC;

-- The user chose a new password. It stops being temporary, and it joins the last-four list.
CREATE OR REPLACE FUNCTION auth.login_set_password(
  p_user uuid, p_salt bytea, p_hash bytea, p_iterations integer
) RETURNS void
  LANGUAGE plpgsql
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  v_at timestamptz := clock_timestamp();
BEGIN
  UPDATE auth.user_credential
     SET password_salt = p_salt, password_hash = p_hash, password_iterations = p_iterations,
         password_set_at = v_at, must_change = false, temp_expires_at = NULL, updated_at = v_at
   WHERE user_id = p_user;
  IF NOT FOUND THEN
    RAISE EXCEPTION 'no_credential' USING ERRCODE = '42501';
  END IF;
  INSERT INTO auth.user_password_history (user_id, set_at, password_salt, password_hash, password_iterations)
  VALUES (p_user, v_at, p_salt, p_hash, p_iterations);
  DELETE FROM auth.user_password_history h
   WHERE h.user_id = p_user
     AND h.set_at NOT IN (SELECT x.set_at FROM auth.user_password_history x
                           WHERE x.user_id = p_user ORDER BY x.set_at DESC LIMIT 4);
END
$fn$;

REVOKE ALL ON FUNCTION auth.login_set_password(uuid, bytea, bytea, integer) FROM PUBLIC;

-- The user set up an authenticator and proved it with a code. Only a user who has none can do this;
-- replacing one goes through a reset.
CREATE OR REPLACE FUNCTION auth.login_set_authenticator(p_user uuid, p_secret bytea, p_step bigint) RETURNS void
  LANGUAGE plpgsql
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
BEGIN
  UPDATE auth.user_credential
     SET totp_secret = p_secret, totp_confirmed_at = clock_timestamp(), totp_last_step = p_step,
         updated_at = clock_timestamp()
   WHERE user_id = p_user AND totp_secret IS NULL;
  IF NOT FOUND THEN
    RAISE EXCEPTION 'authenticator_exists' USING ERRCODE = '42501';
  END IF;
END
$fn$;

REVOKE ALL ON FUNCTION auth.login_set_authenticator(uuid, bytea, bigint) FROM PUBLIC;

-- Server command: creates a Super Admin who signs in with a user name and password. The password
-- given here is temporary: at first sign-in the person must choose their own and set up an
-- authenticator. Refused when a Super Admin with a password already exists, unless p_additional.
-- Run by the database owner only; no application role may call it.
CREATE OR REPLACE FUNCTION auth.create_super_admin_login(
  p_username text,
  p_issuer text,
  p_salt bytea,
  p_hash bytea,
  p_iterations integer,
  p_valid_hours integer,
  p_additional boolean
) RETURNS uuid
  LANGUAGE plpgsql
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  v_name text := lower(btrim(coalesce(p_username, '')));
  v_user uuid := gen_random_uuid();
  v_at timestamptz := clock_timestamp();
BEGIN
  IF v_name !~ '^[a-z0-9][a-z0-9._@-]{2,63}$' THEN
    RAISE EXCEPTION 'bad_username' USING ERRCODE = '22023';
  END IF;
  IF p_issuer IS NULL OR char_length(p_issuer) NOT BETWEEN 1 AND 500 THEN
    RAISE EXCEPTION 'bad_issuer' USING ERRCODE = '22023';
  END IF;
  IF p_valid_hours IS NULL OR p_valid_hours NOT BETWEEN 1 AND 168 THEN
    RAISE EXCEPTION 'bad_valid_hours' USING ERRCODE = '22023';
  END IF;
  -- One at a time, so two runs cannot both pass the checks below.
  PERFORM pg_advisory_xact_lock(hashtext('auth.create_super_admin_login'));
  IF EXISTS (SELECT 1 FROM auth.user_credential c WHERE c.username = v_name) THEN
    RAISE EXCEPTION 'username_taken' USING ERRCODE = '23505';
  END IF;
  IF NOT coalesce(p_additional, false) AND EXISTS (
       SELECT 1
         FROM auth.user_credential c
         JOIN auth.app_user u ON u.user_id = c.user_id AND u.status = 'active'
         JOIN auth.admin_assignment a ON a.user_id = c.user_id
        WHERE a.role_id = 'super_admin' AND a.scope_kind = 'global'
          AND a.status = 'active' AND a.revoked_at IS NULL) THEN
    RAISE EXCEPTION 'super_admin_exists' USING ERRCODE = '42501';
  END IF;
  INSERT INTO auth.app_user (user_id, partner_id, status, locked_until)
  VALUES (v_user, NULL, 'active', NULL);
  INSERT INTO auth.user_issuer (user_id, issuer) VALUES (v_user, p_issuer);
  INSERT INTO auth.admin_assignment (assignment_id, user_id, role_id, scope_kind, status, version, granted_by, granted_at)
  VALUES (gen_random_uuid(), v_user, 'super_admin', 'global', 'active', 1, v_user, v_at);
  INSERT INTO auth.user_credential (
    user_id, username, password_salt, password_hash, password_iterations, password_set_at,
    must_change, temp_expires_at)
  VALUES (v_user, v_name, p_salt, p_hash, p_iterations, v_at,
          true, v_at + make_interval(hours => p_valid_hours));
  PERFORM auth.login_event('auth.bootstrap.completed', 'success', v_user,
    jsonb_build_object('role', 'super_admin', 'provider_kind', 'database'), NULL, NULL);
  RETURN v_user;
END
$fn$;

REVOKE ALL ON FUNCTION auth.create_super_admin_login(text, text, bytea, bytea, integer, integer, boolean) FROM PUBLIC;

-- Server command: a Super Admin who lost the password or the authenticator. Sets a new temporary
-- password, removes the authenticator, clears the wrong-try lock and closes the person's open
-- sessions. The account lock an administrator set (app_user) is not touched.
CREATE OR REPLACE FUNCTION auth.reset_super_admin_login(
  p_username text,
  p_salt bytea,
  p_hash bytea,
  p_iterations integer,
  p_valid_hours integer
) RETURNS uuid
  LANGUAGE plpgsql
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  v_name text := lower(btrim(coalesce(p_username, '')));
  v_user uuid;
  v_at timestamptz := clock_timestamp();
BEGIN
  IF p_valid_hours IS NULL OR p_valid_hours NOT BETWEEN 1 AND 168 THEN
    RAISE EXCEPTION 'bad_valid_hours' USING ERRCODE = '22023';
  END IF;
  SELECT c.user_id INTO v_user
    FROM auth.user_credential c
   WHERE c.username = v_name
     AND EXISTS (SELECT 1 FROM auth.admin_assignment a
                  WHERE a.user_id = c.user_id AND a.role_id = 'super_admin' AND a.scope_kind = 'global'
                    AND a.status = 'active' AND a.revoked_at IS NULL);
  IF v_user IS NULL THEN
    RAISE EXCEPTION 'no_such_super_admin' USING ERRCODE = '42501';
  END IF;
  UPDATE auth.user_credential
     SET password_salt = p_salt, password_hash = p_hash, password_iterations = p_iterations,
         password_set_at = v_at, must_change = true,
         temp_expires_at = v_at + make_interval(hours => p_valid_hours),
         failed_count = 0, locked_until = NULL,
         totp_secret = NULL, totp_confirmed_at = NULL, totp_last_step = NULL, updated_at = v_at
   WHERE user_id = v_user;
  UPDATE auth.request_session SET revoked_at = v_at
   WHERE user_id = v_user AND revoked_at IS NULL;
  PERFORM auth.login_event('auth.password.reset', 'success', v_user,
    jsonb_build_object('by', 'server_command', 'authenticator_removed', true), NULL, NULL);
  RETURN v_user;
END
$fn$;

REVOKE ALL ON FUNCTION auth.reset_super_admin_login(text, bytea, bytea, integer, integer) FROM PUBLIC;

-- Ownership moves to <db>_auth_definer in db/kit/definer-owner.sql, which also takes the tables away
-- from the migration user. The login service may run the sign-in functions; the two server commands
-- stay with the database owner.
DO $gr$
DECLARE
  l text := current_database() || '_login';
BEGIN
  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = l) THEN
    EXECUTE format('REVOKE ALL ON TABLE auth.user_credential, auth.user_password_history, auth.login_setting FROM %I', l);
    EXECUTE format(
      'GRANT EXECUTE ON FUNCTION auth.login_event(text, text, uuid, jsonb, text, text), auth.login_find(text), '
      || 'auth.login_failed(uuid, integer, integer), auth.login_code_used(uuid, bigint), auth.login_completed(uuid), '
      || 'auth.login_password_history(uuid), auth.login_set_password(uuid, bytea, bytea, integer), '
      || 'auth.login_set_authenticator(uuid, bytea, bigint) TO %I', l);
  END IF;
END
$gr$;
