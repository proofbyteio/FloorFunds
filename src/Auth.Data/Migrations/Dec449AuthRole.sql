-- DEC-449: auth.role (built_in | legacy | custom). Owner-only, forced RLS, no admin_api grants.
-- The eight built-in ids are fixed (DEC-372/400): not renamed or deactivated via grid writes.

CREATE TABLE IF NOT EXISTS auth.role (
  role_id text        NOT NULL,
  kind    text        NOT NULL,
  name    text        NOT NULL,
  active  boolean     NOT NULL DEFAULT true,
  version integer     NOT NULL DEFAULT 1,
  CONSTRAINT role_pkey PRIMARY KEY (role_id),
  CONSTRAINT role_kind CHECK (kind IN ('built_in', 'legacy', 'custom')),
  CONSTRAINT role_name_len CHECK (char_length(name) BETWEEN 2 AND 100),
  CONSTRAINT role_version CHECK (version >= 1),
  CONSTRAINT role_id_shape CHECK (role_id ~ '^[a-z][a-z0-9_]{1,62}$')
);

ALTER TABLE auth.role ENABLE ROW LEVEL SECURITY;
ALTER TABLE auth.role FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS role_owner ON auth.role;
CREATE POLICY role_owner ON auth.role FOR ALL TO CURRENT_USER USING (true) WITH CHECK (true);

INSERT INTO auth.role (role_id, kind, name, active, version) VALUES
  ('super_admin',   'built_in', 'Super Admin',   true, 1),
  ('partner_admin', 'built_in', 'Partner Admin', true, 1),
  ('client_admin',  'built_in', 'Client Admin',  true, 1),
  ('supervisor',    'built_in', 'Supervisor',    true, 1),
  ('cashier',       'built_in', 'Cashier',       true, 1),
  ('auditor',       'built_in', 'Auditor',       true, 1),
  ('accounting',    'built_in', 'Accounting',    true, 1),
  ('support',       'built_in', 'Support',       true, 1)
ON CONFLICT (role_id) DO NOTHING;

DO $gr$
DECLARE
  a text := current_database() || '_admin_api';
  r text := current_database() || '_auth_definer';
BEGIN
  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = a) THEN
    EXECUTE format('REVOKE ALL ON TABLE auth.role FROM %I', a);
  END IF;
  IF EXISTS (
    SELECT 1 FROM pg_roles
     WHERE rolname = r AND NOT rolcanlogin AND NOT rolsuper AND NOT rolbypassrls
  ) THEN
    EXECUTE format('GRANT SELECT, INSERT, UPDATE ON auth.role TO %I', r);
    EXECUTE 'DROP POLICY IF EXISTS role_definer ON auth.role';
    EXECUTE format('CREATE POLICY role_definer ON auth.role FOR ALL TO %I USING (true) WITH CHECK (true)', r);
  END IF;
END
$gr$;
