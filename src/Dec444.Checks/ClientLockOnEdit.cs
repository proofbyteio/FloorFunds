// DEC-421 / DEC-457: SA/PA PUT location with a different client_id → 422 validation_failed
// on field client_id; row unchanged. Same client_id → 200.
// Full HTTP proof needs AUTH_CHECKS_DB + CONNECTION_STRING + ADMIN_API_CONNECTION_STRING
// (same as Admin.Api.Checks). Pack runs --dec421 against a throwaway cluster.
using System.Text.RegularExpressions;

namespace Dec444.Checks;

public static class ClientLockOnEdit
{
    public const string Field = "client_id";
    public const string Code = "A location's client can't be changed. Reload the page to see its current details.";
    public const string Error = "validation_failed";

    public static string ContractSummary() =>
        $"PUT /api/orgs/locations/{{id}} wrong client → 422 {Error} field={Field} code={Code}; same client → 200";

    public static int RunAsync(string mode)
    {
        var docs = RunSourceGates();
        if (mode == "--dec421-docs") return docs;

        Console.WriteLine("DEC-421 contract: " + ContractSummary());
        var db = Environment.GetEnvironmentVariable("AUTH_CHECKS_DB") ?? "";
        if (!(db == "ff_sse" || Regex.IsMatch(db, "^ff_kit_[a-z0-9_]{1,45}$")))
        {
            Console.WriteLine(
                "SKIP dec421-http: set AUTH_CHECKS_DB (ff_sse or ff_kit_*) plus CONNECTION_STRING and ADMIN_API_CONNECTION_STRING; pack runs full HTTP proof.");
            return docs;
        }

        Console.Error.WriteLine(
            "dec421-http: AUTH_CHECKS_DB is set but in-process host bootstrap lives in the pack runner; invoke pack harness.");
        return 2;
    }

    public static int RunSourceGates()
    {
        var pass = 0;
        var fail = 0;
        void Ok(string name, bool cond, string? detail = null)
        {
            if (cond) { pass++; Console.WriteLine($"PASS {name}"); }
            else { fail++; Console.WriteLine($"FAIL {name}{(detail is null ? "" : " :: " + detail)}"); }
        }

        var apiPath = Path.Combine(RepoRoot(), "src", "Admin.Api", "LoginConfigApi.cs");
        var shellPath = Path.Combine(RepoRoot(), "ui", "admin-shell", "shell.js");
        var formPath = Path.Combine(RepoRoot(), "ui", "admin-shell", "location-form.mjs");
        if (!File.Exists(apiPath) || !File.Exists(shellPath) || !File.Exists(formPath))
        {
            Console.Error.WriteLine("refuse: LoginConfigApi.cs / shell.js / location-form.mjs not found");
            return 2;
        }

        var api = ApiSource.Handlers(RepoRoot());
        var shell = ApiSource.ReadLf(shellPath);
        var form = ApiSource.ReadLf(formPath);

        var putIdx = api.IndexOf("public Task<IResult> PutOrgLocationAsync(", StringComparison.Ordinal);
        Ok("put-org-location-method-present", putIdx >= 0);
        var putSlice = putIdx < 0 ? "" : api.AsSpan(putIdx, Math.Min(2200, api.Length - putIdx)).ToString();

        Ok("put-org-location-uses-field-validation-not-parent-immutable",
            putSlice.Contains("Validation([new(\"client_id\"", StringComparison.Ordinal)
            && putSlice.Contains(Code, StringComparison.Ordinal)
            && !Regex.IsMatch(putSlice, @"throw Err\(422,\s*""parent_immutable""\)"));

        Ok("shell-sets-clientReadOnly-when-editing",
            Regex.IsMatch(shell, @"let\s+clientReadOnly\s*=\s*editing\s*\|\|"));

        Ok("location-form-hides-client-when-readOnly",
            form.Contains("if (clientReadOnly)", StringComparison.Ordinal)
            && form.Contains("clientSelect.hidden = true", StringComparison.Ordinal));

        Console.WriteLine($"dec421-docs: pass={pass} fail={fail}");
        return fail == 0 ? 0 : 1;
    }

    static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "src", "Admin.Api", "LoginConfigApi.cs")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return Directory.GetCurrentDirectory();
    }
}
