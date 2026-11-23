namespace Admin.Api;

/// <summary>
/// DEC-480 / DEC-483: single template for duplicate role-name refusal.
/// Must match <c>ui/admin-shell/role-name-taken.mjs</c> (docs gates).
/// DEC-480 WORDING PENDING — temporary until DEC-483.
/// </summary>
public static class RoleNameTakenCopy
{
    public const string Template = "DEC-480 WORDING PENDING (duplicate of \"{name}\")";

    public static string Format(string existingName) =>
        Template.Replace("{name}", existingName ?? "", StringComparison.Ordinal);
}
