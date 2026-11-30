using System.Text.Json.Nodes;
using Npgsql;

namespace Admin.Api;

// Reference data: partners picker, countries, regions, time zones, postal rules, and the existence checks the forms use.
// One part of the partial class LoginConfigApi; the class declaration and shared constants are in LoginConfigApi.cs.
public sealed partial class LoginConfigApi
{
    /// <summary>
    /// Partners that already exist, filtered by the resolved grant. PQ-284 reversible default:
    /// the shell offers this list and does not accept a typed partner id.
    /// </summary>
    public Task<IResult> PartnersAsync(HttpContext ctx) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (!who.MayManageLocations) throw Err(403, "forbidden");
        await using var cmd = new NpgsqlCommand("SELECT partner_id FROM auth.list_existing_partners()", c, tx);
        var ids = new JsonArray();
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync()) ids.Add(r.GetGuid(0).ToString());
        return Json(200, new JsonObject { ["partners"] = ids });
    });

    /// <summary>FFP shared lookups (DEC-258/260): active countries for address dropdowns.</summary>
    public Task<IResult> LookupCountriesAsync(HttpContext ctx) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        // DEC-551 / DEC-556 / DEC-557: Supervisor (Location Admin) may read lookups.
        if (!who.MayReadLocations) throw Err(403, "forbidden");
        await using var cmd = new NpgsqlCommand(
            "SELECT iso_code, name FROM auth.countries WHERE active ORDER BY name", c, tx);
        var rows = new JsonArray();
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            var code = r.GetString(0).Trim();
            rows.Add(new JsonObject { ["code"] = code, ["label"] = r.GetString(1) + " (" + code + ")" });
        }
        return Json(200, new JsonObject { ["countries"] = rows });
    });

    /// <summary>Regions for a country ISO code (?country=US|CA).</summary>
    public Task<IResult> LookupRegionsAsync(HttpContext ctx) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (!who.MayReadLocations) throw Err(403, "forbidden");
        var country = (ctx.Request.Query["country"].ToString() ?? "").Trim().ToUpperInvariant();
        if (country.Length != 2) throw Validation([new("country", "required")]);
        await using var cmd = new NpgsqlCommand(
            "SELECT iso_3166_2, name FROM auth.regions WHERE country_iso = $1 ORDER BY name", c, tx);
        cmd.Parameters.Add(new() { Value = country });
        var rows = new JsonArray();
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
            rows.Add(new JsonObject { ["code"] = r.GetString(0), ["label"] = r.GetString(1) + " (" + r.GetString(0) + ")" });
        return Json(200, new JsonObject { ["country"] = country, ["regions"] = rows });
    });

    /// <summary>IANA time zones for a country (?country=US|CA).</summary>
    public Task<IResult> LookupTimeZonesAsync(HttpContext ctx) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (!who.MayReadLocations) throw Err(403, "forbidden");
        var country = (ctx.Request.Query["country"].ToString() ?? "").Trim().ToUpperInvariant();
        if (country.Length != 2) throw Validation([new("country", "required")]);
        await using var cmd = new NpgsqlCommand(
            "SELECT iana_name, label FROM auth.time_zones WHERE country_iso = $1 ORDER BY label", c, tx);
        cmd.Parameters.Add(new() { Value = country });
        var rows = new JsonArray();
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
            rows.Add(new JsonObject { ["value"] = r.GetString(0), ["label"] = r.GetString(1) + " (" + r.GetString(0) + ")" });
        return Json(200, new JsonObject { ["country"] = country, ["time_zones"] = rows });
    });

    /// <summary>Postal-rule metadata for a country (?country=US|CA).</summary>
    public Task<IResult> LookupPostalRuleAsync(HttpContext ctx) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (!who.MayReadLocations) throw Err(403, "forbidden");
        var country = (ctx.Request.Query["country"].ToString() ?? "").Trim().ToUpperInvariant();
        if (country.Length != 2) throw Validation([new("country", "required")]);
        await using var cmd = new NpgsqlCommand(
            "SELECT pattern, max_length, normalize FROM auth.postal_rules WHERE country_iso = $1", c, tx);
        cmd.Parameters.Add(new() { Value = country });
        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync()) throw Err(404, "not_found");
        return Json(200, new JsonObject
        {
            ["country"] = country,
            ["pattern"] = r.GetString(0),
            ["max_length"] = r.GetInt32(1),
            ["normalize"] = r.GetString(2),
        });
    });

    static async Task<bool> CountryActive(NpgsqlConnection c, NpgsqlTransaction tx, string country)
    {
        await using var cmd = new NpgsqlCommand("SELECT 1 FROM auth.countries WHERE iso_code = $1 AND active LIMIT 1", c, tx);
        cmd.Parameters.Add(new() { Value = country });
        await using var r = await cmd.ExecuteReaderAsync();
        return await r.ReadAsync();
    }

    static async Task<bool> RegionExists(NpgsqlConnection c, NpgsqlTransaction tx, string country, string region)
    {
        await using var cmd = new NpgsqlCommand(
            "SELECT 1 FROM auth.regions WHERE country_iso = $1 AND iso_3166_2 = $2 LIMIT 1", c, tx);
        cmd.Parameters.Add(new() { Value = country });
        cmd.Parameters.Add(new() { Value = region });
        await using var r = await cmd.ExecuteReaderAsync();
        return await r.ReadAsync();
    }

    static async Task<bool> TimeZoneExists(NpgsqlConnection c, NpgsqlTransaction tx, string country, string iana)
    {
        await using var cmd = new NpgsqlCommand(
            "SELECT 1 FROM auth.time_zones WHERE country_iso = $1 AND iana_name = $2 LIMIT 1", c, tx);
        cmd.Parameters.Add(new() { Value = country });
        cmd.Parameters.Add(new() { Value = iana });
        await using var r = await cmd.ExecuteReaderAsync();
        return await r.ReadAsync();
    }

    static async Task<(string Pattern, int MaxLength, string Normalize)?> PostalRule(
        NpgsqlConnection c, NpgsqlTransaction tx, string country)
    {
        await using var cmd = new NpgsqlCommand(
            "SELECT pattern, max_length, normalize FROM auth.postal_rules WHERE country_iso = $1", c, tx);
        cmd.Parameters.Add(new() { Value = country });
        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync()) return null;
        return (r.GetString(0), r.GetInt32(1), r.GetString(2));
    }
}
