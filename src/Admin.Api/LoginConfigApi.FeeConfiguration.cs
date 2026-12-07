using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Npgsql;
using NpgsqlTypes;

namespace Admin.Api;

// Fee configuration (owner request 2026-12-02; no DEC numbers yet): player tiers and fees for one location.
//   Player tiers: a list kept per location. The code is what the player card lookup returns.
//   Fees: one row per transaction type, tier, terminal type and amount range, with a base fee, a percentage,
//   optional minimum and maximum, a status and an effective-from date. No tier means the general fee;
//   no terminal type means all terminal types.
//   Who (owner request 2026-12-06): the Fees row in Roles & permissions. View reads both; Edit adds and
//   changes tiers and adds and deactivates fees; Delete deletes a fee. Super Admin, Partner Admin and
//   Client Admin may hold more than View; every other role views only.
//   Nothing is removed: a tier is deactivated; a fee is deactivated or marked deleted and the row stays.
// One part of the partial class LoginConfigApi; the class declaration and shared constants are in LoginConfigApi.cs.
public sealed partial class LoginConfigApi
{
    static readonly Regex FeeMoneyRe = new(@"^\d{1,10}(\.\d{1,2})?\z", RegexOptions.CultureInvariant);
    static readonly Regex FeePercentRe = new(@"^\d{1,3}(\.\d{1,3})?\z", RegexOptions.CultureInvariant);
    static readonly Regex FeeDateRe = new(@"^\d{4}-\d{2}-\d{2}\z", RegexOptions.CultureInvariant);

    internal const string FeePastDateCopy = "Effective from cannot be before today.";

    internal const string FeeOverlapCopy =
        "This amount range overlaps another active fee for the same transaction type, tier, terminal type and effective date.";

    /// <summary>The role classes that may change fees and pricing rules when their level allows: Super Admin, Partner Admin, Client Admin.</summary>
    static bool FeeEditorClass(Caller who) => who.IsAdmin || who.IsClientAdmin;

    /// <summary>
    /// The gate every tier, fee and pricing rule write goes through, in this order: role class (refusal audited),
    /// the level on the screen's own row, the caller's scope, an active location, active parents. Nothing is read
    /// from the body before it.
    /// </summary>
    async Task<(Guid Id, Guid PartnerId, Guid? ClientId, string? ClientName, string? PartnerName, string Slug, string Name, OrgAddress? Address, string Status)>
        LocationForFeeWriteAsync(Caller who, NpgsqlConnection c, NpgsqlTransaction tx, string id, string screen = ScreenLevels.Fees, int need = ScreenLevels.Edit)
    {
        if (!FeeEditorClass(who))
        {
            await WriteLevelDeniedAsync(who, screen, ActionForNeed(need), need);
            throw Err(403, "forbidden");
        }
        await EnsureLevel(who, screen, need);
        var loc = await LocationForOptionsAsync(who, c, tx, id);
        if (loc.Status == "inactive") throw Err(409, "org_inactive");
        await EnsureLocationEditAncestorsActiveAsync(c, tx, loc.ClientId, loc.PartnerId);
        return loc;
    }

    async Task<(Guid Id, Guid PartnerId, Guid? ClientId, string? ClientName, string? PartnerName, string Slug, string Name, OrgAddress? Address, string Status)>
        LocationForFeeReadAsync(Caller who, NpgsqlConnection c, NpgsqlTransaction tx, string id, string screen = ScreenLevels.Fees)
    {
        if (!who.MayReadLocations) throw Err(403, "forbidden");
        await EnsureLevel(who, screen, ScreenLevels.View);
        return await LocationForOptionsAsync(who, c, tx, id);
    }

    static JsonObject LocationHeader(
        Caller who, (Guid Id, Guid PartnerId, Guid? ClientId, string? ClientName, string? PartnerName, string Slug, string Name, OrgAddress? Address, string Status) loc,
        string screen = ScreenLevels.Fees) => new()
    {
        ["location_id"] = loc.Id.ToString("D"),
        ["name"] = loc.Name,
        ["client_name"] = loc.ClientName,
        ["partner_name"] = loc.PartnerName,
        ["status"] = loc.Status,
        // The shell hides the form and the row actions on this; the server still decides every write.
        ["can_edit"] = FeeEditorClass(who) && who.Grant.Meets(screen, ScreenLevels.Edit) && loc.Status == "active",
        ["can_delete"] = FeeEditorClass(who) && who.Grant.Meets(screen, ScreenLevels.Delete) && loc.Status == "active",
    };

    static void ThrowStale(JsonObject result)
    {
        var version = result["row_version"]?.GetValue<long>() ?? 0L;
        throw Err(409, "concurrency_conflict", b => b["current_row_version"] = version);
    }

    // ================= Player tiers =================

    async Task<JsonObject> PlayerTiersViewAsync(
        Caller who, NpgsqlConnection c, NpgsqlTransaction tx,
        (Guid Id, Guid PartnerId, Guid? ClientId, string? ClientName, string? PartnerName, string Slug, string Name, OrgAddress? Address, string Status) loc)
    {
        await using var cmd = new NpgsqlCommand("SELECT auth.list_location_player_tiers($1)::text", c, tx);
        cmd.Parameters.Add(new() { Value = loc.Id });
        var view = LocationHeader(who, loc);
        view["items"] = JsonNode.Parse((string)(await cmd.ExecuteScalarAsync())!) as JsonArray ?? [];
        return view;
    }

    /// <summary>A tier's name and optional lookup code. Returns null and fills <paramref name="errs"/> when anything is wrong.</summary>
    internal static (string Name, string? Code)? ValidatePlayerTier(JsonElement o, List<FieldError> errs)
    {
        string? name = null;
        if (!o.TryGetProperty("name", out var n) || n.ValueKind != JsonValueKind.String || n.GetString()!.Trim().Length == 0)
            errs.Add(new("name", "Enter a tier name."));
        else
        {
            var t = n.GetString()!.Trim();
            if (t.Length > MasterNameMax) errs.Add(new("name", "Tier name must be 100 characters or fewer."));
            else if (t.Any(char.IsControl)) errs.Add(new("name", "Enter a tier name."));
            else name = t;
        }
        string? code = null;
        if (o.TryGetProperty("code", out var c) && c.ValueKind != JsonValueKind.Null)
        {
            var t = c.ValueKind == JsonValueKind.String ? c.GetString()!.Trim() : null;
            if (t is null || (t.Length > 0 && !MasterCodeRe.IsMatch(t)))
                errs.Add(new("code", "Lookup code can use letters, numbers, hyphens and underscores, up to 20 characters."));
            else if (t.Length > 0) code = t;
        }
        return errs.Count > 0 ? null : (name!, code);
    }

    static void ThrowOnTierError(JsonObject result)
    {
        switch (result["error"]?.GetValue<string>())
        {
            case null: return;
            case "not_found": throw Err(404, "not_found");
            case "stale": ThrowStale(result); return;
            case "name_taken": throw Validation([new("name", "This location already has a tier with this name.")]);
            case "code_taken": throw Validation([new("code", "This location already has a tier with this lookup code.")]);
            default: throw new InvalidOperationException("unexpected player tier answer");
        }
    }

    // ---------- GET /api/orgs/locations/{id}/player-tiers ----------

    public Task<IResult> GetLocationPlayerTiersAsync(HttpContext ctx, string id) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        var loc = await LocationForFeeReadAsync(who, c, tx, id);
        var view = await PlayerTiersViewAsync(who, c, tx, loc);
        await tx.CommitAsync();
        return Json(200, view);
    });

    // ---------- POST /api/orgs/locations/{id}/player-tiers and PUT .../player-tiers/{tier} ----------

    public Task<IResult> SaveLocationPlayerTierAsync(HttpContext ctx, string id, string? tier) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        var loc = await LocationForFeeWriteAsync(who, c, tx, id);
        Guid? tierId = null;
        long expected = 0;
        if (tier is not null)
        {
            if (ParseId(tier) is not { } g || g == Guid.Empty) throw Err(404, "not_found");
            tierId = g;
            expected = ExpectedVersion(ctx);
        }
        var o = await ReadObjectBodyAsync(ctx, who);
        var errs = new List<FieldError>();
        var n = ValidatePlayerTier(o, errs);
        if (n is null) throw Validation(errs);

        JsonObject result;
        await using (var cmd = new NpgsqlCommand("SELECT auth.save_location_player_tier($1, $2, $3, $4, $5, $6)::text", c, tx))
        {
            cmd.Parameters.Add(new() { Value = loc.Id });
            cmd.Parameters.Add(new() { Value = (object?)tierId ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Uuid });
            cmd.Parameters.Add(new() { Value = expected });
            cmd.Parameters.Add(new() { Value = n.Value.Name });
            cmd.Parameters.Add(TextOrNull(n.Value.Code));
            cmd.Parameters.Add(TextOrNull(who.Id.UserName));
            result = await MasterCallAsync(cmd);
        }
        if (result["error"] is not null) { await tx.RollbackAsync(); ThrowOnTierError(result); }
        var view = await PlayerTiersViewAsync(who, c, tx, loc);
        await tx.CommitAsync();
        view["tier_id"] = result["tier_id"]!.GetValue<string>();
        return Json(tierId is null ? 201 : 200, view);
    });

    // ---------- POST /api/orgs/locations/{id}/player-tiers/{tier}/activate and /deactivate ----------

    public Task<IResult> SetLocationPlayerTierActiveAsync(HttpContext ctx, string id, string tier, bool active) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        var loc = await LocationForFeeWriteAsync(who, c, tx, id);
        if (ParseId(tier) is not { } tierId || tierId == Guid.Empty) throw Err(404, "not_found");
        var expected = ExpectedVersion(ctx);

        JsonObject result;
        await using (var cmd = new NpgsqlCommand("SELECT auth.set_location_player_tier_active($1, $2, $3, $4, $5)::text", c, tx))
        {
            cmd.Parameters.Add(new() { Value = loc.Id });
            cmd.Parameters.Add(new() { Value = tierId });
            cmd.Parameters.Add(new() { Value = expected });
            cmd.Parameters.Add(new() { Value = active });
            cmd.Parameters.Add(TextOrNull(who.Id.UserName));
            result = await MasterCallAsync(cmd);
        }
        if (result["error"] is not null) { await tx.RollbackAsync(); ThrowOnTierError(result); }
        var view = await PlayerTiersViewAsync(who, c, tx, loc);
        await tx.CommitAsync();
        return Json(200, view);
    });

    // ================= Fees =================

    async Task<JsonObject> FeesViewAsync(
        Caller who, NpgsqlConnection c, NpgsqlTransaction tx,
        (Guid Id, Guid PartnerId, Guid? ClientId, string? ClientName, string? PartnerName, string Slug, string Name, OrgAddress? Address, string Status) loc)
    {
        await using var cmd = new NpgsqlCommand("SELECT auth.get_location_fees($1)::text", c, tx);
        cmd.Parameters.Add(new() { Value = loc.Id });
        var saved = JsonNode.Parse((string)(await cmd.ExecuteScalarAsync())!) as JsonObject ?? throw new InvalidOperationException("no answer");
        var view = LocationHeader(who, loc);
        foreach (var key in new[] { "fees", "transaction_types", "tiers", "terminal_types", "today" })
            view[key] = saved[key]!.DeepClone();
        return view;
    }

    /// <summary>The text of a number sent as a JSON number or as a string; null when the field is absent, null or blank.</summary>
    static string? NumberText(JsonElement o, string field, out bool present)
    {
        present = false;
        if (!o.TryGetProperty(field, out var v) || v.ValueKind == JsonValueKind.Null) return null;
        var t = v.ValueKind switch
        {
            JsonValueKind.String => v.GetString()!.Trim(),
            JsonValueKind.Number => v.GetRawText(),
            _ => "?",
        };
        if (t.Length == 0) return null;
        present = true;
        return t;
    }

    static decimal? Money(JsonElement o, string field, bool required, string message, List<FieldError> errs)
    {
        var t = NumberText(o, field, out var present);
        if (!present)
        {
            if (required) errs.Add(new(field, message));
            return null;
        }
        if (FeeMoneyRe.IsMatch(t!)) return decimal.Parse(t!, CultureInfo.InvariantCulture);
        errs.Add(new(field, message));
        return null;
    }

    static Guid? OptionalId(JsonElement o, string field, string message, List<FieldError> errs)
    {
        if (!o.TryGetProperty(field, out var v) || v.ValueKind == JsonValueKind.Null) return null;
        if (v.ValueKind == JsonValueKind.String)
        {
            var t = v.GetString()!;
            if (t.Length == 0) return null;
            if (ParseId(t) is { } g && g != Guid.Empty) return g;
        }
        errs.Add(new(field, message));
        return null;
    }

    /// <summary>
    /// Validates a fee body and returns it in the shape auth.save_location_fee reads, or null with
    /// <paramref name="errs"/> filled. Amounts are whole cents; the percentage is 0 to 100 with up to three decimals.
    /// </summary>
    internal static JsonObject? ValidateFee(JsonElement o, List<FieldError> errs)
    {
        Guid? type = null;
        if (o.TryGetProperty("transaction_type_id", out var ty) && ty.ValueKind == JsonValueKind.String
            && ParseId(ty.GetString()!) is { } tg && tg != Guid.Empty) type = tg;
        else errs.Add(new("transaction_type_id", "Choose a transaction type."));
        var tier = OptionalId(o, "tier_id", "Choose a tier from the list.", errs);
        var terminal = OptionalId(o, "terminal_type_id", "Choose a terminal type from the list.", errs);

        var from = Money(o, "amount_from", true, "Enter the amount this fee starts at, such as 0 or 100.01.", errs);
        var to = Money(o, "amount_to", false, "Enter the amount this fee ends at, or leave it blank for no upper limit.", errs);
        if (from is not null && to is not null && to < from)
            errs.Add(new("amount_to", "Amount to must be the same as or more than amount from."));

        var baseFee = Money(o, "base_fee", false, "Enter the base fee as an amount, such as 5.00.", errs);
        decimal? percent = null;
        var pt = NumberText(o, "fee_percent", out var hasPercent);
        if (hasPercent)
        {
            if (FeePercentRe.IsMatch(pt!) && decimal.Parse(pt!, CultureInfo.InvariantCulture) <= 100m)
                percent = decimal.Parse(pt!, CultureInfo.InvariantCulture);
            else errs.Add(new("fee_percent", "Enter the fee percentage as a number from 0 to 100, with up to 3 decimal places."));
        }
        var min = Money(o, "min_fee", false, "Enter the minimum fee as an amount, or leave it blank.", errs);
        var max = Money(o, "max_fee", false, "Enter the maximum fee as an amount, or leave it blank.", errs);
        if (min is not null && max is not null && max < min)
            errs.Add(new("max_fee", "Maximum fee must be the same as or more than minimum fee."));

        string? effective = null;
        if (o.TryGetProperty("effective_from", out var ef) && ef.ValueKind == JsonValueKind.String
            && FeeDateRe.IsMatch(ef.GetString()!)
            && DateOnly.TryParseExact(ef.GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            effective = ef.GetString()!;
        else errs.Add(new("effective_from", "Enter the date this fee takes effect."));

        if (errs.Count > 0) return null;
        static JsonNode? Num(decimal? d) => d is null ? null : JsonValue.Create(d.Value.ToString(CultureInfo.InvariantCulture));
        return new JsonObject
        {
            ["transaction_type_id"] = type!.Value.ToString("D"),
            ["tier_id"] = tier?.ToString("D"),
            ["terminal_type_id"] = terminal?.ToString("D"),
            ["amount_from"] = Num(from),
            ["amount_to"] = Num(to),
            // A blank base fee or percentage is zero: a fee may be base only, percentage only, or both.
            ["base_fee"] = Num(baseFee ?? 0m),
            ["fee_percent"] = Num(percent ?? 0m),
            ["min_fee"] = Num(min),
            ["max_fee"] = Num(max),
            ["effective_from"] = effective,
        };
    }

    static void ThrowOnFeeError(JsonObject result)
    {
        switch (result["error"]?.GetValue<string>())
        {
            case null: return;
            case "not_found": throw Err(404, "not_found");
            case "stale": ThrowStale(result); return;
            case "overlap": throw Validation([new("amount_from", FeeOverlapCopy)]);
            case "unknown_type": throw Validation([new("transaction_type_id", "Choose a transaction type this location supports.")]);
            case "unknown_tier": throw Validation([new("tier_id", "Choose an active tier of this location.")]);
            case "past_date": throw Validation([new("effective_from", FeePastDateCopy)]);
            case "unknown_terminal": throw Validation([new("terminal_type_id", "Choose a terminal type this location supports.")]);
            default: throw new InvalidOperationException("unexpected fee answer");
        }
    }

    // ---------- GET /api/orgs/locations/{id}/fees ----------

    public Task<IResult> GetLocationFeesAsync(HttpContext ctx, string id) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        var loc = await LocationForFeeReadAsync(who, c, tx, id);
        var view = await FeesViewAsync(who, c, tx, loc);
        await tx.CommitAsync();
        return Json(200, view);
    });

    // ---------- POST /api/orgs/locations/{id}/fees ----------

    // A fee is added, never changed: there is no route that edits one. To change a price, the old fee is
    // deactivated or deleted and a new fee is added, effective today or on a later day (shown as Future).
    public Task<IResult> AddLocationFeeAsync(HttpContext ctx, string id) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        var loc = await LocationForFeeWriteAsync(who, c, tx, id);
        var o = await ReadObjectBodyAsync(ctx, who);
        var errs = new List<FieldError>();
        var body = ValidateFee(o, errs);
        if (body is null) throw Validation(errs);

        JsonObject result;
        await using (var cmd = new NpgsqlCommand("SELECT auth.save_location_fee($1, $2, $3, $4, $5)::text", c, tx))
        {
            cmd.Parameters.Add(new() { Value = loc.Id });
            cmd.Parameters.Add(new() { Value = DBNull.Value, NpgsqlDbType = NpgsqlDbType.Uuid });
            cmd.Parameters.Add(new() { Value = 0L });
            cmd.Parameters.Add(new() { Value = body.ToJsonString(), NpgsqlDbType = NpgsqlDbType.Jsonb });
            cmd.Parameters.Add(TextOrNull(who.Id.UserName));
            result = await MasterCallAsync(cmd);
        }
        if (result["error"] is not null) { await tx.RollbackAsync(); ThrowOnFeeError(result); }
        var view = await FeesViewAsync(who, c, tx, loc);
        await tx.CommitAsync();
        view["fee_id"] = result["fee_id"]!.GetValue<string>();
        return Json(201, view);
    });

    // ---------- POST /api/orgs/locations/{id}/fees/{fee}/activate, /deactivate and /delete ----------

    /// <summary>Delete is a soft delete: the row stays, marked deleted, and is not shown again.</summary>
    public Task<IResult> SetLocationFeeStateAsync(HttpContext ctx, string id, string fee, string action) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        var loc = await LocationForFeeWriteAsync(who, c, tx, id, ScreenLevels.Fees, action == "delete" ? ScreenLevels.Delete : ScreenLevels.Edit);
        if (ParseId(fee) is not { } feeId || feeId == Guid.Empty) throw Err(404, "not_found");
        var expected = ExpectedVersion(ctx);

        JsonObject result;
        await using (var cmd = new NpgsqlCommand("SELECT auth.set_location_fee_state($1, $2, $3, $4, $5)::text", c, tx))
        {
            cmd.Parameters.Add(new() { Value = loc.Id });
            cmd.Parameters.Add(new() { Value = feeId });
            cmd.Parameters.Add(new() { Value = expected });
            cmd.Parameters.Add(new() { Value = action });
            cmd.Parameters.Add(TextOrNull(who.Id.UserName));
            result = await MasterCallAsync(cmd);
        }
        if (result["error"] is not null) { await tx.RollbackAsync(); ThrowOnFeeError(result); }
        var view = await FeesViewAsync(who, c, tx, loc);
        await tx.CommitAsync();
        return Json(200, view);
    });
}
