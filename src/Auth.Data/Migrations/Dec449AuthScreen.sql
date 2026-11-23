-- DEC-449: auth.screen. Roles & permissions is NOT a row (DEC-390 hard-wired SA only).
-- max_level 0-3; missing role_permission row means level 0.

CREATE TABLE IF NOT EXISTS auth.screen (
  screen_key text    NOT NULL,
  max_level  smallint NOT NULL,
  self_view  boolean  NOT NULL DEFAULT false,
  sort       integer  NOT NULL,
  CONSTRAINT screen_pkey PRIMARY KEY (screen_key),
  CONSTRAINT screen_max_level CHECK (max_level BETWEEN 0 AND 3),
  CONSTRAINT screen_key_shape CHECK (screen_key ~ '^[a-z][a-z0-9_]{1,62}$')
);

ALTER TABLE auth.screen ENABLE ROW LEVEL SECURITY;
ALTER TABLE auth.screen FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS screen_owner ON auth.screen;
CREATE POLICY screen_owner ON auth.screen FOR ALL TO CURRENT_USER USING (true) WITH CHECK (true);

INSERT INTO auth.screen (screen_key, max_level, self_view, sort) VALUES
  ('home',            1, false, 10),
  ('partners',        3, false, 20),
  ('my_partner',      1, true,  30),
  ('clients',         3, false, 40),
  ('my_client',       1, true,  50),
  ('locations',       3, false, 60),
  ('catalog',         3, false, 70),
  ('sign_in_config',  2, false, 80)
ON CONFLICT (screen_key) DO NOTHING;

DO $gr$
DECLARE
  a text := current_database() || '_admin_api';
  r text := current_database() || '_auth_definer';
BEGIN
  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = a) THEN
    EXECUTE format('REVOKE ALL ON TABLE auth.screen FROM %I', a);
  END IF;
  IF EXISTS (
    SELECT 1 FROM pg_roles
     WHERE rolname = r AND NOT rolcanlogin AND NOT rolsuper AND NOT rolbypassrls
  ) THEN
    EXECUTE format('GRANT SELECT, INSERT, UPDATE ON auth.screen TO %I', r);
    EXECUTE 'DROP POLICY IF EXISTS screen_definer ON auth.screen';
    EXECUTE format('CREATE POLICY screen_definer ON auth.screen FOR ALL TO %I USING (true) WITH CHECK (true)', r);
  END IF;
END
$gr$;
