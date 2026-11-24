-- DEC-525 / M-1: issuer can read login_cutoff.reason when a cached session is closed.
-- New SECURITY DEFINER helper for the issuer LOGIN role. Does not edit Dec517 blocks.

CREATE OR REPLACE FUNCTION auth.login_cutoff_reason(p_user uuid, p_iat timestamptz)
  RETURNS text
  LANGUAGE plpgsql
  STABLE
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  v_reason text;
BEGIN
  IF p_user IS NULL OR p_iat IS NULL THEN
    RETURN NULL;
  END IF;
  IF NOT EXISTS (
    SELECT 1 FROM information_schema.columns
     WHERE table_schema = 'auth' AND table_name = 'login_cutoff' AND column_name = 'reason'
  ) THEN
    RETURN NULL;
  END IF;
  SELECT c.reason INTO v_reason
    FROM auth.login_cutoff c
   WHERE c.user_id = p_user
     AND p_iat <= c.revoked_before
   LIMIT 1;
  RETURN v_reason;
END
$fn$;

REVOKE ALL ON FUNCTION auth.login_cutoff_reason(uuid, timestamptz) FROM PUBLIC;

DO $grant525$
DECLARE
  i text := current_database() || '_issuer';
BEGIN
  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = i) THEN
    EXECUTE format('GRANT EXECUTE ON FUNCTION auth.login_cutoff_reason(uuid, timestamptz) TO %I', i);
  END IF;
END
$grant525$;
