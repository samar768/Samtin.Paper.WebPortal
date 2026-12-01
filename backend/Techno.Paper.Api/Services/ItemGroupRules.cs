using Microsoft.Data.SqlClient;
using Techno.Paper.Api.Infrastructure;
using Techno.Paper.Api.Middleware;

namespace Techno.Paper.Api.Services;

internal static class ItemGroupRules
{
    public const string Id = "item-groups";
    public const string Menu = "MnuItemGroupMaster";
    public const string CategoryLookup = "item-group-categories";

    public static readonly FieldResponse[] Fields =
    [
        new("Name", "master", "Group name", "varchar", true, 35, 0, 0, null, true),
        new("TarrifSHNo", "master", "Manual code", "varchar", true, 10, 0, 0, null, true),
        new("CatCode", "master", "Item category", "varchar", true, 6, 0, 0, null, true, CategoryLookup)
    ];

    public static async Task<MasterCapabilitiesResponse> AccessAsync(
        Database database, PocOptions options, SessionResponse session, CancellationToken ct)
    {
        var access = await MasterAccess.ReadAsync(database, options, session, "Master", Menu, ct);
        if (!access.View) return access;
        await using var control = await database.OpenAsync(true, ct);
        var overrides = await Database.QueryAsync(control, null, """
            SELECT TOP (1) 1 AS HasOverride FROM dbo.User_Control_Permission
            WHERE UserName=@user AND Comp_Code IN (@company,'') AND MnuModule='Master' AND MnuName=@menu
            """, ct, ("@user", session.Username), ("@company", session.Company), ("@menu", Menu));
        if (overrides.Count != 0)
            throw new ApiFault(403, "master_control_permissions",
                "Item Group has desktop field permissions that require administrator review before web access.");
        return access;
    }

    public static async Task ValidateCategoryAsync(SqlConnection db, SqlTransaction tx, string? id,
        string? previousCategory, string? category, CancellationToken ct)
    {
        var rows = await Database.QueryAsync(db, tx, """
            SELECT c.Code,c.[Type] FROM dbo.ItemCat c JOIN dbo.ItemType t ON t.Code=c.[Type]
            WHERE c.Code=@category OR c.Code=@previous
            """, ct, ("@category", category), ("@previous", previousCategory));
        var selected = rows.Where(row => string.Equals(row["Code"], category, StringComparison.OrdinalIgnoreCase)).ToList();
        if (selected.Count != 1)
            throw new ApiFault(422, "invalid_item_group_category", "Select an existing item category with a valid item type.");
        if (id is null || string.Equals(previousCategory, selected[0]["Code"], StringComparison.OrdinalIgnoreCase)) return;
        var previous = rows.Where(row => string.Equals(row["Code"], previousCategory, StringComparison.OrdinalIgnoreCase)).ToList();
        if ((previous.Count != 1 || previous[0]["Type"] != selected[0]["Type"]) && await InUseAsync(db, tx, id, ct))
            throw new ApiFault(409, "item_group_type_in_use",
                "This group is in use. Select a category with the same item type.");
    }

    public static async Task<bool> InUseAsync(SqlConnection db, SqlTransaction tx, string id, CancellationToken ct) =>
        (await Database.QueryAsync(db, tx, """
            SELECT 1 AS InUse WHERE EXISTS(SELECT 1 FROM dbo.ItemMast WHERE ItemGroup=@key)
               OR EXISTS(SELECT 1 FROM dbo.PhysicalStock WHERE ItemGroup=@key OR CHARINDEX('|' + @key + '|',ItemGroup)>0)
            """, ct, ("@key", id))).Count != 0;
}

public sealed class ItemGroupLookupAccessPolicy(Database database, PocOptions options) : ILookupAccessPolicy
{
    public string Resource => ItemGroupRules.Id;
    public async Task<bool> CanViewAsync(SessionResponse session, CancellationToken ct) =>
        (await ItemGroupRules.AccessAsync(database, options, session, ct)).View;
}
