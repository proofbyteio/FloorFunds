// Dec444 pack entry. Modes via args.
//
//   --dec421-docs | --dec421   DEC-421 / DEC-457 client immutable on location PUT
//   --ca-location-403-docs     DEC-452 / DEC-455 CA location-write 403 (source gates)
//   --ca-location-403          same + HTTP skeleton when AUTH_CHECKS_DB is set
//   --release-docs             DEC-450 scope v4 release checks (i)–(xi) + HOLD(DEC-454)
//   --dec461-docs | --dec461   DEC-461 / SA M1 grid level enforcement
//   --dec468-docs | --dec468   DEC-468 optional reason rename/create/deactivate-empty
//   --dec469-docs              DEC-469 View/Edit/Delete checkbox columns
//   --dec470-docs              DEC-470 hide Catalog Edit/Delete until built
//   --dec471-docs              DEC-471 View untick clears Edit/Delete
//   --dec472-docs              DEC-472 theme restyle roles-grid controls
//   --dec476-docs              DEC-476 inactive-client edit sentence
//   --dec479-docs              DEC-479 location create/move refusal sentences
//   --dec480-docs | --dec480   DEC-480 role name uniqueness (case-insensitive)
//   --dec481-docs              DEC-481 release-check load error + Retry
//   --dec482-docs              DEC-482 nothing-saved only after failed save
//   --dec516-docs | --dec516   DEC-516 whitespace-collapsed role name uniqueness
//   --dec539-docs              DEC-539 hold-check screen_level_for_wire (no SA shortcut)
//   --dec552-docs | --dec552   DEC-552 NANP phone shape (PhoneNumber / ParseAddress)
//   --dec553-docs | --dec553   DEC-553 phone_country must match address country
//   --dec551-docs | --dec551   DEC-551 Supervisor MayReadLocations on lookup GETs
//   --dec555-docs | --dec555   DEC-555 revoke role_level/role_stronger_than from admin_api
//   --dec554-docs | --dec554   DEC-554 NOT VALID NANP phone CHECKs
//   --dec562-docs              DEC-562 level_denied on LoginMethodWrite/OrgCreateEdit gates
//   --roles-malformed-docs | --roles-malformed   role bodies: bad JSON / wrong types -> 422, never 500
//   --api-source-docs          ApiSource helper: finds every LoginConfigApi partial, LF-normalized
//   --run-abort-docs | --run-abort   a caller dropped mid-request: no Error line, no pool clear
//   --request-gate-docs | --request-gate   a burst of denied requests never starves the pool (every one is a 403, audited)
//   --grant-levels-docs        a role's screen levels are loaded in one statement (one round trip), not one per screen
//   --location-options-docs    Location Options screen: access control (DEC-720) and storage gates
//   --master-tables-docs       Master tables: Super Admin writes, soft delete only, storage gates
//   --fee-configuration-docs   Fee configuration: player tiers and fees per location, soft delete only, storage gates
//   --logging-guard-docs       startup guard: refuses any server setting that could log the session token
//   --dynamic-pricing-docs     Dynamic pricing: rules per location, who may change them, which rule applies, the fee cap
//   --terminals-docs           Terminals: who may change them, the system-wide identifier, processors, nothing deleted
//   --transaction-tables-docs  Transaction tables: card digits kept, EMV tags refused, nothing deleted (source gates)
//
using Dec444.Checks;

if (args is ["--dec421-docs"] or ["--dec421"])
    return ClientLockOnEdit.RunAsync(args[0]);

if (args is ["--release-docs"] or ["--release"])
    return ReleaseChecks.RunDocs();

if (args is ["--dec461-docs"])
    return Dec461GridLevels.RunDocs();

if (args is ["--dec461"])
    return await Dec461GridLevels.RunHttpAsync();

if (args is ["--dec468-docs"])
    return Dec468OptionalReasons.RunDocs();

if (args is ["--dec468"])
    return await Dec468OptionalReasons.RunHttpAsync();

if (args is ["--dec469-docs"])
    return Dec469CheckboxColumns.RunDocs();

if (args is ["--dec470-docs"])
    return Dec470CatalogHide.RunDocs();

if (args is ["--dec471-docs"])
    return Dec471ViewUntick.RunDocs();

if (args is ["--dec472-docs"])
    return Dec472ThemeRestyle.RunDocs();

if (args is ["--dec476-docs"])
    return Dec476InactiveClientEdit.RunDocs();

if (args is ["--dec479-docs"])
    return Dec479LocationMessages.RunDocs();

if (args is ["--dec480-docs"])
    return Dec480RoleNameUnique.RunDocs();

if (args is ["--dec480"])
    return await Dec480RoleNameUnique.RunHttpAsync();

if (args is ["--dec481-docs"])
    return Dec481ReleaseCheckRetry.RunDocs();

if (args is ["--dec482-docs"])
    return Dec482NothingSavedOnLoad.RunDocs();

if (args is ["--dec516-docs"])
    return Dec516RoleNameWhitespace.RunDocs();

if (args is ["--dec516"])
    return await Dec516RoleNameWhitespace.RunSqlAsync();

if (args is ["--dec539-docs"])
    return Dec539HoldCheck.RunDocs();

if (args is ["--dec552-docs"] or ["--dec552"])
    return await Dec552NanpPhoneShape.RunAsync();

if (args is ["--dec553-docs"] or ["--dec553"])
    return await Dec553PhoneCountryMatch.RunAsync();

if (args is ["--dec551-docs"] or ["--dec551"])
    return await Dec551SupervisorLookups.RunAsync();

if (args is ["--dec555-docs"])
    return Dec555RevokeRoleLevel.RunDocs();

if (args is ["--dec555"])
    return await Dec555RevokeRoleLevel.RunSqlAsync();

// DEC-581: --dec554* stay on the old Dec554PhoneNanpChecks suite (not Dec579).
if (args is ["--dec554-docs"])
    return Dec554PhoneNanpChecks.RunDocs();

if (args is ["--dec554"])
    return await Dec554PhoneNanpChecks.RunSqlAsync();

// DEC-579 keeps its own entry points.
if (args is ["--dec579-docs"])
    return Dec579PhoneNanpSurvival.RunDocs();

if (args is ["--dec579"])
    return await Dec579PhoneNanpSurvival.RunSqlAsync();

if (args is ["--dec562-docs"])
    return Dec562LevelDeniedGates.RunDocs();

if (args is ["--dec576-docs"])
    return Dec576LoginConfigOnCreateGate.RunDocs();

if (args is ["--dec517-skip-docs"])
    return Dec517SkipWarnings.RunDocs();
if (args is ["--dec604"])
    return await Dec604SetupFailOnSkip.RunAsync();
if (args is ["--dec605"])
    return await Dec605RolesLevelDenied.RunAsync();

if (args is ["--dec612"])
    return await Dec612RolesAuditMapping.RunAsync();

if (args is ["--dec615"])
    return await Dec615NoMigrateHistoryRefuse.RunAsync();

if (args is ["--dec524-docs"])
    return Dec524AccessChanged.RunDocs();

if (args is ["--dec525-l2-docs"] or ["--dec525-l2"])
    return Dec525L2BadLevels.RunDocs();

if (args is ["--dec525-e2e"])
    return await Dec525AccessChangedE2E.RunAsync();

if (args is ["--dec592-docs"])
    return Dec592LoginConfigGateOrder.RunDocs();

if (args is ["--dec593-docs"])
    return Dec593WhitespaceReason.RunDocs();

if (args is ["--dec503-roles-audit-docs"])
    return Dec503RolesGridAudit.RunDocs();

if (args is ["--api-source-docs"])
    return ApiSourceSelfCheck.RunDocs();

if (args is ["--grant-levels-docs"])
    return GrantLevelsOneQuery.RunDocs();

if (args is ["--location-options-docs"])
    return LocationOptionsDocs.RunDocs();

if (args is ["--master-tables-docs"])
    return MasterTablesDocs.RunDocs();

if (args is ["--fee-configuration-docs"])
    return FeeConfigurationDocs.RunDocs();

if (args is ["--dynamic-pricing-docs"])
    return DynamicPricingDocs.RunDocs();

if (args is ["--terminals-docs"])
    return TerminalsDocs.RunDocs();

if (args is ["--transaction-tables-docs"])
    return TransactionTablesDocs.RunDocs();

if (args is ["--logging-guard-docs"])
    return LoggingGuardDocs.RunDocs();

if (args is ["--request-gate-docs"])
    return RequestGate.RunDocs();

if (args is ["--request-gate"])
    return await RequestGate.RunLiveAsync();

if (args is ["--run-abort-docs"])
    return RunCallerAbort.RunDocs();

if (args is ["--run-abort"])
    return await RunCallerAbort.RunLiveAsync();

if (args is ["--roles-malformed-docs"])
    return RolesMalformedBody.RunDocs();

if (args is ["--roles-malformed"])
    return await RolesMalformedBody.RunHttpAsync();

if (args is ["--ca-my-client-list-docs"])
    return CaMyClientList.RunDocs();

if (args is ["--ca-my-client-list"])
    return await CaMyClientList.RunHttpAsync();

if (args is ["--pa-partner-list-docs"])
    return PaPartnerListCreateForms.RunDocs();

if (args is ["--pa-partner-list"])
    return await PaPartnerListCreateForms.RunHttpAsync();

if (args is ["--ca-location-403-docs"] or [])
    return CaLocationWrites403.RunSourceGates();

if (args is ["--ca-location-403"])
    return await CaLocationWrites403.RunHttpAsync();

Console.Error.WriteLine(
    "usage: --dec421-docs | --dec421 | --ca-location-403-docs | --ca-location-403 | --release-docs | --dec461-docs | --dec461 | --dec468-docs | --dec468 | --dec469-docs | --dec470-docs | --dec471-docs | --dec472-docs | --dec476-docs | --dec479-docs | --dec480-docs | --dec480 | --dec481-docs | --dec482-docs | --dec516-docs | --dec516 | --dec539-docs | --dec552-docs | --dec552 | --dec553-docs | --dec553 | --dec551-docs | --dec551 | --dec555-docs | --dec555 | --dec554-docs | --dec554 | --dec579-docs | --dec579 | --dec562-docs | --dec576-docs | --dec517-skip-docs | --dec604 | --dec524-docs | --dec525-l2-docs | --dec525-e2e | --dec592-docs | --dec593-docs | --dec503-roles-audit-docs | --ca-my-client-list-docs | --ca-my-client-list | --pa-partner-list-docs | --pa-partner-list | --dec605 | --dec612 | --dec615 | --roles-malformed-docs | --roles-malformed | --api-source-docs | --run-abort-docs | --run-abort | --request-gate-docs | --request-gate | --grant-levels-docs | --location-options-docs | --master-tables-docs | --fee-configuration-docs | --dynamic-pricing-docs | --logging-guard-docs | --terminals-docs | --transaction-tables-docs");
return 2;
