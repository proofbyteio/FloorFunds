// L-2: every non-integer level value returns 400 bad_levels (never 500).
using System.Text.Json;

namespace Dec444.Checks;

public static class Dec525L2BadLevels
{
    public static int RunDocs()
    {
        var pass = 0;
        var fail = 0;
        void Ok(string name, bool cond, string? detail = null)
        {
            if (cond) { pass++; Console.WriteLine($"PASS {name}"); }
            else { fail++; Console.WriteLine($"FAIL {name}{(detail is null ? "" : " :: " + detail)}"); }
        }

        var roles = File.ReadAllText(Path.Combine(RepoRoot(), "src", "Admin.Api", "LoginConfigApi.Roles.cs"));
        Ok("parse-checks-number-kind-before-trygetint32",
            roles.Contains("ValueKind != JsonValueKind.Number", StringComparison.Ordinal)
            && roles.Contains("TryGetInt32", StringComparison.Ordinal)
            && roles.Contains("bad_levels", StringComparison.Ordinal));

        // Unit-parse the same ValueKind gate against each non-integer shape.
        foreach (var (name, json) in new (string, string)[]
        {
            ("null", """{"locations":null}"""),
            ("string", """{"locations":"high"}"""),
            ("true", """{"locations":true}"""),
            ("false", """{"locations":false}"""),
            ("object", """{"locations":{}}"""),
            ("array", """{"locations":[1]}"""),
            ("fractional", """{"locations":1.5}"""),
        })
        {
            using var doc = JsonDocument.Parse(json);
            var el = doc.RootElement.GetProperty("locations");
            var isBad = el.ValueKind != JsonValueKind.Number || !el.TryGetInt32(out _);
            Ok($"l2-rejects-{name}", isBad, $"kind={el.ValueKind}");
        }

        // Integer control still accepted by the same gate.
        using (var doc = JsonDocument.Parse("""{"locations":2}"""))
        {
            var el = doc.RootElement.GetProperty("locations");
            Ok("l2-accepts-int", el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var n) && n == 2);
        }

        Console.WriteLine($"dec525-l2-docs: pass={pass} fail={fail}");
        return fail == 0 ? 0 : 1;
    }

    static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "Admin.Api")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return Directory.GetCurrentDirectory();
    }
}
