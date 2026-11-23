/**
 * DEC-480 / DEC-483: single template for duplicate role-name refusal (create + rename).
 * Server (RoleNameTakenCopy) and UI must stay identical — Dec480/Dec483 docs gates assert that.
 *
 * DEC-480 WORDING PENDING — temporary until DEC-483 replaces this string.
 * Placeholder {name} = the EXISTING role's stored name.
 */
export const ROLE_NAME_TAKEN_TEMPLATE =
  'DEC-480 WORDING PENDING (duplicate of "{name}")';

/** @param {string} existingName stored name of the conflicting role */
export function roleNameTakenMessage(existingName) {
  const name = existingName == null ? "" : String(existingName);
  return ROLE_NAME_TAKEN_TEMPLATE.replaceAll("{name}", name);
}
