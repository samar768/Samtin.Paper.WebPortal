using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Techno.Paper.Api.Infrastructure;
using Techno.Paper.Api.Middleware;

namespace Techno.Paper.Api.Services;

internal static class ItemMasterRules
{
    public const string Id = "item-master";
    public const string Menu = "MnuItemMaster";
    public const string Scope = "AND ISNULL(ItemNature,'')<>'N' AND CHARINDEX('|' + @site + '|',SiteList)>0";

    /// <summary>
    /// A transaction item help that may create an item inline. Types limits the item category types the help lists (null: any);
    /// GroupLookup narrows the Item Group help to those types so a created item is always selectable.
    /// </summary>
    internal sealed record LookupCreateRule(IReadOnlySet<string>? Types, string? GroupLookup, string Document);

    internal static readonly IReadOnlyDictionary<string, LookupCreateRule> CreateLookups = new Dictionary<string, LookupCreateRule>
    {
        ["items"] = new(new HashSet<string> { "FM" }, "item-master-finished-groups", "Sales Order"),
        ["sio-items"] = new(null, null, "Sales Invoice (Other)"),
        ["sir-items"] = new(new HashSet<string> { "FM", "SV", "FT" }, "item-master-sale-groups", "Sales Invoice (Reel)"),
        ["sis-items"] = new(new HashSet<string> { "FM" }, "item-master-finished-groups", "Sales Invoice (Sheet)")
    };

    internal static void CheckLookupType(string lookupId, string? itemType)
    {
        var rule = CreateLookups[lookupId];
        if (rule.Types is not null && !rule.Types.Contains(itemType ?? ""))
            throw Invalid("Item group", rule.Types.Count == 1
                ? $"choose a finished product group for {rule.Document}."
                : $"choose a finished product, service or freight group for {rule.Document}.");
    }

    public static readonly FieldResponse[] Fields =
    [
        Text("ManualCode", "Item code", 21),
        Text("Name", "Item name", 50, true),
        Text("DispName", "Display name", 100),
        Text("ItemDesc", "Description", 250),
        Text("ItemGroup", "Item group", 6, true, "item-master-groups"),
        Text("ItemType", "Category", 2) with { Writable = false },
        Text("TarrifSHNo", "Tariff", 6, true, "item-master-tariffs"),
        Text("VatCode", "VAT code", 6, lookup: "item-master-vat"),
        Text("ActiveYN", "Active", 1, lookup: "item-master-yes-no"),
        Text("SKU", "Stock unit", 6, true, "item-master-units"),
        Text("SecondryUnit", "Secondary unit", 6, lookup: "item-master-units"),
        Number("ConversionRate", "Conversion rate"),
        Number("LRate", "Purchase rate"),
        Number("MinStock", "Minimum stock"),
        Number("MaxStock", "Maximum stock"),
        Number("ReOrder", "Reorder level"),
        Text("LotNoYN", "Lot number required", 1, true, "item-master-yes-no"),
        Text("ItemID", "Paper Item ID", 21) with { Writable = false },
        Text("Varity", "Variety", 6, lookup: "item-master-varieties"),
        Text("GSM", "GSM", 6, lookup: "item-master-gsm"),
        Text("SizeWidth", "Width", 4), Text("SizeLength", "Length", 4),
        Text("Grain", "Grain", 1, lookup: "item-master-grain"),
        Text("Sheets", "Sheets", 3), Text("RimWeight", "Ream weight", 3)
    ];

    private static FieldResponse Text(string key, string label, int length, bool required = false, string? lookup = null) =>
        new(key, "master", label, "varchar", required, length, 0, 0, null, true, lookup);

    private static FieldResponse Number(string key, string label) =>
        new(key, "master", label, "float", false, 0, 0, 0, null, true);

    private static readonly string[] PaperFields = ["Varity", "GSM", "SizeWidth", "SizeLength", "Grain", "Sheets", "RimWeight"];

    public static async Task<MasterCapabilitiesResponse> AccessAsync(Database database, PocOptions options, SessionResponse session, CancellationToken ct)
    {
        var access = await MasterAccess.ReadAsync(database, options, session, "Master", Menu, ct);
        if (!access.View) return access;
        await using var control = await database.OpenAsync(true, ct);
        var restricted = await Database.QueryAsync(control, null,
            """
            SELECT TOP (1) 1 AS Restricted FROM dbo.User_Control_Permission
            WHERE UserName=@user AND Comp_Code IN (@company,'') AND MnuModule='Master' AND MnuName=@menu
              AND ISNULL(RTRIM(GroupText),'')<>'Stock Summary'
            """, ct, ("@user", session.Username), ("@company", session.Company), ("@menu", Menu));
        return restricted.Count == 0 ? access with { Delete = false, Print = false } :
            new(false, false, false, false, false, false);
    }

    public static async Task<bool> CanEditUnitAsync(SqlConnection connection, SqlTransaction? transaction, string site, CancellationToken ct)
    {
        var rows = await Database.QueryAsync(connection, transaction,
            "SELECT UnitEditable FROM dbo.Enviro WHERE Site_Code=@site", ct, ("@site", site));
        if (rows.Count != 1) throw new ApiFault(409, "item_configuration", "Review the current site's Environment Settings before editing items.");
        return !string.Equals(rows[0]["UnitEditable"]?.Trim(), "N", StringComparison.OrdinalIgnoreCase);
    }

    public static async Task PrepareAsync(SqlConnection connection, SqlTransaction transaction, string? recordId,
        string site, Dictionary<string, string?> values, Dictionary<string, string?>? before, CancellationToken ct)
    {
        bool Changed(string field) => before is null || values[field] != before[field];
        foreach (var field in Fields.Where(field => field.Writable))
        {
            if (!Changed(field.Key)) continue;
            values[field.Key] = values[field.Key]?.Trim() is { Length: > 0 } text ? text : null;
            _ = MetadataService.Validate(field, values[field.Key]);
        }
        if (before is not null && Changed("SKU") && !await CanEditUnitAsync(connection, transaction, site, ct))
            throw Invalid("SKU", "The stock unit cannot be changed under this site's settings.");
        foreach (var field in new[] { "LotNoYN", "ActiveYN" })
            if (Changed(field) && values[field] is not ("Y" or "N"))
                throw Invalid(field, "Select Yes or No.");
        foreach (var field in new[] { "ConversionRate", "LRate", "MinStock", "MaxStock", "ReOrder" })
            if (Changed(field) && decimal.TryParse(values[field], CultureInfo.InvariantCulture, out var number) && number < 0)
                throw Invalid(field, "Enter zero or a positive value.");

        if (Changed("ItemGroup"))
        {
            var group = await Database.QueryAsync(connection, transaction,
                """
                SELECT c.Type FROM dbo.ItemGroup g JOIN dbo.ItemCat c ON c.Code=g.CatCode
                JOIN dbo.ItemType t ON t.Code=c.Type WHERE g.Code=@code
                """, ct, ("@code", values["ItemGroup"]));
            values["ItemType"] = group.SingleOrDefault()?.GetValueOrDefault("Type")
                ?? throw Invalid("ItemGroup", "Choose an item group with a valid category.");
        }

        async Task<string?> Resolve(string field, string sql)
        {
            if (values[field] is null) return null;
            var rows = await Database.QueryAsync(connection, transaction, sql, ct, ("@code", values[field]));
            return rows.SingleOrDefault()?.GetValueOrDefault("Name")?.Trim() ??
                throw Invalid(field, "Choose an existing lookup value.");
        }
        foreach (var (field, sql) in new (string, string)[]
        {
            ("TarrifSHNo", "SELECT Code AS Name FROM dbo.TariffMast WHERE Code=@code"),
            ("VatCode", "SELECT Code AS Name FROM dbo.VatCodeMast WHERE Code=@code"),
            ("SKU", "SELECT Unit AS Name FROM dbo.UnitMast WHERE Unit=@code"),
            ("SecondryUnit", "SELECT Unit AS Name FROM dbo.UnitMast WHERE Unit=@code")
        })
            if (Changed(field)) values[field] = await Resolve(field, sql);

        if (Changed("ItemGroup") || PaperFields.Any(Changed))
        {
            bool hasPaper = PaperFields.Any(field => !string.IsNullOrWhiteSpace(values[field]));
            if (hasPaper && values["ItemType"] is not ("FM" or "SF"))
                throw Invalid("ItemGroup", "Paper details are only valid for finished or semi-finished items. Clear them before changing the group.");
            if (hasPaper)
            {
                var variety = await Resolve("Varity", "SELECT Name FROM dbo.VarityMast WHERE Code=@code");
                var gsm = await Resolve("GSM", "SELECT Name FROM dbo.GSMMast WHERE Code=@code");
                values["ItemID"] = PaperId(variety, gsm, values["SizeWidth"], values["SizeLength"],
                    values["Grain"], values["Sheets"], values["RimWeight"]);
                values["ManualCode"] = values["ItemID"];
            }
            else values["ItemID"] = null;
        }
        if (!string.IsNullOrEmpty(values["ItemID"]) && values["ManualCode"] != values["ItemID"] && Changed("ManualCode"))
            throw Invalid("ManualCode", "The item code is generated from the paper details.");
        if (values["ManualCode"] is null && before is null)
        {
            var rows = await Database.QueryAsync(connection, transaction,
                """
                SELECT MAX(CONVERT(decimal(21,0),ManualCode))+1 AS NextCode
                FROM dbo.ItemMast WITH(UPDLOCK,HOLDLOCK)
                WHERE ManualCode<>'' AND ManualCode COLLATE Latin1_General_BIN2 NOT LIKE '%[^0-9]%'
                """, ct);
            values["ManualCode"] = rows.Single()["NextCode"] ?? "1";
        }
        if (values["ManualCode"] is null && Changed("ManualCode"))
            throw Invalid("ManualCode", "Enter an item code.");
        var duplicate = await Database.QueryAsync(connection, transaction,
            """
            SELECT TOP (1) 1 AS Duplicate FROM dbo.ItemMast WITH(UPDLOCK,HOLDLOCK)
            WHERE (@id IS NULL OR Code<>@id) AND (Name=@name OR ManualCode=@manual)
            """, ct, ("@id", recordId), ("@name", values["Name"]), ("@manual", values["ManualCode"]));
        if (duplicate.Count != 0)
            throw new ApiFault(409, "item_duplicate", "An item already uses this name or item code.");
    }

    internal static string PaperId(string? variety, string? gsm, string? width, string? length, string? grain, string? sheets, string? weight)
    {
        if (variety is null || variety.Length < 3 || variety[..3].Trim().Length != 3)
            throw Invalid("Varity", "Choose a variety whose name starts with three characters.");
        if (gsm is null || !Regex.IsMatch(gsm, "^[0-9]{1,3}$"))
            throw Invalid("GSM", "Choose a GSM with one to three digits.");
        static string FixedDigits(string key, string? value, int length) =>
            value is not null && value.Length == length && value.All(char.IsAsciiDigit) ? value
                : throw Invalid(key, $"Enter exactly {length} digits.");
        if (grain is not ("L" or "S")) throw Invalid("Grain", "Select Long or Short grain.");
        return variety[..3] + gsm.PadLeft(3, '0') + FixedDigits("SizeWidth", width, 4) + FixedDigits("SizeLength", length, 4) +
            grain + FixedDigits("Sheets", sheets, 3) + FixedDigits("RimWeight", weight, 3);
    }

    private static ApiFault Invalid(string field, string message) => new(422, "invalid_item_field", $"{field}: {message}");
}

public sealed class ItemMasterLookupAccessPolicy(Database database, PocOptions options) : ILookupAccessPolicy
{
    public string Resource => ItemMasterRules.Id;
    public async Task<bool> CanViewAsync(SessionResponse session, CancellationToken ct)
    {
        if (!(await ItemMasterRules.AccessAsync(database, options, session, ct)).View) return false;
        await using var connection = await database.OpenAsync(false, ct);
        var registration = await Database.QueryAsync(connection, null,
            """
            SELECT 1 AS Enabled FROM webpoc.MasterRegistration r JOIN webpoc.MasterDefinition d
              ON d.MasterId=r.Id AND d.Revision=r.ActiveRevision
            WHERE r.Id=@id AND r.Enabled=1
            """, ct, ("@id", ItemMasterRules.Id));
        return registration.Count == 1;
    }
}
