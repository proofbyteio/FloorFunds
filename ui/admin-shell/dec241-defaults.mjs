/**
 * DEC-241 / mock-only copy defaults (revertible module).
 * Not in validation-rules-central.md. Owner/PM mock pack sentences for Partner/Client/Location UX.
 * Product rules sentences stay in org-form-rules.mjs / OrgFormValidation.cs.
 */
export const SELECT_A_PARTNER = "Select a partner.";
export const SELECT_A_CLIENT = "Select a client.";
/** DEC-479: location CREATE under inactive client (server + UI). */
export const SELECT_AN_ACTIVE_CLIENT =
  "Select a client that's active. Inactive clients can't get new locations.";
/** DEC-476: location EDIT under inactive client (edit sentence unchanged by DEC-479). */
export const LOCATION_EDIT_INACTIVE_CLIENT =
  "This location's client is inactive, so the location can't be edited. Activate the client first.";
/** DEC-479: location CREATE under inactive partner (server + UI). */
export const SELECT_AN_ACTIVE_PARTNER =
  "Select a partner that's active. Inactive partners can't get new locations.";
/** DEC-479 / DEC-457: location PUT move refusal (server field code; UI shows API code as-is). */
export const LOCATION_CLIENT_IMMUTABLE =
  "A location's client can't be changed. Reload the page to see its current details.";
export const SELECT_A_PARTNER_FIRST = "Select a partner first";
export const CLIENT_PAGE_LEAD = "Add a client under a partner.";
export const LOCATION_PAGE_LEAD = "Add a location under a client.";
export const PARTNER_PAGE_LEAD = "Add a partner organization.";
export const ERROR_SUMMARY_HEADING = "There is a problem";
export const PA_CLIENT_PARTNER_HINT = "Clients you create belong to your partner.";
export const PA_LOCATION_ROLE_HINT = "Partner is set to your own partner. Choose one of your clients.";
export const CA_LOCATION_ROLE_HINT = "Partner and client are set to your own client.";
