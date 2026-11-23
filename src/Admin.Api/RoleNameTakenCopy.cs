namespace Admin.Api;

/// <summary>
/// DEC-480 / DEC-483: single template for duplicate role-name refusal.
/// Must match <c>ui/admin-shell/role-name-taken.mjs</c> (docs gates).
/// </summary>
public static class RoleNameTakenCopy
{
    public const string Template = "A role named \"{name}\" already exists. Choose a different name.";

    public static string Format(string existingName) =>
        Template.Replace("{name}", existingName ?? "", StringComparison.Ordinal);
}
