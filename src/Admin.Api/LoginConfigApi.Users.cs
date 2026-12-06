using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using NpgsqlTypes;

namespace Admin.Api;

// The Users screen (database sign-in, stage 4).
//   GET  /api/users                       the users the caller looks after; filters client_id, location_id, role, status.
//   GET  /api/users/{id}                  one user, for the Edit user page.
//   PUT  /api/users/{id}                  first name, last name, email and, for a location user, the locations.
//   POST /api/users/{id}/deactivate       cannot sign in; still listed; can be activated again.
//   POST /api/users/{id}/activate
//   POST /api/users/{id}/delete           cannot sign in and is never listed again. Nothing is hard-deleted.
//   POST /api/users/{id}/reset-password   a new temporary password for a database user, shown once.
// Screen key users in Roles & permissions: View for the two reads, Edit for PUT and reset-password (and
// for creating a user), Delete for deactivate, activate and delete.
// Super Admins, Partner Admins and Client Admins, each for the users below their own level. The database
// functions decide who may see and change whom; this file only gives the refusals their HTTP shape.
// One part of the partial class LoginConfigApi; creating a user is in LoginConfigApi.SignInRules.cs.
public sealed partial class LoginConfigApi
{
    static bool MayManageUsers(Caller who) => who.IsSuper || who.IsPartnerAdmin || who.IsClientAdmin;

    static Guid UserIdOr404(string id) => Guid.TryParseExact(id, "D", out var g) && g != Guid.Empty ? g : throw Err(404, "not_found");

    /// <summary>Runs one of the user functions and gives its refusals their HTTP shape. Null when it returned NULL.</summary>
    static async Task<JsonNode?> UserCallAsync(NpgsqlCommand cmd, NpgsqlTransaction tx)
    {
        try { return await cmd.ExecuteScalarAsync() is string json ? JsonNode.Parse(json) : null; }
        catch (PostgresException e) when (e.SqlState == "42501")
        {
            await tx.RollbackAsync();
            throw Err(403, "forbidden");
        }
        catch (PostgresException e) when (e.SqlState is "22023" or "23505")
        {
            await tx.RollbackAsync();
            if (e.MessageText == "user_not_found") throw Err(404, "not_found");
            if (e.MessageText == "not_a_database_user") throw Err(409, "not_a_database_user");
            var (field, message) = e.MessageText switch
            {
                "bad_first_name" => ("first_name", "Enter a first name of up to 50 characters."),
                "bad_last_name" => ("last_name", "Enter a last name of up to 50 characters."),
                "bad_email" => ("email", "Enter an email address, like name@example.com."),
                "email_taken" => ("email", "That Microsoft account already has a user."),
                "location_required" => ("location_ids", "Select at least one location."),
                "location_not_available" => ("location_ids", "Select active locations of this user's client."),
                "mixed_sign_in_methods" => ("location_ids", "Choose locations that sign in the same way this user does."),
                _ => ("first_name", "The user could not be changed."),
            };
            throw Validation([new(field, message)]);
        }
    }

    public Task<IResult> ListUsersAsync(HttpContext ctx) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (!MayManageUsers(who)) throw Err(403, "forbidden");
        await EnsureLevel(who, ScreenLevels.Users, ScreenLevels.View);
        var q = ctx.Request.Query;
        Guid? Id(string key) => q[key].ToString() is { Length: > 0 } t ? (Guid.TryParseExact(t, "D", out var g) ? g : throw Err(400, "bad_filter")) : null;
        var role = q["role"].ToString() is { Length: > 0 } r ? r : null;
        if (role is not (null or "super_admin" or "partner_admin" or "client_admin" or "supervisor")) throw Err(400, "bad_filter");
        var status = q["status"].ToString() is { Length: > 0 } s ? s : null;
        if (status is not (null or "active" or "inactive")) throw Err(400, "bad_filter");

        await using var cmd = new NpgsqlCommand("SELECT auth.list_users($1, $2, $3, $4)::text", c, tx);
        cmd.Parameters.Add(new() { Value = (object?)Id("client_id") ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Uuid });
        cmd.Parameters.Add(new() { Value = (object?)Id("location_id") ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Uuid });
        cmd.Parameters.Add(new() { Value = (object?)role ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
        cmd.Parameters.Add(new() { Value = (object?)status ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
        var items = await UserCallAsync(cmd, tx) as JsonArray ?? [];
        await tx.CommitAsync();
        ctx.Response.Headers.CacheControl = "no-store";
        // What this person's role allows on the screen; the page hides the rest.
        return Json(200, new JsonObject
        {
            ["items"] = items,
            ["can_edit"] = who.Grant.Meets(ScreenLevels.Users, ScreenLevels.Edit),
            ["can_delete"] = who.Grant.Meets(ScreenLevels.Users, ScreenLevels.Delete),
        });
    });

    public Task<IResult> GetUserAsync(HttpContext ctx, string id) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (!MayManageUsers(who)) throw Err(403, "forbidden");
        await EnsureLevel(who, ScreenLevels.Users, ScreenLevels.View);
        await using var cmd = new NpgsqlCommand("SELECT auth.get_user($1)::text", c, tx);
        cmd.Parameters.Add(new() { Value = UserIdOr404(id) });
        var user = await UserCallAsync(cmd, tx) ?? throw Err(404, "not_found");
        await tx.CommitAsync();
        ctx.Response.Headers.CacheControl = "no-store";
        return Json(200, user);
    });

    public Task<IResult> PutUserAsync(HttpContext ctx, string id) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (!MayManageUsers(who)) throw Err(403, "forbidden");
        await EnsureLevel(who, ScreenLevels.Users, ScreenLevels.Edit);
        var user = UserIdOr404(id);
        var read = await ReadBodyAsync(ctx);
        if (read.TimedOut) throw BodyTimeout(ctx, who);
        if (read.TooLarge) throw Err(413, "payload_too_large");
        if (ParseObject(read.Bytes) is not { } o) throw Err(400, "malformed_body");

        string Text(string key) => o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : "";
        var errs = new List<FieldError>();
        var firstName = System.Text.RegularExpressions.Regex.Replace(Text("first_name"), @"\s+", " ");
        var lastName = System.Text.RegularExpressions.Regex.Replace(Text("last_name"), @"\s+", " ");
        var email = Text("email").ToLowerInvariant();
        if (firstName.Length is < 1 or > 50 || firstName.Any(char.IsControl)) errs.Add(new("first_name", "Enter a first name of up to 50 characters."));
        if (lastName.Length is < 1 or > 50 || lastName.Any(char.IsControl)) errs.Add(new("last_name", "Enter a last name of up to 50 characters."));
        if (email.Length > 254 || !System.Text.RegularExpressions.Regex.IsMatch(email, @"^[^@\s]+@[^@\s]+\.[^@\s]+$")) errs.Add(new("email", "Enter an email address, like name@example.com."));
        // Sent only for a location user; left out, the locations stay as they are.
        List<Guid>? locations = null;
        if (o.TryGetProperty("location_ids", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            locations = [];
            foreach (var e in arr.EnumerateArray())
                if (e.ValueKind == JsonValueKind.String && Guid.TryParseExact(e.GetString(), "D", out var g) && g != Guid.Empty) locations.Add(g);
                else { locations.Clear(); break; }
            if (locations.Count is < 1 or > 50) errs.Add(new("location_ids", "Select at least one location."));
        }
        if (errs.Count > 0) throw Validation(errs);

        await using var cmd = new NpgsqlCommand("SELECT auth.update_user($1, $2, $3, $4, $5)::text", c, tx);
        cmd.Parameters.Add(new() { Value = user });
        cmd.Parameters.Add(new() { Value = firstName, NpgsqlDbType = NpgsqlDbType.Text });
        cmd.Parameters.Add(new() { Value = lastName, NpgsqlDbType = NpgsqlDbType.Text });
        cmd.Parameters.Add(new() { Value = email, NpgsqlDbType = NpgsqlDbType.Text });
        cmd.Parameters.Add(new() { Value = (object?)locations?.ToArray() ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Uuid });
        var saved = await UserCallAsync(cmd, tx) ?? throw Err(404, "not_found");
        await tx.CommitAsync();
        ctx.Response.Headers.CacheControl = "no-store";
        return Json(200, saved);
    });

    /// <summary>action is deactivate, activate or delete.</summary>
    public Task<IResult> SetUserStatusAsync(HttpContext ctx, string id, string action) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (!MayManageUsers(who)) throw Err(403, "forbidden");
        // Deactivate, activate and delete all need Delete, as on the other screens.
        await EnsureLevel(who, ScreenLevels.Users, ScreenLevels.Delete);
        await using var cmd = new NpgsqlCommand("SELECT auth.set_user_status($1, $2)::text", c, tx);
        cmd.Parameters.Add(new() { Value = UserIdOr404(id) });
        cmd.Parameters.Add(new() { Value = action, NpgsqlDbType = NpgsqlDbType.Text });
        var user = await UserCallAsync(cmd, tx);
        await tx.CommitAsync();
        ctx.Response.Headers.CacheControl = "no-store";
        return action == "delete" ? Json(200, new JsonObject { ["deleted"] = true }) : Json(200, user ?? throw Err(404, "not_found"));
    });

    public Task<IResult> ResetUserPasswordAsync(HttpContext ctx, string id) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (!MayManageUsers(who)) throw Err(403, "forbidden");
        await EnsureLevel(who, ScreenLevels.Users, ScreenLevels.Edit);
        var temporary = NewTemporaryPassword();
        var salt = System.Security.Cryptography.RandomNumberGenerator.GetBytes(16);
        var hash = System.Security.Cryptography.Rfc2898DeriveBytes.Pbkdf2(
            temporary.Normalize(System.Text.NormalizationForm.FormKC), salt, PasswordIterations, System.Security.Cryptography.HashAlgorithmName.SHA256, 32);
        await using var cmd = new NpgsqlCommand("SELECT auth.reset_user_password($1, $2, $3, $4, $5)::text", c, tx);
        cmd.Parameters.Add(new() { Value = UserIdOr404(id) });
        cmd.Parameters.Add(new() { Value = salt });
        cmd.Parameters.Add(new() { Value = hash });
        cmd.Parameters.Add(new() { Value = PasswordIterations });
        cmd.Parameters.Add(new() { Value = TemporaryPasswordHours });
        var done = await UserCallAsync(cmd, tx) ?? throw Err(404, "not_found");
        await tx.CommitAsync();
        ctx.Response.Headers.CacheControl = "no-store";
        return Json(200, new JsonObject
        {
            ["username"] = done["username"]!.GetValue<string>(),
            // Shown once, here. Only its hash is stored.
            ["temporary_password"] = temporary,
            ["valid_hours"] = TemporaryPasswordHours,
        });
    });
}
