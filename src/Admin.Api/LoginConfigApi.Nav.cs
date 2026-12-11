using System.Text.Json.Nodes;
using Npgsql;

namespace Admin.Api;

// Navigation and the catalog screen entry point.
// One part of the partial class LoginConfigApi; the class declaration and shared constants are in LoginConfigApi.cs.
public sealed partial class LoginConfigApi
{
    public Task<IResult> NavAsync(HttpContext ctx) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (c.State != System.Data.ConnectionState.Open || tx.Connection is null) throw Err(403, "forbidden");
        var screens = new JsonArray();
        // DEC-499: menu from each person's levels. DEC-496: SA hard bypass (full menu).
        // DEC-502: roles / release_check stay SA-only (not grid rows).
        if (who.IsSuper)
        {
            // REQ-068: list screens + create_* for SA create buttons.
            // DEC-343: create_location_admin removed from /api/nav (shell NAV_DEFS entry already gone; no test asserts the key).
            screens.Add("list_partners");
            screens.Add("list_clients");
            screens.Add("list_locations");
            screens.Add("create_partner");
            screens.Add("create_client");
            screens.Add("create_location");
            screens.Add("config");
            screens.Add("roles");
            screens.Add("release_check");
            // Password expiry for Super, Partner and Client Admins: a Super Admin screen.
            screens.Add("sign_in_rules");
        }
        else if (who.IsPartnerAdmin)
        {
            // REQ-068 / DEC-499: hide list/create/config below the needed level.
            if (who.Grant.Meets(ScreenLevels.Clients, ScreenLevels.View)) screens.Add("list_clients");
            if (who.Grant.Meets(ScreenLevels.Locations, ScreenLevels.View)) screens.Add("list_locations");
            if (who.Grant.Meets(ScreenLevels.MyPartner, ScreenLevels.View)) screens.Add("my_partner");
            if (who.Grant.Meets(ScreenLevels.Clients, ScreenLevels.Edit)) screens.Add("create_client");
            if (who.Grant.Meets(ScreenLevels.Locations, ScreenLevels.Edit)) screens.Add("create_location");
            if (who.Grant.Meets(ScreenLevels.SignInConfig, ScreenLevels.Edit)) screens.Add("config");
        }
        else if (who.IsClientAdmin)
        {
            // DEC-286 / DEC-499: CA views locations + my_client when level ≥ View; no create_* keys.
            if (who.Grant.Meets(ScreenLevels.Locations, ScreenLevels.View)) screens.Add("list_locations");
            if (who.Grant.Meets(ScreenLevels.MyClient, ScreenLevels.View)) screens.Add("my_client");
        }
        else if (who.IsLocationAdmin)
        {
            // DEC-303 / DEC-499: supervisor — assigned locations list only when View.
            if (who.Grant.Meets(ScreenLevels.Locations, ScreenLevels.View)) screens.Add("list_locations");
        }
        // Location Options screen: the shell links it from location detail only with View on location_options.
        if (who.MayReadLocations && who.Grant.Meets(ScreenLevels.LocationOptions, ScreenLevels.View))
            screens.Add("location_options");
        // Fees (with Player tiers) and Dynamic pricing: linked from location detail, each with View on its own row.
        if (who.MayReadLocations && who.Grant.Meets(ScreenLevels.Fees, ScreenLevels.View)) screens.Add("fees");
        if (who.MayReadLocations && who.Grant.Meets(ScreenLevels.DynamicPricing, ScreenLevels.View)) screens.Add("dynamic_pricing");
        // Terminals: linked from location detail with View on its own row.
        if (who.MayReadLocations && who.Grant.Meets(ScreenLevels.Terminals, ScreenLevels.View)) screens.Add("terminals");
        // Users (the list, Create user, Edit user): Super Admin, Partner Admin and Client Admin, each for the roles below their own.
        // View lists them; Edit also offers Create user and Edit user.
        if (who.IsSuper || who.IsPartnerAdmin || who.IsClientAdmin)
        {
            if (who.Grant.Meets(ScreenLevels.Users, ScreenLevels.View)) screens.Add("users");
            if (who.Grant.Meets(ScreenLevels.Users, ScreenLevels.Edit)) screens.Add("users_edit");
        }
        // Master tables (owner request 2026-12-01): every admin role sees the lists; only a Super Admin changes them.
        if (who.MayReadLocations) screens.Add("master_tables");
        // DEC-498 / DEC-499: catalog only when Catalog View (CatalogNav still applies for role class).
        if (CatalogNav.Includes(who.Id.UserId, who.Grant)
            && who.Grant.Meets(ScreenLevels.Catalog, ScreenLevels.View))
            screens.Add("catalog");
        string signedInAs = "";
        await using (var sub = new NpgsqlCommand("SELECT auth.session_subject()", c, tx))
        {
            var value = await sub.ExecuteScalarAsync();
            if (value is string s) signedInAs = s;
        }
        return Json(200, new JsonObject
        {
            ["screens"] = screens,
            ["product_name"] = opt.ProductName,
            ["signed_in_as"] = signedInAs,
            ["role"] = SignedInCopy.Role(who.Grant.Role),
        });
    });

    /// <summary>Catalog stays read-only in this shell. The screen is granted to an admin; the write is not performed.</summary>
    public Task<IResult> CatalogScreenAsync(HttpContext ctx) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (c.State != System.Data.ConnectionState.Open || tx.Connection is null) throw Err(403, "forbidden");
        if (!CatalogNav.Includes(who.Id.UserId, who.Grant)) throw Err(403, "forbidden");
        // DEC-498: Catalog View required.
        await EnsureLevel(who, ScreenLevels.Catalog, ScreenLevels.View);
        return Json(200, new JsonObject { ["screen"] = "catalog", ["write"] = "held" });
    });
}
