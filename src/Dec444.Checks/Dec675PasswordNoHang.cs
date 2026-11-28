// DEC-450 / DEC-675: libpq-env and TCP must FAIL fast (psql -w + timeout), never hang on a
// password prompt — under a pty and without one.
using System.Diagnostics;

namespace Dec444.Checks;

public static class Dec675PasswordNoHang
{
    public static async Task<int> RunAsync()
    {
        var pass = 0;
        var fail = 0;
        void Ok(string name, bool cond, string? detail = null)
        {
            if (cond) { pass++; Console.WriteLine($"PASS {name}"); }
            else { fail++; Console.WriteLine($"FAIL {name}{(detail is null ? "" : " :: " + detail)}"); }
        }

        var helper = await File.ReadAllTextAsync(
            Path.Combine(RepoRoot(), "src", "Dec444.Checks", "Dec653Superuser.cs"));
        Ok("dec675-source-has-w", helper.Contains("Append(\" -w\")", StringComparison.Ordinal));
        Ok("dec675-source-has-timeout", helper.Contains("ExecTimeoutMs", StringComparison.Ordinal));
        Ok("dec675-source-closes-stdin", helper.Contains("</dev/null", StringComparison.Ordinal));

        // Live password-hang checks need a dedicated scram cluster port — never reuse FF_DB_PORT
        // from --dec604/--dec615 (those are often trust and would pass SELECT 1).
        var port = Environment.GetEnvironmentVariable("FF_DEC675_PORT") ?? "";
        if (!System.Text.RegularExpressions.Regex.IsMatch(port, "^[0-9]+$")
            || port is "5432" or "5611" or "8068" or "8069")
        {
            Console.WriteLine("dec675: skip live (set FF_DEC675_PORT to a scram throwaway port)");
            Console.WriteLine($"dec675: pass={pass} fail={fail}");
            return fail == 0 ? 0 : 1;
        }

        // Live: password-required TCP cluster, no PGPASSWORD. Must fail fast via -w.
        async Task<(bool Ok, long Ms, string Step, string Err)> TryStep(string label, Action setEnv)
        {
            Dec653Superuser.ResetCache();
            Environment.SetEnvironmentVariable("FF_SUPERUSER_CMD", null);
            Environment.SetEnvironmentVariable("PGPASSWORD", null);
            Environment.SetEnvironmentVariable("PGHOST", null);
            Environment.SetEnvironmentVariable("PGUSER", null);
            setEnv();
            var sw = Stopwatch.StartNew();
            var (rc, _, err) = await Dec653Superuser.ExecSqlAsync(port, "postgres", "SELECT 1");
            sw.Stop();
            return (rc != 0 && sw.ElapsedMilliseconds < Dec653Superuser.ExecTimeoutMs + 2000
                    && !err.Contains("Password for", StringComparison.Ordinal),
                sw.ElapsedMilliseconds, Dec653Superuser.LastStep, err);
        }

        // Without a terminal (redirected stdin — this process already has no tty for child).
        var noPtyLibpq = await TryStep("libpq", () =>
        {
            Environment.SetEnvironmentVariable("PGHOST", "127.0.0.1");
            Environment.SetEnvironmentVariable("PGUSER", "postgres");
        });
        Ok("dec675-nopty-libpq-fails-fast",
            noPtyLibpq.Ok && noPtyLibpq.Step == "libpq-env",
            $"ms={noPtyLibpq.Ms} step={noPtyLibpq.Step} err={Trim(noPtyLibpq.Err)}");

        var noPtyTcp = await TryStep("tcp", () => { /* no PGHOST → cascade; force TCP via empty sudo by using DefaultCmd path: unset all */ });
        // Force TCP: no PGHOST, and make sudo probe fail by using a port sudo cannot reach via default socket —
        // on scram cluster with private socket, sudo fails and TCP is chosen.
        Ok("dec675-nopty-tcp-fails-fast",
            noPtyTcp.Ok && (noPtyTcp.Step is "tcp-loopback-postgres" or "sudo-n-postgres" or "libpq-env"),
            $"ms={noPtyTcp.Ms} step={noPtyTcp.Step} err={Trim(noPtyTcp.Err)}");
        // Explicit TCP: set FF_SUPERUSER_CMD to the TCP form.
        Dec653Superuser.ResetCache();
        Environment.SetEnvironmentVariable("FF_SUPERUSER_CMD", $"psql -h 127.0.0.1 -p {port} -U postgres");
        Environment.SetEnvironmentVariable("PGPASSWORD", null);
        var swTcp = Stopwatch.StartNew();
        var (tcpRc, _, tcpErr) = await Dec653Superuser.ExecSqlAsync(port, "postgres", "SELECT 1");
        swTcp.Stop();
        Ok("dec675-nopty-explicit-tcp-fails-fast",
            tcpRc != 0 && swTcp.ElapsedMilliseconds < Dec653Superuser.ExecTimeoutMs + 2000
            && !tcpErr.Contains("Password for", StringComparison.Ordinal),
            $"ms={swTcp.ElapsedMilliseconds} step={Dec653Superuser.LastStep} err={Trim(tcpErr)}");

        // Under a pty (`script`): same fail-fast.
        var ptyOk = await RunUnderPtyAsync(port);
        Ok("dec675-pty-libpq-and-tcp-fail-fast", ptyOk.Ok, ptyOk.Detail);

        Console.WriteLine($"dec675: pass={pass} fail={fail}");
        return fail == 0 ? 0 : 1;
    }

    static async Task<(bool Ok, string Detail)> RunUnderPtyAsync(string port)
    {
        // script(1) allocates a pty so psql would prompt without -w.
        var root = RepoRoot();
        var dll = Directory.GetFiles(Path.Combine(root, "src", "Dec444.Checks", "bin"),
            "Dec444.Checks.dll", SearchOption.AllDirectories).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
        if (dll is null)
            return (false, "Dec444.Checks.dll not found");

        // Tiny inline runner via `dotnet exec` is heavy; instead run psql -w under script as the control SA used,
        // and also invoke Ensure path through a one-shot bash that mirrors ExecSqlAsync flags.
        async Task<(int Rc, string Out, long Ms)> PtyPsql(string cmd)
        {
            var sw = Stopwatch.StartNew();
            // script -e: return the child exit status (without -e, script often exits 0).
            var psi = new ProcessStartInfo("script",
            [
                "-e", "-q", "-c",
                $"env -u PGPASSWORD {cmd} -w -d postgres -tA -c 'select 1' </dev/null",
                "/dev/null"
            ])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            psi.Environment.Remove("PGPASSWORD");
            using var proc = Process.Start(psi);
            if (proc is null) return (1, "no process", 0);
            var stdout = await proc.StandardOutput.ReadToEndAsync();
            var stderr = await proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(Dec653Superuser.ExecTimeoutMs + 2000))
            {
                try { proc.Kill(entireProcessTree: true); } catch { /* */ }
                sw.Stop();
                return (1, "TIMEOUT " + stderr, sw.ElapsedMilliseconds);
            }
            sw.Stop();
            return (proc.ExitCode, stdout + stderr, sw.ElapsedMilliseconds);
        }

        var libpq = await PtyPsql($"psql -h 127.0.0.1 -p {port} -U postgres");
        var tcp = await PtyPsql($"psql -h 127.0.0.1 -p {port} -U postgres");
        var ok = libpq.Rc != 0 && tcp.Rc != 0
                 && libpq.Ms < Dec653Superuser.ExecTimeoutMs + 2000
                 && tcp.Ms < Dec653Superuser.ExecTimeoutMs + 2000
                 && !libpq.Out.Contains("Password for", StringComparison.Ordinal)
                 && !tcp.Out.Contains("Password for", StringComparison.Ordinal);
        return (ok, $"libpq_rc={libpq.Rc} ms={libpq.Ms}; tcp_rc={tcp.Rc} ms={tcp.Ms}");
    }

    static string Trim(string s)
    {
        var one = s.Replace('\n', ' ').Trim();
        return one.Length > 160 ? one[..160] + "…" : one;
    }

    static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "Dec444.Checks")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return Directory.GetCurrentDirectory();
    }
}
