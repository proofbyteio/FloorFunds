-- DEC-461 / SA M1: admin_api may read a screen level only for a role the
-- current actor holds (or any role when actor_is_global). Used by the
-- permission resolver so grid levels enforce create/edit. Does not grant
-- EXECUTE on auth.role_level to admin_api (DEC-460).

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
  IF NOT auth.actor_is_global() AND NOT EXISTS (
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

-- Ownership moves to <db>_auth_definer in db/kit/definer-owner.sql (owner may
-- not SET ROLE during migrations.sql). GRANT EXECUTE to admin_api here when present.
DO $gr$
DECLARE
  a text := current_database() || '_admin_api';
BEGIN
  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = a) THEN
    EXECUTE format('GRANT EXECUTE ON FUNCTION auth.screen_level_for_wire(text, text) TO %I', a);
  END IF;
END
$gr$;
