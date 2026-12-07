using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Npgsql;
using NpgsqlTypes;

namespace Admin.Api;

// Dynamic pricing (owner request 2026-12-06; no DEC numbers yet): pricing rules for one location.
//   A rule changes the fee the fee table gives, for a time: every week on chosen days between two times,
//   or once for a named event between two moments. All times are on the location's own clock.
//   It raises or lowers the fee by a percentage or an amount, or sets a fixed fee. One rule applies at a
//   time; the database picks it (auth._location_pricing_rule_for) and never lets the fee pass its maximum.
//   Who: the Dynamic pricing row in Roles & permissions. View reads the rules and tests a price; Edit adds
//   and deactivates; Delete deletes. Super Admin, Partner Admin and Client Admin may hold more than View.
//   A rule is added, never changed, and never removed: Delete marks the row and it stays.
// One part of the partial class LoginConfigApi; the gates are in LoginConfigApi.FeeConfiguration.cs.
public sealed partial class LoginConfigApi
{
    static readonly Regex RuleClockRe = new(@"^([01]\d|2[0-3]):[0-5]\d\z|^24:00\z", RegexOptions.CultureInvariant);
    static readonly Regex RuleMomentRe = new(@"^\d{4}-\d{2}-\d{2}T([01]\d|2[0-3]):[0-5]\d\z", RegexOptions.CultureInvariant);
    static readonly Regex RulePercentRe = new(@"^\d{1,4}(\.\d{1,3})?\z", RegexOptions.CultureInvariant);

    internal const string RuleOverlapCopy = "This rule's time overlaps another active rule for the same transaction type, tier and terminal type";

    async Task<JsonObject> PricingRulesViewAsync(
        Caller who, NpgsqlConnection c, NpgsqlTransaction tx,
        (Guid Id, Guid PartnerId, Guid? ClientId, string? ClientName, string? PartnerName, string Slug, string Name, OrgAddress? Address, string Status) loc)
    {
        await using var cmd = new NpgsqlCommand("SELECT auth.get_location_pricing_rules($1)::text", c, tx);
        cmd.Parameters.Add(new() { Value = loc.Id });
        var saved = JsonNode.Parse((string)(await cmd.ExecuteScalarAsync())!) as JsonObject ?? throw new InvalidOperationException("no answer");
        var view = LocationHeader(who, loc, ScreenLevels.DynamicPricing);
        foreach (var key in new[] { "rules", "transaction_types", "tiers", "terminal_types", "dynamic_pricing", "time_zone", "now", "today" })
            view[key] = saved[key]?.DeepClone();
        return view;
    }

    /// <summary>Minutes since midnight for "HH:MM"; 1440 for "24:00". Null when the text is not a clock time.</summary>
    static int? ClockMinutes(JsonElement o, string field)
    {
        if (!o.TryGetProperty(field, out var v) || v.ValueKind != JsonValueKind.String) return null;
        var t = v.GetString()!.Trim();
        if (!RuleClockRe.IsMatch(t)) return null;
        return int.Parse(t[..2], CultureInfo.InvariantCulture) * 60 + int.Parse(t[3..], CultureInfo.InvariantCulture);
    }

    /// <summary>A moment on the location's clock, "yyyy-MM-ddTHH:mm". Null when the text is not one.</summary>
    static string? LocalMoment(JsonElement o, string field)
    {
        if (!o.TryGetProperty(field, out var v) || v.ValueKind != JsonValueKind.String) return null;
        var t = v.GetString()!.Trim();
        return RuleMomentRe.IsMatch(t)
            && DateTime.TryParseExact(t, "yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ? t : null;
    }

    /// <summary>
    /// Validates a pricing rule body and returns it in the shape auth.add_location_pricing_rule reads, or null
    /// with <paramref name="errs"/> filled. The change is sent as a direction and a positive number; it is
    /// stored signed (a rule that lowers the fee is negative).
    /// </summary>
    internal static JsonObject? ValidatePricingRule(JsonElement o, List<FieldError> errs)
    {
        string? name = null;
        if (!o.TryGetProperty("name", out var n) || n.ValueKind != JsonValueKind.String || n.GetString()!.Trim().Length == 0)
            errs.Add(new("name", "Enter a name for this rule, such as Friday night."));
        else
        {
            var t = n.GetString()!.Trim();
            if (t.Length > MasterNameMax) errs.Add(new("name", "Rule name must be 100 characters or fewer."));
            else if (t.Any(char.IsControl)) errs.Add(new("name", "Enter a name for this rule, such as Friday night."));
            else name = t;
        }
        var kind = o.TryGetProperty("kind", out var k) && k.ValueKind == JsonValueKind.String ? k.GetString() : null;
        if (kind is not ("weekly" or "event")) errs.Add(new("kind", "Choose Every week or One-time event."));

        var type = OptionalId(o, "transaction_type_id", "Choose a transaction type from the list.", errs);
        var tier = OptionalId(o, "tier_id", "Choose a tier from the list.", errs);
        var terminal = OptionalId(o, "terminal_type_id", "Choose a terminal type from the list.", errs);

        JsonArray? days = null;
        int? start = null, end = null;
        string? startsAt = null, endsAt = null;
        if (kind == "weekly")
        {
            var picked = new SortedSet<int>();
            var okDays = o.TryGetProperty("days", out var d) && d.ValueKind == JsonValueKind.Array;
            if (okDays)
                foreach (var e in d.EnumerateArray())
                {
                    if (e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out var day) && day is >= 0 and <= 6) picked.Add(day);
                    else okDays = false;
                }
            if (!okDays || picked.Count == 0) errs.Add(new("days", "Choose at least one day."));
            else days = new JsonArray(picked.Select(x => (JsonNode)JsonValue.Create(x)).ToArray());
            start = ClockMinutes(o, "start_time");
            end = ClockMinutes(o, "end_time");
            if (start is null or 1440) { errs.Add(new("start_time", "Enter the start time as HH:MM on the 24-hour clock, like 18:00.")); start = null; }
            if (end is null or 0) { errs.Add(new("end_time", "Enter the end time as HH:MM on the 24-hour clock, like 23:00. Use 24:00 for midnight.")); end = null; }
            if (start is not null && end is not null && end <= start)
                errs.Add(new("end_time", "End time must be later than start time on the same day. For a rule that runs past midnight, add a second rule for the next day."));
        }
        else if (kind == "event")
        {
            startsAt = LocalMoment(o, "starts_at");
            endsAt = LocalMoment(o, "ends_at");
            if (startsAt is null) errs.Add(new("starts_at", "Enter the date and time the event starts."));
            if (endsAt is null) errs.Add(new("ends_at", "Enter the date and time the event ends."));
            if (startsAt is not null && endsAt is not null && string.CompareOrdinal(endsAt, startsAt) <= 0)
                errs.Add(new("ends_at", "The event must end after it starts."));
        }

        var effect = o.TryGetProperty("effect", out var ef) && ef.ValueKind == JsonValueKind.String ? ef.GetString() : null;
        var direction = o.TryGetProperty("direction", out var dr) && dr.ValueKind == JsonValueKind.String ? dr.GetString() : null;
        decimal? value = null;
        if (effect is not ("percent" or "amount" or "fixed")) errs.Add(new("effect", "Choose how the rule changes the fee."));
        else if (effect == "fixed")
        {
            value = Money(o, "effect_value", true, "Enter the fixed fee as an amount, such as 5.00. Enter 0 to waive the fee.", errs);
        }
        else
        {
            if (direction is not ("raise" or "lower")) errs.Add(new("direction", "Choose Raise or Lower."));
            var text = NumberText(o, "effect_value", out var present);
            if (effect == "percent")
            {
                var limit = direction == "lower" ? 100m : 1000m;
                if (present && RulePercentRe.IsMatch(text!) && decimal.Parse(text!, CultureInfo.InvariantCulture) is var p and > 0m && p <= limit) value = p;
                else errs.Add(new("effect_value", direction == "lower"
                    ? "Enter the percentage to lower the fee by, more than 0 and up to 100. 100 waives the fee."
                    : "Enter the percentage to raise the fee by, more than 0 and up to 1000."));
            }
            else
            {
                if (present && FeeMoneyRe.IsMatch(text!) && decimal.Parse(text!, CultureInfo.InvariantCulture) is var a and > 0m) value = a;
                else errs.Add(new("effect_value", "Enter the amount to change the fee by, such as 2.00."));
            }
            if (value is not null && direction == "lower") value = -value;
        }

        string? effective = null;
        if (o.TryGetProperty("effective_from", out var ed) && ed.ValueKind == JsonValueKind.String
            && FeeDateRe.IsMatch(ed.GetString()!)
            && DateOnly.TryParseExact(ed.GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            effective = ed.GetString()!;
        else errs.Add(new("effective_from", "Enter the date this rule takes effect."));

        if (errs.Count > 0) return null;
        return new JsonObject
        {
            ["name"] = name,
            ["kind"] = kind,
            ["transaction_type_id"] = type?.ToString("D"),
            ["tier_id"] = tier?.ToString("D"),
            ["terminal_type_id"] = terminal?.ToString("D"),
            ["days"] = days,
            ["start_minute"] = start,
            ["end_minute"] = end,
            ["starts_at"] = startsAt,
            ["ends_at"] = endsAt,
            ["effect"] = effect,
            ["effect_value"] = value!.Value.ToString(CultureInfo.InvariantCulture),
            ["effective_from"] = effective,
        };
    }

    static void ThrowOnPricingRuleError(JsonObject result, string? kind)
    {
        switch (result["error"]?.GetValue<string>())
        {
            case null: return;
            case "not_found": throw Err(404, "not_found");
            case "stale": ThrowStale(result); return;
            case "overlap":
                var other = result["rule_name"]?.GetValue<string>();
                throw Validation([new(kind == "event" ? "starts_at" : "start_time", RuleOverlapCopy + (other is null ? "." : ": " + other + "."))]);
            case "unknown_type": throw Validation([new("transaction_type_id", "Choose a transaction type this location supports.")]);
            case "unknown_tier": throw Validation([new("tier_id", "Choose an active tier of this location.")]);
            case "unknown_terminal": throw Validation([new("terminal_type_id", "Choose a terminal type this location supports.")]);
            case "past_date": throw Validation([new("effective_from", FeePastDateCopy)]);
            case "past_event": throw Validation([new("ends_at", "This event has already ended on the location's clock.")]);
            default: throw new InvalidOperationException("unexpected pricing rule answer");
        }
    }

    // ---------- GET /api/orgs/locations/{id}/pricing-rules ----------

    public Task<IResult> GetLocationPricingRulesAsync(HttpContext ctx, string id) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        var loc = await LocationForFeeReadAsync(who, c, tx, id, ScreenLevels.DynamicPricing);
        var view = await PricingRulesViewAsync(who, c, tx, loc);
        await tx.CommitAsync();
        return Json(200, view);
    });

    // ---------- POST /api/orgs/locations/{id}/pricing-rules ----------

    public Task<IResult> AddLocationPricingRuleAsync(HttpContext ctx, string id) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        var loc = await LocationForFeeWriteAsync(who, c, tx, id, ScreenLevels.DynamicPricing, ScreenLevels.Edit);
        var o = await ReadObjectBodyAsync(ctx, who);
        var errs = new List<FieldError>();
        var body = ValidatePricingRule(o, errs);
        if (body is null) throw Validation(errs);

        JsonObject result;
        await using (var cmd = new NpgsqlCommand("SELECT auth.add_location_pricing_rule($1, $2, $3)::text", c, tx))
        {
            cmd.Parameters.Add(new() { Value = loc.Id });
            cmd.Parameters.Add(new() { Value = body.ToJsonString(), NpgsqlDbType = NpgsqlDbType.Jsonb });
            cmd.Parameters.Add(TextOrNull(who.Id.UserName));
            result = await MasterCallAsync(cmd);
        }
        if (result["error"] is not null) { await tx.RollbackAsync(); ThrowOnPricingRuleError(result, body["kind"]!.GetValue<string>()); }
        var view = await PricingRulesViewAsync(who, c, tx, loc);
        await tx.CommitAsync();
        view["rule_id"] = result["rule_id"]!.GetValue<string>();
        return Json(201, view);
    });

    // ---------- POST /api/orgs/locations/{id}/pricing-rules/{rule}/deactivate and /delete ----------

    /// <summary>Delete is a soft delete: the row stays, marked deleted, and is not shown again.</summary>
    public Task<IResult> SetLocationPricingRuleStateAsync(HttpContext ctx, string id, string rule, string action) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        var loc = await LocationForFeeWriteAsync(who, c, tx, id, ScreenLevels.DynamicPricing, action == "delete" ? ScreenLevels.Delete : ScreenLevels.Edit);
        if (ParseId(rule) is not { } ruleId || ruleId == Guid.Empty) throw Err(404, "not_found");
        var expected = ExpectedVersion(ctx);

        JsonObject result;
        await using (var cmd = new NpgsqlCommand("SELECT auth.set_location_pricing_rule_state($1, $2, $3, $4, $5)::text", c, tx))
        {
            cmd.Parameters.Add(new() { Value = loc.Id });
            cmd.Parameters.Add(new() { Value = ruleId });
            cmd.Parameters.Add(new() { Value = expected });
            cmd.Parameters.Add(new() { Value = action });
            cmd.Parameters.Add(TextOrNull(who.Id.UserName));
            result = await MasterCallAsync(cmd);
        }
        if (result["error"] is not null) { await tx.RollbackAsync(); ThrowOnPricingRuleError(result, null); }
        var view = await PricingRulesViewAsync(who, c, tx, loc);
        await tx.CommitAsync();
        return Json(200, view);
    });

    // ---------- POST /api/orgs/locations/{id}/pricing-rules/test ----------

    /// <summary>
    /// The price one transaction would get at a chosen moment on the location's clock (now when none is given):
    /// the fee from the fee table, the rule in effect and the final fee. Reads only; a POST because it has a body.
    /// </summary>
    public Task<IResult> TestLocationPriceAsync(HttpContext ctx, string id) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        var loc = await LocationForFeeReadAsync(who, c, tx, id, ScreenLevels.DynamicPricing);
        var o = await ReadObjectBodyAsync(ctx, who);
        var errs = new List<FieldError>();
        Guid? type = null;
        if (o.TryGetProperty("transaction_type_id", out var ty) && ty.ValueKind == JsonValueKind.String
            && ParseId(ty.GetString()!) is { } tg && tg != Guid.Empty) type = tg;
        else errs.Add(new("transaction_type_id", "Choose a transaction type."));
        var tier = OptionalId(o, "tier_id", "Choose a tier from the list.", errs);
        var terminal = OptionalId(o, "terminal_type_id", "Choose a terminal type from the list.", errs);
        var amount = Money(o, "amount", true, "Enter the transaction amount, such as 200.00.", errs);
        string? at = null;
        if (o.TryGetProperty("at", out var av) && av.ValueKind == JsonValueKind.String && av.GetString()!.Trim().Length > 0)
        {
            at = LocalMoment(o, "at");
            if (at is null) errs.Add(new("at", "Enter the date and time to test."));
        }
        if (errs.Count > 0) throw Validation(errs);

        JsonObject result;
        await using (var cmd = new NpgsqlCommand("SELECT auth.test_location_price($1, $2, $3, $4, $5, $6)::text", c, tx))
        {
            cmd.Parameters.Add(new() { Value = loc.Id });
            cmd.Parameters.Add(new() { Value = type!.Value });
            cmd.Parameters.Add(new() { Value = (object?)tier ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Uuid });
            cmd.Parameters.Add(new() { Value = (object?)terminal ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Uuid });
            cmd.Parameters.Add(new() { Value = amount!.Value, NpgsqlDbType = NpgsqlDbType.Numeric });
            cmd.Parameters.Add(new()
            {
                Value = at is null ? DBNull.Value : DateTime.ParseExact(at, "yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None),
                NpgsqlDbType = NpgsqlDbType.Timestamp,
            });
            result = await MasterCallAsync(cmd);
        }
        await tx.CommitAsync();
        return Json(200, result);
    });
}
