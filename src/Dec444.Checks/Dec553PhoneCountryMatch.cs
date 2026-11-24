// DEC-553: explicit phone_country must match address country (US/CA).
// Unit path always runs via ParseAddress. HTTP: Partner/Client/Location × create+edit
// when AUTH_CHECKS_DB + ADMIN_API_BASE + SA_TOKEN are set (throwaway kit).
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Admin.Api;

namespace Dec444.Checks;

public static class Dec553PhoneCountryMatch
{
    const string SelectCountry = "Select a country.";

    public static async Task<int> RunAsync()
    {
        var pass = 0;
        var fail = 0;
        void Ok(string name, bool cond, string? detail = null)
        {
            if (cond) { pass++; Console.WriteLine($"PASS {name}"); }
            else { fail++; Console.WriteLine($"FAIL {name}{(detail is null ? "" : " :: " + detail)}"); }
        }

        // Existing UI unit fixture must stay US/US match (do not edit core.test.mjs).
        var core = File.ReadAllText(Path.Combine(RepoRoot(), "ui", "orgs", "tests", "core.test.mjs"));
        Ok("core-test-mjs-line55-still-us-us",
            Regex.IsMatch(core,
                @"postal_code:\s*""78701"",\s*phone:\s*""\+15125550111"",\s*phone_country:\s*""US""",
                RegexOptions.CultureInvariant),
            "core.test.mjs address fixture changed");

        // STOP if an existing test sends mismatch and would fail under DEC-553.
        // Scan for phone_country differing from country in test fixtures.
        var mismatchHits = FindMismatchFixtures(RepoRoot());
        if (mismatchHits.Count > 0)
        {
            Directory.CreateDirectory(Path.Combine(RepoRoot(), "outputs", "dec553"));
            await File.WriteAllTextAsync(
                Path.Combine(RepoRoot(), "outputs", "dec553", "STOP.md"),
                "# DEC-553 STOP\n\nExisting test fixtures send phone_country ≠ address country:\n\n"
                + string.Join("\n", mismatchHits.Select(h => "- " + h)) + "\n");
            Console.WriteLine("STOP dec553: existing mismatch fixtures — see outputs/dec553/STOP.md");
            return 2;
        }
        Ok("no-existing-mismatch-fixtures", true);

        // Unit: US+CA and CA+US mismatch → phone_country Select a country.
        foreach (var (country, phoneCountry, label) in new (string, string, string)[]
                 {
                     ("US", "CA", "us-addr-ca-phone"),
                     ("CA", "US", "ca-addr-us-phone"),
                 })
        {
            var errs = new List<FieldError>();
            var addr = await ParseAsync(country, phoneCountry, "4155550198", errs);
            Ok($"unit-mismatch-{label}",
                addr is null
                && errs.Any(e => e.Field == "phone_country" && e.Code == SelectCountry)
                && !errs.Any(e => e.Field == "phone"),
                $"errs=[{string.Join("; ", errs.Select(e => e.Field + "=" + e.Code))}]");
        }

        // Match accepted.
        foreach (var (country, phoneCountry, phone, label) in new (string, string, string, string)[]
                 {
                     ("US", "US", "4155550198", "us-us"),
                     ("CA", "CA", "4165550198", "ca-ca"),
                 })
        {
            var errs = new List<FieldError>();
            var addr = await ParseAsync(country, phoneCountry, phone, errs);
            Ok($"unit-match-{label}",
                addr is not null && errs.Count == 0,
                $"phone={addr?.PhoneE164} errs={errs.Count}");
        }

        // Blank / missing phone_country accepted (defaults to address country).
        foreach (var (phoneCountry, label) in new (string?, string)[]
                 {
                     (null, "missing"),
                     ("", "blank"),
                     ("   ", "whitespace"),
                 })
        {
            var errs = new List<FieldError>();
            var addr = await ParseAsync("US", phoneCountry, "4155550198", errs);
            Ok($"unit-default-{label}",
                addr is not null && addr.PhoneE164 == "+14155550198" && errs.Count == 0,
                $"phone={addr?.PhoneE164} errs=[{string.Join("; ", errs.Select(e => e.Field + "=" + e.Code))}]");
        }

        var api = File.ReadAllText(Path.Combine(RepoRoot(), "src", "Admin.Api", "LoginConfigApi.cs"));
        var val = File.ReadAllText(Path.Combine(RepoRoot(), "src", "Admin.Api", "OrgFormValidation.cs"));
        Ok("source-dec553-mismatch-gate",
            val.Contains("phoneCountryMismatch", StringComparison.Ordinal)
            && val.Contains("DEC-553", StringComparison.Ordinal));
        Ok("source-shared-parse-address-partner-client-location",
            api.Contains("ParsePartnerBodyAsync", StringComparison.Ordinal)
            && api.Contains("ParseClientBodyAsync", StringComparison.Ordinal)
            && api.Contains("ParseLocationBodyAsync", StringComparison.Ordinal)
            && Regex.Matches(api, "ParseAddressAsync").Count >= 3);

        var httpRc = await RunHttpIfConfiguredAsync(Ok);
        Console.WriteLine($"dec553: pass={pass} fail={fail} http_extra_rc={httpRc}");
        return fail == 0 && httpRc == 0 ? 0 : 1;
    }

    static async Task<int> RunHttpIfConfiguredAsync(Action<string, bool, string?> Ok)
    {
        var db = Environment.GetEnvironmentVariable("AUTH_CHECKS_DB") ?? "";
        var baseUrl = Environment.GetEnvironmentVariable("ADMIN_API_BASE") ?? "";
        var saTok = Environment.GetEnvironmentVariable("SA_TOKEN") ?? "";
        if (!(db == "ff_sse" || Regex.IsMatch(db, "^ff_kit_[a-z0-9_]{1,45}$"))
            || baseUrl.Length == 0 || saTok.Length == 0)
        {
            Console.WriteLine("SKIP dec553-http: set AUTH_CHECKS_DB, ADMIN_API_BASE, SA_TOKEN");
            return 0;
        }

        using var http = new HttpClient { BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/") };
        var stamp = Guid.NewGuid().ToString("N")[..6];

        // --- Partner create/edit ---
        await EntityMismatchAndMatchAsync(http, saTok, Ok, "partner", stamp,
            create: async (name, country, phoneCountry, phone) =>
                await Send(http, saTok, HttpMethod.Post, "api/orgs/partners", new
                {
                    name,
                    address = Addr(country, phoneCountry, phone),
                }),
            edit: async (id, name, country, phoneCountry, phone) =>
                await Send(http, saTok, HttpMethod.Put, "api/orgs/partners/" + id, new
                {
                    name,
                    address = Addr(country, phoneCountry, phone),
                }),
            idField: "partner_id");

        // Need a partner + client for location/client paths.
        var partnerCreate = await Send(http, saTok, HttpMethod.Post, "api/orgs/partners", new
        {
            name = "Dec553 Parent " + stamp,
            address = Addr("US", "US", "4155550198"),
        });
        Ok("http-seed-partner", partnerCreate.Status is >= 200 and < 300, $"status={partnerCreate.Status}");
        var partnerId = partnerCreate.Json?.TryGetProperty("partner_id", out var pEl) == true
            ? pEl.GetString() ?? "" : "";
        if (partnerId.Length == 0)
        {
            Ok("http-client-location-blocked", false, "no partner_id");
            return 1;
        }

        // --- Client create/edit (screen create-client POST + PUT) ---
        await EntityMismatchAndMatchAsync(http, saTok, Ok, "client", stamp,
            create: async (name, country, phoneCountry, phone) =>
                await Send(http, saTok, HttpMethod.Post, "api/screens/create-client", new
                {
                    partner_id = partnerId,
                    name,
                    address = Addr(country, phoneCountry, phone),
                }),
            edit: async (id, name, country, phoneCountry, phone) =>
                await Send(http, saTok, HttpMethod.Put, "api/orgs/clients/" + id, new
                {
                    partner_id = partnerId,
                    name,
                    address = Addr(country, phoneCountry, phone),
                }),
            idField: "client_id");

        // Seed a client for location tests (create-client body is partner_id+name+address only).
        var clientCreate = await Send(http, saTok, HttpMethod.Post, "api/screens/create-client", new
        {
            partner_id = partnerId,
            name = "Dec553 Client " + stamp,
            address = Addr("US", "US", "4155550198"),
        });
        Ok("http-seed-client", clientCreate.Status is >= 200 and < 300, $"status={clientCreate.Status} body={Clip(clientCreate.Body)}");
        var clientId = clientCreate.Json?.TryGetProperty("client_id", out var cEl) == true
            ? cEl.GetString() ?? "" : "";
        if (clientId.Length == 0)
        {
            Ok("http-location-blocked", false, "no client_id");
            return 1;
        }

        await EntityMismatchAndMatchAsync(http, saTok, Ok, "location", stamp,
            create: async (name, country, phoneCountry, phone) =>
                await Send(http, saTok, HttpMethod.Post, "api/orgs/locations", new
                {
                    client_id = clientId,
                    name,
                    address = Addr(country, phoneCountry, phone),
                }),
            edit: async (id, name, country, phoneCountry, phone) =>
                await Send(http, saTok, HttpMethod.Put, "api/orgs/locations/" + id, new
                {
                    client_id = clientId,
                    name,
                    address = Addr(country, phoneCountry, phone),
                }),
            idField: "location_id");

        return 0;
    }

    static async Task EntityMismatchAndMatchAsync(
        HttpClient http,
        string saTok,
        Action<string, bool, string?> Ok,
        string entity,
        string stamp,
        Func<string, string, string?, string, Task<(int Status, string Body, JsonElement? Json)>> create,
        Func<string, string, string, string?, string, Task<(int Status, string Body, JsonElement? Json)>> edit,
        string idField)
    {
        foreach (var (country, phoneCountry, label) in new (string, string, string)[]
                 {
                     ("US", "CA", "us-ca"),
                     ("CA", "US", "ca-us"),
                 })
        {
            var phone = country == "US" ? "4155550198" : "4165550198";
            var r = await create($"Dec553 {entity} mm {label} {stamp}", country, phoneCountry, phone);
            Ok($"http-{entity}-create-mismatch-{label}",
                r.Status is 400 or 422
                && r.Body.Contains("phone_country", StringComparison.Ordinal)
                && r.Body.Contains(SelectCountry, StringComparison.Ordinal),
                $"status={r.Status} body={Clip(r.Body)}");
        }

        var matchPhone = "4155550198";
        var match = await create($"Dec553 {entity} match {stamp}", "US", "US", matchPhone);
        Ok($"http-{entity}-create-match",
            match.Status is >= 200 and < 300,
            $"status={match.Status} body={Clip(match.Body)}");

        var blank = await create($"Dec553 {entity} blankpc {stamp}", "US", null, matchPhone);
        Ok($"http-{entity}-create-blank-phone-country",
            blank.Status is >= 200 and < 300,
            $"status={blank.Status} body={Clip(blank.Body)}");

        var id = match.Json?.TryGetProperty(idField, out var idEl) == true ? idEl.GetString() ?? "" : "";
        if (id.Length == 0)
        {
            Ok($"http-{entity}-edit-blocked", false, $"no {idField}");
            return;
        }

        var editMm = await edit(id, $"Dec553 {entity} edit mm {stamp}", "US", "CA", matchPhone);
        Ok($"http-{entity}-edit-mismatch-us-ca",
            editMm.Status is 400 or 422
            && editMm.Body.Contains("phone_country", StringComparison.Ordinal)
            && editMm.Body.Contains(SelectCountry, StringComparison.Ordinal),
            $"status={editMm.Status} body={Clip(editMm.Body)}");

        var editOk = await edit(id, $"Dec553 {entity} edit ok {stamp}", "US", "US", matchPhone);
        Ok($"http-{entity}-edit-match",
            editOk.Status is >= 200 and < 300,
            $"status={editOk.Status}");

        var editBlank = await edit(id, $"Dec553 {entity} edit blank {stamp}", "US", null, matchPhone);
        Ok($"http-{entity}-edit-blank-phone-country",
            editBlank.Status is >= 200 and < 300,
            $"status={editBlank.Status}");
    }

    static object Addr(string country, string? phoneCountry, string phone)
    {
        var region = country == "CA" ? "ON" : "CA";
        var postal = country == "CA" ? "M5V 2T6" : "94105";
        var tz = country == "CA" ? "America/Toronto" : "America/Los_Angeles";
        var city = country == "CA" ? "Toronto" : "San Francisco";
        if (phoneCountry is null)
        {
            return new
            {
                address_line_1 = "1 Market St",
                city,
                region,
                postal_code = postal,
                country,
                phone,
                time_zone = tz,
            };
        }
        return new
        {
            address_line_1 = "1 Market St",
            city,
            region,
            postal_code = postal,
            country,
            phone,
            phone_country = phoneCountry,
            time_zone = tz,
        };
    }

    static async Task<OrgAddress?> ParseAsync(
        string country, string? phoneCountry, string phone, List<FieldError> errs)
    {
        var region = country == "CA" ? "ON" : "CA";
        var postal = country == "CA" ? "M5V2T6" : "94105";
        var tz = country == "CA" ? "America/Toronto" : "America/Los_Angeles";
        var city = country == "CA" ? "Toronto" : "San Francisco";
        var o = new Dictionary<string, object?>
        {
            ["address_line_1"] = "1 Market St",
            ["address_line_2"] = "",
            ["city"] = city,
            ["country"] = country,
            ["region"] = region,
            ["postal_code"] = postal,
            ["phone"] = phone,
            ["email"] = "",
            ["time_zone"] = tz,
        };
        if (phoneCountry is not null) o["phone_country"] = phoneCountry;
        var json = JsonDocument.Parse(JsonSerializer.Serialize(o));
        return await OrgFormValidation.ParseAddressAsync(
            json.RootElement, errs,
            c => Task.FromResult(c is "US" or "CA"),
            (co, re) => Task.FromResult(
                (co == "US" && re == "CA") || (co == "CA" && re is "ON" or "BC")),
            (co, t) => Task.FromResult(
                (co == "US" && t == "America/Los_Angeles")
                || (co == "CA" && t == "America/Toronto")),
            co => Task.FromResult<(string, int, string)?>(co switch
            {
                "US" => ("^\\d{5}(-\\d{4})?$", 10, "us_zip"),
                "CA" => ("^[A-Z]\\d[A-Z] \\d[A-Z]\\d$", 7, "ca_postal"),
                _ => null,
            }));
    }

    static List<string> FindMismatchFixtures(string root)
    {
        var hits = new List<string>();
        var roots = new[]
        {
            Path.Combine(root, "ui"),
            Path.Combine(root, "src", "Dec444.Checks"),
            Path.Combine(root, "src", "Admin.Api.Checks"),
        };
        foreach (var dir in roots)
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var file in Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories))
            {
                if (file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                    || file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                    continue;
                if (!file.EndsWith(".mjs", StringComparison.Ordinal)
                    && !file.EndsWith(".js", StringComparison.Ordinal)
                    && !file.EndsWith(".cs", StringComparison.Ordinal))
                    continue;
                // Skip this new check file itself.
                if (file.EndsWith("Dec553PhoneCountryMatch.cs", StringComparison.Ordinal)) continue;
                string text;
                try { text = File.ReadAllText(file); }
                catch { continue; }
                // Look for country US + phone_country CA (or reverse) in nearby lines.
                if (Regex.IsMatch(text,
                        @"country\s*[:=]\s*[""']US[""'][\s\S]{0,200}phone_country\s*[:=]\s*[""']CA[""']",
                        RegexOptions.CultureInvariant)
                    || Regex.IsMatch(text,
                        @"country\s*[:=]\s*[""']CA[""'][\s\S]{0,200}phone_country\s*[:=]\s*[""']US[""']",
                        RegexOptions.CultureInvariant)
                    || Regex.IsMatch(text,
                        @"phone_country\s*[:=]\s*[""']CA[""'][\s\S]{0,200}country\s*[:=]\s*[""']US[""']",
                        RegexOptions.CultureInvariant)
                    || Regex.IsMatch(text,
                        @"phone_country\s*[:=]\s*[""']US[""'][\s\S]{0,200}country\s*[:=]\s*[""']CA[""']",
                        RegexOptions.CultureInvariant))
                {
                    hits.Add(Path.GetRelativePath(root, file));
                }
            }
        }
        return hits;
    }

    static async Task<(int Status, string Body, JsonElement? Json)> Send(
        HttpClient http, string tok, HttpMethod method, string path, object body)
    {
        using var req = new HttpRequestMessage(method, path)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
        req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + tok);
        using var res = await http.SendAsync(req);
        var text = await res.Content.ReadAsStringAsync();
        JsonElement? el = null;
        try { el = JsonDocument.Parse(text).RootElement.Clone(); } catch { /* non-json */ }
        return ((int)res.StatusCode, text, el);
    }

    static string Clip(string s) => s.Length <= 280 ? s : s[..280] + "…";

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
