// DEC-452 / DEC-455: Client Admin location-write 403 confirmation.
//
//   dotnet run --project src/Dec444.Checks -- --ca-location-403-docs
//       Source-grep gates (no DB). Always runnable.
//
//   dotnet run --project src/Dec444.Checks -- --ca-location-403
//       Same docs, then HTTP skeleton when AUTH_CHECKS_DB / CONNECTION_STRING /
//       ADMIN_API_CONNECTION_STRING / ISSUER_CONNECTION_STRING match Admin.Api.Checks.
//
using Dec444.Checks;

if (args is ["--ca-location-403-docs"] or [])
    return CaLocationWrites403.RunSourceGates();

if (args is ["--ca-location-403"])
    return await CaLocationWrites403.RunHttpAsync();

Console.Error.WriteLine("usage: --ca-location-403-docs | --ca-location-403");
return 2;
