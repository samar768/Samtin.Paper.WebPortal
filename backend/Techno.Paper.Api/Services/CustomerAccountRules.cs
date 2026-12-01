using Microsoft.Data.SqlClient;
using Techno.Paper.Api.Infrastructure;
using Techno.Paper.Api.Middleware;

namespace Techno.Paper.Api.Services;

internal static class CustomerAccountRules
{
    public const string Id = "customer-accounts";
    public const string Menu = "MnuAccountMaster";
    /// <summary>Sales Order and Sales Invoice party helps that may create a customer inline.</summary>
    public static readonly string[] Lookups = ["parties", "consignees", "delivery-parties", "sio-buyers", "sio-consignees", "sio-delivery"];
    public static bool IsSalesLookup(string id) => Lookups.Contains(id);
    /// <summary>FrmAccountMaster: W local, O central (other state), C out of country, N all. The invoice buyer help filters on it.</summary>
    private static readonly string[] Locations = ["W", "O", "C", "N"];
    public static readonly FieldResponse[] Fields =
    [
        new("Name", "master", "Customer name", "varchar", true, 100, 0, 0, null, true),
        new("DisplayName", "master", "Display name", "varchar", true, 100, 0, 0, null, true),
        new("ManualCode", "master", "Customer code", "varchar", true, 15, 0, 0, null, true),
        new("GroupCode", "master", "Customer ledger group", "varchar", true, 10, 0, 0, null, true, "customer-account-groups"),
        new("Location", "master", "Location", "varchar", true, 1, 0, 0, null, true, "customer-account-locations")
    ];
    /// <summary>FrmAccountMaster tbAdd defaults Location to W (local).</summary>
    public static Dictionary<string, string?> Defaults => Fields.ToDictionary(entry => entry.Key, entry => entry.Key == "Location" ? "W" : null);

    public static async Task<MasterCapabilitiesResponse> AccessAsync(Database database, PocOptions options, SessionResponse session, CancellationToken ct)
    {
        var access = await MasterAccess.ReadAsync(database, options, session, "Accounts", Menu, ct);
        if (!access.View) return new(false, false, false, false, false, false);
        await using var control = await database.OpenAsync(true, ct);
        var overrides = await Database.QueryAsync(control, null, """
            SELECT TOP (1) 1 AS HasOverride FROM dbo.User_Control_Permission
            WHERE UserName=@user AND Comp_Code IN (@company,'') AND MnuModule='Accounts' AND MnuName=@menu
            """, ct, ("@user", session.Username), ("@company", session.Company), ("@menu", Menu));
        return new(overrides.Count == 0, overrides.Count == 0 && access.Add, false, false, false, false);
    }

    public static async Task InsertAsync(SqlConnection db, SqlTransaction tx, SessionResponse session,
        string key, Dictionary<string, string?> values, CancellationToken ct)
    {
        var group = await Database.QueryAsync(db, tx, """
            SELECT GroupCode,GroupNature FROM dbo.AcGroup WHERE GroupCode=@group AND Nature='Customer'
              AND NULLIF(RTRIM(GroupNature),'') IS NOT NULL
            """, ct, ("@group", values["GroupCode"]));
        if (group.Count != 1) throw new ApiFault(422, "invalid_customer_group", "Select an existing customer ledger group.");
        if (!Locations.Contains(values.GetValueOrDefault("Location")))
            throw new ApiFault(422, "invalid_customer_location", "Select Local, Central, Out of country or All.");
        var duplicate = await Database.QueryAsync(db, tx, """
            SELECT TOP (1) 1 AS Duplicate FROM dbo.SubGroup WITH(UPDLOCK,HOLDLOCK)
            WHERE Name=@name OR ManualCode=@manual
            """, ct, ("@name", values["Name"]), ("@manual", values["ManualCode"]));
        if (duplicate.Count != 0) throw new ApiFault(409, "master_duplicate", "A customer or account already uses that name or code.");

        await Database.ExecuteAsync(db, tx, """
            INSERT dbo.SubGroup(SubCode,Name,DisplayName,ManualCode,GroupCode,GroupNature,Nature,ActiveYN,Location,
                Site_Code,SiteList,CreditLimit,DueDays,FBTOnPer,FBTPer,U_Name,U_EntDt,U_AE)
            VALUES(@key,@name,@display,@manual,@group,@nature,'Customer','Y',@location,@site,'|' + @site + '|',0,0,0,0,@user,GETDATE(),'A');
            INSERT dbo.SubGroup2(SubCode,FatherName) VALUES(@key,'');
            """, ct, ("@key", key), ("@name", values["Name"]), ("@display", values["DisplayName"]),
            ("@manual", values["ManualCode"]), ("@group", group[0]["GroupCode"]), ("@nature", group[0]["GroupNature"]),
            ("@location", values["Location"]), ("@site", session.Site), ("@user", session.Username));
    }
}

public sealed class CustomerAccountLookupAccessPolicy(Database database, PocOptions options) : ILookupAccessPolicy
{
    public string Resource => CustomerAccountRules.Id;
    public async Task<bool> CanViewAsync(SessionResponse session, CancellationToken ct) =>
        (await CustomerAccountRules.AccessAsync(database, options, session, ct)).Add;
}
