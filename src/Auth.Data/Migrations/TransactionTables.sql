-- Transaction tables (owner request 2026-12-10; no DEC numbers yet).
--
-- The records behind cash advance and check cashing. Tables only: nothing reads or writes them yet;
-- the functions and screens come with the transaction work.
--
--   txn.customer             the person, kept once per partner and shared by its locations.
--   txn.transaction_session  one row per customer request, holding the final status. Named this way
--                            because auth.session is the sign-in session.
--   txn.transaction          one row per message to the processor: the sale, and any void. A void is
--                            its own row with its own receipt number.
--   txn.session_payout       how an approved session was paid out: cash, chip, ticket, one or several.
--   auth.payout_type         the master list those payouts choose from.
--
-- A terminal is recorded in three places, because a customer can be approved at a kiosk or ATM and
-- collect at the cage: the session (where it started), each transaction (where that sale or void
-- ran) and each payout (where it was handed over).
--
-- Card data: only the first 6 to 8 and the last 4 digits are kept. No full card number, track data,
-- security code or PIN block is stored anywhere here, and the EMV tags that carry them are refused.
-- An ID number is kept as its last 4 characters plus a keyed hash, used only to find a returning
-- customer.
--
-- Nothing is deleted: a delete is refused on every table, and a transaction row can no longer be
-- changed once it has left 'pending'.

CREATE SCHEMA IF NOT EXISTS txn;
REVOKE ALL ON SCHEMA txn FROM PUBLIC;

-- Payout types (Cash, Chip, Ticket): a master list, the same shape as the others.
CREATE TABLE IF NOT EXISTS auth.payout_type (
  value_id        uuid        NOT NULL,
  name            text        NOT NULL,
  code            text        NULL,
  description     text        NULL,
  is_active       boolean     NOT NULL DEFAULT true,
  created_at      timestamptz NOT NULL,
  created_by      uuid        NULL,
  created_by_name text        NULL,
  updated_at      timestamptz NOT NULL,
  updated_by      uuid        NULL,
  updated_by_name text        NULL,
  row_version     bigint      NOT NULL DEFAULT 1,
  CONSTRAINT payout_type_pkey PRIMARY KEY (value_id),
  CONSTRAINT payout_type_name CHECK (char_length(name) BETWEEN 1 AND 100 AND name = btrim(name) AND name !~ '[[:cntrl:]]'),
  CONSTRAINT payout_type_code CHECK (code IS NULL OR code ~ '^[A-Za-z0-9_-]{1,20}$'),
  CONSTRAINT payout_type_description CHECK (
    description IS NULL OR (char_length(description) BETWEEN 1 AND 500 AND description = btrim(description))),
  CONSTRAINT payout_type_row_version CHECK (row_version >= 1)
);
CREATE UNIQUE INDEX IF NOT EXISTS payout_type_name_uq ON auth.payout_type (lower(name));
CREATE UNIQUE INDEX IF NOT EXISTS payout_type_code_uq ON auth.payout_type (lower(code)) WHERE code IS NOT NULL;

ALTER TABLE auth.payout_type ENABLE ROW LEVEL SECURITY;
ALTER TABLE auth.payout_type FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS payout_type_owner ON auth.payout_type;
CREATE POLICY payout_type_owner ON auth.payout_type FOR ALL TO CURRENT_USER USING (true) WITH CHECK (true);

INSERT INTO auth.payout_type (value_id, name, code, created_at, updated_at, created_by_name, updated_by_name)
SELECT gen_random_uuid(), v.name, v.code, now(), now(), 'System', 'System'
  FROM (VALUES ('Cash', 'CASH'), ('Chip', 'CHIP'), ('Ticket', 'TICKET')) AS v(name, code)
 WHERE NOT EXISTS (SELECT 1 FROM auth.payout_type p WHERE lower(p.name) = lower(v.name));

-- A session's and a transaction's terminal must belong to its location.
CREATE UNIQUE INDEX IF NOT EXISTS terminal_id_location_uq ON auth.terminal (terminal_id, location_id);

-- Refuses every delete on the tables below.
CREATE OR REPLACE FUNCTION txn._no_delete() RETURNS trigger
  LANGUAGE plpgsql
  SET search_path = pg_catalog
AS $fn$
BEGIN
  RAISE EXCEPTION 'rows in %.% are never deleted', TG_TABLE_SCHEMA, TG_TABLE_NAME USING ERRCODE = '42501';
END
$fn$;

REVOKE ALL ON FUNCTION txn._no_delete() FROM PUBLIC;

-- EMV tags are kept as {"9F26": "A1B2...", ...}: upper-case hex tag, text value. The tags that carry
-- the card number, track data or PIN are refused: 56 and 9F1F (track 1), 57, 9F6B and 9F20
-- (track 2), 5A (card number), 99 (PIN data).
CREATE OR REPLACE FUNCTION txn._emv_tags_ok(p_tags jsonb) RETURNS boolean
  LANGUAGE sql
  IMMUTABLE
  SET search_path = pg_catalog
AS $fn$
  SELECT jsonb_typeof(p_tags) = 'object'
     AND NOT EXISTS (
       SELECT 1 FROM jsonb_each(p_tags) AS e(tag, val)
        WHERE e.tag !~ '^([0-9A-F]{2}){1,4}$'
           OR jsonb_typeof(e.val) <> 'string'
           OR e.tag IN ('56', '57', '5A', '99', '9F1F', '9F20', '9F6B'))
$fn$;

REVOKE ALL ON FUNCTION txn._emv_tags_ok(jsonb) FROM PUBLIC;

-- Customers, one per person per partner.
CREATE TABLE IF NOT EXISTS txn.customer (
  customer_id       uuid        NOT NULL,
  partner_id        uuid        NOT NULL,
  first_name        text        NOT NULL,
  middle_name       text        NULL,
  last_name         text        NOT NULL,
  date_of_birth     date        NOT NULL,
  id_type_id        uuid        NOT NULL,
  id_number_last4   text        NOT NULL,
  id_number_hash    bytea       NOT NULL,
  id_issuer_country char(2)     NOT NULL,
  id_issuer_region  text        NULL,
  id_expires_on     date        NULL,
  address_line_1    text        NULL,
  address_line_2    text        NULL,
  city              text        NULL,
  region            text        NULL,
  postal_code       text        NULL,
  country           char(2)     NULL,
  is_active         boolean     NOT NULL DEFAULT true,
  created_at        timestamptz NOT NULL,
  created_by        uuid        NULL,
  created_by_name   text        NULL,
  updated_at        timestamptz NOT NULL,
  updated_by        uuid        NULL,
  updated_by_name   text        NULL,
  row_version       bigint      NOT NULL DEFAULT 1,
  CONSTRAINT customer_pkey PRIMARY KEY (customer_id),
  CONSTRAINT customer_partner_fk FOREIGN KEY (partner_id) REFERENCES auth.partner (partner_id) ON DELETE RESTRICT,
  CONSTRAINT customer_id_type_fk FOREIGN KEY (id_type_id) REFERENCES auth.id_type (value_id) ON DELETE RESTRICT,
  CONSTRAINT customer_names CHECK (
    char_length(first_name) BETWEEN 1 AND 100 AND first_name = btrim(first_name)
    AND char_length(last_name) BETWEEN 1 AND 100 AND last_name = btrim(last_name)
    AND (middle_name IS NULL OR (char_length(middle_name) BETWEEN 1 AND 100 AND middle_name = btrim(middle_name)))),
  CONSTRAINT customer_id_number_last4 CHECK (id_number_last4 ~ '^[A-Za-z0-9]{1,4}$'),
  -- A SHA-256 sized keyed hash; the key is held by the application, not the database.
  CONSTRAINT customer_id_number_hash CHECK (octet_length(id_number_hash) = 32),
  CONSTRAINT customer_countries CHECK (id_issuer_country ~ '^[A-Z]{2}$' AND (country IS NULL OR country ~ '^[A-Z]{2}$')),
  CONSTRAINT customer_row_version CHECK (row_version >= 1)
);
-- The same ID is one customer within a partner.
CREATE UNIQUE INDEX IF NOT EXISTS customer_partner_id_uq ON txn.customer (partner_id, id_type_id, id_issuer_country, id_number_hash);
CREATE INDEX IF NOT EXISTS customer_partner_name_ix ON txn.customer (partner_id, lower(last_name), lower(first_name));

-- Sessions: one per customer request.
--   open       started, nothing approved yet
--   approved   the charge is approved, not yet paid out
--   completed  paid out
--   declined   the processor refused and the customer did not try again
--   voided     a void was approved
--   abandoned  started and never finished
CREATE TABLE IF NOT EXISTS txn.transaction_session (
  session_id             uuid          NOT NULL,
  location_id            uuid          NOT NULL,
  terminal_id            uuid          NOT NULL,
  transaction_type_id    uuid          NOT NULL,
  customer_id            uuid          NULL,
  player_card_number     text          NULL,
  tier_id                uuid          NULL,
  tier_basis             text          NOT NULL DEFAULT 'not_checked',
  status                 text          NOT NULL DEFAULT 'open',
  amount                 numeric(12,2) NULL,
  fee                    numeric(12,2) NULL,
  total                  numeric(12,2) NULL,
  currency               char(3)       NOT NULL DEFAULT 'USD',
  current_transaction_id uuid          NULL,
  business_date          date          NOT NULL,
  started_at             timestamptz   NOT NULL,
  ended_at               timestamptz   NULL,
  started_by             uuid          NULL,
  started_by_name        text          NULL,
  updated_at             timestamptz   NOT NULL,
  updated_by             uuid          NULL,
  updated_by_name        text          NULL,
  row_version            bigint        NOT NULL DEFAULT 1,
  CONSTRAINT transaction_session_pkey PRIMARY KEY (session_id),
  CONSTRAINT transaction_session_location_fk FOREIGN KEY (location_id) REFERENCES auth.location (location_id) ON DELETE RESTRICT,
  CONSTRAINT transaction_session_terminal_fk FOREIGN KEY (terminal_id, location_id) REFERENCES auth.terminal (terminal_id, location_id) ON DELETE RESTRICT,
  CONSTRAINT transaction_session_type_fk FOREIGN KEY (transaction_type_id) REFERENCES auth.transaction_type (value_id) ON DELETE RESTRICT,
  CONSTRAINT transaction_session_customer_fk FOREIGN KEY (customer_id) REFERENCES txn.customer (customer_id) ON DELETE RESTRICT,
  CONSTRAINT transaction_session_tier_fk FOREIGN KEY (tier_id) REFERENCES auth.location_player_tier (tier_id) ON DELETE RESTRICT,
  CONSTRAINT transaction_session_status CHECK (status IN ('open', 'approved', 'completed', 'declined', 'voided', 'abandoned')),
  -- Why the fee tier is what it is: found from the player card, no card given, or the lookup failed.
  CONSTRAINT transaction_session_tier_basis CHECK (tier_basis IN ('not_checked', 'player_card', 'no_card', 'lookup_failed')),
  CONSTRAINT transaction_session_tier CHECK (tier_id IS NULL OR tier_basis = 'player_card'),
  CONSTRAINT transaction_session_player_card CHECK (player_card_number IS NULL OR char_length(player_card_number) BETWEEN 1 AND 40),
  CONSTRAINT transaction_session_money CHECK (
    (amount IS NULL OR amount > 0) AND (fee IS NULL OR fee >= 0)
    AND (total IS NULL OR (amount IS NOT NULL AND fee IS NOT NULL AND total = amount + fee))),
  CONSTRAINT transaction_session_currency CHECK (currency ~ '^[A-Z]{3}$'),
  -- An approved, completed or voided session knows its customer, its money and the transaction that stands.
  CONSTRAINT transaction_session_approved CHECK (
    status NOT IN ('approved', 'completed', 'voided')
    OR (customer_id IS NOT NULL AND total IS NOT NULL AND current_transaction_id IS NOT NULL)),
  CONSTRAINT transaction_session_ended CHECK (
    (ended_at IS NOT NULL) = (status IN ('completed', 'declined', 'voided', 'abandoned'))
    AND (ended_at IS NULL OR ended_at >= started_at)),
  CONSTRAINT transaction_session_row_version CHECK (row_version >= 1)
);
CREATE INDEX IF NOT EXISTS transaction_session_location_day_ix ON txn.transaction_session (location_id, business_date);
CREATE INDEX IF NOT EXISTS transaction_session_customer_ix ON txn.transaction_session (customer_id) WHERE customer_id IS NOT NULL;
-- What is still in flight: the cage's pickup list, and the scheduler that voids uncollected approvals.
CREATE INDEX IF NOT EXISTS transaction_session_in_flight_ix ON txn.transaction_session (location_id, started_at) WHERE status IN ('open', 'approved');

-- Transactions: one per message to the processor.
CREATE TABLE IF NOT EXISTS txn.transaction (
  transaction_id            uuid          NOT NULL,
  session_id                uuid          NOT NULL,
  sequence_no               integer       NOT NULL,
  location_id               uuid          NOT NULL,
  terminal_id               uuid          NOT NULL,
  entry_kind                text          NOT NULL,
  reverses_transaction_id   uuid          NULL,
  status                    text          NOT NULL DEFAULT 'pending',
  receipt_number            bigint        NULL,
  merchant_transaction_id   text          NOT NULL,
  -- money
  amount                    numeric(12,2) NOT NULL,
  fee_amount                numeric(12,2) NOT NULL,
  total_amount              numeric(12,2) NOT NULL,
  currency                  char(3)       NOT NULL DEFAULT 'USD',
  -- how the fee was reached, copied so later fee changes never alter it
  fee_id                    uuid          NULL,
  table_fee                 numeric(12,2) NULL,
  pricing_rule_id           uuid          NULL,
  pricing_rule_name         text          NULL,
  fee_overridden            boolean       NOT NULL DEFAULT false,
  fee_override_reason       text          NULL,
  fee_override_by           uuid          NULL,
  fee_override_by_name      text          NULL,
  -- what was selected, and what ran
  selected_kind             text          NULL,
  ran_as                    text          NULL,
  pin_verified              boolean       NULL,
  -- processor
  processor_id              uuid          NULL,
  processor_tid             text          NULL,
  processor_mid             text          NULL,
  response_code             text          NULL,
  response_message          text          NULL,
  auth_code                 text          NULL,
  processor_sequence        text          NULL,
  processor_reference       text          NULL,
  -- card: first 6 to 8 and last 4 only
  card_type_id              uuid          NULL,
  card_bin                  text          NULL,
  card_last4                text          NULL,
  entry_mode                text          NULL,
  -- EMV values the receipt prints, and the full allowed tag set
  emv_aid                   text          NULL,
  emv_application_label     text          NULL,
  emv_tvr                   text          NULL,
  emv_tsi                   text          NULL,
  emv_cryptogram            text          NULL,
  emv_tags                  jsonb         NOT NULL DEFAULT '{}'::jsonb,
  -- the messages as sent and received, with card data removed before they are saved
  request                   jsonb         NULL,
  response                  jsonb         NULL,
  -- a void
  void_reason               text          NULL,
  void_approved_by          uuid          NULL,
  void_approved_by_name     text          NULL,
  -- who and when
  performed_by              uuid          NULL,
  performed_by_name         text          NULL,
  business_date             date          NOT NULL,
  occurred_at               timestamptz   NOT NULL,
  completed_at              timestamptz   NULL,
  CONSTRAINT transaction_pkey PRIMARY KEY (transaction_id),
  CONSTRAINT transaction_id_session_uq UNIQUE (transaction_id, session_id),
  CONSTRAINT transaction_sequence_uq UNIQUE (session_id, sequence_no),
  CONSTRAINT transaction_merchant_id_uq UNIQUE (merchant_transaction_id),
  CONSTRAINT transaction_of_session_fk FOREIGN KEY (session_id) REFERENCES txn.transaction_session (session_id) ON DELETE RESTRICT,
  CONSTRAINT transaction_location_fk FOREIGN KEY (location_id) REFERENCES auth.location (location_id) ON DELETE RESTRICT,
  CONSTRAINT transaction_terminal_fk FOREIGN KEY (terminal_id, location_id) REFERENCES auth.terminal (terminal_id, location_id) ON DELETE RESTRICT,
  -- A void reverses a transaction of the same session.
  CONSTRAINT transaction_reverses_fk FOREIGN KEY (reverses_transaction_id, session_id) REFERENCES txn.transaction (transaction_id, session_id) ON DELETE RESTRICT,
  CONSTRAINT transaction_fee_fk FOREIGN KEY (fee_id) REFERENCES auth.location_fee (fee_id) ON DELETE RESTRICT,
  CONSTRAINT transaction_pricing_rule_fk FOREIGN KEY (pricing_rule_id) REFERENCES auth.location_pricing_rule (rule_id) ON DELETE RESTRICT,
  CONSTRAINT transaction_processor_fk FOREIGN KEY (processor_id) REFERENCES auth.processor (value_id) ON DELETE RESTRICT,
  CONSTRAINT transaction_card_type_fk FOREIGN KEY (card_type_id) REFERENCES auth.card_type (value_id) ON DELETE RESTRICT,
  CONSTRAINT transaction_sequence_no CHECK (sequence_no >= 1),
  CONSTRAINT transaction_entry_kind CHECK (entry_kind IN ('sale', 'void')),
  CONSTRAINT transaction_void_reverses CHECK ((entry_kind = 'void') = (reverses_transaction_id IS NOT NULL)),
  CONSTRAINT transaction_status CHECK (status IN ('pending', 'approved', 'declined', 'error')),
  CONSTRAINT transaction_completed CHECK ((completed_at IS NOT NULL) = (status <> 'pending')),
  CONSTRAINT transaction_receipt_number CHECK (receipt_number IS NULL OR receipt_number >= 1),
  CONSTRAINT transaction_merchant_id CHECK (merchant_transaction_id ~ '^[A-Za-z0-9_-]{1,64}$'),
  CONSTRAINT transaction_money CHECK (amount > 0 AND fee_amount >= 0 AND total_amount = amount + fee_amount AND (table_fee IS NULL OR table_fee >= 0)),
  CONSTRAINT transaction_currency CHECK (currency ~ '^[A-Z]{3}$'),
  -- An override replaces the whole fee, is never above the calculated one, and names who approved it and why.
  CONSTRAINT transaction_fee_override CHECK (
    (NOT fee_overridden AND fee_override_reason IS NULL AND fee_override_by IS NULL AND fee_override_by_name IS NULL)
    OR (fee_overridden AND fee_override_by IS NOT NULL AND fee_override_reason IS NOT NULL AND char_length(btrim(fee_override_reason)) BETWEEN 1 AND 500
        AND table_fee IS NOT NULL AND fee_amount <= table_fee)),
  CONSTRAINT transaction_selected_kind CHECK (selected_kind IS NULL OR selected_kind IN ('credit', 'debit')),
  -- Credit runs as a Sale; Debit runs as a Purchase, always with a PIN.
  CONSTRAINT transaction_ran_as CHECK (ran_as IS NULL OR ran_as IN ('sale', 'purchase')),
  CONSTRAINT transaction_no_pinless_debit CHECK (ran_as IS DISTINCT FROM 'purchase' OR status <> 'approved' OR pin_verified IS TRUE),
  CONSTRAINT transaction_card_bin CHECK (card_bin IS NULL OR card_bin ~ '^[0-9]{6,8}$'),
  CONSTRAINT transaction_card_last4 CHECK (card_last4 IS NULL OR card_last4 ~ '^[0-9]{4}$'),
  CONSTRAINT transaction_entry_mode CHECK (entry_mode IS NULL OR entry_mode IN ('chip', 'contactless', 'swipe', 'keyed')),
  CONSTRAINT transaction_emv_tags CHECK (txn._emv_tags_ok(emv_tags)),
  CONSTRAINT transaction_messages CHECK (
    (request IS NULL OR jsonb_typeof(request) = 'object') AND (response IS NULL OR jsonb_typeof(response) = 'object')),
  CONSTRAINT transaction_void_reason CHECK (
    (entry_kind = 'sale' AND void_reason IS NULL AND void_approved_by IS NULL AND void_approved_by_name IS NULL)
    OR (entry_kind = 'void' AND void_reason IS NOT NULL AND char_length(btrim(void_reason)) BETWEEN 1 AND 500))
);
CREATE INDEX IF NOT EXISTS transaction_location_day_ix ON txn.transaction (location_id, business_date);
-- A receipt number is used once per location and business day. A void has its own.
CREATE UNIQUE INDEX IF NOT EXISTS transaction_receipt_uq ON txn.transaction (location_id, business_date, receipt_number) WHERE receipt_number IS NOT NULL;
-- A sale is voided at most once.
CREATE UNIQUE INDEX IF NOT EXISTS transaction_one_approved_void_uq ON txn.transaction (reverses_transaction_id) WHERE status = 'approved' AND reverses_transaction_id IS NOT NULL;

-- The session points at the transaction that currently stands, and it must be one of its own.
ALTER TABLE txn.transaction_session DROP CONSTRAINT IF EXISTS transaction_session_current_fk;
ALTER TABLE txn.transaction_session
  ADD CONSTRAINT transaction_session_current_fk FOREIGN KEY (current_transaction_id, session_id)
  REFERENCES txn.transaction (transaction_id, session_id) ON DELETE RESTRICT DEFERRABLE INITIALLY DEFERRED;

-- A transaction is written as 'pending' and updated once with the processor's answer. After that it
-- never changes; a correction is a new row.
CREATE OR REPLACE FUNCTION txn._transaction_settled() RETURNS trigger
  LANGUAGE plpgsql
  SET search_path = pg_catalog
AS $fn$
BEGIN
  IF OLD.status <> 'pending' THEN
    RAISE EXCEPTION 'transaction % is % and can no longer be changed', OLD.transaction_id, OLD.status USING ERRCODE = '42501';
  END IF;
  IF NEW.transaction_id <> OLD.transaction_id OR NEW.session_id <> OLD.session_id OR NEW.sequence_no <> OLD.sequence_no
     OR NEW.entry_kind <> OLD.entry_kind OR NEW.reverses_transaction_id IS DISTINCT FROM OLD.reverses_transaction_id
     OR NEW.merchant_transaction_id <> OLD.merchant_transaction_id
     OR NEW.amount <> OLD.amount OR NEW.fee_amount <> OLD.fee_amount OR NEW.total_amount <> OLD.total_amount THEN
    RAISE EXCEPTION 'transaction %: what was sent cannot be changed', OLD.transaction_id USING ERRCODE = '42501';
  END IF;
  RETURN NEW;
END
$fn$;

REVOKE ALL ON FUNCTION txn._transaction_settled() FROM PUBLIC;

DROP TRIGGER IF EXISTS transaction_settled ON txn.transaction;
CREATE TRIGGER transaction_settled BEFORE UPDATE ON txn.transaction
  FOR EACH ROW EXECUTE FUNCTION txn._transaction_settled();

-- Payouts: how an approved session was handed over. The rows of a session add up to its amount;
-- that is checked by the function that completes the session, not here.
CREATE TABLE IF NOT EXISTS txn.session_payout (
  payout_id      uuid          NOT NULL,
  session_id     uuid          NOT NULL,
  payout_type_id uuid          NOT NULL,
  amount         numeric(12,2) NOT NULL,
  reference      text          NULL,
  terminal_id    uuid          NOT NULL,
  paid_by        uuid          NOT NULL,
  paid_by_name   text          NULL,
  paid_at        timestamptz   NOT NULL,
  CONSTRAINT session_payout_pkey PRIMARY KEY (payout_id),
  CONSTRAINT session_payout_session_fk FOREIGN KEY (session_id) REFERENCES txn.transaction_session (session_id) ON DELETE RESTRICT,
  CONSTRAINT session_payout_type_fk FOREIGN KEY (payout_type_id) REFERENCES auth.payout_type (value_id) ON DELETE RESTRICT,
  CONSTRAINT session_payout_terminal_fk FOREIGN KEY (terminal_id) REFERENCES auth.terminal (terminal_id) ON DELETE RESTRICT,
  CONSTRAINT session_payout_amount CHECK (amount > 0),
  -- A ticket or voucher number, when the payout has one.
  CONSTRAINT session_payout_reference CHECK (reference IS NULL OR (char_length(reference) BETWEEN 1 AND 64 AND reference = btrim(reference)))
);
-- One row per payout type in a session.
CREATE UNIQUE INDEX IF NOT EXISTS session_payout_session_type_uq ON txn.session_payout (session_id, payout_type_id);

DO $rls$
DECLARE
  t text;
BEGIN
  FOREACH t IN ARRAY ARRAY['customer', 'transaction_session', 'transaction', 'session_payout'] LOOP
    EXECUTE format('ALTER TABLE txn.%I ENABLE ROW LEVEL SECURITY', t);
    EXECUTE format('ALTER TABLE txn.%I FORCE ROW LEVEL SECURITY', t);
    EXECUTE format('REVOKE ALL ON TABLE txn.%I FROM PUBLIC', t);
    EXECUTE format('DROP POLICY IF EXISTS %I ON txn.%I', t || '_owner', t);
    EXECUTE format('CREATE POLICY %I ON txn.%I FOR ALL TO CURRENT_USER USING (true) WITH CHECK (true)', t || '_owner', t);
    EXECUTE format('DROP TRIGGER IF EXISTS %I ON txn.%I', t || '_no_delete', t);
    EXECUTE format('CREATE TRIGGER %I BEFORE DELETE ON txn.%I FOR EACH ROW EXECUTE FUNCTION txn._no_delete()', t || '_no_delete', t);
  END LOOP;
END
$rls$;

-- The table for a list name, or NULL when the name is not a master list. Payout types are added;
-- auth._master_kinds() stays as it was, because payout types are not selected per location.
CREATE OR REPLACE FUNCTION auth._master_table(p_kind text) RETURNS text
  LANGUAGE sql
  IMMUTABLE
  SET search_path = pg_catalog
AS $fn$
  SELECT CASE p_kind
    WHEN 'transaction_type' THEN 'transaction_type'
    WHEN 'check_type' THEN 'check_type'
    WHEN 'card_type' THEN 'card_type'
    WHEN 'id_type' THEN 'id_type'
    WHEN 'terminal_type' THEN 'terminal_type'
    WHEN 'processor' THEN 'processor'
    WHEN 'payout_type' THEN 'payout_type'
  END
$fn$;

REVOKE ALL ON FUNCTION auth._master_table(text) FROM PUBLIC;

-- Grants and definer policies when the roles are present. The Admin API gets nothing on the txn
-- tables: it has no function that reads or writes them yet. No DELETE is granted to anyone.
DO $gr$
DECLARE
  a text := current_database() || '_admin_api';
  r text := current_database() || '_auth_definer';
  t text;
BEGIN
  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = a) THEN
    EXECUTE format('REVOKE ALL ON TABLE auth.payout_type, txn.customer, txn.transaction_session, txn.transaction, txn.session_payout FROM %I', a);
    EXECUTE format('REVOKE ALL ON SCHEMA txn FROM %I', a);
  END IF;
  IF EXISTS (
    SELECT 1 FROM pg_roles
     WHERE rolname = r AND NOT rolcanlogin AND NOT rolsuper AND NOT rolbypassrls
  ) THEN
    EXECUTE format('GRANT USAGE ON SCHEMA txn TO %I', r);
    EXECUTE format('GRANT EXECUTE ON FUNCTION txn._emv_tags_ok(jsonb) TO %I', r);
    FOREACH t IN ARRAY ARRAY['auth.payout_type', 'txn.customer', 'txn.transaction_session', 'txn.transaction', 'txn.session_payout'] LOOP
      EXECUTE format('GRANT SELECT, INSERT, UPDATE ON %s TO %I', t, r);
      EXECUTE format('DROP POLICY IF EXISTS %I ON %s', split_part(t, '.', 2) || '_definer_select', t);
      EXECUTE format('DROP POLICY IF EXISTS %I ON %s', split_part(t, '.', 2) || '_definer_insert', t);
      EXECUTE format('DROP POLICY IF EXISTS %I ON %s', split_part(t, '.', 2) || '_definer_update', t);
      EXECUTE format('CREATE POLICY %I ON %s FOR SELECT TO %I USING (true)', split_part(t, '.', 2) || '_definer_select', t, r);
      EXECUTE format('CREATE POLICY %I ON %s FOR INSERT TO %I WITH CHECK (true)', split_part(t, '.', 2) || '_definer_insert', t, r);
      EXECUTE format('CREATE POLICY %I ON %s FOR UPDATE TO %I USING (true) WITH CHECK (true)', split_part(t, '.', 2) || '_definer_update', t, r);
    END LOOP;
  END IF;
END
$gr$;
