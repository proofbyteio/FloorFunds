using System.Text.Json.Nodes;
using Npgsql;

namespace Admin.Api;

// Shared list and paging helpers: query parsing, ILIKE escaping, scoped counts, name lookups.
// One part of the partial class LoginConfigApi; the class declaration and shared constants are in LoginConfigApi.cs.
public sealed partial class LoginConfigApi
{
    // ---------- REQ-068 list helpers + activate/deactivate ----------

    sealed record ListQuery(string? Q, string Status, string Sort, bool DirDesc, int Page);

    /// <summary>Escape \ % _ for ILIKE … ESCAPE '\' (SA L-7 / PO F-16).</summary>
    static string? EscapeIlike(string? q)
    {
        if (q is null) return null;
        return q.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);
    }


    static ListQuery ParseListQuery(HttpContext ctx, string[] allowedSort)
    {
        // SA L-7 / PO F-16: bound q length; escape ILIKE wildcards at call sites via EscapeIlike.
        var qRaw = (ctx.Request.Query["q"].ToString() ?? "").Trim();
        if (qRaw.Length > 100) throw Err(400, "invalid_q");
        string? q = qRaw.Length == 0 ? null : qRaw;
        var statusRaw = (ctx.Request.Query["status"].ToString() ?? "").Trim().ToLowerInvariant();
        var status = statusRaw switch
        {
            "" or "active" => "active",
            "inactive" => "inactive",
            _ => throw Err(400, "invalid_status"),
        };
        var sortRaw = (ctx.Request.Query["sort"].ToString() ?? "").Trim().ToLowerInvariant();
        var sort = string.IsNullOrEmpty(sortRaw) ? "name"
            : allowedSort.Contains(sortRaw, StringComparer.Ordinal) ? sortRaw : throw Err(400, "invalid_sort");
        var dirRaw = (ctx.Request.Query["dir"].ToString() ?? "").Trim().ToLowerInvariant();
        var dirDesc = dirRaw switch
        {
            "" or "asc" => false,
            "desc" => true,
            _ => throw Err(400, "invalid_dir"),
        };
        var pageRaw = (ctx.Request.Query["page"].ToString() ?? "").Trim();
        var page = 1;
        if (pageRaw.Length > 0)
        {
            if (!int.TryParse(pageRaw, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out page)
                || page < 1 || page > 100000)
                throw Err(400, "invalid_page");
        }
        return new ListQuery(q, status, sort, dirDesc, page);
    }

    static JsonObject ListPage(JsonArray items, long total, int page) => new()
    {
        ["items"] = items,
        ["total"] = total,
        ["page"] = page,
        ["page_size"] = 10,
    };

    static async Task<string?> PartnerNameAsync(NpgsqlConnection c, NpgsqlTransaction tx, Guid partnerId)
    {
        await using var cmd = new NpgsqlCommand("SELECT name FROM auth.partner WHERE partner_id = $1", c, tx);
        cmd.Parameters.Add(new() { Value = partnerId });
        return await cmd.ExecuteScalarAsync() as string;
    }

    static async Task<string?> ClientNameAsync(NpgsqlConnection c, NpgsqlTransaction tx, Guid clientId)
    {
        await using var cmd = new NpgsqlCommand("SELECT name FROM auth.client WHERE client_id = $1", c, tx);
        cmd.Parameters.Add(new() { Value = clientId });
        return await cmd.ExecuteScalarAsync() as string;
    }

    static async Task<long> CountScopedPartnersAsync(NpgsqlConnection c, NpgsqlTransaction tx, Caller who, ListQuery q)
    {
        await using var cmd = new NpgsqlCommand(
            """
            SELECT count(*)::bigint FROM auth.partner
             WHERE status = $1
               AND ($2::text IS NULL OR name ILIKE '%' || $2 || '%' ESCAPE E'\\')
               AND ($3::uuid[] IS NULL OR partner_id = ANY($3))
            """, c, tx);
        cmd.Parameters.Add(new() { Value = q.Status });
        cmd.Parameters.Add(new() { Value = (object?)EscapeIlike(q.Q) ?? DBNull.Value });
        cmd.Parameters.Add(new() { Value = who.IsPartnerAdmin ? who.Grant.AssignedPartners.ToArray() : (object)DBNull.Value });
        var v = await cmd.ExecuteScalarAsync();
        return v is long l ? l : 0;
    }

    static async Task<long> CountScopedClientsAsync(
        NpgsqlConnection c, NpgsqlTransaction tx, Caller who, ListQuery q, Guid? onlyPartner)
    {
        await using var cmd = new NpgsqlCommand(
            """
            SELECT count(*)::bigint
              FROM auth.client c
             WHERE c.status = $1
               AND ($2::text IS NULL OR c.name ILIKE '%' || $2 || '%' ESCAPE E'\\')
               AND ($3::uuid IS NULL OR c.partner_id = $3)
               AND ($4::uuid[] IS NULL OR c.partner_id = ANY($4))
               AND ($5::uuid[] IS NULL OR c.client_id = ANY($5))
            """, c, tx);
        cmd.Parameters.Add(new() { Value = q.Status });
        cmd.Parameters.Add(new() { Value = (object?)EscapeIlike(q.Q) ?? DBNull.Value });
        cmd.Parameters.Add(new() { Value = (object?)onlyPartner ?? DBNull.Value });
        cmd.Parameters.Add(new() { Value = who.IsPartnerAdmin ? who.Grant.AssignedPartners.ToArray() : (object)DBNull.Value });
        cmd.Parameters.Add(new() { Value = who.IsClientAdmin ? who.Grant.AssignedClients.ToArray() : (object)DBNull.Value });
        var v = await cmd.ExecuteScalarAsync();
        return v is long l ? l : 0;
    }

    static async Task<long> CountScopedLocationsAsync(NpgsqlConnection c, NpgsqlTransaction tx, Caller who, ListQuery q)
    {
        await using var cmd = new NpgsqlCommand(
            """
            SELECT count(*)::bigint
              FROM auth.location l
             WHERE l.status = $1
               AND ($2::text IS NULL OR l.name ILIKE '%' || $2 || '%' ESCAPE E'\\')
               AND ($3::uuid[] IS NULL OR l.partner_id = ANY($3))
               AND ($4::uuid[] IS NULL OR l.client_id = ANY($4))
               AND ($5::uuid[] IS NULL OR l.location_id = ANY($5))
            """, c, tx);
        cmd.Parameters.Add(new() { Value = q.Status });
        cmd.Parameters.Add(new() { Value = (object?)EscapeIlike(q.Q) ?? DBNull.Value });
        cmd.Parameters.Add(new() { Value = who.IsPartnerAdmin ? who.Grant.AssignedPartners.ToArray() : (object)DBNull.Value });
        cmd.Parameters.Add(new() { Value = who.IsClientAdmin ? who.Grant.AssignedClients.ToArray() : (object)DBNull.Value });
        cmd.Parameters.Add(new() { Value = who.IsLocationAdmin ? who.Grant.AssignedLocations.ToArray() : (object)DBNull.Value });
        var v = await cmd.ExecuteScalarAsync();
        return v is long l ? l : 0;
    }
}
