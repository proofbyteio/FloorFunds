using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace Login.Service;

/// <summary>What the database says about one user name at the moment of a sign-in.</summary>
public sealed record LoginUser(
    Guid UserId, string Username, bool Active, bool Locked, byte[] Salt, byte[] Hash, int Iterations,
    bool MustChange, bool TempExpired, bool PasswordExpired, byte[]? TotpSecret, string? AdminType,
    Guid? PartnerId, bool AuthenticatorRequired)
{
    /// <summary>May sign in at all: a Super Admin, or someone working under a partner.</summary>
    public bool MaySignIn => AdminType == "super" || (AdminType == "partner" && PartnerId is not null);
}

/// <summary>The person a Microsoft account belongs to, as the database sees them at this sign-in.</summary>
public sealed record EntraUser(Guid UserId, string Email, bool Active, string? AdminType, Guid? PartnerId)
{
    public bool MaySignIn => Active && AdminType == "partner" && PartnerId is not null;
}

public sealed record StoredPassword(byte[] Salt, byte[] Hash, int Iterations);

/// <summary>
/// The login service's only way into the database: the auth.login_* functions, run as the login
/// role. It has no table access, so nothing here can read or write a row directly.
/// </summary>
public sealed class LoginDb(NpgsqlDataSource db)
{
    public async Task<LoginUser?> FindAsync(string username, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand("SELECT auth.login_find($1)::text");
        cmd.Parameters.Add(new NpgsqlParameter { Value = username, NpgsqlDbType = NpgsqlDbType.Text });
        if (await cmd.ExecuteScalarAsync(ct) is not string json) return null;
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        return new LoginUser(
            r.GetProperty("user_id").GetGuid(),
            r.GetProperty("username").GetString()!,
            r.GetProperty("active").GetBoolean(),
            r.GetProperty("locked").GetBoolean(),
            Convert.FromHexString(r.GetProperty("salt").GetString()!),
            Convert.FromHexString(r.GetProperty("hash").GetString()!),
            r.GetProperty("iterations").GetInt32(),
            r.GetProperty("must_change").GetBoolean(),
            r.GetProperty("temp_expired").GetBoolean(),
            r.GetProperty("password_expired").GetBoolean(),
            r.GetProperty("totp_secret").ValueKind == JsonValueKind.String ? Convert.FromHexString(r.GetProperty("totp_secret").GetString()!) : null,
            r.TryGetProperty("admin_type", out var at) && at.ValueKind == JsonValueKind.String ? at.GetString() : null,
            r.TryGetProperty("partner_id", out var pid) && pid.ValueKind == JsonValueKind.String ? pid.GetGuid() : null,
            // Absent or anything but false means required.
            !(r.TryGetProperty("authenticator_required", out var ar) && ar.ValueKind == JsonValueKind.False));
    }

    /// <summary>The person behind a Microsoft account, or null when nobody was created for it.</summary>
    public async Task<EntraUser?> FindEntraAsync(EntraIdentity who, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand("SELECT auth.login_entra($1, $2, $3)::text");
        cmd.Parameters.Add(new NpgsqlParameter { Value = who.TenantId });
        cmd.Parameters.Add(new NpgsqlParameter { Value = who.Account, NpgsqlDbType = NpgsqlDbType.Text });
        cmd.Parameters.Add(new NpgsqlParameter { Value = who.ObjectId });
        if (await cmd.ExecuteScalarAsync(ct) is not string json) return null;
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        return new EntraUser(
            r.GetProperty("user_id").GetGuid(),
            r.GetProperty("email").GetString()!,
            r.GetProperty("active").GetBoolean(),
            r.TryGetProperty("admin_type", out var at) && at.ValueKind == JsonValueKind.String ? at.GetString() : null,
            r.TryGetProperty("partner_id", out var pid) && pid.ValueKind == JsonValueKind.String ? pid.GetGuid() : null);
    }

    /// <summary>Counts one wrong try. True when this try locked the sign-in.</summary>
    public async Task<bool> FailedAsync(Guid user, int limit, int minutes, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand("SELECT auth.login_failed($1, $2, $3)");
        cmd.Parameters.Add(new NpgsqlParameter { Value = user });
        cmd.Parameters.Add(new NpgsqlParameter { Value = limit });
        cmd.Parameters.Add(new NpgsqlParameter { Value = minutes });
        return (bool)(await cmd.ExecuteScalarAsync(ct))!;
    }

    /// <summary>False when the code's 30-second step was already used.</summary>
    public async Task<bool> CodeUsedAsync(Guid user, long step, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand("SELECT auth.login_code_used($1, $2)");
        cmd.Parameters.Add(new NpgsqlParameter { Value = user });
        cmd.Parameters.Add(new NpgsqlParameter { Value = step });
        return (bool)(await cmd.ExecuteScalarAsync(ct))!;
    }

    public async Task CompletedAsync(Guid user, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand("SELECT auth.login_completed($1)");
        cmd.Parameters.Add(new NpgsqlParameter { Value = user });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<List<StoredPassword>> PasswordHistoryAsync(Guid user, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand("SELECT auth.login_password_history($1)::text");
        cmd.Parameters.Add(new NpgsqlParameter { Value = user });
        var json = (string)(await cmd.ExecuteScalarAsync(ct))!;
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.EnumerateArray().Select(e => new StoredPassword(
            Convert.FromHexString(e.GetProperty("salt").GetString()!),
            Convert.FromHexString(e.GetProperty("hash").GetString()!),
            e.GetProperty("iterations").GetInt32())).ToList();
    }

    public async Task SetPasswordAsync(Guid user, byte[] salt, byte[] hash, int iterations, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand("SELECT auth.login_set_password($1, $2, $3, $4)");
        cmd.Parameters.Add(new NpgsqlParameter { Value = user });
        cmd.Parameters.Add(new NpgsqlParameter { Value = salt });
        cmd.Parameters.Add(new NpgsqlParameter { Value = hash });
        cmd.Parameters.Add(new NpgsqlParameter { Value = iterations });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task SetAuthenticatorAsync(Guid user, byte[] sealedSecret, long step, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand("SELECT auth.login_set_authenticator($1, $2, $3)");
        cmd.Parameters.Add(new NpgsqlParameter { Value = user });
        cmd.Parameters.Add(new NpgsqlParameter { Value = sealedSecret });
        cmd.Parameters.Add(new NpgsqlParameter { Value = step });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// Writes one audit event. A sign-in is never let through or refused because of this: a failure
    /// to write is reported to the caller, who decides (a successful sign-in is refused, see Flow).
    /// </summary>
    public async Task<bool> EventAsync(string type, bool success, Guid? user, object details, string? ip, string? userAgent, CancellationToken ct)
    {
        try
        {
            await using var cmd = db.CreateCommand("SELECT auth.login_event($1, $2, $3, $4::jsonb, $5, $6)");
            cmd.Parameters.Add(new NpgsqlParameter { Value = type });
            cmd.Parameters.Add(new NpgsqlParameter { Value = success ? "success" : "failure" });
            cmd.Parameters.Add(new NpgsqlParameter { Value = (object?)user ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Uuid });
            cmd.Parameters.Add(new NpgsqlParameter { Value = JsonSerializer.Serialize(details), NpgsqlDbType = NpgsqlDbType.Text });
            cmd.Parameters.Add(new NpgsqlParameter { Value = (object?)ip ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
            cmd.Parameters.Add(new NpgsqlParameter { Value = (object?)userAgent ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
            await cmd.ExecuteNonQueryAsync(ct);
            return true;
        }
        catch (Exception e) when (e is NpgsqlException or InvalidOperationException) { return false; }
    }
}
