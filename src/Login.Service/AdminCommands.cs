using Npgsql;

namespace Login.Service;

/// <summary>
/// The server commands. They connect as the database owner (CONNECTION_STRING), which the running
/// service never has, and they are the only way to make or recover a Super Admin's sign-in.
/// The temporary password is printed once, here, and stored only as a hash.
/// </summary>
public static class AdminCommands
{
    public static async Task<int> RunAsync(string[] args)
    {
        var command = args[0];
        string? username = null, issuer = Environment.GetEnvironmentVariable("Login__Issuer");
        bool additional = false;
        int hours = 24;
        for (int i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--username" when i + 1 < args.Length: username = args[++i]; break;
                case "--issuer" when i + 1 < args.Length: issuer = args[++i]; break;
                case "--hours" when i + 1 < args.Length && int.TryParse(args[i + 1], out var h): hours = h; i++; break;
                case "--additional" when command == "create-super-admin": additional = true; break;
                default: return Usage();
            }
        }
        if (string.IsNullOrWhiteSpace(username)) return Usage();
        var name = Flow.NormalizeName(username);
        if (name is null) return Fail("The user name must be 3 to 64 characters: lower-case letters, numbers, and . _ @ - (starting with a letter or number).");
        if (hours is < 1 or > 168) return Fail("--hours must be between 1 and 168.");
        var cs = Environment.GetEnvironmentVariable("CONNECTION_STRING");
        if (string.IsNullOrEmpty(cs)) return Fail("CONNECTION_STRING is not set. It must be the database owner's connection string.");
        if (command == "create-super-admin" && string.IsNullOrWhiteSpace(issuer))
            return Fail("The login service's address is needed: set Login__Issuer or pass --issuer. It must be the same address the service runs with.");

        var temporary = Passwords.NewTemporary();
        var (salt, hash) = Passwords.Hash(Passwords.Normalize(temporary)!);
        try
        {
            await using var db = NpgsqlDataSource.Create(cs);
            await using var cmd = command == "create-super-admin"
                ? db.CreateCommand("SELECT auth.create_super_admin_login($1, $2, $3, $4, $5, $6, $7)")
                : db.CreateCommand("SELECT auth.reset_super_admin_login($1, $2, $3, $4, $5)");
            cmd.Parameters.Add(new NpgsqlParameter { Value = name });
            if (command == "create-super-admin") cmd.Parameters.Add(new NpgsqlParameter { Value = issuer!.TrimEnd('/') });
            cmd.Parameters.Add(new NpgsqlParameter { Value = salt });
            cmd.Parameters.Add(new NpgsqlParameter { Value = hash });
            cmd.Parameters.Add(new NpgsqlParameter { Value = Passwords.Iterations });
            cmd.Parameters.Add(new NpgsqlParameter { Value = hours });
            if (command == "create-super-admin") cmd.Parameters.Add(new NpgsqlParameter { Value = additional });
            await cmd.ExecuteScalarAsync();
        }
        catch (PostgresException e)
        {
            return Fail(e.MessageText switch
            {
                "username_taken" => $"The user name '{name}' is already in use.",
                "super_admin_exists" => "A Super Admin with a password already exists. Sign in as that person, or pass --additional to make another one on purpose.",
                "no_such_super_admin" => $"No active Super Admin has the user name '{name}'.",
                "bad_username" => "That user name cannot be used.",
                "bad_issuer" => "The login service's address is not valid.",
                _ when e.SqlState == "42501" => "The database refused. Run this with the database owner's connection string, after the database has been set up.",
                _ when e.SqlState == "42883" => "The database does not have the sign-in functions yet. Apply the migrations first.",
                _ => "The database refused the command (" + e.SqlState + ").",
            });
        }
        catch (NpgsqlException)
        {
            return Fail("Could not reach the database. Check CONNECTION_STRING.");
        }

        Console.WriteLine(command == "create-super-admin" ? "Super Admin created." : "Super Admin sign-in reset. The old password and authenticator no longer work, and open sessions were closed.");
        Console.WriteLine();
        Console.WriteLine($"  User name:           {name}");
        Console.WriteLine($"  Temporary password:  {temporary}");
        Console.WriteLine($"  Valid for:           {hours} hours");
        Console.WriteLine();
        Console.WriteLine("At the first sign-in the person chooses their own password and sets up an authenticator app on their phone.");
        Console.WriteLine("This password is shown once and is not stored anywhere. Pass it on in person or by phone.");
        return 0;
    }

    static int Fail(string message) { Console.Error.WriteLine(message); return 1; }

    static int Usage()
    {
        Console.Error.WriteLine("usage: Login.Service create-super-admin --username <name> [--issuer <address>] [--hours <1-168>] [--additional]");
        Console.Error.WriteLine("       Login.Service reset-super-admin --username <name> [--hours <1-168>]");
        return 2;
    }
}
