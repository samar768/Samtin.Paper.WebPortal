using System.Globalization;
using System.Xml.Linq;
using Microsoft.Data.SqlClient;
using Techno.Paper.Api.Domain;
using Techno.Paper.Api.Infrastructure;
using Techno.Paper.Api.Middleware;

namespace Techno.Paper.Api.Services;

/// <summary>One invoice entry profile available under the user's ERP menu grants.</summary>
public sealed record InvoiceProfileResponse(string Id, string Label);

/// <summary>A bounded page of saved invoice summaries and the authorized profile filters.</summary>
public sealed record InvoiceListResponse(IReadOnlyList<InvoiceProfileResponse> Profiles,
    IReadOnlyList<Dictionary<string, string?>> Rows, bool HasNext, IReadOnlyList<string> AddProfiles);

/// <summary>The saved invoice values, without write or posting capabilities.</summary>
public sealed record InvoiceResponse(string Classification, Dictionary<string, string?> Header,
    IReadOnlyList<Dictionary<string, string?>> Lines);

/// <summary>One voucher available in the Windows invoice type lookup (FHP_Type).</summary>
public sealed record InvoiceVoucher(string Code, string Label);

/// <summary>One General invoice draft line entered in the item's stock unit.</summary>
public sealed record GeneralInvoiceDraftLine(string Item, decimal Quantity, decimal Rate);
/// <summary>Inputs to a read-only General invoice gross preview.</summary>
public sealed record GeneralInvoicePreviewRequest(string Buyer, string Location, IReadOnlyList<GeneralInvoiceDraftLine?> Lines);
/// <summary>Per-line quantities and gross amount before tax or expenses.</summary>
public sealed record GeneralInvoicePreviewLine(decimal? SecondaryQuantity, decimal Gross);
/// <summary>Server-calculated General invoice preview, not a posting or reservation.</summary>
public sealed record GeneralInvoicePreviewResponse(IReadOnlyList<GeneralInvoicePreviewLine> Lines, decimal Gross);

public interface IInvoiceService
{
    Task<IReadOnlyList<InvoiceVoucher>> VoucherTypesAsync(SessionResponse session, string profile, CancellationToken ct);
    Task<InvoiceListResponse> ListAsync(SessionResponse session, string? profile, string? search, int page,
        int pageSize, bool oldestFirst, CancellationToken ct);
    Task<InvoiceResponse> GetAsync(SessionResponse session, string? profile, string id, CancellationToken ct);
    Task<GeneralInvoicePreviewResponse> PreviewGeneralAsync(SessionResponse session, GeneralInvoicePreviewRequest request, CancellationToken ct);
}

public sealed class InvoiceService(Database database) : IInvoiceService
{
    /// <summary>Lookup resource shared by the Other, Reel and Sheet entry forms (kept for the existing term lookup role).</summary>
    internal const string InvoiceLookupResource = "sales-invoice-other";
    private const string VoucherSql = """
        SELECT V_Type, Description, Category FROM dbo.Voucher_Type
        WHERE Category IN ('INV','INVW') AND ISNULL(ActiveYN,'')<>'N'
        """;

    public async Task<IReadOnlyList<InvoiceVoucher>> VoucherTypesAsync(SessionResponse session, string profile, CancellationToken ct)
    {
        if (profile == "general" || !CanDraft(session, await NavigationService.ReadAccessAsync(database, session, ct), profile))
            throw new ApiFault(403, "invoice_draft_denied", "Invoice Add access is required for this invoice type.");
        await using var connection = await database.OpenAsync(false, ct);
        var rows = await Database.QueryAsync(connection, null, VoucherSql + "\nORDER BY Description,V_Type", ct);
        return rows.Select(row => new InvoiceVoucher(row["V_Type"]!.Trim(), row["Description"]?.Trim() ?? row["V_Type"]!.Trim())).ToArray();
    }

    internal static async Task<string> VoucherCategoryAsync(SqlConnection connection, string voucher, CancellationToken ct,
        SqlTransaction? transaction = null)
    {
        var rows = await Database.QueryAsync(connection, transaction, VoucherSql + "\nAND V_Type=@voucher", ct, ("@voucher", voucher));
        if (rows.Count != 1)
            throw new ApiFault(404, "invoice_voucher_unavailable", "Select an active invoice voucher from the invoice voucher list.");
        return rows[0]["Category"]!.Trim();
    }

    private sealed record Profile(string Id, string Label, string Menu, string EntryType);

    private static readonly Profile[] Profiles =
    [
        new("reel", "Reel", "MnuSaleInvoiceReel", "SB"),
        new("sheet", "Sheet", "MnuSaleInvoiceSheet", "SBS"),
        new("other", "Other", "MnuSaleInvoiceOther", "SBO"),
        new("general", "General", "MnuSaleInvoicegeneral", "SBO")
    ];

    internal static string? MenuHref(string module, string menu)
    {
        if (!module.Equals("Sales", StringComparison.OrdinalIgnoreCase)) return null;
        var profile = Profiles.FirstOrDefault(value => value.Menu.Equals(menu, StringComparison.OrdinalIgnoreCase));
        return profile is null ? null : $"/dashboard/sale-invoice?profile={profile.Id}";
    }

    internal static string Classification(string entryType) => entryType switch
    {
        "SB" => "reel", "SBS" => "sheet", "SBO" => "unresolved", _ => throw new PolicyConflictException()
    };

    private sealed record Scope(Profile[] Visible, Profile[] Selected, string Grants, string[] AddProfiles);

    internal static bool CanDraft(SessionResponse session, MenuAccess menu, string profile) =>
        !session.ReadOnly && profile is "general" or "other" or "reel" or "sheet" &&
        Profiles.FirstOrDefault(value => value.Id == profile) is { Menu: var name } &&
        NavigationRules.HasVisibleMenu(menu, "Sales", name) &&
        SalesRules.ResolveGrant(menu.Grants.Where(row => row.Module.Equals("Sales", StringComparison.OrdinalIgnoreCase) &&
            row.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Select(row => row.Permission))?.Contains('A') == true;

    internal static string? BuyerLookup(string location) => location switch
    {
        "local" => "invoice-general-buyers-local",
        "central" => "invoice-general-buyers-central",
        "foreign" => "invoice-general-buyers-foreign",
        _ => null
    };

    internal const string GeneralItemSql = """
        SELECT Code,Name,ManualCode,SKU,SecondryUnit,ConversionRate,Round_Truncate_Limit,SiteList
        FROM dbo.ItemMast WHERE ISNULL(ActiveYN,'Y')='Y' AND ISNULL(ItemNature,'')<>'N'
        """;

    private async Task<Scope> GetScopeAsync(SessionResponse session, string? profile, CancellationToken ct)
    {
        await using var control = await database.OpenAsync(true, ct);
        var menu = await NavigationService.ReadAccessAsync(control, null, session.Username, session.Company, ct);
        var allowed = Profiles.Where(p => NavigationRules.HasVisibleMenu(menu, "Sales", p.Menu)).ToArray();
        var selected = string.IsNullOrEmpty(profile) ? allowed : allowed.Where(p => p.Id == profile).ToArray();
        if (selected.Length == 0)
            throw new ApiFault(403, "invoice_view_denied", "You do not have View access to this Sales Invoice profile.");
        var grants = await Database.QueryAsync(control, null, """
            SELECT RTRIM(V_Type) AS Voucher, CONVERT(varchar(10), DATEADD(day, -VP_Days, GETDATE()), 23) AS Cutoff
            FROM dbo.User_Voucher_Permission WHERE User_Name=@user AND Comp_Code=@company AND Category='INV'
            """, ct, ("@user", session.Username), ("@company", session.Company));
        if (grants.Any(row => string.IsNullOrWhiteSpace(row["Voucher"]) || row["Cutoff"] is null) ||
            grants.GroupBy(row => row["Voucher"], StringComparer.OrdinalIgnoreCase).Any(group => group.Count() > 1))
            throw new ApiFault(409, "invoice_voucher_configuration", "Invoice voucher view grants require administrator review.");
        return new(allowed, selected, new XElement("grants", grants.Select(row =>
            new XElement("grant", new XAttribute("voucher", row["Voucher"]!), new XAttribute("cutoff", row["Cutoff"]!))))
            .ToString(SaveOptions.DisableFormatting), allowed.Select(p => p.Id).Where(id => CanDraft(session, menu, id)).ToArray());
    }

    private const string ScopedSale = """
        DECLARE @voucherGrants xml = @grants;
        WITH AuthorizedInvoices AS (
            SELECT s.*, COUNT(*) OVER (PARTITION BY s.DocId) AS Copies FROM dbo.Sale s
            WHERE s.Site_Code=@site AND s.V_Prefix=@prefix AND s.V_Date>=@start AND s.V_Date<DATEADD(day,1,@end)
              AND ((@reel=1 AND s.EntryType='SB') OR (@sheet=1 AND s.EntryType='SBS') OR (@other=1 AND s.EntryType='SBO'))
              AND EXISTS(SELECT 1 FROM dbo.Voucher_Type v WHERE v.V_Type=s.V_Type AND v.Category IN ('INV','INVW'))
              AND (@voucherGrants.exist('/grants/grant')=0 OR EXISTS(
                SELECT 1 FROM @voucherGrants.nodes('/grants/grant') AS g(entry)
                WHERE g.entry.value('@voucher','varchar(5)')=s.V_Type AND s.V_Date>=g.entry.value('@cutoff','date')))
        )
        """;

    private static (string Name, object? Value)[] Parameters(SessionResponse session, Scope scope) =>
    [
        ("@site", session.Site), ("@prefix", int.Parse(session.Prefix, CultureInfo.InvariantCulture)),
        ("@start", DateTime.ParseExact(session.StartDate, "yyyy-MM-dd", CultureInfo.InvariantCulture)),
        ("@end", DateTime.ParseExact(session.EndDate, "yyyy-MM-dd", CultureInfo.InvariantCulture)),
        ("@reel", scope.Selected.Any(p => p.EntryType == "SB")), ("@sheet", scope.Selected.Any(p => p.EntryType == "SBS")),
        ("@other", scope.Selected.Any(p => p.EntryType == "SBO")), ("@grants", scope.Grants)
    ];

    public async Task<InvoiceListResponse> ListAsync(SessionResponse session, string? profile, string? search, int page,
        int pageSize, bool oldestFirst, CancellationToken ct)
    {
        if (search?.Length > 100 || page is < 0 or > 10000)
            throw new ApiFault(400, "invalid_search", "Invalid invoice search or page.");
        ListingPolicy.ValidatePageSize(pageSize);
        var scope = await GetScopeAsync(session, profile, ct);
        await using var connection = await database.OpenAsync(false, ct);
        var direction = oldestFirst ? "ASC" : "DESC";
        var rows = await Database.QueryAsync(connection, null, ScopedSale + $"""

            , Found AS (
              SELECT s.DocId,s.RecId,s.V_Type,s.EntryType,CONVERT(varchar(10),s.V_Date,23) AS V_Date,
                s.PartyCode,p.Party,s.SerialNo,s.GAmount,s.NAmount,s.ApprovedBy,s.Transfered,s.ISGSTCancelled,
                s.Copies,
                ROW_NUMBER() OVER (ORDER BY s.V_Date {direction},s.DocId {direction}) AS RowNumber
              FROM AuthorizedInvoices s
              OUTER APPLY (SELECT MAX(g.Name) AS Party FROM dbo.SubGroup g WHERE g.SubCode=s.PartyCode) p
              WHERE @search='' OR CHARINDEX(@search,s.RecId)>0 OR CHARINDEX(@search,p.Party)>0
                OR CHARINDEX(@search,s.PartyCode)>0 OR CHARINDEX(@search,s.V_Type)>0 OR CHARINDEX(@search,s.SerialNo)>0
            )
            SELECT DocId,RecId,V_Type,EntryType,V_Date,PartyCode,Party,SerialNo,GAmount,NAmount,ApprovedBy,Transfered,ISGSTCancelled,Copies
            FROM Found WHERE RowNumber>@skip AND RowNumber<=@skip+@take ORDER BY RowNumber
            """, ct, [.. Parameters(session, scope), ("@search", search?.Trim() ?? ""), ("@skip", page * pageSize), ("@take", pageSize + 1)]);
        foreach (var row in rows)
        {
            if (row["Copies"] != "1") throw DuplicateDocument();
            row.Remove("Copies");
        }
        return new(scope.Visible.Select(p => new InvoiceProfileResponse(p.Id, p.Label)).ToArray(),
            rows.Take(pageSize).ToArray(), rows.Count > pageSize, scope.AddProfiles);
    }

    public async Task<InvoiceResponse> GetAsync(SessionResponse session, string? profile, string id, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 21)
            throw new ApiFault(400, "invalid_invoice_id", "Supply a valid Sales Invoice document ID.");
        var scope = await GetScopeAsync(session, profile, ct);
        await using var connection = await database.OpenAsync(false, ct);
        var headers = await Database.QueryAsync(connection, null, ScopedSale + """

            SELECT TOP (2) s.DocId,s.RecId,s.V_No,s.V_Type,s.EntryType,s.SaleType,s.V_Date,s.PartyCode,p.Party,s.PartyAddress,
                s.Consignee,c.ConsigneeName,s.SerialNo,s.BookNo,s.GRNo,s.GRDate,s.Transporter,
                s.DeliveryAt,a.DeliveryName,s.Through,s.VehicleNo,
                s.FromPlace,f.FromName,s.ToPlace,t.ToName,s.PrepDate,s.PrepTime,s.RemDate,s.RemTime,s.Godown,s.GIDocId,s.FormCode,s.Form31No,
                s.SupplimentYN,s.RefInvNo,s.RefOrdDocId,s.TotReels,s.TotWeight,s.KantaWT,s.GAmount,s.TaxAmt,s.NAmount,
                s.Remark,s.PreparedBy,s.ModifiedBy,s.ApprovedBy,s.Transfered,s.ISGSTCancelled,s.Copies,
                s.PolicyNo,s.Excise,v.VoucherName,tf.FormName,tr.TransporterName,g.GodownName,gate.GateEntryNo,c.ConsigneeCity
            FROM AuthorizedInvoices s
            OUTER APPLY (SELECT MAX(g.Name) AS Party FROM dbo.SubGroup g WHERE g.SubCode=s.PartyCode) p
            OUTER APPLY (SELECT MAX(g.Name) AS ConsigneeName,MAX(city.CityName) AS ConsigneeCity
                         FROM dbo.SubGroup g LEFT JOIN dbo.City city ON city.CityCode=g.CityCode WHERE g.SubCode=s.Consignee) c
            OUTER APPLY (SELECT MAX(g.Name) AS DeliveryName FROM dbo.SubGroup g WHERE g.SubCode=s.DeliveryAt) a
            OUTER APPLY (SELECT MAX(city.CityName) AS FromName FROM dbo.City city WHERE city.CityCode=s.FromPlace) f
            OUTER APPLY (SELECT MAX(city.CityName) AS ToName FROM dbo.City city WHERE city.CityCode=s.ToPlace) t
            OUTER APPLY (SELECT MAX(vt.Description) AS VoucherName FROM dbo.Voucher_Type vt WHERE vt.V_Type=s.V_Type) v
            OUTER APPLY (SELECT MAX(form.Form_Desc) AS FormName FROM dbo.TaxForms form WHERE form.Form_Code=s.FormCode) tf
            OUTER APPLY (SELECT MAX(sg.Name) AS TransporterName FROM dbo.SubGroup sg WHERE sg.SubCode=s.Transporter) tr
            OUTER APPLY (SELECT MAX(gm.GodName) AS GodownName FROM dbo.GodownMast gm WHERE gm.GodCode=s.Godown AND gm.Site_Code=@site) g
            OUTER APPLY (SELECT CASE WHEN COUNT(*)=1 THEN MAX(CONCAT(gi.RecId,'-',gi.Site_Code)) END AS GateEntryNo
                         FROM dbo.GateInOut gi WHERE gi.DocId=s.GIDocId AND gi.Site_Code=@site) gate
            WHERE s.DocId=@id
            """, ct, [.. Parameters(session, scope), ("@id", id)]);
        if (headers.Count == 0) throw new ApiFault(404, "invoice_not_found", "Sales Invoice was not found in the current scope.");
        if (headers.Count != 1 || headers[0]["Copies"] != "1") throw DuplicateDocument();
        var header = headers[0];
        header.Remove("Copies");
        const int maxLines = 2000;
        var lines = await Database.QueryAsync(connection, null, """
            SELECT TOP (@limit) d.V_SNo,d.OrdDocID,d.ItemCode,d.ItemDesc,i.ItemName,d.Qty,d.Reel,d.Rate,d.Amount,
                d.ReelNo,d.ReelFromDocId,d.SizeReel,d.SizeHeight,d.SizeUnit,d.GSM,d.BF,d.Grain,d.RimWeight,
                d.RimPerBndl,d.Sheets,d.SecondryUnit,d.XBaseRate,d.SECURate,d.ItemType,d.LandedRate_Ac,d.LandedValue_Ac,i.SKU
            FROM dbo.SaleDetail d OUTER APPLY (SELECT MAX(m.Name) AS ItemName,MAX(m.SKU) AS SKU FROM dbo.ItemMast m WHERE m.Code=d.ItemCode) i
            WHERE d.DocId=@id AND d.V_Type=@voucher AND d.Site_Code=@site AND d.V_Date=@date AND d.RecId=@reference
            ORDER BY d.V_SNo
            """, ct, ("@limit", maxLines + 1), ("@id", header["DocId"]), ("@voucher", header["V_Type"]),
            ("@site", session.Site), ("@date", DateTime.Parse(header["V_Date"]!, CultureInfo.InvariantCulture)),
            ("@reference", header["RecId"]));
        if (lines.Count > maxLines)
            throw new ApiFault(422, "invoice_line_limit", "This invoice exceeds the supported read-only line limit.");
        if (lines.Select(row => row["V_SNo"]).Distinct().Count() != lines.Count) throw DuplicateDocument();
        var classification = Classification(header["EntryType"]!.Trim().ToUpperInvariant());
        return new(classification, header, lines);
    }

    private static ApiFault DuplicateDocument() =>
        new(409, "invoice_duplicate_key", "Duplicate invoice identifiers require administrator review.");

    internal static string? GeneralBuyerSql(string id)
    {
        var location = id switch
        {
            "invoice-general-buyers-local" => "W",
            "invoice-general-buyers-central" => "O",
            "invoice-general-buyers-foreign" => "C", _ => null
        };
        return location is null ? null : $"""
            SELECT sg.SubCode,sg.Name,sg.ManualCode,c.CityName,d.Name AS Distributor,dc.CityName AS DistributorCity,sg.SiteList
            FROM dbo.SubGroup sg LEFT JOIN dbo.City c ON sg.CityCode=c.CityCode
            LEFT JOIN dbo.SubGroup d ON sg.Distributor=d.SubCode LEFT JOIN dbo.City dc ON d.CityCode=dc.CityCode
            WHERE sg.Nature IN ('Customer','Agent') AND ISNULL(sg.ActiveYN,'Y')<>'N' AND sg.Location IN ('{location}','N')
            """;
    }

    public async Task<GeneralInvoicePreviewResponse> PreviewGeneralAsync(SessionResponse session, GeneralInvoicePreviewRequest request, CancellationToken ct)
    {
        var menu = await NavigationService.ReadAccessAsync(database, session, ct);
        if (!CanDraft(session, menu, "general"))
            throw new ApiFault(403, "invoice_draft_denied", "You do not have Add access for General invoices in this context.");
        var buyerSql = GeneralBuyerSql(BuyerLookup(request.Location) ?? "");
        if (buyerSql is null || string.IsNullOrWhiteSpace(request.Buyer) || request.Buyer.Length > 10 || request.Lines is not { Count: >= 1 and <= 100 })
            throw new ApiFault(422, "invoice_draft_input", "Select a buyer and location, and enter 1 to 100 invoice lines.");
        var lines = request.Lines.Select((line, index) =>
        {
            if (line is null || string.IsNullOrWhiteSpace(line.Item) || line.Item.Length > 10)
                throw ApiFault.At(422, "invoice_draft_input", "Select an eligible item.", $"lines[{index}].item");
            if (line.Quantity is <= 0 or > 9999999 || line.Rate is < 0 or > 9999999 ||
                decimal.Round(line.Quantity, 3) != line.Quantity || decimal.Round(line.Rate, 3) != line.Rate)
                throw ApiFault.At(422, "invoice_line_range", "Enter a positive SKU quantity and a nonnegative rate, both at most 9,999,999 with up to 3 decimal places.", $"lines[{index}]");
            return line;
        }).ToArray();
        await using var connection = await database.OpenAsync(false, ct);
        var buyer = await Database.QueryAsync(connection, null, $"""
            SELECT TOP (2) s.SubCode FROM ({buyerSql}) s
            WHERE s.SubCode=@code AND CHARINDEX('|' + @site + '|',s.SiteList)>0
            """, ct, ("@code", request.Buyer), ("@site", session.Site));
        if (buyer.Count != 1)
            throw ApiFault.At(422, "invoice_buyer_unavailable", "The buyer is not available for this location and site.", "buyer");
        var keys = lines.Select((_, index) => $"(@item{index}, {index})");
        var items = await Database.QueryAsync(connection, null, $"""
            SELECT k.LineIndex,s.ConversionRate,s.Round_Truncate_Limit FROM ({GeneralItemSql}) s
            JOIN (VALUES {string.Join(",", keys)}) k(Code,LineIndex) ON k.Code=s.Code
            WHERE CHARINDEX('|' + @site + '|',s.SiteList)>0
            """, ct, [("@site", session.Site), .. lines.Select((line, index) => ($"@item{index}", (object?)line.Item))]);
        var byLine = items.ToLookup(row => row["LineIndex"]);
        var result = lines.Select((line, index) =>
        {
            var matches = byLine[index.ToString(CultureInfo.InvariantCulture)].ToArray();
            if (matches.Length != 1)
                throw ApiFault.At(422, "invoice_item_unavailable", "This item is not available for the selected site.", $"lines[{index}].item");
            var item = matches[0];
            if (!decimal.TryParse(item["ConversionRate"] ?? "0", NumberStyles.Float, CultureInfo.InvariantCulture, out var factor) ||
                !int.TryParse(item["Round_Truncate_Limit"] ?? "0", NumberStyles.Integer, CultureInfo.InvariantCulture, out var scale) ||
                scale > 15 || factor is < 0 or > 999999999)
                throw ApiFault.At(422, "invoice_conversion_configuration", "The item conversion configuration requires review.", $"lines[{index}].item");
            return CalculateGeneralLine(line, factor, scale);
        }).ToArray();
        return new(result, GeneralGross(result));
    }

    internal static GeneralInvoicePreviewLine CalculateGeneralLine(GeneralInvoiceDraftLine line, decimal factor, int scale) =>
        new(factor > 0 ? decimal.Round(line.Quantity * factor, scale > 0 ? scale : 2) : null,
            decimal.Round(line.Quantity * line.Rate, 3, MidpointRounding.AwayFromZero));

    internal static decimal GeneralGross(IEnumerable<GeneralInvoicePreviewLine> lines) =>
        lines.Aggregate(0m, (total, line) => decimal.Round(total + line.Gross, 2, MidpointRounding.AwayFromZero));
}
