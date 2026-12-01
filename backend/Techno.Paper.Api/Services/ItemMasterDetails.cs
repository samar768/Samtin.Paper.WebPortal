using System.Globalization;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Techno.Paper.Api.Infrastructure;
using Techno.Paper.Api.Middleware;

namespace Techno.Paper.Api.Services;

internal static class ItemMasterDetails
{
    public static async Task<ItemDetailsResponse> ReadAsync(SqlConnection db, SqlTransaction? transaction,
        string? key, bool canViewStock, CancellationToken ct)
    {
        if (key is null) return new([], [], false);
        var vendors = await Database.QueryAsync(db, transaction,
            "SELECT SuppCode,LPRate,LandedRate,Remark FROM dbo.ItemSupp WHERE ItemCode=@key ORDER BY SuppCode", ct, ("@key", key));
        var specs = await Database.QueryAsync(db, transaction,
            "SELECT SpeciCode,Value FROM dbo.ItemSpeci WHERE ItemCode=@key ORDER BY SpeciCode", ct, ("@key", key));
        return new(vendors.Select(r => new ItemVendor(r["SuppCode"]!, r["LPRate"], r["LandedRate"], r["Remark"])).ToArray(),
            specs.Select(r => new ItemSpecification(r["SpeciCode"]!, r["Value"]!)).ToArray(), canViewStock);
    }

    public static async Task<bool> CanViewStockAsync(Database database, SessionResponse session, CancellationToken ct)
    {
        await using var control = await database.OpenAsync(true, ct);
        var access = await NavigationService.ReadAccessAsync(control, null, session.Username, session.Company, ct);
        if (!NavigationRules.HasVisibleMenu(access, "Accounts", "MnuStockReport")) return false;
        var group = await Database.QueryAsync(control, null, """
            SELECT TOP (1) 1 AS Allowed FROM dbo.User_Control_Permission
            WHERE UserName=@user AND Comp_Code IN (@company,'') AND MnuModule='Master' AND MnuName='MnuItemMaster'
              AND RTRIM(GroupText)='Stock Summary' AND RTRIM(GroupName)='GroupBox3'
            """, ct, ("@user", session.Username), ("@company", session.Company));
        return group.Count != 0;
    }

    public static async Task SaveAsync(SqlConnection db, SqlTransaction transaction, string key, SessionResponse session,
        ItemDetailsChange change, ItemDetailsResponse before, CancellationToken ct)
    {
        static ApiFault Invalid(string message) => new(422, "invalid_item_details", message);
        static string Text(string? value, string field, int length) =>
            (string?)MetadataService.Validate(new FieldResponse(field, "item", field, "varchar", false, length, 0, 0, null, true), value) ?? "";
        static object? Rate(string? raw)
        {
            var value = MetadataService.Validate(new FieldResponse("Rate", "item", "Rate", "float", false, 0, 0, 0, null, true), raw);
            if (value is decimal rate && rate < 0) throw Invalid("Vendor rates cannot be negative.");
            return value;
        }
        if (change.Vendors is { } vendors)
        {
            if (vendors.Count > 100 || vendors.Any(row => row is null || string.IsNullOrWhiteSpace(row.Code)) ||
                vendors.Select(row => row.Code.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != vendors.Count)
                throw Invalid("Choose a supplier on each row. Duplicate suppliers and more than 100 rows are not allowed.");
            var codes = vendors.Select(row => row.Code.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var row in before.Vendors.Where(row => !codes.Contains(row.Code)))
                await Database.ExecuteAsync(db, transaction, "DELETE FROM dbo.ItemSupp WHERE ItemCode=@key AND SuppCode=@code", ct,
                    ("@key", key), ("@code", row.Code));
            foreach (var row in vendors)
            {
                var code = Text(row.Code.Trim(), "Supplier", 10);
                var prior = before.Vendors.FirstOrDefault(prior => prior.Code.Equals(code, StringComparison.OrdinalIgnoreCase));
                if (prior == row) continue;
                if (prior is null)
                {
                    var reference = await Database.QueryAsync(db, transaction, """
                        SELECT SubCode FROM dbo.SubGroup WHERE SubCode=@code AND Nature='Supplier'
                        AND ISNULL(ActiveYN,'Y')='Y' AND CHARINDEX('|' + @site + '|',SiteList)>0
                        """, ct, ("@code", code), ("@site", session.Site));
                    if (reference.Count != 1) throw Invalid("Choose an active supplier for the current site.");
                    code = reference[0]["SubCode"]!;
                }
                var sql = prior is null
                    ? "INSERT dbo.ItemSupp(ItemCode,SuppCode,LPRate,LandedRate,Remark) VALUES(@key,@code,@purchase,@landed,@remark)"
                    : "UPDATE dbo.ItemSupp SET LPRate=@purchase,LandedRate=@landed,Remark=@remark WHERE ItemCode=@key AND SuppCode=@code";
                await Database.ExecuteAsync(db, transaction, sql, ct, ("@key", key), ("@code", code),
                    ("@purchase", Rate(row.PurchaseRate)), ("@landed", Rate(row.LandedRate)), ("@remark", Text(row.Remark, "Remark", 100)));
            }
        }
        if (change.Specifications is { } specs)
        {
            if (specs.Count > 100 || specs.Any(row => row is null || string.IsNullOrWhiteSpace(row.Code) || row.Value is null) ||
                specs.Select(row => row.Code.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != specs.Count)
                throw Invalid("Choose a specification on each row. Duplicate specifications and more than 100 rows are not allowed.");
            var codes = specs.Select(row => row.Code.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var row in before.Specifications.Where(row => !codes.Contains(row.Code)))
                await Database.ExecuteAsync(db, transaction, "DELETE FROM dbo.ItemSpeci WHERE ItemCode=@key AND SpeciCode=@code", ct,
                    ("@key", key), ("@code", row.Code));
            foreach (var row in specs)
            {
                var code = Text(row.Code.Trim(), "Specification", 6);
                var prior = before.Specifications.FirstOrDefault(prior => prior.Code.Equals(code, StringComparison.OrdinalIgnoreCase));
                if (prior == row) continue;
                if (prior is null)
                {
                    var reference = await Database.QueryAsync(db, transaction, "SELECT Code FROM dbo.SpecificationsMast WHERE Code=@code",
                        ct, ("@code", code));
                    if (reference.Count != 1) throw Invalid("Choose an existing specification.");
                    code = reference[0]["Code"]!;
                }
                var sql = prior is null
                    ? "INSERT dbo.ItemSpeci(ItemCode,SpeciCode,Value,U_Name,U_EntDt,U_AE) VALUES(@key,@code,@value,@user,GETDATE(),'A')"
                    : "UPDATE dbo.ItemSpeci SET Value=@value,U_Name=@user,U_EntDt=GETDATE(),U_AE='E' WHERE ItemCode=@key AND SpeciCode=@code";
                await Database.ExecuteAsync(db, transaction, sql, ct, ("@key", key), ("@code", code),
                    ("@value", Text(row.Value, "Default value", 100)), ("@user", session.Username));
            }
        }
    }

    public static void Audit(Dictionary<string, string?> values, ItemDetailsChange change, ItemDetailsResponse data)
    {
        if (change.Vendors is not null) values["Approved Vendors"] = JsonSerializer.Serialize(data.Vendors);
        if (change.Specifications is not null) values["Specifications"] = JsonSerializer.Serialize(data.Specifications);
    }

    public static async Task<ItemStockResponse> StockAsync(SqlConnection db, SqlTransaction transaction, string key,
        SessionResponse session, string? unit, CancellationToken ct)
    {
        var from = DateOnly.ParseExact(session.StartDate, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var to = DateOnly.ParseExact(session.EndDate, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var stock = (await Database.QueryAsync(db, transaction, """
            WITH Movement AS (
                SELECT COALESCE(ROUND(SUM(CASE WHEN V_Date<@from THEN RecQty END),7),0)
                     - COALESCE(ROUND(SUM(CASE WHEN V_Date<@from THEN IssueQty END),7),0) AS OQ,
                    COALESCE(SUM(CASE WHEN V_Date<@from AND EType_IR='R' THEN ROUND(FifoValue,7)
                                      WHEN V_Date<@from AND EType_IR='I' THEN -ROUND(FifoValue,7) END),0) AS OV,
                    COALESCE(SUM(CASE WHEN V_Date>=@from THEN ROUND(RecQty,7) END),0) AS RQ,
                    COALESCE(SUM(CASE WHEN V_Date>=@from AND EType_IR='R' THEN ROUND(FifoValue,7) END),0) AS RV,
                    COALESCE(SUM(CASE WHEN V_Date>=@from THEN ROUND(IssueQty,7) END),0) AS IQ,
                    COALESCE(SUM(CASE WHEN V_Date>=@from AND EType_IR='I' THEN ROUND(FifoValue,7) END),0) AS IV
                FROM dbo.Stock WHERE ItemCode=@key AND Site_Code=@site AND V_Date<=@until
            )
            SELECT OQ,OV,RQ,RV,IQ,IV FROM Movement
            """, ct, ("@key", key), ("@site", session.Site), ("@from", from.ToDateTime(TimeOnly.MinValue)),
            ("@until", to.ToDateTime(TimeOnly.MinValue)))).Single();
        double Rounded(string column, int digits) => double.Parse(double.Parse(stock[column]!, CultureInfo.InvariantCulture)
            .ToString($"F{digits}", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        string Display(double value, int digits) => value.ToString($"F{digits}", CultureInfo.InvariantCulture);
        var (oq, ov, rq, rv, iq, iv) = (Rounded("OQ", 3), Rounded("OV", 2), Rounded("RQ", 3),
            Rounded("RV", 2), Rounded("IQ", 3), Rounded("IV", 2));
        return new(session.Site, session.StartDate, session.EndDate, unit, Display(oq, 3), Display(ov, 2),
            Display(rq, 3), Display(rv, 2), Display(iq, 3), Display(iv, 2), Display(oq + rq - iq, 3), Display(ov + rv - iv, 2));
    }
}
