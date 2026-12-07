-- Fees and Dynamic pricing get their own rows in Roles & permissions, and dynamic pricing rules are
-- added on top of a location's fees (owner request 2026-12-06).
--
-- Access, for both screen keys (fees, dynamic_pricing):
--   View    see the screen.
--   Edit    add and deactivate. On fees it also covers the location's player tiers.
--   Delete  delete (a soft delete: the row stays).
--   Partner Admin starts with all three. Client Admin starts with View and may be given Edit and
--   Delete. Every other role may hold View at most. A Super Admin is not held to levels.
--
-- A pricing rule changes the fee the fee table gives, for a time: every week on chosen days between
-- two times, or once for a named event between two moments. All times are on the location's own
-- clock, in the location's time zone. A rule raises or lowers the fee by a percentage or an amount,
-- or sets it to a fixed fee. One rule applies at a time; rules do not add up.

INSERT INTO auth.screen (screen_key, max_level, self_view, sort) VALUES
  ('fees', 3, false, 68),
  ('dynamic_pricing', 3, false, 69)
ON CONFLICT (screen_key) DO NOTHING;

-- Fees: what each role could do before the row existed, taken from its Location options level.
INSERT INTO auth.role_permission (role_id, screen_key, level)
SELECT rp.role_id, 'fees', CASE WHEN rp.role_id = 'partner_admin' AND rp.level >= 2 THEN 3 ELSE 1 END
  FROM auth.role_permission rp
 WHERE rp.screen_key = 'location_options' AND rp.level >= 1
ON CONFLICT (role_id, screen_key) DO NOTHING;

INSERT INTO auth.role_permission (role_id, screen_key, level)
SELECT rp.role_id, 'dynamic_pricing', rp.level
  FROM auth.role_permission rp
 WHERE rp.screen_key = 'fees'
ON CONFLICT (role_id, screen_key) DO NOTHING;

-- Only Partner Admin and Client Admin may hold more than View on these two screens.
ALTER TABLE auth.role_permission DROP CONSTRAINT IF EXISTS role_permission_fees_edit_roles;
ALTER TABLE auth.role_permission
  ADD CONSTRAINT role_permission_fees_edit_roles CHECK (
    screen_key NOT IN ('fees', 'dynamic_pricing') OR level <= 1 OR role_id IN ('partner_admin', 'client_admin'));

-- Who may change a location's tiers, fees and pricing rules: Super Admin, the partner's Partner
-- Admin, and now the client's Client Admin. The level each holds is checked by the Admin API.
CREATE OR REPLACE FUNCTION auth._actor_edits_location(p_location uuid) RETURNS boolean
  LANGUAGE sql
  STABLE
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
  SELECT auth._request_user() IS NOT NULL AND EXISTS (
    SELECT 1 FROM auth.location l
     WHERE l.location_id = p_location
       AND (auth.actor_is_global()
            OR auth.actor_can_partner(l.partner_id)
            OR (l.client_id IS NOT NULL AND auth.actor_can_client(l.client_id))))
$fn$;

REVOKE ALL ON FUNCTION auth._actor_edits_location(uuid) FROM PUBLIC;

-- Now on the location's own clock; UTC when its time zone is not one the database knows.
CREATE OR REPLACE FUNCTION auth._location_now(p_location uuid) RETURNS timestamp
  LANGUAGE sql
  STABLE
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
  SELECT coalesce(
    (SELECT now() AT TIME ZONE coalesce(
              (SELECT z.name FROM pg_catalog.pg_timezone_names z WHERE z.name = l.time_zone), 'UTC')
       FROM auth.location l
      WHERE l.location_id = p_location),
    now() AT TIME ZONE 'UTC')
$fn$;

REVOKE ALL ON FUNCTION auth._location_now(uuid) FROM PUBLIC;

-- Pricing rules, per location. Times have no time zone of their own: they are read on the
-- location's clock. end_minute 1440 is midnight at the end of the day.
CREATE TABLE IF NOT EXISTS auth.location_pricing_rule (
  rule_id             uuid          NOT NULL,
  location_id         uuid          NOT NULL,
  name                text          NOT NULL,
  kind                text          NOT NULL,
  transaction_type_id uuid          NULL,
  tier_id             uuid          NULL,
  terminal_type_id    uuid          NULL,
  days                smallint[]    NULL,
  start_minute        smallint      NULL,
  end_minute          smallint      NULL,
  starts_at           timestamp     NULL,
  ends_at             timestamp     NULL,
  effect              text          NOT NULL,
  effect_value        numeric(12,3) NOT NULL,
  effective_from      date          NOT NULL,
  is_active           boolean       NOT NULL DEFAULT true,
  is_deleted          boolean       NOT NULL DEFAULT false,
  created_at          timestamptz   NOT NULL,
  created_by          uuid          NOT NULL,
  created_by_name     text          NULL,
  updated_at          timestamptz   NOT NULL,
  updated_by          uuid          NOT NULL,
  updated_by_name     text          NULL,
  row_version         bigint        NOT NULL DEFAULT 1,
  CONSTRAINT location_pricing_rule_pkey PRIMARY KEY (rule_id),
  CONSTRAINT location_pricing_rule_location_fk FOREIGN KEY (location_id) REFERENCES auth.location (location_id) ON DELETE RESTRICT,
  CONSTRAINT location_pricing_rule_type_fk FOREIGN KEY (transaction_type_id) REFERENCES auth.transaction_type (value_id) ON DELETE RESTRICT,
  CONSTRAINT location_pricing_rule_tier_fk FOREIGN KEY (tier_id) REFERENCES auth.location_player_tier (tier_id) ON DELETE RESTRICT,
  CONSTRAINT location_pricing_rule_terminal_fk FOREIGN KEY (terminal_type_id) REFERENCES auth.terminal_type (value_id) ON DELETE RESTRICT,
  CONSTRAINT location_pricing_rule_name CHECK (char_length(name) BETWEEN 1 AND 100 AND name = btrim(name) AND name !~ '[[:cntrl:]]'),
  CONSTRAINT location_pricing_rule_kind CHECK (kind IN ('weekly', 'event')),
  CONSTRAINT location_pricing_rule_weekly CHECK (
    kind <> 'weekly' OR (
      days IS NOT NULL AND cardinality(days) BETWEEN 1 AND 7 AND days <@ ARRAY[0,1,2,3,4,5,6]::smallint[]
      AND start_minute BETWEEN 0 AND 1439 AND end_minute BETWEEN 1 AND 1440 AND end_minute > start_minute
      AND starts_at IS NULL AND ends_at IS NULL)),
  CONSTRAINT location_pricing_rule_event CHECK (
    kind <> 'event' OR (
      starts_at IS NOT NULL AND ends_at IS NOT NULL AND ends_at > starts_at
      AND days IS NULL AND start_minute IS NULL AND end_minute IS NULL)),
  CONSTRAINT location_pricing_rule_effect CHECK (
    (effect = 'percent' AND effect_value BETWEEN -100 AND 1000 AND effect_value <> 0)
    OR (effect = 'amount' AND effect_value <> 0 AND effect_value = round(effect_value, 2))
    OR (effect = 'fixed' AND effect_value >= 0 AND effect_value = round(effect_value, 2))),
  CONSTRAINT location_pricing_rule_row_version CHECK (row_version >= 1)
);
CREATE INDEX IF NOT EXISTS location_pricing_rule_lookup_ix
  ON auth.location_pricing_rule (location_id) WHERE is_active AND NOT is_deleted;

ALTER TABLE auth.location_pricing_rule ENABLE ROW LEVEL SECURITY;
ALTER TABLE auth.location_pricing_rule FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS location_pricing_rule_owner ON auth.location_pricing_rule;
CREATE POLICY location_pricing_rule_owner ON auth.location_pricing_rule FOR ALL TO CURRENT_USER USING (true) WITH CHECK (true);

-- The rule that clashes with a new one, or NULL. Two rules clash when they are the same kind, for
-- the same transaction type, tier and terminal type, both active and not deleted, and their times
-- meet: a shared day with overlapping hours for weekly rules, overlapping moments for events.
-- Rules for different groups never clash: the most specific one wins when both match.
CREATE OR REPLACE FUNCTION auth._location_pricing_rule_clash(
  p_location uuid,
  p_kind text,
  p_type uuid,
  p_tier uuid,
  p_terminal uuid,
  p_days smallint[],
  p_start smallint,
  p_end smallint,
  p_starts timestamp,
  p_ends timestamp
) RETURNS uuid
  LANGUAGE sql
  STABLE
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
  SELECT r.rule_id
    FROM auth.location_pricing_rule r
   WHERE r.location_id = p_location
     AND r.is_active AND NOT r.is_deleted
     AND r.kind = p_kind
     AND r.transaction_type_id IS NOT DISTINCT FROM p_type
     AND r.tier_id IS NOT DISTINCT FROM p_tier
     AND r.terminal_type_id IS NOT DISTINCT FROM p_terminal
     AND CASE p_kind
           WHEN 'weekly' THEN r.days && p_days AND r.start_minute < p_end AND p_start < r.end_minute
           ELSE r.starts_at < p_ends AND p_starts < r.ends_at
         END
   ORDER BY r.created_at
   LIMIT 1
$fn$;

REVOKE ALL ON FUNCTION auth._location_pricing_rule_clash(uuid, text, uuid, uuid, uuid, smallint[], smallint, smallint, timestamp, timestamp) FROM PUBLIC;

-- The rule in effect for one transaction at p_at (a moment on the location's clock), or NULL.
-- Among the active rules whose date has arrived, whose time holds p_at and whose group fits:
--   1. an event wins over a weekly rule
--   2. then the most specific group: tier, then terminal type, then transaction type
--   3. then the newest rule
CREATE OR REPLACE FUNCTION auth._location_pricing_rule_for(
  p_location uuid,
  p_transaction_type uuid,
  p_tier uuid,
  p_terminal_type uuid,
  p_at timestamp
) RETURNS uuid
  LANGUAGE sql
  STABLE
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
  SELECT r.rule_id
    FROM auth.location_pricing_rule r
   WHERE r.location_id = p_location
     AND r.is_active AND NOT r.is_deleted
     AND r.effective_from <= p_at::date
     AND (r.transaction_type_id IS NULL OR r.transaction_type_id = p_transaction_type)
     AND (r.tier_id IS NULL OR r.tier_id = p_tier)
     AND (r.terminal_type_id IS NULL OR r.terminal_type_id = p_terminal_type)
     AND CASE r.kind
           WHEN 'weekly' THEN
             extract(dow FROM p_at)::smallint = ANY (r.days)
             AND (extract(hour FROM p_at) * 60 + extract(minute FROM p_at))::integer >= r.start_minute
             AND (extract(hour FROM p_at) * 60 + extract(minute FROM p_at))::integer < r.end_minute
           ELSE r.starts_at <= p_at AND p_at < r.ends_at
         END
   ORDER BY (r.kind = 'event') DESC, (r.tier_id IS NOT NULL) DESC, (r.terminal_type_id IS NOT NULL) DESC,
            (r.transaction_type_id IS NOT NULL) DESC, r.created_at DESC, r.rule_id
   LIMIT 1
$fn$;

REVOKE ALL ON FUNCTION auth._location_pricing_rule_for(uuid, uuid, uuid, uuid, timestamp) FROM PUBLIC;

-- The price for one transaction at p_at on the location's clock: the fee the fee table gives, then
-- the pricing rule in effect when the location has dynamic pricing switched on.
--   percent  fee changed by that percentage (10 raises it a tenth, -100 waives it)
--   amount   fee raised or lowered by that amount
--   fixed    fee replaced by that amount
-- The result is rounded to the cent, never below zero, and never above the fee's own maximum when
-- it has one. The fee's minimum is not applied again: a rule that lowers the fee is meant to.
-- Returns what _quote_location_fee returns, with fee as the final price, plus table_fee (the fee
-- before the rule) and, when a rule applied, rule_id, rule_name, rule_kind, effect and effect_value.
CREATE OR REPLACE FUNCTION auth._price_location_fee(
  p_location uuid,
  p_transaction_type uuid,
  p_tier uuid,
  p_terminal_type uuid,
  p_amount numeric,
  p_at timestamp
) RETURNS jsonb
  LANGUAGE plpgsql
  STABLE
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  q jsonb;
  r auth.location_pricing_rule%ROWTYPE;
  v_on boolean;
  v_table numeric(12,2);
  v_fee numeric;
  v_max numeric(12,2);
BEGIN
  q := auth._quote_location_fee(p_location, p_transaction_type, p_tier, p_terminal_type, p_amount, p_at::date);
  IF q ? 'error' THEN
    RETURN q;
  END IF;
  v_table := (q ->> 'fee')::numeric;
  q := q || jsonb_build_object('table_fee', v_table, 'at', to_char(p_at, 'YYYY-MM-DD"T"HH24:MI'));
  SELECT o.enable_dynamic_pricing INTO v_on FROM auth.location_options o WHERE o.location_id = p_location;
  q := q || jsonb_build_object('dynamic_pricing', coalesce(v_on, false));
  IF NOT coalesce(v_on, false) THEN
    RETURN q;
  END IF;
  SELECT * INTO r FROM auth.location_pricing_rule
   WHERE rule_id = auth._location_pricing_rule_for(p_location, p_transaction_type, p_tier, p_terminal_type, p_at);
  IF NOT FOUND THEN
    RETURN q;
  END IF;
  v_fee := CASE r.effect
             WHEN 'percent' THEN v_table * (1 + r.effect_value / 100)
             WHEN 'amount' THEN v_table + r.effect_value
             ELSE r.effect_value
           END;
  v_fee := greatest(round(v_fee, 2), 0);
  v_max := (q ->> 'max_fee')::numeric;
  IF v_max IS NOT NULL AND v_fee > v_max THEN
    v_fee := v_max;
  END IF;
  RETURN q || jsonb_build_object(
    'fee', v_fee::numeric(12,2), 'rule_id', r.rule_id, 'rule_name', r.name, 'rule_kind', r.kind,
    'effect', r.effect, 'effect_value', r.effect_value);
END
$fn$;

REVOKE ALL ON FUNCTION auth._price_location_fee(uuid, uuid, uuid, uuid, numeric, timestamp) FROM PUBLIC;

-- The quote a transaction asks for now includes the pricing rule in effect at this moment on the
-- location's clock. Same arguments and same answer as before, with the extra keys above.
CREATE OR REPLACE FUNCTION auth.quote_location_fee(
  p_location uuid,
  p_transaction_type uuid,
  p_tier uuid,
  p_terminal_type uuid,
  p_amount numeric
) RETURNS jsonb
  LANGUAGE plpgsql
  STABLE
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
BEGIN
  IF NOT auth._actor_views_location(p_location) THEN
    RAISE EXCEPTION 'forbidden' USING ERRCODE = '42501';
  END IF;
  RETURN auth._price_location_fee(p_location, p_transaction_type, p_tier, p_terminal_type, p_amount, auth._location_now(p_location));
END
$fn$;

REVOKE ALL ON FUNCTION auth.quote_location_fee(uuid, uuid, uuid, uuid, numeric) FROM PUBLIC;

-- The price at a chosen moment, for the Test a price box. p_at NULL is now. Changes nothing.
CREATE OR REPLACE FUNCTION auth.test_location_price(
  p_location uuid,
  p_transaction_type uuid,
  p_tier uuid,
  p_terminal_type uuid,
  p_amount numeric,
  p_at timestamp
) RETURNS jsonb
  LANGUAGE plpgsql
  STABLE
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
BEGIN
  IF NOT auth._actor_views_location(p_location) THEN
    RAISE EXCEPTION 'forbidden' USING ERRCODE = '42501';
  END IF;
  RETURN auth._price_location_fee(p_location, p_transaction_type, p_tier, p_terminal_type, p_amount,
                                  coalesce(p_at, auth._location_now(p_location)));
END
$fn$;

REVOKE ALL ON FUNCTION auth.test_location_price(uuid, uuid, uuid, uuid, numeric, timestamp) FROM PUBLIC;

-- A location's pricing rules, with the choices the form offers, whether dynamic pricing is switched
-- on, the location's time zone and the moment on its clock. Deleted rules are not returned.
CREATE OR REPLACE FUNCTION auth.get_location_pricing_rules(p_location uuid) RETURNS jsonb
  LANGUAGE plpgsql
  STABLE
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  v_rules jsonb;
  v_types jsonb;
  v_tiers jsonb;
  v_terminals jsonb;
  v_on boolean;
  v_zone text;
  v_now timestamp := auth._location_now(p_location);
BEGIN
  IF NOT auth._actor_views_location(p_location) THEN
    RAISE EXCEPTION 'forbidden' USING ERRCODE = '42501';
  END IF;
  SELECT coalesce(jsonb_agg(jsonb_build_object(
           'rule_id', r.rule_id, 'name', r.name, 'kind', r.kind,
           'transaction_type_id', r.transaction_type_id, 'transaction_type_name', tt.name,
           'tier_id', r.tier_id, 'tier_name', pt.name,
           'terminal_type_id', r.terminal_type_id, 'terminal_type_name', tm.name,
           'days', to_jsonb(r.days), 'start_minute', r.start_minute, 'end_minute', r.end_minute,
           'starts_at', to_char(r.starts_at, 'YYYY-MM-DD"T"HH24:MI'),
           'ends_at', to_char(r.ends_at, 'YYYY-MM-DD"T"HH24:MI'),
           'effect', r.effect, 'effect_value', r.effect_value,
           'effective_from', to_char(r.effective_from, 'YYYY-MM-DD'),
           'is_active', r.is_active,
           'updated_at', to_char(r.updated_at AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS.US"Z"'),
           'updated_by_name', r.updated_by_name,
           'row_version', r.row_version)
         ORDER BY (r.kind = 'event') DESC, r.starts_at, r.start_minute, lower(r.name)), '[]'::jsonb)
    INTO v_rules
    FROM auth.location_pricing_rule r
    LEFT JOIN auth.transaction_type tt ON tt.value_id = r.transaction_type_id
    LEFT JOIN auth.location_player_tier pt ON pt.tier_id = r.tier_id
    LEFT JOIN auth.terminal_type tm ON tm.value_id = r.terminal_type_id
   WHERE r.location_id = p_location AND NOT r.is_deleted;

  SELECT coalesce(jsonb_agg(jsonb_build_object('value_id', m.value_id, 'name', m.name) ORDER BY lower(m.name)), '[]'::jsonb)
    INTO v_types
    FROM auth.transaction_type m
    JOIN auth.location_transaction_type s ON s.value_id = m.value_id AND s.location_id = p_location AND s.is_selected
   WHERE m.is_active;
  SELECT coalesce(jsonb_agg(jsonb_build_object('value_id', m.value_id, 'name', m.name) ORDER BY lower(m.name)), '[]'::jsonb)
    INTO v_terminals
    FROM auth.terminal_type m
    JOIN auth.location_terminal_type s ON s.value_id = m.value_id AND s.location_id = p_location AND s.is_selected
   WHERE m.is_active;
  SELECT coalesce(jsonb_agg(jsonb_build_object('tier_id', t.tier_id, 'name', t.name) ORDER BY lower(t.name)), '[]'::jsonb)
    INTO v_tiers
    FROM auth.location_player_tier t
   WHERE t.location_id = p_location AND t.is_active;
  SELECT o.enable_dynamic_pricing INTO v_on FROM auth.location_options o WHERE o.location_id = p_location;
  SELECT l.time_zone INTO v_zone FROM auth.location l WHERE l.location_id = p_location;

  RETURN jsonb_build_object(
    'rules', v_rules, 'transaction_types', v_types, 'tiers', v_tiers, 'terminal_types', v_terminals,
    'dynamic_pricing', coalesce(v_on, false), 'time_zone', v_zone,
    'now', to_char(v_now, 'YYYY-MM-DD"T"HH24:MI'), 'today', to_char(v_now::date, 'YYYY-MM-DD'));
END
$fn$;

REVOKE ALL ON FUNCTION auth.get_location_pricing_rules(uuid) FROM PUBLIC;

-- Add a pricing rule. A rule is added, never changed: to change one, deactivate or delete it and add
-- another. p_body holds name, kind, transaction_type_id, tier_id, terminal_type_id, effect,
-- effect_value, effective_from and, for a weekly rule, days, start_minute and end_minute, or for an
-- event, starts_at and ends_at; the API has already checked their shape. Returns
-- {"rule_id", "row_version"} or {"error": "unknown_type" | "unknown_tier" | "unknown_terminal" |
-- "past_date" | "past_event" | "overlap"}.
CREATE OR REPLACE FUNCTION auth.add_location_pricing_rule(
  p_location uuid,
  p_body jsonb,
  p_actor_name text
) RETURNS jsonb
  LANGUAGE plpgsql
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  v_actor uuid := auth._request_user();
  v_who text := nullif(btrim(p_actor_name), '');
  v_now timestamptz := clock_timestamp();
  v_local timestamp := auth._location_now(p_location);
  v_id uuid := gen_random_uuid();
  v_name text := btrim(p_body ->> 'name');
  v_kind text := p_body ->> 'kind';
  v_type uuid := (p_body ->> 'transaction_type_id')::uuid;
  v_tier uuid := (p_body ->> 'tier_id')::uuid;
  v_term uuid := (p_body ->> 'terminal_type_id')::uuid;
  v_effect text := p_body ->> 'effect';
  v_value numeric(12,3) := (p_body ->> 'effect_value')::numeric;
  v_eff date := (p_body ->> 'effective_from')::date;
  v_days smallint[];
  v_start smallint;
  v_end smallint;
  v_starts timestamp;
  v_ends timestamp;
  v_clash uuid;
BEGIN
  IF NOT auth._actor_edits_location(p_location) THEN
    RAISE EXCEPTION 'forbidden' USING ERRCODE = '42501';
  END IF;
  IF v_name IS NULL OR v_kind IS NULL OR v_kind NOT IN ('weekly', 'event') OR v_effect IS NULL
     OR v_value IS NULL OR v_eff IS NULL THEN
    RAISE EXCEPTION 'rule_body' USING ERRCODE = '22023';
  END IF;
  IF v_kind = 'weekly' THEN
    SELECT array_agg(DISTINCT d::smallint ORDER BY d::smallint) INTO v_days
      FROM jsonb_array_elements_text(p_body -> 'days') AS d;
    v_start := (p_body ->> 'start_minute')::smallint;
    v_end := (p_body ->> 'end_minute')::smallint;
  ELSE
    v_starts := (p_body ->> 'starts_at')::timestamp;
    v_ends := (p_body ->> 'ends_at')::timestamp;
  END IF;

  -- One rule change at a time per location, so two saves cannot both pass the overlap check.
  PERFORM pg_advisory_xact_lock(hashtextextended('location_pricing_rule:' || p_location::text, 0));

  IF v_type IS NOT NULL AND NOT EXISTS (
    SELECT 1 FROM auth.transaction_type m
      JOIN auth.location_transaction_type s ON s.value_id = m.value_id AND s.location_id = p_location AND s.is_selected
     WHERE m.value_id = v_type AND m.is_active) THEN
    RETURN jsonb_build_object('error', 'unknown_type');
  END IF;
  IF v_tier IS NOT NULL AND NOT EXISTS (
    SELECT 1 FROM auth.location_player_tier t
     WHERE t.tier_id = v_tier AND t.location_id = p_location AND t.is_active) THEN
    RETURN jsonb_build_object('error', 'unknown_tier');
  END IF;
  IF v_term IS NOT NULL AND NOT EXISTS (
    SELECT 1 FROM auth.terminal_type m
      JOIN auth.location_terminal_type s ON s.value_id = m.value_id AND s.location_id = p_location AND s.is_selected
     WHERE m.value_id = v_term AND m.is_active) THEN
    RETURN jsonb_build_object('error', 'unknown_terminal');
  END IF;
  IF v_eff < v_local::date THEN
    RETURN jsonb_build_object('error', 'past_date');
  END IF;
  IF v_kind = 'event' AND v_ends <= v_local THEN
    RETURN jsonb_build_object('error', 'past_event');
  END IF;

  v_clash := auth._location_pricing_rule_clash(p_location, v_kind, v_type, v_tier, v_term, v_days, v_start, v_end, v_starts, v_ends);
  IF v_clash IS NOT NULL THEN
    RETURN jsonb_build_object('error', 'overlap', 'rule_id', v_clash,
                              'rule_name', (SELECT name FROM auth.location_pricing_rule WHERE rule_id = v_clash));
  END IF;

  INSERT INTO auth.location_pricing_rule (
    rule_id, location_id, name, kind, transaction_type_id, tier_id, terminal_type_id,
    days, start_minute, end_minute, starts_at, ends_at, effect, effect_value, effective_from,
    is_active, is_deleted, created_at, created_by, created_by_name, updated_at, updated_by, updated_by_name, row_version)
  VALUES (
    v_id, p_location, v_name, v_kind, v_type, v_tier, v_term,
    v_days, v_start, v_end, v_starts, v_ends, v_effect, v_value, v_eff,
    true, false, v_now, v_actor, v_who, v_now, v_actor, v_who, 1);
  RETURN jsonb_build_object('rule_id', v_id, 'row_version', 1);
END
$fn$;

REVOKE ALL ON FUNCTION auth.add_location_pricing_rule(uuid, jsonb, text) FROM PUBLIC;

-- Deactivate or delete a pricing rule. p_action is 'deactivate' or 'delete'. Delete is a soft
-- delete: the row stays with is_deleted set, and no screen shows it again.
-- Returns {"row_version": n} or {"error": "not_found" | "stale"}.
CREATE OR REPLACE FUNCTION auth.set_location_pricing_rule_state(
  p_location uuid,
  p_rule uuid,
  p_expected bigint,
  p_action text,
  p_actor_name text
) RETURNS jsonb
  LANGUAGE plpgsql
  SECURITY DEFINER
  SET search_path = pg_catalog, auth
AS $fn$
DECLARE
  v_actor uuid := auth._request_user();
  v_who text := nullif(btrim(p_actor_name), '');
  r auth.location_pricing_rule%ROWTYPE;
BEGIN
  IF NOT auth._actor_edits_location(p_location) THEN
    RAISE EXCEPTION 'forbidden' USING ERRCODE = '42501';
  END IF;
  IF p_action IS NULL OR p_action NOT IN ('deactivate', 'delete') THEN
    RAISE EXCEPTION 'rule_action' USING ERRCODE = '22023';
  END IF;
  PERFORM pg_advisory_xact_lock(hashtextextended('location_pricing_rule:' || p_location::text, 0));
  SELECT * INTO r FROM auth.location_pricing_rule
   WHERE rule_id = p_rule AND location_id = p_location AND NOT is_deleted FOR UPDATE;
  IF NOT FOUND THEN
    RETURN jsonb_build_object('error', 'not_found');
  END IF;
  IF r.row_version <> p_expected THEN
    RETURN jsonb_build_object('error', 'stale', 'row_version', r.row_version);
  END IF;
  IF p_action = 'deactivate' AND NOT r.is_active THEN
    RETURN jsonb_build_object('row_version', r.row_version);
  END IF;
  UPDATE auth.location_pricing_rule
     SET is_active = CASE p_action WHEN 'deactivate' THEN false ELSE is_active END,
         is_deleted = (p_action = 'delete'),
         updated_at = clock_timestamp(), updated_by = v_actor, updated_by_name = v_who, row_version = row_version + 1
   WHERE rule_id = p_rule;
  RETURN jsonb_build_object('row_version', r.row_version + 1);
END
$fn$;

REVOKE ALL ON FUNCTION auth.set_location_pricing_rule_state(uuid, uuid, bigint, text, text) FROM PUBLIC;

-- Ownership moves to <db>_auth_definer in db/kit/definer-owner.sql. Grants and definer policies
-- here when the roles are present. No DELETE is granted to anyone: no rule is ever removed.
DO $gr$
DECLARE
  a text := current_database() || '_admin_api';
  r text := current_database() || '_auth_definer';
BEGIN
  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = a) THEN
    EXECUTE format('REVOKE ALL ON TABLE auth.location_pricing_rule FROM %I', a);
    EXECUTE format(
      'GRANT EXECUTE ON FUNCTION auth.quote_location_fee(uuid, uuid, uuid, uuid, numeric), auth.test_location_price(uuid, uuid, uuid, uuid, numeric, timestamp), auth.get_location_pricing_rules(uuid), auth.add_location_pricing_rule(uuid, jsonb, text), auth.set_location_pricing_rule_state(uuid, uuid, bigint, text, text) TO %I',
      a);
  END IF;
  IF EXISTS (
    SELECT 1 FROM pg_roles
     WHERE rolname = r AND NOT rolcanlogin AND NOT rolsuper AND NOT rolbypassrls
  ) THEN
    EXECUTE format('GRANT SELECT, INSERT, UPDATE ON auth.location_pricing_rule TO %I', r);
    EXECUTE 'DROP POLICY IF EXISTS location_pricing_rule_definer_select ON auth.location_pricing_rule';
    EXECUTE 'DROP POLICY IF EXISTS location_pricing_rule_definer_insert ON auth.location_pricing_rule';
    EXECUTE 'DROP POLICY IF EXISTS location_pricing_rule_definer_update ON auth.location_pricing_rule';
    EXECUTE format('CREATE POLICY location_pricing_rule_definer_select ON auth.location_pricing_rule FOR SELECT TO %I USING (true)', r);
    EXECUTE format('CREATE POLICY location_pricing_rule_definer_insert ON auth.location_pricing_rule FOR INSERT TO %I WITH CHECK (true)', r);
    EXECUTE format('CREATE POLICY location_pricing_rule_definer_update ON auth.location_pricing_rule FOR UPDATE TO %I USING (true) WITH CHECK (true)', r);
  END IF;
END
$gr$;
