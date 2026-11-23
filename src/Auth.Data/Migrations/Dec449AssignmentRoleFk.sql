-- DEC-449: replace admin_assignment.role_id CHECK with FK to auth.role(role_id).
-- Keep existing shape checks (supervisor location via scope_shape; SA global via admin_assignment_super).

ALTER TABLE auth.admin_assignment DROP CONSTRAINT IF EXISTS admin_assignment_role;

DO $fk$
BEGIN
  IF NOT EXISTS (
    SELECT 1 FROM pg_constraint WHERE conname = 'admin_assignment_role_fk'
  ) THEN
    ALTER TABLE auth.admin_assignment
      ADD CONSTRAINT admin_assignment_role_fk
      FOREIGN KEY (role_id) REFERENCES auth.role (role_id);
  END IF;
END
$fk$;
