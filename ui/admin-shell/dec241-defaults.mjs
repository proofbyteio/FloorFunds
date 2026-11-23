/**
 * DEC-241 / mock-only copy defaults (revertible module).
 * Not in validation-rules-central.md. Owner/PM mock pack sentences for Partner/Client/Location UX.
 * Product rules sentences stay in org-form-rules.mjs / OrgFormValidation.cs.
 */
export const SELECT_A_PARTNER = "Select a partner.";
export const SELECT_A_CLIENT = "Select a client.";
export const SELECT_AN_ACTIVE_CLIENT = "Select an active client.";
/** DEC-476: location EDIT under inactive client (create keeps SELECT_AN_ACTIVE_CLIENT). */
export const LOCATION_EDIT_INACTIVE_CLIENT =
  "This location's client is inactive, so the location can't be edited. Activate the client first.";
export const SELECT_AN_ACTIVE_PARTNER = "Select an active partner.";
export const SELECT_A_PARTNER_FIRST = "Select a partner first";
export const CLIENT_PAGE_LEAD = "Add a client under a partner.";
export const LOCATION_PAGE_LEAD = "Add a location under a client.";
export const PARTNER_PAGE_LEAD = "Add a partner organization.";
export const ERROR_SUMMARY_HEADING = "There is a problem";
export const PA_CLIENT_PARTNER_HINT = "Clients you create belong to your partner.";
export const PA_LOCATION_ROLE_HINT = "Partner is set to your own partner. Choose one of your clients.";
export const CA_LOCATION_ROLE_HINT = "Partner and client are set to your own client.";
