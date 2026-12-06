-- Database sign-in, stage 2: the sign-in rules people set on screens.
--
-- 1. One rule for Super Admins, Partner Admins and Client Admins: how many days a password lasts
--    (never, or 1 to 365). Kept in auth.login_setting (stage 1). Only a Super Admin reads or changes it.
--    These three roles always use an authenticator; that is not a setting.
-- 2. Two rules for each location, for the people who sign in to that location: whether an
--    authenticator is required, and how many days a password lasts (never, or 1 to 365).
--    A location with no saved rules requires an authenticator and never expires a password.
--    Read: whoever may see the location. Change: Super Admin and the partner's Partner Admin,
--    the same people who change Location options.
-- Every change is kept in auth.sign_in_rule_change. admin_api gets no table grants; it reads and
-- writes through the functions below.

ALTER TABLE auth.login_setting ADD COLUMN IF NOT EXISTS row_version bigint NOT NULL DEFAULT 1;
ALTER TABLE auth.login_setting ADD COLUMN IF NOT EXISTS updated_by uuid NULL;
ALTER TABLE auth.login_setting ADD COLUMN IF NOT EXISTS updated_by_name text NULL;
ALTER TABLE auth.login_setting ADD COLUMN IF NOT EXISTS updated_at timestamptz NULL;

CREATE TABLE IF NOT EXISTS auth.location_sign_in_rule (
  location_id            uuid        NOT NULL,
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
  v_after jsonb := jsonb_build_object('authenticator_required', p_authenticator_required, 'password_expiry_days', p_expiry_days);
BEGIN
  IF v_actor IS NULL OR NOT EXISTS (
    SELECT 1 FROM auth.location l
     WHERE l.location_id = p_location
       AND (auth.actor_is_global() OR auth.actor_can_partner(l.partner_id))
  ) THEN
    RAISE EXCEPTION 'forbidden' USING ERRCODE = '42501';
  END IF;
  IF p_authenticator_required IS NULL OR (p_expiry_days IS NOT NULL AND p_expiry_days NOT BETWEEN 1 AND 365) THEN
    RAISE EXCEPTION 'sign_in_rule_value' USING ERRCODE = '22023';
  END IF;

  SELECT o.row_version, jsonb_build_object('authenticator_required', o.authenticator_required, 'password_expiry_days', o.password_expiry_days)
    INTO v_ver, v_before
    FROM auth.location_sign_in_rule o WHERE o.location_id = p_location FOR UPDATE;
  IF NOT FOUND THEN
    IF p_expected <> 0 THEN
      RETURN 0;
    END IF;
    INSERT INTO auth.location_sign_in_rule (
      location_id, authenticator_required, password_expiry_days, created_by, created_at, updated_by, updated_by_name, updated_at, row_version)
    VALUES (p_location, p_authenticator_required, p_expiry_days, v_actor, v_now, v_actor, v_name, v_now, 1)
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
     SET authenticator_required = p_authenticator_required, password_expiry_days = p_expiry_days,
         updated_by = v_actor, updated_by_name = v_name, updated_at = v_now, row_version = v_ver + 1
   WHERE location_id = p_location;
  INSERT INTO auth.sign_in_rule_change (change_id, location_id, at, actor_user_id, actor_name, before, after, row_version)
  VALUES (gen_random_uuid(), p_location, v_now, v_actor, v_name, v_before, v_after, v_ver + 1);
  RETURN v_ver + 1;
END
$fn$;

REVOKE ALL ON FUNCTION auth.save_location_sign_in_rule(uuid, bigint, boolean, integer, text) FROM PUBLIC;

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
-- functions need. The API role may only run the five functions.
DO $gr$
DECLARE
  a text := current_database() || '_admin_api';
BEGIN
  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = a) THEN
    EXECUTE format('REVOKE ALL ON TABLE auth.location_sign_in_rule, auth.sign_in_rule_change, auth.login_setting FROM %I', a);
    EXECUTE format(
      'GRANT EXECUTE ON FUNCTION auth.get_admin_sign_in_rule(), auth.save_admin_sign_in_rule(bigint, integer, text), '
      || 'auth.get_location_sign_in_rule(uuid), auth.save_location_sign_in_rule(uuid, bigint, boolean, integer, text), '
      || 'auth.list_sign_in_rule_changes(uuid) TO %I', a);
  END IF;
END
$gr$;
