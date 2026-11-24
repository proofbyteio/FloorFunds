-- DEC-574: NOT VALID NANP phone CHECKs (moved out of Dec517SignoutConstraints).
-- DEC-554 / DEC-560 / DEC-561: alongside E.164; keep partner/client/location_phone_e164.
-- Idempotent. Does not edit the Dec517 migration block.

DO $nanp574$
BEGIN
  IF to_regclass('auth.partner') IS NOT NULL
     AND NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'partner_phone_nanp')
  THEN
    ALTER TABLE auth.partner
      ADD CONSTRAINT partner_phone_nanp
      CHECK (phone ~ '^\+1[2-9][0-9]{2}[2-9][0-9]{6}$') NOT VALID;
  END IF;

  IF to_regclass('auth.client') IS NOT NULL
     AND NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'client_phone_nanp')
  THEN
    ALTER TABLE auth.client
      ADD CONSTRAINT client_phone_nanp
      CHECK (phone ~ '^\+1[2-9][0-9]{2}[2-9][0-9]{6}$') NOT VALID;
  END IF;

  IF to_regclass('auth.location') IS NOT NULL
     AND NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'location_phone_nanp')
  THEN
    ALTER TABLE auth.location
      ADD CONSTRAINT location_phone_nanp
      CHECK (phone IS NULL OR phone ~ '^\+1[2-9][0-9]{2}[2-9][0-9]{6}$') NOT VALID;
  END IF;
END
$nanp574$;
