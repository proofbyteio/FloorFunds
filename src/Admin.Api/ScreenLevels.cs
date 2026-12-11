namespace Admin.Api;

/// <summary>
/// DEC-489 screen keys and required levels (View=1, Edit=2, Delete=3).
/// Super Admin bypasses level checks (DEC-496).
/// </summary>
public static class ScreenLevels
{
    public const string Home = "home";
    public const string Partners = "partners";
    public const string MyPartner = "my_partner";
    public const string Clients = "clients";
    public const string MyClient = "my_client";
    public const string Locations = "locations";
    public const string Catalog = "catalog";
    public const string SignInConfig = "sign_in_config";
    /// <summary>Location Options screen (max level Edit). DEC-720: only Super Admin and Partner Admin edit.</summary>
    public const string LocationOptions = "location_options";
    /// <summary>Users screen: View lists, Edit creates and changes, Delete deactivates, activates and deletes. Partner Admin and Client Admin only.</summary>
    public const string Users = "users";
    /// <summary>Fees and player tiers of a location: View sees them, Edit adds and deactivates, Delete deletes. More than View is for Partner Admin and Client Admin only.</summary>
    public const string Fees = "fees";
    /// <summary>Dynamic pricing rules of a location: the same three levels and the same role rule as Fees.</summary>
    public const string DynamicPricing = "dynamic_pricing";
    /// <summary>Terminals of a location (max level Edit): View sees them, Edit adds, changes, deactivates and activates. More than View is for Partner Admin and Client Admin only.</summary>
    public const string Terminals = "terminals";

    public const int View = 1;
    public const int Edit = 2;
    public const int Delete = 3;

    public static readonly string[] All =
    [
        Home, Partners, MyPartner, Clients, MyClient, Locations, Catalog, SignInConfig, LocationOptions, Users, Fees, DynamicPricing, Terminals,
    ];
}
