using Catalog.Contracts;
using Npgsql;

namespace Admin.Api;

/// <summary>
/// Reads auth.resolve_grant inside the caller's transaction. The function is SECURITY DEFINER.
/// admin_api is not granted SELECT on auth.app_user. Any error denies. There is no cache.
/// DEC-461 / DEC-489: grid levels from auth.role_permission gate OrgCreateEdit / LoginMethodWrite
/// and every screen action for Partner Admin, Client Admin, and Supervisor.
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

        // DEC-501: custom roles and Accounting/Auditor/Cashier/Support stay Nothing (no access).
        if (global && roleWire == "super_admin")
        {
            // DEC-496: SA hard bypass — levels unused; keep OrgCreateEdit/LoginMethodWrite true.
            return new AdminGrant(BuiltInRole.SuperAdmin, true, true, new HashSet<Guid>(), true,
                new HashSet<Guid>(partners), new HashSet<Guid>(locations), version);
        }

        if (roleWire == "partner_admin" && partners.Length > 0)
        {
            var levels = await LoadLevelsAsync(connection, transaction, roleWire, ct);
            var orgCreateEdit = Level(levels, ScreenLevels.Locations) >= ScreenLevels.Edit;
            var loginMethodWrite = Level(levels, ScreenLevels.SignInConfig) >= ScreenLevels.Edit;
            return new AdminGrant(BuiltInRole.PartnerAdmin, loginMethodWrite, orgCreateEdit, new HashSet<Guid>(), true,
                new HashSet<Guid>(partners), new HashSet<Guid>(locations), version, ScreenLevels: levels);
        }

        // DEC-492: CA and supervisor levels replace fixed false flags (DEC-452/455 still applied in handlers).
        if (roleWire == "client_admin" && clients.Length > 0)
        {
            var levels = await LoadLevelsAsync(connection, transaction, roleWire, ct);
            var orgCreateEdit = Level(levels, ScreenLevels.Locations) >= ScreenLevels.Edit;
            var loginMethodWrite = Level(levels, ScreenLevels.SignInConfig) >= ScreenLevels.Edit;
            return new AdminGrant(BuiltInRole.ClientAdmin, loginMethodWrite, orgCreateEdit, new HashSet<Guid>(), false,
                PartnerIds: null, LocationIds: new HashSet<Guid>(locations), PermVersion: version,
                ClientIds: new HashSet<Guid>(clients), ScreenLevels: levels);
        }

        // DEC-539: LoadLevels → screen_level_for_wire hold-checks the actor (no SA any-role shortcut).
        if (roleWire == "supervisor" && locations.Length > 0)
        {
            var levels = await LoadLevelsAsync(connection, transaction, roleWire, ct);
            var orgCreateEdit = Level(levels, ScreenLevels.Locations) >= ScreenLevels.Edit;
            var loginMethodWrite = Level(levels, ScreenLevels.SignInConfig) >= ScreenLevels.Edit;
            return new AdminGrant(BuiltInRole.LocationAdmin, loginMethodWrite, orgCreateEdit, new HashSet<Guid>(), false,
                PartnerIds: null, LocationIds: new HashSet<Guid>(locations), PermVersion: version,
                ClientIds: null, ScreenLevels: levels);
        }

        return AdminGrant.Nothing;
    }

    static int Level(IReadOnlyDictionary<string, int> levels, string screen) =>
        levels.TryGetValue(screen, out var n) ? n : 0;

    /// <summary>
    /// The caller's level on every screen, in ONE statement (one database round trip; it was one per screen, eight in all).
    /// auth.screen_level_for_wire is called once per screen exactly as before, so its hold-check still runs for each and still
    /// raises 'forbidden' (42501) if the actor does not hold the role, which the caller turns into a 403. The screen keys are our own
    /// constants (ScreenLevels.All), passed as one text[] parameter.
    /// </summary>
    static async Task<Dictionary<string, int>> LoadLevelsAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string roleWire, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            "SELECT t.screen, auth.screen_level_for_wire($1, t.screen) FROM unnest($2::text[]) AS t(screen)",
            connection, transaction);
        cmd.Parameters.Add(new() { Value = roleWire });
        cmd.Parameters.Add(new() { Value = ScreenLevels.All });
        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            map[reader.GetString(0)] = reader.IsDBNull(1) ? 0 : Convert.ToInt32(reader.GetValue(1));
        return map;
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
