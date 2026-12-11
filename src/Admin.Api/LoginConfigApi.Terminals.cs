using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Npgsql;
using NpgsqlTypes;

namespace Admin.Api;

// Terminals (owner request 2026-12-10; no DEC numbers yet): the terminals of one location.
//   A terminal has a name, an identifier that is unique across the whole system, a terminal type, and for
//   each service (credit, debit, check, ATM) an optional processor with the ids that processor issued.
//   It belongs to one location; its partner and client are the location's.
//   Who: the Terminals row in Roles & permissions. View reads them; Edit adds, changes, deactivates and
//   activates. Super Admin, Partner Admin and Client Admin may hold Edit; every other role views only.
//   Nothing is removed: a terminal is deactivated and can be activated again.
// One part of the partial class LoginConfigApi; the gates are in LoginConfigApi.FeeConfiguration.cs.
public sealed partial class LoginConfigApi
{
    internal const int TerminalIdentifierMax = 40;
    static readonly Regex TerminalIdentifierRe = new(@"^[A-Za-z0-9][A-Za-z0-9_-]{0,39}\z", RegexOptions.CultureInvariant);
    static readonly Regex TerminalProcessorIdRe = new(@"^[A-Za-z0-9_-]{1,40}\z", RegexOptions.CultureInvariant);

    internal const string TerminalIdentifierCopy =
        "Terminal identifier can use letters, numbers, hyphens and underscores, up to 40 characters, and must start with a letter or number.";

    internal const string TerminalIdentifierTakenCopy = "Another terminal already uses this identifier. An identifier is used once across all locations.";

    /// <summary>The four services a terminal may have a processor for: field prefix, the word shown, and the ids that processor issues.</summary>
    internal static readonly (string Prefix, string Label, string[] Ids)[] TerminalServices =
    [
        ("credit", "credit", ["tid", "mid"]),
        ("debit", "debit", ["tid", "mid"]),
        ("check", "check", ["tid", "mid"]),
        ("atm", "ATM", ["tid"]),
    ];

    async Task<JsonObject> TerminalsViewAsync(
        Caller who, NpgsqlConnection c, NpgsqlTransaction tx,
        (Guid Id, Guid PartnerId, Guid? ClientId, string? ClientName, string? PartnerName, string Slug, string Name, OrgAddress? Address, string Status) loc)
    {
        await using var cmd = new NpgsqlCommand("SELECT auth.get_location_terminals($1)::text", c, tx);
        cmd.Parameters.Add(new() { Value = loc.Id });
        var saved = JsonNode.Parse((string)(await cmd.ExecuteScalarAsync())!) as JsonObject ?? throw new InvalidOperationException("no answer");
        var view = LocationHeader(who, loc, ScreenLevels.Terminals);
        // Terminals are never deleted, so the shell is not offered a delete.
        view.Remove("can_delete");
        foreach (var key in new[] { "terminals", "terminal_types", "processors" })
            view[key] = saved[key]?.DeepClone();
        return view;
    }

    /// <summary>
    /// Validates a terminal body and returns it in the shape auth.save_location_terminal reads, or null with
    /// <paramref name="errs"/> filled. An id a processor issued is refused when that processor is not chosen.
    /// </summary>
    internal static JsonObject? ValidateTerminal(JsonElement o, List<FieldError> errs)
    {
        string? name = null;
        if (!o.TryGetProperty("name", out var n) || n.ValueKind != JsonValueKind.String || n.GetString()!.Trim().Length == 0)
            errs.Add(new("name", "Enter a terminal name."));
        else
        {
            var t = n.GetString()!.Trim();
            if (t.Length > MasterNameMax) errs.Add(new("name", "Terminal name must be 100 characters or fewer."));
            else if (t.Any(char.IsControl)) errs.Add(new("name", "Enter a terminal name."));
            else name = t;
        }

        string? identifier = null;
        if (!o.TryGetProperty("terminal_identifier", out var i) || i.ValueKind != JsonValueKind.String || i.GetString()!.Trim().Length == 0)
            errs.Add(new("terminal_identifier", "Enter a terminal identifier."));
        else if (!TerminalIdentifierRe.IsMatch(i.GetString()!.Trim())) errs.Add(new("terminal_identifier", TerminalIdentifierCopy));
        else identifier = i.GetString()!.Trim();

        Guid? type = null;
        if (o.TryGetProperty("terminal_type_id", out var ty) && ty.ValueKind == JsonValueKind.String
            && ParseId(ty.GetString()!) is { } tg && tg != Guid.Empty) type = tg;
        else errs.Add(new("terminal_type_id", "Choose a terminal type."));

        var body = new JsonObject();
        foreach (var s in TerminalServices)
        {
            var before = errs.Count;
            var processor = OptionalId(o, s.Prefix + "_processor_id", "Choose a processor from the list.", errs);
            // A processor that was sent but is not an id already has its own error; its ids are not blamed as well.
            var processorRefused = errs.Count > before;
            body[s.Prefix + "_processor_id"] = processor?.ToString("D");
            foreach (var id in s.Ids)
            {
                var field = s.Prefix + "_" + id;
                string? value = null;
                if (o.TryGetProperty(field, out var v) && v.ValueKind != JsonValueKind.Null)
                {
                    var t = v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : null;
                    if (t is null || (t.Length > 0 && !TerminalProcessorIdRe.IsMatch(t)))
                        errs.Add(new(field, "This id can use letters, numbers, hyphens and underscores, up to 40 characters."));
                    else if (t.Length > 0 && processor is null && !processorRefused)
                        errs.Add(new(field, "Choose the " + s.Label + " processor before entering this id."));
                    else if (t.Length > 0) value = t;
                }
                body[field] = value;
            }
        }

        if (errs.Count > 0) return null;
        body["name"] = name;
        body["terminal_identifier"] = identifier;
        body["terminal_type_id"] = type!.Value.ToString("D");
        return body;
    }

    static void ThrowOnTerminalError(JsonObject result)
    {
        switch (result["error"]?.GetValue<string>())
        {
            case null: return;
            case "not_found": throw Err(404, "not_found");
            case "stale": ThrowStale(result); return;
            case "name_taken": throw Validation([new("name", "This location already has a terminal with this name.")]);
            case "identifier_taken": throw Validation([new("terminal_identifier", TerminalIdentifierTakenCopy)]);
            case "unknown_terminal_type": throw Validation([new("terminal_type_id", "Choose a terminal type this location supports.")]);
            case "unknown_processor":
                throw Validation([new(result["field"]?.GetValue<string>() ?? "credit_processor_id", "Choose an active processor from the list.")]);
            default: throw new InvalidOperationException("unexpected terminal answer");
        }
    }

    // ---------- GET /api/orgs/locations/{id}/terminals ----------

    public Task<IResult> GetLocationTerminalsAsync(HttpContext ctx, string id) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        var loc = await LocationForFeeReadAsync(who, c, tx, id, ScreenLevels.Terminals);
        var view = await TerminalsViewAsync(who, c, tx, loc);
        await tx.CommitAsync();
        return Json(200, view);
    });

    // ---------- POST /api/orgs/locations/{id}/terminals and PUT /api/orgs/locations/{id}/terminals/{terminal} ----------

    public Task<IResult> SaveLocationTerminalAsync(HttpContext ctx, string id, string? terminal) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        var loc = await LocationForFeeWriteAsync(who, c, tx, id, ScreenLevels.Terminals, ScreenLevels.Edit);
        Guid? terminalId = null;
        long expected = 0;
        if (terminal is not null)
        {
            if (ParseId(terminal) is not { } g || g == Guid.Empty) throw Err(404, "not_found");
            terminalId = g;
            expected = ExpectedVersion(ctx);
        }
        var o = await ReadObjectBodyAsync(ctx, who);
        var errs = new List<FieldError>();
        var body = ValidateTerminal(o, errs);
        if (body is null) throw Validation(errs);

        JsonObject result;
        await using (var cmd = new NpgsqlCommand("SELECT auth.save_location_terminal($1, $2, $3, $4, $5)::text", c, tx))
        {
            cmd.Parameters.Add(new() { Value = loc.Id });
            cmd.Parameters.Add(new() { Value = (object?)terminalId ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Uuid });
            cmd.Parameters.Add(new() { Value = expected });
            cmd.Parameters.Add(new() { Value = body.ToJsonString(), NpgsqlDbType = NpgsqlDbType.Jsonb });
            cmd.Parameters.Add(TextOrNull(who.Id.UserName));
            result = await MasterCallAsync(cmd);
        }
        if (result["error"] is not null) { await tx.RollbackAsync(); ThrowOnTerminalError(result); }
        var view = await TerminalsViewAsync(who, c, tx, loc);
        await tx.CommitAsync();
        view["terminal_id"] = result["terminal_id"]!.GetValue<string>();
        return Json(terminalId is null ? 201 : 200, view);
    });

    // ---------- POST /api/orgs/locations/{id}/terminals/{terminal}/activate and /deactivate ----------

    /// <summary>Deactivate is the soft delete: the row stays and can be activated again.</summary>
    public Task<IResult> SetLocationTerminalActiveAsync(HttpContext ctx, string id, string terminal, bool active) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        var loc = await LocationForFeeWriteAsync(who, c, tx, id, ScreenLevels.Terminals, ScreenLevels.Edit);
        if (ParseId(terminal) is not { } terminalId || terminalId == Guid.Empty) throw Err(404, "not_found");
        var expected = ExpectedVersion(ctx);

        JsonObject result;
        await using (var cmd = new NpgsqlCommand("SELECT auth.set_location_terminal_active($1, $2, $3, $4, $5)::text", c, tx))
        {
            cmd.Parameters.Add(new() { Value = loc.Id });
            cmd.Parameters.Add(new() { Value = terminalId });
            cmd.Parameters.Add(new() { Value = expected });
            cmd.Parameters.Add(new() { Value = active });
            cmd.Parameters.Add(TextOrNull(who.Id.UserName));
            result = await MasterCallAsync(cmd);
        }
        if (result["error"] is not null) { await tx.RollbackAsync(); ThrowOnTerminalError(result); }
        var view = await TerminalsViewAsync(who, c, tx, loc);
        await tx.CommitAsync();
        return Json(200, view);
    });
}
