using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Npgsql;

namespace Admin.Api;

/// <summary>A caller after step 1 (authn) and the server-side role lookup. Nothing here comes from request data.</summary>
public sealed record Caller(AdminIdentity Id, AdminGrant Grant, string RequestId, string SessionToken)
{
    public bool IsSuper => Grant.Role == BuiltInRole.SuperAdmin;
    public bool IsPartnerAdmin => Grant.Role == BuiltInRole.PartnerAdmin;
    public bool IsClientAdmin => Grant.Role == BuiltInRole.ClientAdmin;
    public bool IsLocationAdmin => Grant.Role == BuiltInRole.LocationAdmin;
    /// <summary>Super Admin or Partner Admin. Client Admin is not included (no partner/client write).</summary>
    public bool IsAdmin => IsSuper || IsPartnerAdmin;
    /// <summary>May list/get org partners/clients and lookups (SA, PA, CA, LA). Supervisors use MayReadLocations for lookups only (DEC-551/556).</summary>
    public bool MayManageLocations => IsAdmin || IsClientAdmin;
    /// <summary>May list/get locations (SA, PA, CA, or Location Admin under AssignedLocations).</summary>
    public bool MayReadLocations => IsAdmin || IsClientAdmin || IsLocationAdmin;
}

sealed record LlcRow(Guid LocationId, Guid PartnerId, string Slug, string Name, string ProviderKind, string DisplayName, Guid[] Tenants,
    bool AllowDbFallback, bool MfaRequired, long RowVersion,
    Guid CreatedBy, DateTime CreatedAt, Guid UpdatedBy, DateTime UpdatedAt)
{
    public CurrentConfig Current => new(ProviderKind, Tenants, AllowDbFallback, MfaRequired);
    public JsonObject State => AuditOutbox.State(ProviderKind, Tenants, AllowDbFallback, MfaRequired);
}

/// <summary>
/// S2a location login config endpoints (spec §3), check order §4. Trust boundary: app.resolved_global_admin,
/// app.resolved_partner_ids, and app.resolved_location_ids are set only by <see cref="SetScopeAsync"/>, transaction-local
/// (set_config(..., true)), from the resolved grant, never from the body, headers, query, path, or token admin_type.
/// All SQL is parameterised.
/// </summary>
public sealed partial class LoginConfigApi(AdminApiOptions opt, NpgsqlDataSource db, SessionIssuer tokens, IAdminDirectory directory,
    AuditOutbox outbox, ILogger<LoginConfigApi> log, TimeProvider clock)
{
    // The class is split across LoginConfigApi.*.cs by feature: Plumbing, SignInConfig, Locations, Lookups, Partners, Nav, Clients, Lists, Status, Roles.
    // This file keeps the primary constructor, the Caller and LlcRow records and the shared constants.
    const int MaxBody = 64 * 1024;
    static readonly Regex IfMatchRe = new(@"^""([1-9][0-9]{0,17})""\z", RegexOptions.CultureInvariant);
    static readonly JsonDocumentOptions DocOpts = new() { MaxDepth = 16 };
}

