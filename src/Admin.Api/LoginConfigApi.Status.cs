using System.Text.Json.Nodes;
using Npgsql;

namespace Admin.Api;

// Activate and deactivate (with cascade previews) for partners, clients and locations.
// One part of the partial class LoginConfigApi; the class declaration and shared constants are in LoginConfigApi.cs.
public sealed partial class LoginConfigApi
{
    static void MapOrgStatusEx(PostgresException ex)
    {
        if (ex.MessageText is "partner_inactive" or "client_inactive")
            throw Err(409, "ancestor_inactive", b => b["ancestor"] = ex.MessageText.Replace("_inactive", "", StringComparison.Ordinal));
        if (ex.MessageText is "org_inactive_readonly")
            throw Err(409, "org_inactive");
        if (ex.MessageText is "partner_not_found" or "client_not_found" or "location_not_found")
            throw Err(404, "not_found");
        if (ex.MessageText is "forbidden" && ex.SqlState == PostgresErrorCodes.InsufficientPrivilege)
            throw Err(403, "forbidden");
        if (ex.SqlState == PostgresErrorCodes.InsufficientPrivilege)
            throw Err(403, "forbidden");
        throw ex;
    }

    public Task<IResult> DeactivatePartnerAsync(HttpContext ctx, string id) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (!who.IsSuper) throw Err(403, "forbidden");
        // DEC-494 / DEC-489: partners Delete + locations Delete (SA bypasses).
        await EnsureLevelAndLocationsDelete(who, ScreenLevels.Partners);
        if (ParseId(id) is not { } partnerId || partnerId == Guid.Empty) throw Err(404, "not_found");
        await using var cmd = new NpgsqlCommand(
            "SELECT clients_cascaded, locations_cascaded FROM auth.deactivate_partner($1)", c, tx);
        cmd.Parameters.Add(new() { Value = partnerId });
        try
        {
            await using var r = await cmd.ExecuteReaderAsync();
            if (!await r.ReadAsync()) throw Err(404, "not_found");
            var clients = r.GetInt32(0);
            var locations = r.GetInt32(1);
            await r.DisposeAsync();
            await tx.CommitAsync();
            return Json(200, new JsonObject { ["clients_cascaded"] = clients, ["locations_cascaded"] = locations });
        }
        catch (PostgresException ex) { MapOrgStatusEx(ex); throw; }
    });

    public Task<IResult> ActivatePartnerAsync(HttpContext ctx, string id) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (!who.IsSuper) throw Err(403, "forbidden");
        // DEC-353 / DEC-489: Activate = Delete level; DEC-494 also needs Locations Delete.
        await EnsureLevelAndLocationsDelete(who, ScreenLevels.Partners);
        if (ParseId(id) is not { } partnerId || partnerId == Guid.Empty) throw Err(404, "not_found");
        await using var cmd = new NpgsqlCommand("SELECT auth.activate_partner($1)", c, tx);
        cmd.Parameters.Add(new() { Value = partnerId });
        try
        {
            await cmd.ExecuteNonQueryAsync();
            await tx.CommitAsync();
            return Json(200, new JsonObject { ["ok"] = true });
        }
        catch (PostgresException ex) { MapOrgStatusEx(ex); throw; }
    });

    public Task<IResult> DeactivateClientAsync(HttpContext ctx, string id) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (!who.IsAdmin) throw Err(403, "forbidden");
        // DEC-494: clients Delete + locations Delete.
        await EnsureLevelAndLocationsDelete(who, ScreenLevels.Clients);
        if (ParseId(id) is not { } clientId || clientId == Guid.Empty) throw Err(404, "not_found");
        var existing = await LoadClientAsync(c, tx, clientId) ?? throw Err(404, "not_found");
        if (who.IsPartnerAdmin && !who.Grant.AssignedPartners.Contains(existing.PartnerId))
            throw Err(404, "not_found");
        await using var cmd = new NpgsqlCommand(
            "SELECT locations_cascaded FROM auth.deactivate_client($1)", c, tx);
        cmd.Parameters.Add(new() { Value = clientId });
        try
        {
            await using var r = await cmd.ExecuteReaderAsync();
            if (!await r.ReadAsync()) throw Err(404, "not_found");
            var locations = r.GetInt32(0);
            await r.DisposeAsync();
            await tx.CommitAsync();
            return Json(200, new JsonObject { ["locations_cascaded"] = locations });
        }
        catch (PostgresException ex) { MapOrgStatusEx(ex); throw; }
    });

    public Task<IResult> ActivateClientAsync(HttpContext ctx, string id) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (!who.IsAdmin) throw Err(403, "forbidden");
        // DEC-353 / DEC-494: Activate = Delete; also Locations Delete.
        await EnsureLevelAndLocationsDelete(who, ScreenLevels.Clients);
        if (ParseId(id) is not { } clientId || clientId == Guid.Empty) throw Err(404, "not_found");
        var existing = await LoadClientAsync(c, tx, clientId) ?? throw Err(404, "not_found");
        if (who.IsPartnerAdmin && !who.Grant.AssignedPartners.Contains(existing.PartnerId))
            throw Err(404, "not_found");
        await using var cmd = new NpgsqlCommand("SELECT auth.activate_client($1)", c, tx);
        cmd.Parameters.Add(new() { Value = clientId });
        try
        {
            await cmd.ExecuteNonQueryAsync();
            await tx.CommitAsync();
            return Json(200, new JsonObject { ["ok"] = true });
        }
        catch (PostgresException ex) { MapOrgStatusEx(ex); throw; }
    });

    public Task<IResult> DeactivateLocationAsync(HttpContext ctx, string id) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        // REQ-068: location status SA/PA only (not CA), own scope for PA.
        // DEC-489: locations Delete. DEC-455: CA cannot deactivate (blocked by !IsAdmin).
        if (!who.IsAdmin) throw Err(403, "forbidden");
        await EnsureLevel(who, ScreenLevels.Locations, ScreenLevels.Delete);
        if (ParseId(id) is not { } loc || loc == Guid.Empty) throw Err(404, "not_found");
        var existing = await LoadOrgLocationAsync(c, tx, loc) ?? throw Err(404, "not_found");
        if (who.IsPartnerAdmin && !who.Grant.AssignedPartners.Contains(existing.PartnerId))
            throw Err(404, "not_found");
        await using var cmd = new NpgsqlCommand("SELECT auth.deactivate_location($1)", c, tx);
        cmd.Parameters.Add(new() { Value = loc });
        try
        {
            await cmd.ExecuteNonQueryAsync();
            await tx.CommitAsync();
            return Json(200, new JsonObject { ["ok"] = true });
        }
        catch (PostgresException ex) { MapOrgStatusEx(ex); throw; }
    });

    public Task<IResult> ActivateLocationAsync(HttpContext ctx, string id) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (!who.IsAdmin) throw Err(403, "forbidden");
        // DEC-353 / DEC-489: Activate = Delete on locations.
        await EnsureLevel(who, ScreenLevels.Locations, ScreenLevels.Delete);
        if (ParseId(id) is not { } loc || loc == Guid.Empty) throw Err(404, "not_found");
        var existing = await LoadOrgLocationAsync(c, tx, loc) ?? throw Err(404, "not_found");
        if (who.IsPartnerAdmin && !who.Grant.AssignedPartners.Contains(existing.PartnerId))
            throw Err(404, "not_found");
        await using var cmd = new NpgsqlCommand("SELECT auth.activate_location($1)", c, tx);
        cmd.Parameters.Add(new() { Value = loc });
        try
        {
            await cmd.ExecuteNonQueryAsync();
            await tx.CommitAsync();
            return Json(200, new JsonObject { ["ok"] = true });
        }
        catch (PostgresException ex) { MapOrgStatusEx(ex); throw; }
    });

    public Task<IResult> DeactivatePartnerPreviewAsync(HttpContext ctx, string id) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (!who.IsSuper) throw Err(403, "forbidden");
        // DEC-505: partners Delete + locations Delete (match deactivate).
        await EnsureLevelAndLocationsDelete(who, ScreenLevels.Partners);
        if (ParseId(id) is not { } partnerId || partnerId == Guid.Empty) throw Err(404, "not_found");
        await using var cmd = new NpgsqlCommand(
            """
            SELECT p.name,
                   (SELECT count(*)::int FROM auth.client c WHERE c.partner_id = p.partner_id AND c.status = 'active'),
                   (SELECT count(*)::int FROM auth.location l WHERE l.partner_id = p.partner_id AND l.status = 'active')
              FROM auth.partner p WHERE p.partner_id = $1
            """, c, tx);
        cmd.Parameters.Add(new() { Value = partnerId });
        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync()) throw Err(404, "not_found");
        return Json(200, new JsonObject
        {
            ["name"] = r.GetString(0),
            ["active_clients"] = r.GetInt32(1),
            ["active_locations"] = r.GetInt32(2),
        });
    });

    public Task<IResult> DeactivateClientPreviewAsync(HttpContext ctx, string id) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (!who.IsAdmin) throw Err(403, "forbidden");
        // DEC-505: clients Delete + locations Delete (match deactivate).
        await EnsureLevelAndLocationsDelete(who, ScreenLevels.Clients);
        if (ParseId(id) is not { } clientId || clientId == Guid.Empty) throw Err(404, "not_found");
        var existing = await LoadClientAsync(c, tx, clientId) ?? throw Err(404, "not_found");
        if (who.IsPartnerAdmin && !who.Grant.AssignedPartners.Contains(existing.PartnerId))
            throw Err(404, "not_found");
        await using var cmd = new NpgsqlCommand(
            """
            SELECT c.name,
                   (SELECT count(*)::int FROM auth.location l WHERE l.client_id = c.client_id AND l.status = 'active')
              FROM auth.client c WHERE c.client_id = $1
            """, c, tx);
        cmd.Parameters.Add(new() { Value = clientId });
        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync()) throw Err(404, "not_found");
        return Json(200, new JsonObject
        {
            ["name"] = r.GetString(0),
            ["active_locations"] = r.GetInt32(1),
        });
    });

    public Task<IResult> DeactivateLocationPreviewAsync(HttpContext ctx, string id) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (!who.IsAdmin) throw Err(403, "forbidden");
        // DEC-505: locations Delete only.
        await EnsureLevel(who, ScreenLevels.Locations, ScreenLevels.Delete);
        if (ParseId(id) is not { } loc || loc == Guid.Empty) throw Err(404, "not_found");
        var existing = await LoadOrgLocationAsync(c, tx, loc) ?? throw Err(404, "not_found");
        if (who.IsPartnerAdmin && !who.Grant.AssignedPartners.Contains(existing.PartnerId))
            throw Err(404, "not_found");
        return Json(200, new JsonObject { ["name"] = existing.Name });
    });
}
