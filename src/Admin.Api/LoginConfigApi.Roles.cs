using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using NpgsqlTypes;

namespace Admin.Api;

/// <summary>DEC-390 / DEC-417: Super Admin Roles &amp; permissions grid. Non-SA → 403 on every read and write.</summary>
public sealed partial class LoginConfigApi
{
    const string RolesScreen = "roles";

    static void MapRoleEx(PostgresException ex)
    {
        if (ex.SqlState == PostgresErrorCodes.InsufficientPrivilege)
        {
            var code = ex.MessageText switch
            {
                "forbidden" => "forbidden",
                "sa_locked" => "sa_locked",
                "role_inactive" => "role_inactive",
                "holds_role" => "holds_role",
                "built_in_fixed" => "built_in_fixed",
                "has_holders" => "has_holders",
                "deactivate_children" => "deactivate_children",
                "stronger_than_pa" => "stronger_than_pa",
                _ => "forbidden",
            };
            throw Err(403, code);
        }
        if (ex.SqlState == "P0002") throw Err(404, "not_found");
        if (ex.SqlState == "40001") throw Err(409, "version_conflict");
        // DEC-480 / H-1 (DEC-483): name_taken is handled by ThrowNameTakenAsync (lookup),
        // not ex.Detail — Npgsql redacts DETAIL when Include Error Detail is off.
        if (ex.SqlState == "22P02")
            throw Err(400, "bad_levels");
        // DEC-648..651: pass through named rule codes (reason_length, level_above_max, name_taken).
        if (ex.SqlState is "22023" or "23514" or "23503")
        {
            var m = ex.MessageText ?? "";
            if (m is "name_taken" or "reason_length" or "level_above_max")
                throw Err(422, m);
            throw Err(422, "invalid");
        }
    }

    /// <summary>
    /// DEC-503 / DEC-612 / DEC-616: non–Super Admin role-grid attempts write level_denied with the
    /// real action/need_level for that call site, then 403. Optional <paramref name="action"/>
    /// overrides ActionForNeed (Create uses "create" at Edit need — DEC-616).
    /// </summary>
    async Task EnsureSuperAdmin(Caller who, int need, string? action = null)
    {
        if (who.IsSuper) return;
        await WriteLevelDeniedAsync(who, RolesScreen, action ?? ActionForNeed(need), need);
        throw Err(403, "forbidden");
    }

    static string NormalizeRoleReason(JsonElement el, bool required)
    {
        if (el.ValueKind != JsonValueKind.String) return required ? throw Err(422, "reason_required") : "";
        var raw = el.GetString() ?? "";
        var t = raw.Trim();
        // DEC-642: spaces-only reason is refused on CREATE/RENAME (and PUT), not treated as empty.
        if (raw.Length > 0 && t.Length == 0) throw Err(422, "reason_required");
        if (t.Length == 0 && required) throw Err(422, "reason_required");
        return t;
    }

    /// <summary>
    /// Reads a role request body as a JSON object. Too large = 413; anything that is not a well-formed object
    /// (malformed, empty, duplicate keys, undecodable string, deeper than DocOpts allows) = 422 invalid_json.
    /// Goes through <see cref="ParseObject"/> so no parse failure can escape as an unhandled exception (500).
    /// </summary>
    async Task<JsonElement> ReadRoleBodyAsync(HttpContext ctx)
    {
        var read = await ReadBodyAsync(ctx);
        if (read.TooLarge) throw Err(413, "body_too_large");
        return ParseObject(read.Bytes) ?? throw Err(422, "invalid_json");
    }

    /// <summary>A JSON integer property. Wrong type, fractional or out of range = false (TryGetInt32 itself throws on non-numbers).</summary>
    static bool TryRoleInt(JsonElement root, string name, out int value)
    {
        value = 0;
        return root.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out value);
    }

    static JsonObject ParseRoleLevels(JsonElement levelsEl)
    {
        if (levelsEl.ValueKind != JsonValueKind.Object)
            throw Err(422, "levels_required");
        var levels = new JsonObject();
        foreach (var p in levelsEl.EnumerateObject())
        {
            // L-2: every non-integer (null, string, bool, object, array, fractional) → 400.
            // Check ValueKind before TryGetInt32 — non-Number kinds throw InvalidOperationException.
            if (p.Value.ValueKind != JsonValueKind.Number || !p.Value.TryGetInt32(out var n))
                throw Err(400, "bad_levels");
            levels[p.Name] = n;
        }
        return levels;
    }

    /// <summary>
    /// H-1 / DEC-483: after name_taken, read the existing stored name (case-insensitive,
    /// built-ins included) and build the refusal. Do not use ex.Detail; do not enable
    /// Include Error Detail. Uses a fresh connection because the request TX is aborted.
    /// </summary>
    async Task ThrowNameTakenAsync(string attemptedName)
    {
        var existing = attemptedName ?? "";
        await using (var c2 = await db.OpenConnectionAsync())
        await using (var cmd = new NpgsqlCommand(
            "SELECT name FROM auth.role WHERE lower(name) = lower($1) LIMIT 1", c2))
        {
            cmd.Parameters.Add(new() { Value = attemptedName ?? "" });
            if (await cmd.ExecuteScalarAsync() is string stored && stored.Length > 0)
                existing = stored;
        }
        throw Err(422, "name_taken", b =>
        {
            b["existing_name"] = existing;
            b["message"] = RoleNameTakenCopy.Format(existing);
        });
    }

    public Task<IResult> ListRolesAsync(HttpContext ctx) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        await EnsureSuperAdmin(who, ScreenLevels.View);
        if (!who.IsSuper) throw Err(403, "forbidden");
        await using var cmd = new NpgsqlCommand(
            "SELECT role_id, kind, name, active, version, holder_count, held_by_me, fixed FROM auth.list_roles()", c, tx);
        await using var r = await cmd.ExecuteReaderAsync();
        var roles = new JsonArray();
        while (await r.ReadAsync())
        {
            roles.Add(new JsonObject
            {
                ["role_id"] = r.GetString(0),
                ["kind"] = r.GetString(1),
                ["name"] = r.GetString(2),
                ["active"] = r.GetBoolean(3),
                ["version"] = r.GetInt32(4),
                ["holder_count"] = r.GetInt64(5),
                ["held_by_me"] = r.GetBoolean(6),
                ["fixed"] = r.GetBoolean(7),
            });
        }
        return Json(200, new JsonObject { ["roles"] = roles });
    });

    public Task<IResult> GetRolePermissionsAsync(HttpContext ctx, string roleId) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        await EnsureSuperAdmin(who, ScreenLevels.View);
        if (string.IsNullOrWhiteSpace(roleId) || roleId.Length > 64) throw Err(404, "not_found");
        var screens = new JsonArray();
        try
        {
            await using (var cmd = new NpgsqlCommand(
                "SELECT screen_key, max_level, self_view, sort, level FROM auth.get_role_permissions($1)", c, tx))
            {
                cmd.Parameters.Add(new() { Value = roleId });
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                {
                    screens.Add(new JsonObject
                    {
                        ["screen_key"] = r.GetString(0),
                        ["max_level"] = (int)r.GetInt16(1),
                        ["self_view"] = r.GetBoolean(2),
                        ["sort"] = r.GetInt32(3),
                        ["level"] = (int)r.GetInt16(4),
                    });
                }
            }
            var holders = new JsonArray();
            await using (var cmd = new NpgsqlCommand(
                "SELECT user_id, display_name, places FROM auth.role_holders($1)", c, tx))
            {
                cmd.Parameters.Add(new() { Value = roleId });
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                {
                    holders.Add(new JsonObject
                    {
                        ["user_id"] = r.GetGuid(0).ToString("D"),
                        ["name"] = r.GetString(1),
                        ["places"] = r.GetString(2),
                    });
                }
            }
            return Json(200, new JsonObject { ["role_id"] = roleId, ["screens"] = screens, ["holders"] = holders });
        }
        catch (PostgresException ex) { MapRoleEx(ex); throw; }
    });

    public Task<IResult> PutRolePermissionsAsync(HttpContext ctx, string roleId) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        await EnsureSuperAdmin(who, ScreenLevels.Edit);
        if (!who.IsSuper) throw Err(403, "forbidden");
        if (string.IsNullOrWhiteSpace(roleId) || roleId.Length > 64) throw Err(404, "not_found");
        var root = await ReadRoleBodyAsync(ctx);
        if (!TryRoleInt(root, "version", out var version))
            throw Err(422, "version_required");
        if (!root.TryGetProperty("reason", out var reasonEl))
            throw Err(422, "reason_required");
        var reason = NormalizeRoleReason(reasonEl, required: true);
        if (!root.TryGetProperty("levels", out var levelsEl))
            throw Err(422, "levels_required");
        var levels = ParseRoleLevels(levelsEl);
        // DEC-720: Edit on Location options is Super Admin and Partner Admin only. Answered here with a named
        // code; the CHECK role_permission_location_options_edit refuses it in the database as well.
        if (roleId != "partner_admin"
            && levels[ScreenLevels.LocationOptions] is { } lo && lo.GetValue<int>() > ScreenLevels.View)
            throw Err(422, "location_options_edit_pa_only");
        // Only Partner Admin and Client Admin look after users; the CHECK role_permission_users_admin_roles agrees.
        if (roleId is not ("partner_admin" or "client_admin")
            && levels[ScreenLevels.Users] is { } us && us.GetValue<int>() > 0)
            throw Err(422, "users_admin_roles_only");
        // More than View on Fees, Dynamic pricing or Terminals is for Partner Admin and Client Admin; the CHECK role_permission_fees_edit_roles agrees.
        if (roleId is not ("partner_admin" or "client_admin"))
            foreach (var key in new[] { ScreenLevels.Fees, ScreenLevels.DynamicPricing, ScreenLevels.Terminals })
                if (levels[key] is { } fl && fl.GetValue<int>() > ScreenLevels.View)
                    throw Err(422, "fees_edit_admin_roles_only");
        try
        {
            await using var cmd = new NpgsqlCommand(
                "SELECT auth.save_role_levels($1, $2, $3::jsonb, $4)", c, tx);
            cmd.Parameters.Add(new() { Value = roleId });
            cmd.Parameters.Add(new() { Value = version });
            cmd.Parameters.Add(new() { Value = levels.ToJsonString(), NpgsqlDbType = NpgsqlDbType.Jsonb });
            cmd.Parameters.Add(new() { Value = reason });
            var next = Convert.ToInt32(await cmd.ExecuteScalarAsync());
            await tx.CommitAsync();
            return Json(200, new JsonObject { ["role_id"] = roleId, ["version"] = next });
        }
        catch (PostgresException ex) { MapRoleEx(ex); throw; }
    });

    public Task<IResult> CreateRoleAsync(HttpContext ctx) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        // DEC-616: audit action "create" at Edit need (2). Schema enum already allows "create".
        await EnsureSuperAdmin(who, ScreenLevels.Edit, "create");
        var root = await ReadRoleBodyAsync(ctx);
        var name = root.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? "" : "";
        var reason = root.TryGetProperty("reason", out var r) ? NormalizeRoleReason(r, required: false) : "";
        try
        {
            await using var cmd = new NpgsqlCommand("SELECT auth.create_custom_role($1, $2)", c, tx);
            cmd.Parameters.Add(new() { Value = name });
            cmd.Parameters.Add(new() { Value = string.IsNullOrEmpty(reason) ? DBNull.Value : reason });
            var id = (string)(await cmd.ExecuteScalarAsync() ?? "");
            await tx.CommitAsync();
            return Json(201, new JsonObject { ["role_id"] = id, ["name"] = name });
        }
        catch (PostgresException ex) when (ex.SqlState == "22023" && ex.MessageText == "name_taken")
        {
            await ThrowNameTakenAsync(name);
            throw;
        }
        catch (PostgresException ex) { MapRoleEx(ex); throw; }
    });

    public Task<IResult> RenameRoleAsync(HttpContext ctx, string roleId) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        await EnsureSuperAdmin(who, ScreenLevels.Edit);
        if (string.IsNullOrWhiteSpace(roleId) || roleId.Length > 64) throw Err(404, "not_found");
        var root = await ReadRoleBodyAsync(ctx);
        if (!TryRoleInt(root, "version", out var version))
            throw Err(422, "version_required");
        var name = root.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? "" : "";
        var reason = root.TryGetProperty("reason", out var r) ? NormalizeRoleReason(r, required: false) : "";
        try
        {
            await using var cmd = new NpgsqlCommand("SELECT auth.rename_role($1, $2, $3, $4)", c, tx);
            cmd.Parameters.Add(new() { Value = roleId });
            cmd.Parameters.Add(new() { Value = name });
            cmd.Parameters.Add(new() { Value = version });
            cmd.Parameters.Add(new() { Value = string.IsNullOrEmpty(reason) ? DBNull.Value : reason });
            var next = Convert.ToInt32(await cmd.ExecuteScalarAsync());
            await tx.CommitAsync();
            return Json(200, new JsonObject { ["role_id"] = roleId, ["version"] = next, ["name"] = name });
        }
        catch (PostgresException ex) when (ex.SqlState == "22023" && ex.MessageText == "name_taken")
        {
            await ThrowNameTakenAsync(name);
            throw;
        }
        catch (PostgresException ex) { MapRoleEx(ex); throw; }
    });

    public Task<IResult> SetRoleActiveAsync(HttpContext ctx, string roleId) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        // Partner/client activate and deactivate both use Delete (EnsureLevelAndLocationsDelete).
        await EnsureSuperAdmin(who, ScreenLevels.Delete);
        if (string.IsNullOrWhiteSpace(roleId) || roleId.Length > 64) throw Err(404, "not_found");
        var root = await ReadRoleBodyAsync(ctx);
        if (!TryRoleInt(root, "version", out var version))
            throw Err(422, "version_required");
        if (!root.TryGetProperty("active", out var actEl) || (actEl.ValueKind is not JsonValueKind.True and not JsonValueKind.False))
            throw Err(422, "active_required");
        var active = actEl.GetBoolean();
        var reason = root.TryGetProperty("reason", out var r)
            ? NormalizeRoleReason(r, required: active)
            : (active ? throw Err(422, "reason_required") : "");
        try
        {
            await using var cmd = new NpgsqlCommand("SELECT auth.set_role_active($1, $2, $3, $4)", c, tx);
            cmd.Parameters.Add(new() { Value = roleId });
            cmd.Parameters.Add(new() { Value = active });
            cmd.Parameters.Add(new() { Value = version });
            cmd.Parameters.Add(new() { Value = reason });
            var next = Convert.ToInt32(await cmd.ExecuteScalarAsync());
            await tx.CommitAsync();
            return Json(200, new JsonObject { ["role_id"] = roleId, ["version"] = next, ["active"] = active });
        }
        catch (PostgresException ex) { MapRoleEx(ex); throw; }
    });

    public Task<IResult> ReleaseCheckAsync(HttpContext ctx) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        // Read-only findings SELECT → view / 1.
        await EnsureSuperAdmin(who, ScreenLevels.View);
        if (!who.IsSuper) throw Err(403, "forbidden");
        try
        {
            await using var cmd = new NpgsqlCommand(
                "SELECT role_id, role_name, rule, detail FROM auth.release_check_findings()", c, tx);
            await using var r = await cmd.ExecuteReaderAsync();
            var findings = new JsonArray();
            while (await r.ReadAsync())
            {
                findings.Add(new JsonObject
                {
                    ["role_id"] = r.GetString(0),
                    ["role_name"] = r.GetString(1),
                    ["rule"] = r.GetString(2),
                    ["detail"] = r.GetString(3),
                });
            }
            return Json(200, new JsonObject { ["findings"] = findings });
        }
        catch (PostgresException ex) { MapRoleEx(ex); throw; }
    });

}
