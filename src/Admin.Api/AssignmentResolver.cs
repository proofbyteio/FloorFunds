using Catalog.Contracts;
using Npgsql;

namespace Admin.Api;

/// <summary>
/// Reads auth.resolve_grant inside the caller's transaction. The function is SECURITY DEFINER.
/// admin_api is not granted SELECT on auth.app_user. Any error denies. There is no cache.
/// DEC-461: grid levels from auth.role_permission gate OrgCreateEdit / LoginMethodWrite.
/// </summary>
public sealed class DbAdminDirectory : IAdminDirectory
{
    public async Task<AdminGrant> ResolveAsync(AdminIdentity id, NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            "SELECT outcome, role_wire, global_admin, partner_ids, location_ids, perm_version, client_ids FROM auth.resolve_grant($1, $2)",
            connection, transaction);
        cmd.Parameters.Add(new() { Value = id.Issuer });
        cmd.Parameters.Add(new() { Value = id.UserId });
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return AdminGrant.Nothing;
        if (reader.GetString(0) != "grant") return AdminGrant.Nothing;
        var roleWire = reader.GetString(1);
        var global = reader.GetBoolean(2);
        var partners = reader.IsDBNull(3) ? Array.Empty<Guid>() : reader.GetFieldValue<Guid[]>(3);
        var locations = reader.IsDBNull(4) ? Array.Empty<Guid>() : reader.GetFieldValue<Guid[]>(4);
        var version = reader.GetInt64(5);
        var clients = reader.IsDBNull(6) ? Array.Empty<Guid>() : reader.GetFieldValue<Guid[]>(6);
        await reader.CloseAsync();

        // DEC-396: read ≥1, create/edit ≥2, deactivate/activate ≥3.
        // Default DEC-371 seeds keep main's access (PA locations=3, sign_in_config=2).
        var locLevel = await ScreenLevelAsync(connection, transaction, roleWire, "locations", ct);
        var signInLevel = await ScreenLevelAsync(connection, transaction, roleWire, "sign_in_config", ct);
        var orgCreateEdit = locLevel >= 2;
        var loginMethodWrite = signInLevel >= 2;

        if (global && roleWire == "super_admin")
            return new AdminGrant(BuiltInRole.SuperAdmin, true, true, new HashSet<Guid>(), true,
                new HashSet<Guid>(partners), new HashSet<Guid>(locations), version);
        if (roleWire == "partner_admin" && partners.Length > 0)
            return new AdminGrant(BuiltInRole.PartnerAdmin, loginMethodWrite, orgCreateEdit, new HashSet<Guid>(), true,
                new HashSet<Guid>(partners), new HashSet<Guid>(locations), version);
        // DEC-286 / REQ-068: Client Admin — read locations under AssignedClients; no OrgCreateEdit
        // (location POST/PUT are IsAdmin-only). LoginMethodWrite stays closed.
        if (roleWire == "client_admin" && clients.Length > 0)
            return new AdminGrant(BuiltInRole.ClientAdmin, false, false, new HashSet<Guid>(), false,
                PartnerIds: null, LocationIds: new HashSet<Guid>(locations), PermVersion: version,
                ClientIds: new HashSet<Guid>(clients));
        // DEC-303: location-scoped supervisor → LocationAdmin (list/get own locations only).
        if (roleWire == "supervisor" && locations.Length > 0)
            return new AdminGrant(BuiltInRole.LocationAdmin, false, false, new HashSet<Guid>(), false,
                PartnerIds: null, LocationIds: new HashSet<Guid>(locations), PermVersion: version,
                ClientIds: null);
        return AdminGrant.Nothing;
    }

    static async Task<int> ScreenLevelAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string roleWire, string screen, CancellationToken ct)
    {
        // SA: role_level returns screen max; helper allows global actors any wire.
        await using var cmd = new NpgsqlCommand(
            "SELECT auth.screen_level_for_wire($1, $2)", connection, transaction);
        cmd.Parameters.Add(new() { Value = roleWire });
        cmd.Parameters.Add(new() { Value = screen });
        var scalar = await cmd.ExecuteScalarAsync(ct);
        return scalar is null or DBNull ? 0 : Convert.ToInt32(scalar);
    }
}

/// <summary>
/// Builds a catalog principal from a resolved grant. A grant with more than one partner is not folded
/// into the single partner id CatalogPrincipal can hold. Callers that need the union use AdminGrant.AssignedPartners.
/// </summary>
public static class AssignmentPrincipal
{
    public static CatalogPrincipal? TryFromGrant(Guid userId, AdminGrant grant)
    {
        if (grant.Role == BuiltInRole.SuperAdmin)
            return CatalogPrincipalFactory.Management(userId, CatalogRole.SuperAdmin, null);
        if (grant.Role == BuiltInRole.PartnerAdmin && grant.AssignedPartners.Count == 1)
            return CatalogPrincipalFactory.Management(userId, CatalogRole.PartnerAdmin, grant.AssignedPartners.First());
        // CatalogPrincipal has no client id slot; CA is not a catalog reader via this fold.
        if (grant.Role == BuiltInRole.ClientAdmin && grant.AssignedClients.Count == 1)
            return CatalogPrincipalFactory.Management(userId, CatalogRole.ClientAdmin, null);
        return null;
    }
}
