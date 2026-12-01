using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Techno.Paper.Api.Domain;
using Techno.Paper.Api.Infrastructure;
using Techno.Paper.Api.Middleware;
using static Techno.Paper.Api.Services.InvoiceValues;

namespace Techno.Paper.Api.Services;

public interface ISalesInvoiceService
{
    Task<SalesInvoiceDocument> NewAsync(SessionResponse session, SalesInvoiceProfile profile, string? voucher, CancellationToken ct);
    Task<SalesInvoiceDocument> GetAsync(SessionResponse session, SalesInvoiceProfile profile, string id, CancellationToken ct);
    Task<SalesInvoiceDocument> CalculateAsync(SessionResponse session, SalesInvoiceProfile profile, string? id, SalesInvoiceRequest request,
        CancellationToken ct);
    Task<SalesInvoiceDocument> SaveAsync(SessionResponse session, SalesInvoiceProfile profile, string? id, SalesInvoiceRequest request,
        CancellationToken ct);
    Task DeleteAsync(SessionResponse session, SalesInvoiceProfile profile, string id, DeleteSalesInvoiceRequest request, CancellationToken ct);
    Task<IReadOnlyList<SalesInvoiceOrder>> OrdersAsync(SessionResponse session, SalesInvoiceProfile profile, string party, CancellationToken ct);
    Task<IReadOnlyList<SalesInvoiceLine>> OrderLinesAsync(SessionResponse session, SalesInvoiceProfile profile,
        SalesInvoiceOrderLinesRequest request, CancellationToken ct);
    Task<SalesInvoiceReferenceDefaults> ReferenceAsync(SessionResponse session, SalesInvoiceProfile profile, string kind, string key,
        string? id, string? date, CancellationToken ct);
    Task<SalesInvoiceSupplementary> SupplementaryAsync(SessionResponse session, SalesInvoiceProfile profile, string reference, CancellationToken ct);
}

/// <summary>Invoice header and line lookups are shared by every invoice entry form the user can open.</summary>
public sealed class SalesInvoiceLookupAccessPolicy(Database database) : ILookupAccessPolicy
{
    public string Resource => InvoiceService.InvoiceLookupResource;
    public async Task<bool> CanViewAsync(SessionResponse session, CancellationToken ct)
    {
        var menu = await NavigationService.ReadAccessAsync(database, session, ct);
        return SalesInvoiceProfiles.All.Any(profile => NavigationRules.HasVisibleMenu(menu, "Sales", profile.Menu));
    }
}

/// <summary>
/// Sales Invoice entry engine. Reproduces the shared behavior of the Windows Other, Reel and Sheet invoice forms;
/// the <see cref="SalesInvoiceProfile"/> supplies menu, entry type, extra header fields and the grid's line model.
/// </summary>
public sealed class SalesInvoiceService(Database database, PocOptions options, IInvoiceService invoices, ILookupService lookups)
    : ISalesInvoiceService
{
    private static readonly string[] BaseHeaderKeys =
    [
        "V_Type", "V_Date", "RecId", "SerialNo", "PartyCode", "PartyAddress", "SupplimentYN", "RefInvNo", "Transporter",
        "GIDocId", "FormCode", "Form31No", "Excise", "FromPlace", "ToPlace", "VehicleNo", "Godown", "Consignee",
        "DeliveryAt", "Through", "PolicyNo", "GRNo", "GRDate", "PrepDate", "PrepTime", "RemDate", "RemTime", "Remark"
    ];
    private static readonly Dictionary<string, int> HeaderLengths = new(StringComparer.Ordinal)
    {
        ["RecId"] = 10, ["SerialNo"] = 8, ["GRNo"] = 15, ["VehicleNo"] = 15, ["Through"] = 50, ["PolicyNo"] = 50,
        ["Form31No"] = 20, ["PrepTime"] = 10, ["RemTime"] = 10, ["Remark"] = 4000
    };

    private static IEnumerable<string> HeaderKeys(SalesInvoiceProfile profile) => BaseHeaderKeys.Concat(profile.ExtraHeaderKeys);

    private sealed record Access(bool View, bool Add, bool Edit, bool Delete, bool Print, bool Admin);
    private sealed record Stored(string Id, Dictionary<string, string?> Header, List<Dictionary<string, string?>> Lines,
        List<Dictionary<string, string?>> HeaderExpenses, List<Dictionary<string, string?>> LineExpenses,
        List<ExpenseAllocation> Allocations, List<Dictionary<string, string?>> Terms, string Version, string? LockReason,
        SalesInvoiceEInvoice? EInvoice);
    private sealed record Evaluation(Dictionary<string, string?> Header, List<InvoiceLine> Lines,
        List<Dictionary<string, string?>> HeaderExpenses, List<ExpenseAllocation> Allocations,
        List<Dictionary<string, string?>> Terms, decimal Pack, decimal Quantity, decimal Amount, decimal NetAmount,
        SalesInvoiceCredit? Credit, List<SalesInvoiceConfirmation> Confirmations, List<string> Notices,
        decimal PolicyPercent, string? PartyName);

    private static string Name(SalesInvoiceProfile profile) => $"Sales Invoice ({profile.Title})";

    // ---------- access and configuration ----------

    private async Task<Access> AccessAsync(SessionResponse session, SalesInvoiceProfile profile, CancellationToken ct)
    {
        await using var control = await database.OpenAsync(true, ct);
        var menu = await NavigationService.ReadAccessAsync(control, null, session.Username, session.Company, ct);
        var visible = NavigationRules.HasVisibleMenu(menu, "Sales", profile.Menu);
        var grant = visible ? SalesRules.ResolveGrant(menu.Grants.Where(row => row.Module.Equals("Sales", StringComparison.OrdinalIgnoreCase) &&
            row.Name.Equals(profile.Menu, StringComparison.OrdinalIgnoreCase)).Select(row => row.Permission)) ?? "" : "";
        var admin = await Database.QueryAsync(control, null, "SELECT Admin FROM dbo.UserMast WHERE User_Name=@user", ct,
            ("@user", session.Username));
        var writable = visible && !session.ReadOnly && options.DevelopmentWritesApproved;
        return new(visible, writable && grant.Contains('A'), writable && grant.Contains('E'), writable && grant.Contains('D'),
            visible && grant.Contains('P'), admin.Count == 1 && admin[0]["Admin"]?.Trim() == "Y");
    }

    private static void Require(bool allowed, string message)
    {
        if (!allowed) throw new ApiFault(403, "invoice_permission", message);
    }

    private static async Task<InvoiceSettings> SettingsAsync(SqlConnection connection, SqlTransaction? transaction, string site, CancellationToken ct)
    {
        var rows = await Database.QueryAsync(connection, transaction, """
            SELECT ISNULL(SL_Tempo_CrLimit_Type,'B') AS TemporaryLimit,BillingSite,ISNULL(BookNoYN,'Y') AS BookNoYN,
              ISNULL(SL_Credit_Check,'N') AS CreditCheck,ISNULL(SL_Policy_Check,'N') AS PolicyCheck,ISNULL(MaintainReelNo,'N') AS MaintainReelNo,
              ISNULL(SL_ReelInvoiceAgainstFresh,'N') AS FreshForbidden,ISNULL(Sl_Invoice_Kanta_Diff_Excess,0) AS KantaExcess,
              ISNULL(Sl_Invoice_Kanta_Diff_Shortage,0) AS KantaShortage,ISNULL(SheetConversion,0) AS SheetConversion,
              ISNULL(RimWtRoff,0) AS RimWtRoff
            FROM dbo.Enviro WHERE Site_Code=@site
            """, ct, ("@site", site));
        var row = rows.FirstOrDefault();
        string Flag(string key) => row?[key]?.Trim().ToUpperInvariant() ?? "";
        return new(Flag("TemporaryLimit"), row?["BillingSite"]?.Trim() ?? "", Flag("BookNoYN") == "Y", Flag("CreditCheck"),
            Flag("PolicyCheck"), Flag("MaintainReelNo") == "Y", Flag("FreshForbidden") == "Y", Decimal(row?["KantaExcess"]),
            Decimal(row?["KantaShortage"]), Decimal(row?["SheetConversion"]) is var conversion && conversion > 0 ? conversion : 1,
            (int)Decimal(row?["RimWtRoff"]));
    }

    /// <summary>NumberSystem.Combination and Voucher_Type.FormApplied hold quoted lists such as 'O-IGS','O-LGS'.</summary>
    internal static List<string> QuotedList(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        var values = new List<string>();
        foreach (var part in text.Split(','))
        {
            var value = part.Trim();
            if (value.Length < 2 || value[0] != '\'' || value[^1] != '\'' || value[1..^1].Contains('\''))
                throw new ApiFault(409, "number_system_configuration", "A voucher number-system list requires administrator review.");
            values.Add(value[1..^1].Trim());
        }
        return values;
    }

    private static async Task<(List<string>? Reference, List<string>? Serial)> CombinationsAsync(SqlConnection connection,
        SqlTransaction? transaction, string voucher, CancellationToken ct)
    {
        var rows = await Database.QueryAsync(connection, transaction, """
            SELECT (SELECT MAX(Combination) FROM dbo.NumberSystem WHERE V_Type=@voucher AND EType='R') AS Reference,
                   (SELECT MAX(Combination) FROM dbo.NumberSystem WHERE V_Type=@voucher AND EType='S') AS Serial
            """, ct, ("@voucher", voucher));
        List<string>? Parse(string? text) => string.IsNullOrWhiteSpace(text) ? null :
            QuotedList(text).Where(code => code.Length > 0).ToList() is { Count: > 0 } list ? list : null;
        return (Parse(rows[0]["Reference"]), Parse(rows[0]["Serial"]));
    }

    private static async Task<long> NextNumberAsync(SqlConnection connection, SqlTransaction? transaction, string column,
        string site, int prefix, IReadOnlyList<string> vouchers, bool includeCommands, CancellationToken ct)
    {
        var locks = transaction is null ? "" : "WITH(UPDLOCK,HOLDLOCK)";
        var names = vouchers.Select((_, index) => $"@v{index}").ToArray();
        var parameters = new List<(string, object?)> { ("@site", site), ("@prefix", prefix) };
        parameters.AddRange(vouchers.Select((voucher, index) => ($"@v{index}", (object?)voucher)));
        var commands = includeCommands && vouchers.Count == 1
            ? $"UNION ALL SELECT CONVERT(bigint,RIGHT(DocId,8)) FROM webpoc.Command {locks} WHERE LEFT(DocId,13)=@docPrefix"
            : "";
        if (commands.Length > 0)
            parameters.Add(("@docPrefix", SalesRules.DocumentId(site, vouchers[0], prefix.ToString(Invariant), 1)[..13]));
        var rows = await Database.QueryAsync(connection, transaction, $"""
            SELECT ISNULL(MAX(Number),0)+1 AS NextNumber FROM (
              SELECT CONVERT(bigint,CASE WHEN NULLIF(LTRIM(RTRIM([{column}])),'') IS NOT NULL
                       AND LEN(LTRIM(RTRIM([{column}])))<=18
                       AND LTRIM(RTRIM([{column}])) COLLATE Latin1_General_BIN2 NOT LIKE '%[^0-9]%'
                       THEN LTRIM(RTRIM([{column}])) ELSE '0' END) AS Number
              FROM dbo.Sale {locks} WHERE V_Prefix=@prefix AND Site_Code=@site AND V_Type IN ({string.Join(",", names)})
              {commands}) Numbers
            """, ct, [.. parameters]);
        return long.Parse(rows[0]["NextNumber"]!, Invariant);
    }

    private static string BookNumber(string? serial) =>
        long.TryParse(serial, NumberStyles.Integer, Invariant, out var number)
            ? ((long)Math.Floor((number - 1) / 50m) + 1).ToString(Invariant) : "1";

    private static async Task<SalesInvoiceNumbers> ProvisionalNumbersAsync(SqlConnection connection, SessionResponse session,
        InvoiceSettings settings, string? voucher, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(voucher)) return new(null, null, null, null, false, true, settings.BookNumbers);
        var prefix = int.Parse(session.Prefix, Invariant);
        var (reference, serial) = await CombinationsAsync(connection, null, voucher, ct);
        var number = await NextNumberAsync(connection, null, "V_No", session.Site, prefix, [voucher], true, ct);
        var recId = reference is null ? null : (await NextNumberAsync(connection, null, "RecId", session.Site, prefix, reference, false, ct)).ToString(Invariant);
        var serialNo = serial is null ? null : (await NextNumberAsync(connection, null, "SerialNo", session.Site, prefix, serial, false, ct)).ToString(Invariant);
        return new(number.ToString(Invariant), recId, serialNo, serialNo is null ? null : BookNumber(serialNo), false,
            reference is not null, settings.BookNumbers);
    }

    private static async Task<(string Code, string Name)> VoucherAsync(SqlConnection connection, SqlTransaction? transaction,
        string? voucher, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(voucher))
            throw ApiFault.At(422, "required_field", "Select the invoice type.", "header.V_Type");
        var rows = await Database.QueryAsync(connection, transaction, """
            SELECT V_Type,Description FROM dbo.Voucher_Type
            WHERE Category IN ('INV','INVW') AND ISNULL(ActiveYN,'')<>'N' AND V_Type=@voucher
            """, ct, ("@voucher", voucher.Trim()));
        if (rows.Count != 1)
            throw ApiFault.At(422, "invoice_voucher_unavailable", "Select an active invoice type from the list.", "header.V_Type");
        return (rows[0]["V_Type"]!.Trim(), rows[0]["Description"]?.Trim() ?? rows[0]["V_Type"]!.Trim());
    }

    // ---------- reads ----------

    private static string Hash(object value) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    private const string DetailSql = """
        SELECT d.*,i.Name AS ItemName,i.SKU,i.POMandatory,i.ItemType AS ItemTypeCode,bf.Name AS BFName,g.Name AS GSMName,
          ISNULL(o.RecId,'')+'-'+ISNULL(o.Site_Code,'') AS OrderNo
        FROM dbo.SaleDetail d LEFT JOIN dbo.ItemMast i ON i.Code=d.ItemCode LEFT JOIN dbo.SOrd o ON o.DocId=d.OrdDocID
        LEFT JOIN dbo.BFMast bf ON bf.Code=d.BF LEFT JOIN dbo.GSMMast g ON g.Code=d.GSM
        WHERE d.DocId=@id ORDER BY d.V_SNo
        """;

    private static async Task<Stored> LoadAsync(SqlConnection connection, SqlTransaction? transaction, SessionResponse session,
        SalesInvoiceProfile profile, string id, CancellationToken ct)
    {
        var headers = await Database.QueryAsync(connection, transaction, """
            SELECT s.*,v.Description AS VoucherName,f.L_C AS FormLocation,sg.Location AS PartyLocation,sg.Name AS PartyName,
              ISNULL(ro.RecId,'')+'-'+ISNULL(ro.Site_Code,'') AS RefOrderNo,
              (SELECT COUNT(*) FROM dbo.DataAudit a WHERE a.DocId=s.DocId) AS Audited,
              (SELECT COUNT(*) FROM dbo.EBill_Tran e WHERE e.DocId=s.DocId AND ISNULL(e.IsCancelled,0)=1) AS EInvoiceCancelled,
              (SELECT MAX(e.irn) FROM dbo.EBill_Tran e WHERE e.DocId=s.DocId) AS Irn
            FROM dbo.Sale s LEFT JOIN dbo.Voucher_Type v ON v.V_Type=s.V_Type
            LEFT JOIN dbo.TaxForms f ON f.Form_Code=s.FormCode LEFT JOIN dbo.SubGroup sg ON sg.SubCode=s.PartyCode
            LEFT JOIN dbo.SOrd ro ON ro.DocId=s.RefOrdDocId
            WHERE s.DocId=@id AND s.Site_Code=@site AND s.V_Prefix=@prefix AND s.EntryType=@entry
              AND v.Category IN ('INV','INVW')
            """, ct, ("@id", id), ("@site", session.Site), ("@prefix", int.Parse(session.Prefix, Invariant)), ("@entry", profile.EntryType));
        if (headers.Count == 0) throw new ApiFault(404, "invoice_not_found", "Sales Invoice was not found in the current scope.");
        if (headers.Count != 1) throw new ApiFault(409, "invoice_duplicate_key", "Duplicate invoice identifiers require administrator review.");
        var header = headers[0];
        var lines = await Database.QueryAsync(connection, transaction, DetailSql, ct, ("@id", id));
        var headerExpenses = await VoucherExpenseStore.LoadSnapshotAsync(connection, transaction, id, false, ct);
        var lineExpenses = await VoucherExpenseStore.LoadSnapshotAsync(connection, transaction, id, true, ct);
        var allocations = await VoucherExpenseStore.LoadAllocationsAsync(connection, transaction, id, ct);
        var terms = await Database.QueryAsync(connection, transaction,
            "SELECT TCMast_Code,V_SNo,Value,ValueCode FROM dbo.Term_Cond_Trans WHERE Ref_DocId=@id ORDER BY V_SNo", ct, ("@id", id));
        var reason = header["Audited"] != "0" ? "Record has been audited. You cannot edit or delete this record."
            : header.GetValueOrDefault("Transfered")?.Trim().ToUpperInvariant() == "Y" ? "Bill has been transferred. You cannot edit or delete this bill."
            : header["EInvoiceCancelled"] != "0" ? "E-invoice has been cancelled. You cannot edit or delete this bill." : null;
        var einvoice = header["Irn"] is null && header["EInvoiceCancelled"] == "0" ? null
            : new SalesInvoiceEInvoice(header["Irn"], header["EInvoiceCancelled"] != "0");
        var version = Hash(new { header = header.Where(pair => pair.Key is not ("Audited" or "EInvoiceCancelled" or "Irn")).ToArray(),
            lines, headerExpenses, lineExpenses, allocations, terms });
        return new(id, header, lines, headerExpenses, lineExpenses, allocations, terms, version, reason, einvoice);
    }

    /// <summary>A saved SaleDetail row in the grid shape of the profile.</summary>
    private static SalesInvoiceLine StoredLine(SalesInvoiceProfile profile, Dictionary<string, string?> line,
        List<Dictionary<string, string?>> lineExpenses, bool keepIdentity)
    {
        var type = line["ItemTypeCode"]?.Trim() ?? "";
        var service = type is Service or Freight;
        var model = profile.Lines;
        return new(keepIdentity ? line["V_SNo"] : null, Trimmed(line["OrdDocID"]), line["OrdDocID"] is null ? null : line["OrderNo"],
            line["ItemCode"]?.Trim(), line["ItemName"], type, line["POMandatory"]?.Trim().ToUpperInvariant() == "Y", line["ItemDesc"],
            service ? null : Text(Decimal(line["Reel"]), model.PackScale), service ? null : Text(Decimal(line["Qty"]), 3), line["SKU"],
            service ? null : Text(Decimal(line["Rate"]), 5), Text(Decimal(line["Amount"])), service,
            VoucherExpenseStore.ForLine(lineExpenses, line["V_SNo"]!), service ? null : InvoiceLineModel.Describe(model.FromStored(line)));
    }

    private static SalesInvoiceLine Contract(SalesInvoiceProfile profile, InvoiceLine line) => new(line.LineNumber, line.OrdDocId,
        line.OrderNo, line.ItemCode, line.ItemName, line.ItemType, line.OrderRequired, line.Description,
        line.IsService ? null : Text(line.Pack, profile.Lines.PackScale), line.IsService ? null : Text(line.Qty, 3), line.Unit,
        line.IsService ? null : Text(line.Rate, 5), Text(line.Amount, line.IsService ? 2 : profile.Lines.AmountScale), line.IsService,
        line.Expenses, InvoiceLineModel.Describe(line.Paper));

    public async Task<SalesInvoiceDocument> GetAsync(SessionResponse session, SalesInvoiceProfile profile, string id, CancellationToken ct)
    {
        var access = await AccessAsync(session, profile, ct);
        Require(access.View, $"{Name(profile)} view access is required.");
        _ = await invoices.GetAsync(session, profile.Id, id, ct);
        await using var connection = await database.OpenAsync(false, ct);
        var stored = await LoadAsync(connection, null, session, profile, id, ct);
        var settings = await SettingsAsync(connection, null, session.Site, ct);
        var header = stored.Header;
        var result = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["V_Type"] = header["V_Type"]?.Trim(), ["VoucherName"] = header["VoucherName"], ["V_No"] = header["V_No"]?.Trim(),
            ["V_Prefix"] = header["V_Prefix"], ["Policy_Per"] = header["Policy_per"] ?? header.GetValueOrDefault("Policy_Per"),
            ["FormLocation"] = header["FormLocation"], ["PartyLocation"] = header["PartyLocation"], ["BookNo"] = header["BookNo"],
            ["PartyName"] = header["PartyName"], ["RefOrderNo"] = Trimmed(header.GetValueOrDefault("RefOrdDocId")) is null ? null : header["RefOrderNo"]
        };
        foreach (var key in HeaderKeys(profile))
            result[key] = key switch
            {
                "V_Date" or "GRDate" or "PrepDate" or "RemDate" => Date(header.GetValueOrDefault(key)),
                "KantaWT" => Decimal(header.GetValueOrDefault(key)) is var kanta && kanta != 0 ? Text(kanta, 3) : null,
                // Windows reads a blank Reel SaleType as Paper.
                "SaleType" => profile.SaleType(new Dictionary<string, string?> { ["SaleType"] = Trimmed(header.GetValueOrDefault(key))?.ToUpperInvariant() }),
                _ => header.GetValueOrDefault(key)?.TrimEnd()
            };
        var lines = stored.Lines.Select(line => StoredLine(profile, line, stored.LineExpenses, true)).ToList();
        var terms = await TermsAsync(connection, null, header["V_Type"]!.Trim(), stored.Terms, ct);
        var pack = lines.Where(l => !l.Service).Sum(l => Decimal(l.Pack));
        var qty = lines.Where(l => !l.Service).Sum(l => Decimal(l.Qty));
        var net = Decimal(header.GetValueOrDefault("NAmount"));
        var credit = await CreditAsync(connection, null, header["PartyCode"], id, header["V_Date"], net, ct);
        return new(profile.Id, id, stored.Version, result, lines, stored.HeaderExpenses, stored.Allocations, terms,
            new(Text(pack, profile.Lines.PackScale), Text(qty, profile.Lines.QuantityScale), Text(Decimal(header.GetValueOrDefault("GAmount"))), Text(net)),
            credit, new(header["V_No"]?.Trim(), header["RecId"]?.Trim(), header["SerialNo"]?.Trim(), header["BookNo"]?.Trim(), true, true,
                settings.BookNumbers),
            stored.LockReason, new(header["PreparedBy"], header["ModifiedBy"], header["ApprovedBy"], Date(header["U_EntDt"])),
            stored.EInvoice, new(access.Edit && stored.LockReason is null, access.Delete && stored.LockReason is null, access.Print, access.Admin, settings.MaintainReelNo),
            [], []);
    }

    private static async Task<List<Dictionary<string, string?>>> TermsAsync(SqlConnection connection, SqlTransaction? transaction,
        string voucher, IReadOnlyList<Dictionary<string, string?>> saved, CancellationToken ct)
    {
        var category = await Database.QueryAsync(connection, transaction, "SELECT Category FROM dbo.Voucher_Type WHERE V_Type=@voucher",
            ct, ("@voucher", voucher));
        var terms = await VoucherTerms.LoadAsync(connection, transaction, voucher, ct, null, InvoiceService.InvoiceLookupResource,
            category.FirstOrDefault()?["Category"]?.Trim() ?? "INV");
        foreach (var term in terms)
            if (saved.FirstOrDefault(row => row["TCMast_Code"]?.Trim() == term["Code"]?.Trim()) is { } value)
            {
                term["Value"] = value["Value"];
                term["ValueCode"] = value["ValueCode"]?.Trim();
            }
        return terms;
    }

    private static async Task<SalesInvoiceCredit?> CreditAsync(SqlConnection connection, SqlTransaction? transaction, string? party,
        string? id, string? date, decimal document, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(party)) return null;
        var rows = await Database.QueryAsync(connection, transaction, """
            SELECT ISNULL(SUM(l.AmtDr),0)-ISNULL(SUM(l.AmtCr),0) AS Balance,ISNULL(MAX(s.CreditLimit),0) AS CreditLimit,
              DATEADD(dd,0,DATEDIFF(dd,0,MAX(s.CreditLimit_Temp_Date))) AS TemporaryDate,MAX(s.CreditLimit_Temp) AS TemporaryLimit
            FROM dbo.SubGroup s LEFT JOIN dbo.Ledger l ON s.SubCode=l.SubCode AND ISNULL(l.Posted,0)=1 AND l.DocId<>@id
            WHERE s.SubCode=@party
            """, ct, ("@party", party), ("@id", id ?? ""));
        var row = rows[0];
        var limit = Decimal(row["CreditLimit"]);
        if (Date(row["TemporaryDate"]) is { } temporary && Date(date) == temporary) limit += Decimal(row["TemporaryLimit"]);
        var balance = Decimal(row["Balance"]);
        return new(Text(balance), Text(limit), Text(document), Text(limit - balance - document));
    }

    // ---------- new document and reference side effects ----------

    public async Task<SalesInvoiceDocument> NewAsync(SessionResponse session, SalesInvoiceProfile profile, string? voucher, CancellationToken ct)
    {
        var access = await AccessAsync(session, profile, ct);
        Require(access.Add, $"{Name(profile)} Add access is required in a writable workspace.");
        await using var connection = await database.OpenAsync(false, ct);
        var settings = await SettingsAsync(connection, null, session.Site, ct);
        var now = DateTime.Now;
        var start = DateTime.ParseExact(session.StartDate, "yyyy-MM-dd", Invariant);
        var end = DateTime.ParseExact(session.EndDate, "yyyy-MM-dd", Invariant);
        var entryDate = now.Date < start ? start : now.Date > end ? end : now.Date;
        var policy = await Database.QueryAsync(connection, null,
            "SELECT TOP 1 Name,InsurancePer FROM dbo.PolicyMast WHERE ISNULL(Closed,'N')<>'Y' ORDER BY DateTo DESC", ct);
        var header = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["V_Date"] = entryDate.ToString("yyyy-MM-dd", Invariant), ["SupplimentYN"] = "N", ["Excise"] = "I",
            ["FromPlace"] = settings.BillingSite.Length > 0 ? settings.BillingSite : null,
            ["PrepDate"] = now.ToString("yyyy-MM-dd", Invariant), ["PrepTime"] = now.ToString("HH:mm", Invariant),
            ["RemDate"] = now.ToString("yyyy-MM-dd", Invariant), ["RemTime"] = now.ToString("HH:mm", Invariant),
            ["PolicyNo"] = policy.FirstOrDefault()?["Name"]?.Trim(), ["Policy_Per"] = policy.FirstOrDefault()?["InsurancePer"] ?? "0"
        };
        // tbAdd: the Reel form starts as Item Type Paper.
        if (profile.ExtraHeaderKeys.Contains("SaleType")) header["SaleType"] = "P";
        List<Dictionary<string, string?>> headerExpenses = [];
        List<Dictionary<string, string?>> terms = [];
        if (!string.IsNullOrWhiteSpace(voucher))
        {
            var (code, name) = await VoucherAsync(connection, null, voucher, ct);
            header["V_Type"] = code;
            header["VoucherName"] = name;
            headerExpenses = WithPolicy(await VoucherExpenseStore.LoadTemplateAsync(connection, null, code, false, ct), header["Policy_Per"]);
            terms = await TermsAsync(connection, null, code, [], ct);
        }
        var numbers = await ProvisionalNumbersAsync(connection, session, settings, header.GetValueOrDefault("V_Type"), ct);
        header["V_No"] = numbers.VoucherNumber;
        header["RecId"] = numbers.Reference;
        header["SerialNo"] = numbers.SerialNumber;
        header["BookNo"] = numbers.BookNumber;
        return new(profile.Id, null, null, header, [], headerExpenses, [], terms,
            new(Text(0, profile.Lines.PackScale), Text(0, profile.Lines.QuantityScale), "0.00", "0.00"), null, numbers, null,
            new(session.Username, null, null, null), null, new(true, false, access.Print, true, settings.MaintainReelNo), [],
            numbers.ReferenceConfigured || numbers.VoucherNumber is null ? [] :
                ["This voucher has no invoice-number system. Enter the invoice number."]);
    }

    // FFillPolicy: a new invoice starts with the latest open policy percentage on the INSU head.
    private static List<Dictionary<string, string?>> WithPolicy(List<Dictionary<string, string?>> rows, string? percent) =>
        rows.Select(row => string.Equals(row.GetValueOrDefault("ExpShortCode")?.Trim(), "INSU", StringComparison.OrdinalIgnoreCase)
            ? new Dictionary<string, string?>(row, StringComparer.OrdinalIgnoreCase) { ["Per"] = percent ?? "0" } : row).ToList();

    public async Task<SalesInvoiceReferenceDefaults> ReferenceAsync(SessionResponse session, SalesInvoiceProfile profile, string kind,
        string key, string? id, string? date, CancellationToken ct)
    {
        var access = await AccessAsync(session, profile, ct);
        Require(access.Add || access.Edit, $"{Name(profile)} Add or Edit access is required.");
        if (string.IsNullOrWhiteSpace(key) || key.Length > 50) throw new ApiFault(400, "invalid_reference", "Supply a reference key.");
        await using var connection = await database.OpenAsync(false, ct);
        var header = new Dictionary<string, string?>(StringComparer.Ordinal);
        switch (kind)
        {
            case "party":
            {
                var rows = await Database.QueryAsync(connection, null, """
                    SELECT s.PolicyNo,d.Name AS Distributor,s.Location FROM dbo.SubGroup s
                    LEFT JOIN dbo.SubGroup d ON d.SubCode=s.Distributor
                    WHERE s.SubCode=@key AND s.Nature IN ('Customer','Agent')
                    """, ct, ("@key", key));
                if (rows.Count != 1) throw new ApiFault(404, "reference_not_found", "The buyer is not available.");
                header["Through"] = rows[0]["Distributor"]?.Trim();
                header["PolicyNo"] = rows[0]["PolicyNo"]?.Trim();
                header["PartyLocation"] = rows[0]["Location"]?.Trim();
                var credit = await CreditAsync(connection, null, key, id, date, 0, ct);
                return new(header, credit, id is null && profile.PendingOrders ? await OrdersAsync(connection, session, key, ct) : null);
            }
            case "gate":
            {
                var rows = await Database.QueryAsync(connection, null, "SELECT Transporter,VehicleNo FROM dbo.GateInOut WHERE DocId=@key",
                    ct, ("@key", key));
                if (rows.Count != 1) throw new ApiFault(404, "reference_not_found", "The gate entry is not available.");
                header["Transporter"] = rows[0]["Transporter"]?.Trim();
                header["VehicleNo"] = rows[0]["VehicleNo"]?.Trim();
                break;
            }
            case "delivery":
            {
                var rows = await Database.QueryAsync(connection, null, "SELECT CityCode FROM dbo.SubGroup WHERE SubCode=@key",
                    ct, ("@key", key));
                if (rows.Count != 1) throw new ApiFault(404, "reference_not_found", "The delivery party is not available.");
                header["ToPlace"] = rows[0]["CityCode"]?.Trim();
                break;
            }
            case "form":
            {
                var rows = await Database.QueryAsync(connection, null,
                    "SELECT L_C,Tax_Per,PostAccount FROM dbo.TaxForms WHERE Form_Code=@key", ct, ("@key", key));
                if (rows.Count != 1) throw new ApiFault(404, "reference_not_found", "The against form is not available.");
                header["FormLocation"] = rows[0]["L_C"]?.Trim();
                header["TaxPer"] = rows[0]["Tax_Per"];
                header["TaxAccount"] = rows[0]["PostAccount"]?.Trim();
                break;
            }
            case "policy":
            {
                var rows = await Database.QueryAsync(connection, null, "SELECT InsurancePer FROM dbo.PolicyMast WHERE Name=@key",
                    ct, ("@key", key));
                if (rows.Count == 0) throw new ApiFault(404, "reference_not_found", "The policy is not available.");
                header["Policy_Per"] = rows[0]["InsurancePer"] ?? "0";
                break;
            }
            default:
                throw new ApiFault(400, "invalid_reference", "Unknown reference kind.");
        }
        return new(header, null, null);
    }

    public async Task<IReadOnlyList<SalesInvoiceOrder>> OrdersAsync(SessionResponse session, SalesInvoiceProfile profile, string party,
        CancellationToken ct)
    {
        var access = await AccessAsync(session, profile, ct);
        Require(access.Add, $"{Name(profile)} Add access is required.");
        if (!profile.PendingOrders) return [];
        await using var connection = await database.OpenAsync(false, ct);
        return await OrdersAsync(connection, session, party, ct);
    }

    // FFillOrder: approved Other orders of the buyer with an open balance after all invoices of this site.
    private static async Task<IReadOnlyList<SalesInvoiceOrder>> OrdersAsync(SqlConnection connection, SessionResponse session,
        string party, CancellationToken ct)
    {
        var rows = await Database.QueryAsync(connection, null, """
            SELECT OrdDocId,MAX(RecId) AS RecId,CONVERT(varchar(10),MAX(V_Date),23) AS V_Date FROM (
              SELECT o.DocId AS OrdDocId,ISNULL(o.RecId,'')+'-'+ISNULL(o.Site_Code,'') AS RecId,o.V_Date,d.ItemCode,d.Qty,0 AS Issued
              FROM dbo.SOrd o LEFT JOIN dbo.SOrdDet d ON o.DocId=d.DocId
              WHERE o.PartyCode=@party AND ISNULL(o.OrderType,'R')='O' AND ISNULL(o.ApprovedBy,'')<>''
              UNION ALL
              SELECT s.OrdDocId,NULL,NULL,s.ItemCode,0,s.Qty FROM dbo.SaleDetail s WHERE s.PartyCode=@party AND s.Site_Code=@site
            ) t GROUP BY OrdDocId,ItemCode HAVING ISNULL(MAX(Qty),0)-ISNULL(SUM(Issued),0)>0
            """, ct, ("@party", party), ("@site", session.Site));
        return rows.Where(row => !string.IsNullOrWhiteSpace(row["OrdDocId"]))
            .GroupBy(row => row["OrdDocId"]!.Trim())
            .Select(group => new SalesInvoiceOrder(group.Key, group.Max(row => row["RecId"]) ?? group.Key, group.Max(row => row["V_Date"])))
            .OrderBy(order => order.OrderNo, StringComparer.Ordinal).ThenBy(order => order.Date, StringComparer.Ordinal).ToList();
    }

    public async Task<IReadOnlyList<SalesInvoiceLine>> OrderLinesAsync(SessionResponse session, SalesInvoiceProfile profile,
        SalesInvoiceOrderLinesRequest request, CancellationToken ct)
    {
        var access = await AccessAsync(session, profile, ct);
        Require(access.Add, $"{Name(profile)} Add access is required.");
        if (!profile.PendingOrders)
            throw new ApiFault(400, "orders_not_supported", $"{Name(profile)} items are not filled from pending orders.");
        if (request.Orders.Count > 50 || request.Orders.Any(order => string.IsNullOrWhiteSpace(order) || order.Length > 21))
            throw new ApiFault(400, "invalid_orders", "Select up to 50 orders.");
        await using var connection = await database.OpenAsync(false, ct);
        var (voucher, _) = await VoucherAsync(connection, null, request.VoucherType, ct);
        if (request.Orders.Count == 0) return [];
        var template = await VoucherExpenseStore.LoadTemplateAsync(connection, null, voucher, true, ct);
        var names = request.Orders.Select((_, index) => $"@o{index}").ToArray();
        var rows = await Database.QueryAsync(connection, null, $"""
            SELECT OrdDocId AS DocId,MAX(RecId) AS RecId,MAX(V_Date) AS V_Date,ItemCode,MAX(IName) AS IName,MAX(V_SNo) AS V_SNo,
              MAX(ItemDesc) AS ItemDesc,MAX(Rate) AS Rate,ISNULL(MAX(Reel),0) AS Reel,
              ISNULL(MAX(Qty),0)-ISNULL(SUM(Issued),0) AS Balance,MAX(SKU) AS SKU,MAX(ItemType) AS ItemType,MAX(POMandatory) AS POMandatory
            FROM (
              SELECT o.DocId AS OrdDocId,ISNULL(o.RecId,'')+'-'+ISNULL(o.Site_Code,'') AS RecId,o.V_Date,d.ItemCode,i.Name AS IName,d.V_SNo,
                d.ItemDesc,d.Reel,d.Qty,d.Rate,0 AS Issued,i.SKU,i.ItemType,i.POMandatory
              FROM dbo.SOrd o LEFT JOIN dbo.SOrdDet d ON o.DocId=d.DocId LEFT JOIN dbo.ItemMast i ON i.Code=d.ItemCode
              WHERE o.DocId IN ({string.Join(",", names)})
              UNION ALL
              SELECT s.OrdDocId,NULL,NULL,s.ItemCode,NULL,NULL,NULL,0,0,NULL,s.Qty,NULL,NULL,NULL
              FROM dbo.SaleDetail s WHERE s.OrdDocId IN ({string.Join(",", names)})
            ) t GROUP BY OrdDocId,ItemCode HAVING ISNULL(MAX(Qty),0)-ISNULL(SUM(Issued),0)>0
            ORDER BY MAX(RecId),MAX(V_Date)
            """, ct, [.. request.Orders.Select((order, index) => ($"@o{index}", (object?)order))]);
        var lines = new List<SalesInvoiceLine>();
        foreach (var row in rows)
        {
            var balance = Decimal(row["Balance"]);
            var rate = Decimal(row["Rate"]);
            var amount = ExpenseCalculator.Round(rate * balance, 2);
            var expenses = await OrderReferenceAsync(connection, null, template, row["DocId"]!, row["V_SNo"], ct);
            expenses = ExpenseCalculator.Calculate(expenses, [], amount, null, false);
            var type = row["ItemType"]?.Trim() ?? "";
            lines.Add(new(null, row["DocId"]!.Trim(), row["RecId"], row["ItemCode"]?.Trim(), row["IName"], type,
                row["POMandatory"]?.Trim().ToUpperInvariant() == "Y", row["ItemDesc"], Text(Decimal(row["Reel"])), Text(balance, 3),
                row["SKU"], Text(rate, 5), Text(amount), type is Service or Freight, expenses));
        }
        return lines;
    }

    // FSetRefrence: the order line's stored tax values seed the invoice line structure head by head.
    private static async Task<List<Dictionary<string, string?>>> OrderReferenceAsync(SqlConnection connection, SqlTransaction? transaction,
        List<Dictionary<string, string?>> template, string order, string? lineNumber, CancellationToken ct)
    {
        var stored = await Database.QueryAsync(connection, transaction,
            "SELECT ExpCode,Per,Amount FROM dbo.SPExpenseLine WHERE DocId=@order AND V_SNo=@line", ct,
            ("@order", order), ("@line", int.TryParse(lineNumber, NumberStyles.Integer, Invariant, out var number) ? number : -1));
        return template.Select(row => stored.FirstOrDefault(value => value["ExpCode"]?.Trim() == row["ExpCode"]?.Trim()) is { } reference
            ? new Dictionary<string, string?>(row, StringComparer.OrdinalIgnoreCase)
            {
                ["Per"] = ExpenseCalculator.Text(ExpenseCalculator.Round(Decimal(reference["Per"]), 3)),
                ["Amount"] = ExpenseCalculator.Text(ExpenseCalculator.Round(Decimal(reference["Amount"]), 2))
            } : new Dictionary<string, string?>(row, StringComparer.OrdinalIgnoreCase)).ToList();
    }

    public async Task<SalesInvoiceSupplementary> SupplementaryAsync(SessionResponse session, SalesInvoiceProfile profile, string reference,
        CancellationToken ct)
    {
        var access = await AccessAsync(session, profile, ct);
        Require(access.Add, $"{Name(profile)} Add access is required.");
        await using var connection = await database.OpenAsync(false, ct);
        var rows = await Database.QueryAsync(connection, null,
            "SELECT * FROM dbo.Sale WHERE DocId=@id AND (@saleType IS NULL OR SaleType=@saleType)", ct,
            ("@id", reference), ("@saleType", profile.ReferenceSaleType));
        if (rows.Count != 1) throw new ApiFault(404, "reference_not_found", "The reference invoice is not available.");
        var source = rows[0];
        var header = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var key in new[] { "GRNo", "Transporter", "GIDocId", "PrepTime", "RemTime", "VehicleNo", "Form31No", "Remark",
                     "FromPlace", "ToPlace", "PolicyNo", "Through", "FormCode", "Godown", "Consignee", "DeliveryAt", "PartyAddress", "Excise" })
            header[key] = source.GetValueOrDefault(key)?.TrimEnd();
        foreach (var key in new[] { "GRDate", "PrepDate", "RemDate" }) header[key] = Date(source.GetValueOrDefault(key));
        var details = await Database.QueryAsync(connection, null, DetailSql, ct, ("@id", reference));
        var lineExpenses = await VoucherExpenseStore.LoadSnapshotAsync(connection, null, reference, true, ct);
        var lines = details.Select(line => StoredLine(profile, line, lineExpenses, false)).ToList();
        return new(header, lines, await VoucherExpenseStore.LoadSnapshotAsync(connection, null, reference, false, ct));
    }

    // ---------- calculation and validation ----------

    private async Task RequireLookupAsync(SessionResponse session, string lookup, string key, IReadOnlyDictionary<string, string?>? filters,
        CancellationToken ct, string? path = null, string? label = null)
    {
        var resolved = await lookups.ResolveAsync(session, lookup, new ResolveLookupRequest([key], filters), ct);
        if (resolved.Options.Count == 1) return;
        throw ApiFault.At(422, "invalid_lookup", $"Select an available {label ?? "value"} from the list.", path ?? "header");
    }

    private static string FormScope(string? location) => location?.Trim().ToUpperInvariant() switch
    {
        "CENTRAL" => "CENTRAL",
        "OUT OF COUNTRY" => "OUT OF COUNTRY",
        _ => "LOCAL"
    };

    private static string? EditFormLocation(string? partyLocation) => partyLocation?.Trim().ToUpperInvariant() switch
    {
        "O" => "CENTRAL", "C" => "OUT OF COUNTRY", "W" => "LOCAL", _ => null
    };

    private static DateTime? ParseDate(string? value, string path, string label)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return DateTime.TryParseExact(value.Trim(), "yyyy-MM-dd", Invariant, DateTimeStyles.None, out var date)
            ? date : throw ApiFault.At(422, "invalid_date", $"Enter a valid {label}.", path);
    }

    private static Dictionary<string, string?> ReadHeader(SalesInvoiceProfile profile, SalesInvoiceRequest request)
    {
        var keys = HeaderKeys(profile).ToList();
        if (request.Header.Keys.Any(key => !keys.Contains(key)))
            throw new ApiFault(422, "invalid_invoice", "The invoice contains an unsupported field.");
        var header = keys.ToDictionary(key => key, key => Trimmed(request.Header.GetValueOrDefault(key)), StringComparer.Ordinal);
        foreach (var (key, length) in HeaderLengths)
            if (header[key]?.Length > length)
                throw ApiFault.At(422, "field_length", $"{key} must not exceed {length} characters.", $"header.{key}");
        foreach (var key in new[] { "PartyCode", "PartyAddress", "Transporter", "Consignee", "DeliveryAt", "FormCode", "Godown",
                     "FromPlace", "ToPlace", "GIDocId", "RefInvNo", "V_Type", "SupplimentYN", "Excise", "RefOrdDocId" })
            if (header.GetValueOrDefault(key)?.Length > 21) throw ApiFault.At(422, "field_length", "Invalid reference.", $"header.{key}");
        return header;
    }

    private static bool Changed(Stored? stored, string key, string? value) =>
        stored is null || !string.Equals(stored.Header.GetValueOrDefault(key)?.Trim() ?? "", value ?? "", StringComparison.OrdinalIgnoreCase);

    private async Task<Evaluation> EvaluateAsync(SqlConnection connection, SqlTransaction? transaction, SessionResponse session,
        SalesInvoiceProfile profile, Access access, InvoiceSettings settings, Stored? stored, SalesInvoiceRequest request, bool complete,
        CancellationToken ct)
    {
        var header = ReadHeader(profile, request);
        var confirmations = new List<SalesInvoiceConfirmation>();
        var notices = new List<string>();
        var locked = new List<string> { "V_Type", "PartyCode", "SupplimentYN", "GIDocId" };
        if (profile.ExtraHeaderKeys.Contains("SaleType")) locked.Add("SaleType");
        if (stored is not null)
        {
            foreach (var key in locked) header[key] = Trimmed(stored.Header.GetValueOrDefault(key));
            if (!access.Admin) header["V_Date"] = Date(stored.Header["V_Date"]);
            header["RefInvNo"] = Trimmed(stored.Header.GetValueOrDefault("RefInvNo"));
        }
        if (profile.ExtraHeaderKeys.Contains("SaleType"))
        {
            header["SaleType"] = header["SaleType"]?.ToUpperInvariant() ?? (stored is null ? null : "P");
            if (header["SaleType"] is not ("P" or "S"))
                throw ApiFault.At(422, "required_field", "Select Item Type Reel or Sheet.", "header.SaleType");
        }
        var kanta = profile.KantaCheck ? Parse(header["KantaWT"], 3, "header.KantaWT", "Kanta Wt.") : 0;
        var (voucher, _) = await VoucherAsync(connection, transaction, header["V_Type"], ct);
        header["V_Type"] = voucher;
        var date = ParseDate(header["V_Date"], "header.V_Date", "invoice date");
        if (complete && date is null) throw ApiFault.At(422, "required_field", "Enter the invoice date.", "header.V_Date");
        foreach (var key in new[] { "GRDate", "PrepDate", "RemDate" }) ParseDate(header[key], $"header.{key}", key);

        string? Required(string key, string label)
        {
            if (complete && string.IsNullOrEmpty(header[key])) throw ApiFault.At(422, "required_field", $"{label} is required.", $"header.{key}");
            return header[key];
        }

        // Windows checks references through its help lists. Saved values that are unchanged are retained as Windows does.
        async Task Reference(string key, string lookup, string label, IReadOnlyDictionary<string, string?>? filters = null)
        {
            if (header[key] is { } value && Changed(stored, key, value))
                await RequireLookupAsync(session, lookup, value, filters, ct, $"header.{key}", label);
        }

        var form = await Database.QueryAsync(connection, transaction,
            "SELECT L_C,Tax_Per,PostAccount,a.Name AS AccountName FROM dbo.TaxForms f LEFT JOIN dbo.SubGroup a ON a.SubCode=f.PostAccount WHERE f.Form_Code=@code",
            ct, ("@code", header["FormCode"] ?? ""));
        var partyLocation = stored?.Header.GetValueOrDefault("PartyLocation");
        await Reference("FormCode", "sio-forms", "against form", new Dictionary<string, string?>
        {
            ["voucher"] = voucher, ["location"] = stored is null ? null : EditFormLocation(partyLocation)
        });
        Required("PartyCode", "Party");
        await Reference("PartyCode", "sio-buyers", "buyer",
            new Dictionary<string, string?> { ["form-scope"] = FormScope(form.FirstOrDefault()?["L_C"]) });
        if (complete && header["SupplimentYN"] is not ("Y" or "N"))
            throw ApiFault.At(422, "required_field", "Supplementary is required.", "header.SupplimentYN");
        var supplementary = header["SupplimentYN"] == "Y";
        if (!supplementary) header["RefInvNo"] = null;
        else
        {
            Required("RefInvNo", "Ref. Invoice No.");
            if (header["PartyCode"] is { } refParty)
                await Reference("RefInvNo", "sio-ref-invoices", "reference invoice",
                    new Dictionary<string, string?> { ["party"] = refParty, ["voucher"] = voucher, ["sale-type"] = profile.ReferenceSaleType });
        }
        Required("Transporter", "Transporter");
        await Reference("Transporter", "sio-transporters", "transporter");
        Required("FormCode", "Against Form");
        Required("Excise", "Excise");
        if (header["Excise"] is { } excise && excise is not ("I" or "N") && Changed(stored, "Excise", excise))
            throw ApiFault.At(422, "invalid_lookup", "Select Input or Not Applicable.", "header.Excise");
        Required("FromPlace", "From");
        await Reference("FromPlace", "sio-cities", "place");
        Required("ToPlace", "To");
        await Reference("ToPlace", "sio-cities", "place");
        Required("VehicleNo", "Vehicle No.");
        Required("Godown", "Godown");
        await Reference("Godown", "sio-godowns", "godown");
        if (header["PartyAddress"] is not null && header["PartyCode"] is { } addressParty)
            await Reference("PartyAddress", "sio-addresses", "address", new Dictionary<string, string?> { ["party"] = addressParty });
        await Reference("GIDocId", "sio-gates", "gate entry");
        await Reference("Consignee", "sio-consignees", "consignee");
        await Reference("DeliveryAt", "sio-delivery", "delivery party");
        await Reference("PolicyNo", "sio-policies", "policy");
        if (header["VehicleNo"] is { } vehicle) header["VehicleNo"] = vehicle.ToUpperInvariant();

        decimal policyPercent;
        if (header["PolicyNo"] is null) policyPercent = 0;
        else if (stored is not null && !Changed(stored, "PolicyNo", header["PolicyNo"]))
            policyPercent = Decimal(stored.Header.GetValueOrDefault("Policy_per"));
        else
        {
            var policy = await Database.QueryAsync(connection, transaction, "SELECT InsurancePer FROM dbo.PolicyMast WHERE Name=@name",
                ct, ("@name", header["PolicyNo"]));
            policyPercent = Decimal(policy.FirstOrDefault()?["InsurancePer"]);
        }

        // ----- lines (FCalculate, FCkhGrid) -----
        if (request.Lines.Count > 200) throw new ApiFault(422, "invoice_line_limit", "An invoice supports up to 200 lines.");
        var model = profile.Lines;
        var context = new InvoiceLineContext(connection, transaction, session, settings, header, stored?.Id, complete,
            (lookup, key, filters, path, label) => RequireLookupAsync(session, lookup, key, filters, ct, path, label), ct);
        var lineTemplate = await VoucherExpenseStore.LoadTemplateAsync(connection, transaction, voucher, true, ct);
        // FFillSupplimentary: a new supplementary invoice carries the reference invoice's header and line structures.
        List<Dictionary<string, string?>>? referenceDetails = null, referenceLines = null, referenceHeader = null;
        if (stored is null && supplementary && header["RefInvNo"] is { } referenceId)
        {
            referenceDetails = await Database.QueryAsync(connection, transaction,
                "SELECT V_SNo,ItemCode FROM dbo.SaleDetail WHERE DocId=@id ORDER BY V_SNo", ct, ("@id", referenceId));
            referenceLines = await VoucherExpenseStore.LoadSnapshotAsync(connection, transaction, referenceId, true, ct);
            referenceHeader = await VoucherExpenseStore.LoadSnapshotAsync(connection, transaction, referenceId, false, ct);
        }
        var lines = new List<InvoiceLine>();
        var inputPositions = new List<int>();
        var orderBased = request.Lines.Any(line => !string.IsNullOrWhiteSpace(line.OrdDocId));
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var missingRate = false;
        for (var index = 0; index < request.Lines.Count; index++)
        {
            var input = request.Lines[index];
            var path = $"lines[{index}]";
            var old = input.LineNumber is null ? null : stored?.Lines.FirstOrDefault(line => line["V_SNo"] == input.LineNumber);
            if (input.LineNumber is not null && old is null) throw ApiFault.At(422, "unknown_line", "Unknown line identity.", path);
            // A picked reel or bundle decides the item, as the Windows stock help fills the item columns.
            var pick = await model.PickAsync(context, input.Paper, old, path);
            var itemCode = pick?.ItemCode ?? Trimmed(input.ItemCode);
            if (itemCode is null)
            {
                if (new[] { input.Description, input.Pack, input.Qty, input.Rate, input.Amount }.Any(value => !string.IsNullOrWhiteSpace(value)))
                    throw ApiFault.At(422, "required_field", "Select the item.", $"{path}.ItemCode");
                continue;
            }
            var sameItem = old is not null && string.Equals(old["ItemCode"]?.Trim(), itemCode, StringComparison.OrdinalIgnoreCase);
            var order = Trimmed(input.OrdDocId);
            if (old is not null && !string.Equals(old["OrdDocID"]?.Trim() ?? "", order ?? "", StringComparison.Ordinal))
                throw ApiFault.At(422, "order_line_locked", "The order reference of a saved line cannot change.", path);
            if (!sameItem)
            {
                if (orderBased && order is null && profile.PendingOrders)
                    throw ApiFault.At(422, "order_items_only", "Items come from the selected orders. Remove the orders to enter items manually.", $"{path}.ItemCode");
                if (order is null && pick is null) await RequireLookupAsync(session, profile.ItemLookup, itemCode, null, ct, $"{path}.ItemCode", "item");
            }
            var itemRows = await Database.QueryAsync(connection, transaction,
                "SELECT Name,SKU,POMandatory,ItemType FROM dbo.ItemMast WHERE Code=@code", ct, ("@code", itemCode));
            if (itemRows.Count != 1) throw ApiFault.At(422, "invalid_lookup", "Select an available item.", $"{path}.ItemCode");
            var item = new InvoiceItem(itemCode, itemRows[0]["Name"] ?? itemCode, itemRows[0]["SKU"], itemRows[0]["ItemType"]?.Trim() ?? "",
                itemRows[0]["POMandatory"]?.Trim().ToUpperInvariant() == "Y");
            string? orderNo = null;
            if (order is not null)
            {
                var orderRows = await Database.QueryAsync(connection, transaction, """
                    SELECT ISNULL(RecId,'')+'-'+ISNULL(Site_Code,'') AS OrderNo,PartyCode FROM dbo.SOrd WHERE DocId=@id
                    """, ct, ("@id", order));
                if (orderRows.Count != 1 || !sameItem && !string.Equals(orderRows[0]["PartyCode"]?.Trim(), header["PartyCode"], StringComparison.OrdinalIgnoreCase))
                    throw ApiFault.At(422, "invalid_order", "The order is not available for this buyer.", path);
                orderNo = orderRows[0]["OrderNo"];
            }
            var description = input.Description?.Trim() ?? "";
            if (description.Length > 100) throw ApiFault.At(422, "field_length", "Description must not exceed 100 characters.", $"{path}.Description");
            // Service (insurance) and freight rows behave the same on every form: freight takes the entered amount.
            var measure = item.IsService
                ? new LineMeasure(0, 0, 0, item.Type == Freight ? Parse(input.Amount, 2, $"{path}.Amount", "Amount") : 0, null)
                : await model.MeasureAsync(context, input, item, old, pick, path);
            if (complete)
            {
                if (item.OrderRequired && !item.IsService && order is null)
                    throw ApiFault.At(422, "order_required", $"Sale order is mandatory for item {item.Name}.", $"{path}.ItemCode");
                if (!item.IsService && measure.Rate <= 0) missingRate = true;
            }
            List<Dictionary<string, string?>> configuration;
            var referenceLine = referenceDetails?.FirstOrDefault(row => string.Equals(row["ItemCode"]?.Trim(), itemCode, StringComparison.OrdinalIgnoreCase));
            if (old is not null) configuration = VoucherExpenseStore.ForLine(stored!.LineExpenses, old["V_SNo"]!);
            else if (referenceLine is not null) configuration = VoucherExpenseStore.ForLine(referenceLines!, referenceLine["V_SNo"]!);
            else if (order is not null)
            {
                var orderLine = await Database.QueryAsync(connection, transaction,
                    "SELECT MAX(V_SNo) AS V_SNo FROM dbo.SOrdDet WHERE DocId=@order AND ItemCode=@item", ct, ("@order", order), ("@item", itemCode));
                configuration = await OrderReferenceAsync(connection, transaction, lineTemplate, order, orderLine[0]["V_SNo"], ct);
            }
            else configuration = lineTemplate.Select(row => new Dictionary<string, string?>(row, StringComparer.OrdinalIgnoreCase)).ToList();
            if (!sameItem && order is null && referenceLine is null)
                configuration = VoucherExpenseStore.ApplyItemDefaults(configuration,
                    await VoucherExpenseStore.LoadTaxBandAsync(connection, transaction, itemCode, ct));
            var line = new InvoiceLine(old?["V_SNo"], order, orderNo ?? old?["OrderNo"], itemCode, item.Name, item.Type, item.OrderRequired,
                item.Sku, description, measure.Pack, measure.Qty, measure.Rate, measure.Amount, configuration, measure.Paper);
            var (unique, duplicateMessage) = model.UniqueKey(line);
            if (unique is not null && !seen.Add(unique)) throw ApiFault.At(422, "duplicate_line", duplicateMessage, path);
            lines.Add(line);
            inputPositions.Add(index);
            if (input.Expenses is { Count: > 100 }) throw ApiFault.At(422, "invalid_expense", "Too many expense inputs.", path);
        }
        if (complete && lines.Count == 0) throw ApiFault.At(422, "required_field", "Please fill item.", "lines");
        if (header.GetValueOrDefault("RefOrdDocId") is { } refOrder && !lines.Any(line => line.OrdDocId == refOrder))
            throw ApiFault.At(422, "invalid_lookup", "Select a reference order used by the item rows.", "header.RefOrdDocId");

        // FCalculate: goods first with running totals, then service rows in grid order.
        decimal packTotal = 0, quantityTotal = 0, goodsTotal = 0;
        foreach (var line in lines.Where(line => !line.IsService))
        {
            packTotal = ExpenseCalculator.Round(packTotal + line.Pack, 2);
            quantityTotal = ExpenseCalculator.Round(quantityTotal + line.Qty, model.QuantityScale);
            goodsTotal = ExpenseCalculator.Round(goodsTotal + line.Amount, 2);
        }
        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index];
            if (line.ItemType == Service)
            {
                var insurance = ExpenseCalculator.Round(goodsTotal * policyPercent / 100, 2);
                lines[index] = line with { Amount = insurance };
                goodsTotal = ExpenseCalculator.Round(goodsTotal + insurance, 2);
            }
            else if (line.ItemType == Freight) goodsTotal = ExpenseCalculator.Round(goodsTotal + line.Amount, 2);
        }

        // Kanta check in tbSave: weighbridge weight against the invoiced weight within the Enviro allowance.
        if (complete && profile.KantaCheck)
        {
            var difference = kanta - quantityTotal;
            var allowed = difference > 0 ? settings.KantaExcess : settings.KantaShortage;
            if (difference != 0 && allowed != 0 && allowed < Math.Abs(difference))
                throw ApiFault.At(422, "kanta_difference",
                    $"Reel & Kanta weight difference ({Text(difference, 3)}) is greater than the system allows. System allows only {Text(allowed)} KG.",
                    "header.KantaWT");
        }

        // Line structures: QTY carries the row quantity (FGMain_CellEndEdit), then CalOtherAddDed on the row amount.
        var calculatedLines = new List<InvoiceLine>();
        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index];
            var inputIndex = inputPositions[index];
            var definitions = line.Expenses.Select(row => string.Equals(row.GetValueOrDefault("ExpShortCode")?.Trim(), "QTY", StringComparison.OrdinalIgnoreCase)
                ? new Dictionary<string, string?>(row, StringComparer.OrdinalIgnoreCase) { ["Amount"] = ExpenseCalculator.Text(line.Qty) } : row).ToList();
            var inputs = (request.Lines[inputIndex].Expenses ?? []).Select(row => new Dictionary<string, string?>(row)).ToList();
            calculatedLines.Add(line with { Expenses = ExpenseCalculator.Calculate(definitions, inputs, line.Amount, $"lineExpenses[{inputIndex}]", complete) });
        }

        // Header structure: buyer on NAMT, the form's tax head, QTY total; then FSynchronize_Line_Header.
        var party = header["PartyCode"] is { } partyCode
            ? (await Database.QueryAsync(connection, transaction, "SELECT Name FROM dbo.SubGroup WHERE SubCode=@code", ct, ("@code", partyCode)))
                .FirstOrDefault()?["Name"] : null;
        var defaultPolicy = stored is not null ? null : (await Database.QueryAsync(connection, transaction,
            "SELECT TOP 1 InsurancePer FROM dbo.PolicyMast WHERE ISNULL(Closed,'N')<>'Y' ORDER BY DateTo DESC", ct)).FirstOrDefault()?["InsurancePer"];
        var definitionsHeader = stored is not null && !Changed(stored, "V_Type", voucher) && !request.TemplateHeaderStructure
            ? stored.HeaderExpenses.Select(row => new Dictionary<string, string?>(row, StringComparer.OrdinalIgnoreCase)).ToList()
            : referenceHeader is { Count: > 0 } ? referenceHeader
            : WithPolicy(await VoucherExpenseStore.LoadTemplateAsync(connection, transaction, voucher, false, ct), defaultPolicy ?? "0");
        definitionsHeader = ExpenseCalculator.WithCostingExclusions(definitionsHeader, request.ExcludedCostingHeads?.ToList());
        var formChanged = header["FormCode"] is not null && Changed(stored, "FormCode", header["FormCode"]);
        foreach (var row in definitionsHeader)
        {
            var head = row.GetValueOrDefault("ExpShortCode")?.Trim().ToUpperInvariant();
            if (head == "NAMT" && header["PartyCode"] is { } buyer) { row["Account"] = buyer; row["AccountName"] = party; }
            if (head == "QTY") row["Amount"] = ExpenseCalculator.Text(quantityTotal);
            if (head == "TAX" && formChanged && form.Count == 1)
            {
                row["Per"] = ExpenseCalculator.Text(Decimal(form[0]["Tax_Per"]));
                if (!string.IsNullOrWhiteSpace(form[0]["PostAccount"])) { row["Account"] = form[0]["PostAccount"]!.Trim(); row["AccountName"] = form[0]["AccountName"]; }
            }
        }
        var chosenSplits = await HeaderAccountsAsync(connection, transaction, session, definitionsHeader, request.HeaderAccounts, ct);
        var lineDefinitions = calculatedLines.FirstOrDefault()?.Expenses ?? lineTemplate;
        var headerExpenses = ExpenseCalculator.CalculateHeader(definitionsHeader,
            request.HeaderExpenses.Select(row => new Dictionary<string, string?>(row)).ToList(),
            lineDefinitions, calculatedLines.Select(line => line.Expenses), goodsTotal, complete);
        var net = headerExpenses.Where(row => string.Equals(row.GetValueOrDefault("ExpShortCode")?.Trim(), "NAMT", StringComparison.OrdinalIgnoreCase))
            .Select(row => ExpenseCalculator.Number(row, "Amount")).FirstOrDefault();

        // Terms (FGTnC.FCkhGrid) with Windows SaveIn fields on Sale.
        var saleColumns = await VoucherPosting.ColumnsAsync(connection, transaction, "Sale", ct);
        var termBindings = new Dictionary<string, TermLookupSource>();
        var category = await InvoiceService.VoucherCategoryAsync(connection, voucher, ct, transaction);
        var terms = await VoucherTerms.LoadAsync(connection, transaction, voucher, ct, termBindings, InvoiceService.InvoiceLookupResource, category);
        var savedTerms = stored?.Terms.ToLookup(row => row["TCMast_Code"]?.Trim(), row => row.GetValueOrDefault("ValueCode")?.Trim());
        var codesByLookup = terms.Where(term => term.ContainsKey("LookupId")).ToDictionary(term => term["LookupId"]!, term => term["Code"]);
        if (complete)
            await VoucherTerms.ApplyAsync(terms, request.Terms.Select(row => new Dictionary<string, string?>(row)).ToList(), "Sale",
                (lookupId, key) => VoucherTerms.ResolveAsync(connection, transaction!, termBindings[lookupId], key, ct,
                    retained: savedTerms?[codesByLookup[lookupId]?.Trim()].Contains(key, StringComparer.Ordinal) == true), saleColumns);
        else
            foreach (var term in terms)
                if (request.Terms.FirstOrDefault(row => row.GetValueOrDefault("Code") == term["Code"]) is { } value)
                {
                    term["Value"] = value.GetValueOrDefault("Value") ?? term["Value"];
                    if (term.ContainsKey("LookupId")) term["ValueCode"] = value.GetValueOrDefault("ValueCode");
                }

        // FCheckCr_Limit, FCheckPolicy_Limit, FCkhForOrderSale_Vtype, gate reuse and the form's own grid checks.
        var credit = await CreditAsync(connection, transaction, header["PartyCode"], stored?.Id, header["V_Date"], net, ct);
        if (credit is not null && Decimal(credit.Available) < 0)
        {
            var message = $"Party credit limit is exceeded -> [ {Math.Abs(Decimal(credit.Available)).ToString("0.00", Invariant)} ]";
            if (settings.CreditCheck == "S" && complete) throw ApiFault.At(422, "credit_limit", message, "lines");
            if (settings.CreditCheck == "W") confirmations.Add(new("credit_limit", message + ". Do you want to continue?"));
        }
        if (header["PolicyNo"] is { } policyName)
        {
            var policy = await Database.QueryAsync(connection, transaction, """
                SELECT ISNULL(SUM(s.NAmount),0) AS NetAmount,MAX(p.Amount) AS PolicyAmount FROM dbo.PolicyMast p
                LEFT JOIN dbo.Sale s ON s.PolicyNo=p.Name AND s.DocId<>@id WHERE ISNULL(RTRIM(p.Name),'')=@name
                """, ct, ("@id", stored?.Id ?? ""), ("@name", policyName.TrimEnd()));
            var remaining = Decimal(policy[0]["PolicyAmount"]) - (Decimal(policy[0]["NetAmount"]) + net);
            if (remaining < 0)
            {
                var message = $"Policy amount is exceeded -> [ {Math.Abs(remaining).ToString("0.00", Invariant)} ]";
                if (settings.PolicyCheck == "S" && complete)
                    throw ApiFault.At(422, "policy_limit", message + ". Choose another policy or set the policy check to No in Enviro.", "header.PolicyNo");
                if (settings.PolicyCheck == "W") confirmations.Add(new("policy_limit", message + ". Do you want to continue?"));
            }
        }
        var orders = calculatedLines.Select(line => line.OrdDocId).Where(order => order is not null).Distinct().ToList();
        if (complete && orders.Count > 0)
        {
            var names = orders.Select((_, index) => $"@o{index}").ToArray();
            var tagged = await Database.QueryAsync(connection, transaction, $"""
                SELECT o.RecId,CONVERT(varchar(11),o.V_Date,106) AS V_Date,v.Description FROM dbo.SOrd o
                LEFT JOIN dbo.Voucher_Type v ON v.V_Type=o.V_TypeForSaleInvoice
                WHERE o.DocId IN ({string.Join(",", names)})
                  AND (CASE WHEN ISNULL(o.V_TypeForSaleInvoice,'')='' THEN @voucher ELSE o.V_TypeForSaleInvoice END)<>@voucher
                """, ct, [("@voucher", voucher), .. orders.Select((order, index) => ($"@o{index}", (object?)order))]);
            if (tagged.Count > 0)
                throw ApiFault.At(422, "order_voucher_mismatch", "You can't use a sale order tagged with another sale voucher type: " +
                    string.Join("; ", tagged.Select(row => $"Order No. {row["RecId"]}, Order Date {row["V_Date"]}, Tagged type {row["Description"]}")), "lines");
        }
        if (missingRate) confirmations.Add(new("rate_missing", "Rate is missing in some of the lines. Do you want to continue?"));
        confirmations.AddRange(await model.CheckAsync(context, calculatedLines));
        if (header["GIDocId"] is { } gate)
        {
            var used = await Database.QueryAsync(connection, transaction,
                "SELECT COUNT(*) AS Used FROM dbo.Sale WHERE DocId<>@id AND ISNULL(GIDocId,'')=@gate", ct, ("@id", stored?.Id ?? ""), ("@gate", gate));
            if (used[0]["Used"] != "0")
                confirmations.Add(new("gate_used", "This gate entry no. has already been used in a sale invoice. Do you want to continue?"));
        }
        header["Policy_Per"] = policyPercent.ToString(Invariant);
        header["FormLocation"] = form.FirstOrDefault()?["L_C"];
        if (header.GetValueOrDefault("RefOrdDocId") is { } referenceOrder)
            header["RefOrderNo"] = calculatedLines.First(line => line.OrdDocId == referenceOrder).OrderNo;
        var allocations = stored is not null && !Changed(stored, "V_Type", voucher) && !request.TemplateHeaderStructure ? stored.Allocations : [];
        if (chosenSplits.Count > 0)
            allocations = [.. allocations.Where(allocation => !chosenSplits.ContainsKey(allocation.ExpenseCode.Trim())),
                .. chosenSplits.Values.SelectMany(split => split)];
        if (complete) ValidatePosting(headerExpenses, allocations);
        return new(header, calculatedLines, headerExpenses, allocations, terms, packTotal, quantityTotal, goodsTotal, net, credit,
            confirmations, notices, policyPercent, party);
    }

    internal const string AccountLookup = "sio-accounts";

    /// <summary>
    /// FrmStructure / FrmStructureMA: a head's account can change only with a debit/credit side and AcEditable other than N.
    /// Every account is re-resolved through the configured account lookup (SubGroup listed for the site). Returns the replaced
    /// splits by expense code.
    /// </summary>
    private async Task<Dictionary<string, List<ExpenseAllocation>>> HeaderAccountsAsync(SqlConnection connection, SqlTransaction? transaction,
        SessionResponse session, List<Dictionary<string, string?>> rows, IReadOnlyList<SalesInvoiceHeaderAccountInput> chosen, CancellationToken ct)
    {
        var splits = new Dictionary<string, List<ExpenseAllocation>>(StringComparer.OrdinalIgnoreCase);
        if (chosen.Count > rows.Count || chosen.Select(choice => choice.SNo?.Trim()).Distinct().Count() != chosen.Count)
            throw new ApiFault(422, "invalid_expense", "Each expense head can be listed once.");
        async Task<string?> NameAsync(string account, string path)
        {
            await RequireLookupAsync(session, AccountLookup, account, null, ct, path, "posting account");
            return (await Database.QueryAsync(connection, transaction, "SELECT Name FROM dbo.SubGroup WHERE SubCode=@code", ct,
                ("@code", account))).FirstOrDefault()?["Name"];
        }
        for (var index = 0; index < chosen.Count; index++)
        {
            var choice = chosen[index];
            var path = $"headerAccounts[{index}]";
            var row = rows.FirstOrDefault(row => row.GetValueOrDefault("SNo")?.Trim() == choice.SNo?.Trim())
                ?? throw ApiFault.At(422, "invalid_expense", "This expense head is not in the structure. Refresh and try again.", path);
            var label = row.GetValueOrDefault("Label")?.Trim() ?? row.GetValueOrDefault("ExpShortCode")?.Trim();
            if (!ExpenseAccountEditable(row))
                throw ApiFault.At(422, "account_readonly", $"The posting account of [{label}] is not editable.", path);
            if (choice.Allocations.Count > 50) throw ApiFault.At(422, "invalid_expense", "An account split supports up to 50 rows.", path);
            var account = Trimmed(choice.Account);
            if (account?.Length > 10) throw ApiFault.At(422, "invalid_lookup", "Select an available posting account from the list.", $"{path}.Account");
            row["Account"] = account;
            row["AccountName"] = account is null ? null : await NameAsync(account, $"{path}.Account");
            var code = row.GetValueOrDefault("ExpCode")?.Trim() ?? "";
            var split = new List<ExpenseAllocation>();
            for (var position = 0; position < choice.Allocations.Count; position++)
            {
                var item = choice.Allocations[position];
                var splitPath = $"{path}.allocations[{position}]";
                var splitAccount = Trimmed(item.Account);
                var amount = Parse(item.Amount, 3, $"{splitPath}.Amount", "Split amount");
                if (splitAccount is null && amount == 0) continue;
                if (splitAccount is null) throw ApiFault.At(422, "required_field", $"Select the account of [{label}] split row {position + 1}.", $"{splitPath}.Account");
                if (amount == 0) throw ApiFault.At(422, "required_field", $"Enter the amount of [{label}] split row {position + 1}.", $"{splitPath}.Amount");
                if (splitAccount.Length > 10) throw ApiFault.At(422, "invalid_lookup", "Select an available posting account from the list.", $"{splitPath}.Account");
                split.Add(new(code, splitAccount, await NameAsync(splitAccount, $"{splitPath}.Account"), ExpenseCalculator.Text(amount)));
            }
            splits[code] = split;
        }
        return splits;
    }

    internal static bool ExpenseAccountEditable(Dictionary<string, string?> row) =>
        !string.IsNullOrWhiteSpace(row.GetValueOrDefault("DrCr")) &&
        !string.Equals(row.GetValueOrDefault("AcEditable")?.Trim(), "N", StringComparison.OrdinalIgnoreCase);

    /// <summary>DMStructure.FChkGrid: posting account or a fully split amount for each posted head, then debit equals credit.</summary>
    internal static void ValidatePosting(IReadOnlyList<Dictionary<string, string?>> rows, IReadOnlyList<ExpenseAllocation> allocations)
    {
        decimal debit = 0, credit = 0;
        for (var index = 0; index < rows.Count; index++)
        {
            var row = rows[index];
            var side = row.GetValueOrDefault("DrCr")?.Trim().ToUpperInvariant() ?? "";
            var amount = ExpenseCalculator.Round(ExpenseCalculator.Number(row, "Amount"), 2);
            if (side == "D") debit += amount; else if (side == "C") credit += amount;
            if (side.Length == 0 || amount == 0) continue;
            var label = row.GetValueOrDefault("Label")?.Trim() ?? row.GetValueOrDefault("ExpShortCode")?.Trim();
            var path = $"headerExpenses[{index}].Amount";
            var split = allocations.Where(allocation => string.Equals(allocation.ExpenseCode.Trim(),
                row.GetValueOrDefault("ExpCode")?.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            if (split.Count == 0)
            {
                if (string.IsNullOrWhiteSpace(row.GetValueOrDefault("Account")))
                    throw ApiFault.At(422, "posting_account", $"Select the posting account of [{label}] in Show.", path);
                continue;
            }
            if (split.Any(allocation => string.IsNullOrWhiteSpace(allocation.AccountCode)))
                throw ApiFault.At(422, "posting_account", $"Select the posting account of [{label}] in its account split.", path);
            if (split.Any(allocation => Decimal(allocation.Amount) == 0))
                throw ApiFault.At(422, "posting_account", $"Enter the amount of [{label}] in its account split.", path);
            if (ExpenseCalculator.Round(split.Sum(allocation => Decimal(allocation.Amount)), 2) != amount)
                throw ApiFault.At(422, "posting_split", $"Total amount of [{label}] is not equal to its split amount.", path);
        }
        if (debit != credit)
            throw ApiFault.At(422, "posting_unbalanced",
                $"Debit amount ({Text(debit)}) and credit amount ({Text(credit)}) are not equal.", "headerExpenses");
    }

    private static SalesInvoiceDocument Document(SalesInvoiceProfile profile, string? id, string? version, Evaluation evaluation,
        SalesInvoiceNumbers numbers, Access access, InvoiceSettings settings, Stored? stored) =>
        new(profile.Id, id, version, evaluation.Header.Concat(new Dictionary<string, string?>
            {
                ["V_No"] = numbers.VoucherNumber, ["BookNo"] = numbers.BookNumber, ["PartyLocation"] = stored?.Header.GetValueOrDefault("PartyLocation")
            }).GroupBy(pair => pair.Key).ToDictionary(group => group.Key, group => group.Last().Value, StringComparer.Ordinal),
            evaluation.Lines.Select(line => Contract(profile, line)).ToList(),
            evaluation.HeaderExpenses, evaluation.Allocations, evaluation.Terms,
            new(Text(evaluation.Pack, profile.Lines.PackScale), Text(evaluation.Quantity, profile.Lines.QuantityScale), Text(evaluation.Amount),
                Text(evaluation.NetAmount)),
            evaluation.Credit, numbers, stored?.LockReason,
            stored is null ? new(null, null, null, null) : new(stored.Header["PreparedBy"], stored.Header["ModifiedBy"], stored.Header["ApprovedBy"], Date(stored.Header["U_EntDt"])),
            stored?.EInvoice, new(access.Edit && stored?.LockReason is null, access.Delete && stored?.LockReason is null, access.Print, access.Admin,
                settings.MaintainReelNo),
            evaluation.Confirmations, evaluation.Notices);

    public async Task<SalesInvoiceDocument> CalculateAsync(SessionResponse session, SalesInvoiceProfile profile, string? id,
        SalesInvoiceRequest request, CancellationToken ct)
    {
        var access = await AccessAsync(session, profile, ct);
        Require(id is null ? access.Add : access.Edit, $"{Name(profile)} Add or Edit access is required.");
        if (id is not null) _ = await invoices.GetAsync(session, profile.Id, id, ct);
        await using var connection = await database.OpenAsync(false, ct);
        var stored = id is null ? null : await LoadAsync(connection, null, session, profile, id, ct);
        var settings = await SettingsAsync(connection, null, session.Site, ct);
        var evaluation = await EvaluateAsync(connection, null, session, profile, access, settings, stored, request, false, ct);
        var numbers = stored is null
            ? await ProvisionalNumbersAsync(connection, session, settings, evaluation.Header["V_Type"], ct)
            : new(stored.Header["V_No"]?.Trim(), evaluation.Header["RecId"], evaluation.Header["SerialNo"],
                BookNumber(evaluation.Header["SerialNo"]), true, true, settings.BookNumbers);
        return Document(profile, id, stored?.Version, evaluation, numbers, access, settings, stored);
    }

    // ---------- save and delete ----------

    private static async Task LockAsync(SqlConnection connection, SqlTransaction transaction, SessionResponse session, CancellationToken ct)
    {
        await using var command = Database.Command(connection, transaction, """
            DECLARE @result int;
            EXEC @result=sys.sp_getapplock @Resource=@resource,@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=60000;
            IF @result<0 THROW 50000,'Could not acquire the sale invoice command lock.',1;
            """, ("@resource", $"PaperWebPOC:{session.Company}:{session.Site}:{session.Prefix}:SALE"));
        command.CommandTimeout = 65;
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task CheckEntryDateAsync(SqlConnection connection, SqlTransaction transaction, SessionResponse session,
        string voucher, DateTime date, CancellationToken ct)
    {
        var start = DateTime.ParseExact(session.StartDate, "yyyy-MM-dd", Invariant);
        var end = DateTime.ParseExact(session.EndDate, "yyyy-MM-dd", Invariant);
        if (date < start || date > end)
            throw ApiFault.At(422, "invoice_date_outside_year", "The invoice date must be inside the selected financial year.", "header.V_Date");
        var open = await Database.QueryAsync(connection, transaction,
            "SELECT COUNT(*) AS Accepted FROM dbo.Voucher_Type WHERE V_Type=@voucher AND (AcceptEntryAfter IS NULL OR AcceptEntryAfter<@date)",
            ct, ("@voucher", voucher), ("@date", date));
        if (open[0]["Accepted"] == "0")
            throw ApiFault.At(422, "voucher_closed", "The date in which you are making the transaction is closed.", "header.V_Date");
    }

    // FInitialiseTCSDetails: the buyer's TCS category when an open TCSMast entry is effective before the invoice date.
    private static async Task<string?> TcsCategoryAsync(SqlConnection connection, SqlTransaction transaction, Stored? stored,
        string? party, DateTime date, CancellationToken ct)
    {
        var code = stored is null
            ? (await Database.QueryAsync(connection, transaction, "SELECT TCSCategory FROM dbo.SubGroup WHERE SubCode=@party", ct,
                ("@party", party))).FirstOrDefault()?["TCSCategory"]
            : stored.Header.GetValueOrDefault("TCSCat");
        if (Trimmed(code) is not { } category) return null;
        var rows = await Database.QueryAsync(connection, transaction,
            "SELECT Code FROM dbo.TCSMast WHERE Code=@code AND ISNULL(Closed,0)<>1 AND DateFrom<@date", ct, ("@code", category), ("@date", date));
        return rows.FirstOrDefault()?["Code"]?.Trim();
    }

    public async Task<SalesInvoiceDocument> SaveAsync(SessionResponse session, SalesInvoiceProfile profile, string? id,
        SalesInvoiceRequest request, CancellationToken ct)
    {
        var access = await AccessAsync(session, profile, ct);
        Require(id is null ? access.Add : access.Edit, id is null
            ? $"{Name(profile)} Add access is required in a writable workspace."
            : $"{Name(profile)} Edit access is required in a writable workspace.");
        if (!Guid.TryParse(request.IdempotencyKey, out _))
            throw new ApiFault(422, "invalid_invoice", "Save requires a UUID idempotency key.");
        if (id is not null) _ = await invoices.GetAsync(session, profile.Id, id, ct);
        var commandKey = Hash(new { Action = $"invoice-{profile.Id}.save", session.Username, session.Company, session.Site, session.Prefix, request.IdempotencyKey });
        var digest = Hash(new { id, request });
        await using var connection = await database.OpenAsync(false, ct);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        await LockAsync(connection, transaction, session, ct);
        var prior = await Database.QueryAsync(connection, transaction,
            "SELECT PayloadHash,DocId FROM webpoc.Command WITH(UPDLOCK,HOLDLOCK) WHERE CommandKey=@key", ct, ("@key", commandKey));
        if (prior.Count != 0)
        {
            if (prior[0]["PayloadHash"] != digest) throw new ApiFault(409, "idempotency_conflict", "This request key was already used with a different invoice.");
            var exists = await Database.QueryAsync(connection, transaction, "SELECT DocId FROM dbo.Sale WHERE DocId=@id", ct, ("@id", prior[0]["DocId"]));
            if (exists.Count == 0) throw new ApiFault(409, "idempotency_deleted", "The invoice created by this request was deleted.");
            await transaction.RollbackAsync(ct);
            return await GetAsync(session, profile, prior[0]["DocId"]!, ct);
        }
        var stored = id is null ? null : await LoadAsync(connection, transaction, session, profile, id, ct);
        if (stored is not null)
        {
            if (stored.Version != request.Version) throw new ApiFault(409, "stale_invoice", "The invoice changed. Reload before editing.");
            if (stored.LockReason is not null) throw new ApiFault(409, "invoice_locked", stored.LockReason);
        }
        var settings = await SettingsAsync(connection, transaction, session.Site, ct);
        var evaluation = await EvaluateAsync(connection, transaction, session, profile, access, settings, stored, request, true, ct);
        var pending = evaluation.Confirmations.Where(item => !request.Confirmations.Contains(item.Code)).ToList();
        if (pending.Count > 0)
            throw new ApiFault(409, "confirmation_required", string.Join(" ", pending.Select(item => item.Message)))
            { Extra = new Dictionary<string, object?> { ["confirmations"] = pending } };
        var header = evaluation.Header;
        var voucher = header["V_Type"]!;
        var date = DateTime.ParseExact(header["V_Date"]!, "yyyy-MM-dd", Invariant);
        var prefix = int.Parse(session.Prefix, Invariant);
        if (stored is null || Date(stored.Header["V_Date"]) != header["V_Date"])
            await CheckEntryDateAsync(connection, transaction, session, voucher, date, ct);

        // FGenerateNo / FGetDoId inside the serializable transaction.
        var (referenceSet, serialSet) = await CombinationsAsync(connection, transaction, voucher, ct);
        string number;
        if (stored is null)
        {
            number = (await NextNumberAsync(connection, transaction, "V_No", session.Site, prefix, [voucher], true, ct)).ToString(Invariant);
            id = SalesRules.DocumentId(session.Site, voucher, session.Prefix, long.Parse(number, Invariant));
            var taken = await Database.QueryAsync(connection, transaction, "SELECT DocId FROM dbo.Sale WITH(UPDLOCK,HOLDLOCK) WHERE DocId=@id", ct, ("@id", id));
            if (taken.Count > 0) throw new ApiFault(409, "invoice_number_conflict", "The invoice number was taken. Save again.");
        }
        else number = stored.Header["V_No"]!.Trim();
        var reference = stored is null && request.AutomaticReference && referenceSet is not null
            ? (await NextNumberAsync(connection, transaction, "RecId", session.Site, prefix, referenceSet, false, ct)).ToString(Invariant)
            : header["RecId"];
        if (string.IsNullOrWhiteSpace(reference)) throw ApiFault.At(422, "required_field", "Invoice No. is required.", "header.RecId");
        var serial = header["SerialNo"];
        if (stored is null && string.IsNullOrWhiteSpace(serial) && serialSet is not null)
            serial = (await NextNumberAsync(connection, transaction, "SerialNo", session.Site, prefix, serialSet, false, ct)).ToString(Invariant);
        if (serial is not null && !long.TryParse(serial, NumberStyles.None, Invariant, out _))
            throw ApiFault.At(422, "invalid_number", "Serial No. must be a whole number.", "header.SerialNo");
        var book = BookNumber(serial);
        async Task Duplicate(string column, string value, IReadOnlyList<string>? vouchers, string message, string path)
        {
            var names = (vouchers ?? []).Select((_, index) => $"@v{index}").ToArray();
            var rows = await Database.QueryAsync(connection, transaction, $"""
                SELECT COUNT(*) AS Used FROM dbo.Sale WITH(UPDLOCK,HOLDLOCK) WHERE [{column}]=@value AND DocId<>@id AND V_Prefix=@prefix
                  AND Site_Code=@site {(names.Length == 0 ? "" : $"AND V_Type IN ({string.Join(",", names)})")}
                """, ct, [("@value", value), ("@id", id), ("@prefix", prefix), ("@site", session.Site),
                    .. (vouchers ?? []).Select((code, index) => ($"@v{index}", (object?)code))]);
            if (rows[0]["Used"] != "0") throw ApiFault.At(409, "duplicate_number", message, path);
        }
        await Duplicate("RecId", reference.Trim(), referenceSet, "Invoice No. already exists.", "header.RecId");
        if (settings.BookNumbers && serial is not null)
            await Duplicate("SerialNo", serial, serialSet ?? [voucher], "Serial No. already exists.", "header.SerialNo");

        var lines = evaluation.Lines;
        // FCalculateLandedValue (for Tally): distribute the sales-account credit by each line's INV value.
        var accounts = evaluation.HeaderExpenses.Where(row => !string.IsNullOrWhiteSpace(row.GetValueOrDefault("DrCr"))).ToList();
        var salesAccounts = accounts.Where(row => row.GetValueOrDefault("UniqueId")?.Trim() == "SA").Select(row => row.GetValueOrDefault("Account")?.Trim()).ToHashSet();
        var saleAccount = accounts.Where(row => salesAccounts.Contains(row.GetValueOrDefault("Account")?.Trim()))
            .GroupBy(row => row.GetValueOrDefault("Account")?.Trim())
            .Select(group => group.Sum(row => row.GetValueOrDefault("DrCr")?.Trim().ToUpperInvariant() switch
            {
                "C" => ExpenseCalculator.Number(row, "Amount"), "D" => -ExpenseCalculator.Number(row, "Amount"), _ => 0
            })).FirstOrDefault(value => value != 0);
        var counted = lines.Select((line, index) => (line, index)).Where(pair => pair.line.Amount != 0).ToList();
        decimal netInv = 0;
        var invValues = new Dictionary<int, decimal>();
        foreach (var (line, index) in counted)
        {
            invValues[index] = line.Expenses.Where(row => string.Equals(row.GetValueOrDefault("ExpShortCode")?.Trim(), "INV", StringComparison.OrdinalIgnoreCase))
                .Select(row => ExpenseCalculator.Number(row, "Amount")).FirstOrDefault();
            netInv = ExpenseCalculator.Round(netInv + invValues[index], 2);
        }
        var landed = new Dictionary<int, decimal>();
        decimal distributed = 0;
        // Windows gives the remainder to the row whose grid index equals the counted-row total minus one.
        foreach (var (_, index) in counted)
        {
            if (index == counted.Count - 1) landed[index] = ExpenseCalculator.Round(saleAccount - distributed, 2);
            else
            {
                landed[index] = netInv == 0 ? 0 : ExpenseCalculator.Round(saleAccount / netInv * invValues[index], 2);
                distributed += landed[index];
            }
        }

        var site = session.Site;
        var supplementary = header["SupplimentYN"] == "Y";
        var saleType = profile.SaleType(header);
        await Database.ExecuteAsync(connection, transaction, $"""
            {profile.Lines.DeleteStockSql} DELETE dbo.SaleDetail WHERE DocId=@id;
            DELETE dbo.ExciseTrn WHERE DocId=@id; DELETE dbo.FormLedger WHERE DocId=@id;
            """, ct, ("@id", id));
        object? Value(string key) => header.GetValueOrDefault(key);
        object? DateValue(string key) => header.GetValueOrDefault(key) is { } text ? DateTime.ParseExact(text, "yyyy-MM-dd", Invariant) : null;
        var values = new Dictionary<string, object?>
        {
            ["V_Date"] = date, ["PartyCode"] = Value("PartyCode"), ["PartyAddress"] = Value("PartyAddress"), ["RecId"] = reference.Trim(),
            ["SerialNo"] = serial ?? "", ["BookNo"] = book, ["GRNo"] = Value("GRNo") ?? "", ["GRDate"] = DateValue("GRDate"),
            ["Transporter"] = Value("Transporter"), ["SupplimentYN"] = Value("SupplimentYN"), ["RefInvNo"] = Value("RefInvNo"),
            ["PrepDate"] = DateValue("PrepDate"), ["PrepTime"] = Value("PrepTime") ?? "", ["FormCode"] = Value("FormCode"),
            ["Form31No"] = Value("Form31No") ?? "", ["RemDate"] = DateValue("RemDate"), ["RemTime"] = Value("RemTime") ?? "",
            ["GIDocId"] = Value("GIDocId"), ["Through"] = Value("Through") ?? "", ["FromPlace"] = Value("FromPlace"),
            ["ToPlace"] = Value("ToPlace"), ["VehicleNo"] = Value("VehicleNo") ?? "", ["PolicyNo"] = Value("PolicyNo") ?? "",
            ["Excise"] = Value("Excise"), ["Remark"] = Value("Remark") ?? "", ["Godown"] = Value("Godown"),
            ["Consignee"] = Value("Consignee"), ["TotReels"] = evaluation.Pack, ["TotWeight"] = evaluation.Quantity,
            ["DeliveryAt"] = Value("DeliveryAt"), ["ModifiedBy"] = session.Username, ["U_EntDt"] = DateTime.Today,
            ["U_AE"] = stored is null ? "A" : "E", ["SaleType"] = saleType
        };
        if (profile.StoresPolicyPercent) values["Policy_Per"] = evaluation.PolicyPercent;
        if (profile.KantaCheck) values["KantaWT"] = Decimal(header.GetValueOrDefault("KantaWT"));
        if (profile.ExtraHeaderKeys.Contains("RefOrdDocId")) values["RefOrdDocId"] = Value("RefOrdDocId");
        if (profile.StoresTcsCategory) values["TCSCat"] = await TcsCategoryAsync(connection, transaction, stored, header["PartyCode"], date, ct);
        if (stored is null)
        {
            values["DocId"] = id; values["V_Type"] = voucher; values["V_Prefix"] = prefix; values["Site_Code"] = site;
            values["V_No"] = number; values["PreparedBy"] = session.Username; values["EntryType"] = profile.EntryType;
            await Database.ExecuteAsync(connection, transaction,
                $"INSERT dbo.Sale({string.Join(",", values.Keys.Select(key => $"[{key}]"))}) VALUES({string.Join(",", values.Keys.Select((_, index) => $"@p{index}"))})",
                ct, [.. values.Select((pair, index) => ($"@p{index}", pair.Value))]);
        }
        else await VoucherPosting.UpdateAsync(connection, transaction, "Sale", values, [("DocId", id)], ct);

        var posting = new InvoicePosting(connection, transaction, id!, voucher, reference.Trim(), date, header["PartyCode"], header["Godown"],
            header["GRNo"] ?? "", site, supplementary, saleType, ct);
        for (var index = 0; index < lines.Count; index++)
            await profile.Lines.SaveLineAsync(posting, index + 1, lines[index], landed.GetValueOrDefault(index));
        await profile.Lines.CompleteAsync(posting);
        if (profile.UpdatesGateParty && header["GIDocId"] is { } gate)
            await Database.ExecuteAsync(connection, transaction, "UPDATE dbo.GateInOut SET PartyCode=@party WHERE DocId=@gate", ct,
                ("@party", Value("PartyCode")), ("@gate", gate));
        if (settings.TemporaryLimit == "B")
            await Database.ExecuteAsync(connection, transaction, "UPDATE dbo.SubGroup SET CreditLimit_Temp=NULL WHERE SubCode=@party",
                ct, ("@party", Value("PartyCode")));
        decimal Head(string code, bool percent = false) => evaluation.HeaderExpenses
            .Where(row => string.Equals(row.GetValueOrDefault("ExpShortCode")?.Trim(), code, StringComparison.OrdinalIgnoreCase))
            .Select(row => ExpenseCalculator.Number(row, percent ? "Per" : "Amount")).FirstOrDefault();
        if (header["Excise"] == "I")
        {
            var excisable = evaluation.HeaderExpenses.Where(row => row.GetValueOrDefault("UniqueId")?.Trim() == "EA")
                .Select(row => ExpenseCalculator.Number(row, "Amount")).FirstOrDefault();
            if (excisable == 0) excisable = Head("G");
            await Database.ExecuteAsync(connection, transaction, """
                INSERT dbo.ExciseTrn(DocId,V_SNo,V_Type,RecId,V_Date,PtyBillNo,PtyBillDt,StockInputDate,BookEntryNo,BookEntryDt,
                  PartyCode,MfgCode,ItemCode,TrnType,ISU_REC_Type,ExType,SKUQty,QtyU2,ExcisableYN,ExcisableValue,ExcisePer,
                  ExciseAmt,ECESSPer,ECESSAmt,CESSPer,CESSAmt,HCESSPer,HCESSAmt,ADDTPer,ADDTAmt,Site_Code,MfgBillNo,MfgBillDt,Remark)
                VALUES(@id,0,@voucher,@reference,@date,@grNo,@grDate,@date,'',NULL,@party,@party,@item,'ISSUE','LCSL','INPUT',
                  @qty,@pack,'Y',@excisable,@exPer,@exAmt,@ecPer,@ecAmt,@cPer,@cAmt,@hPer,@hAmt,0,0,@site,'',NULL,' ')
                """, ct, ("@id", id), ("@voucher", voucher), ("@reference", reference.Trim()), ("@date", date),
                ("@grNo", Value("GRNo") ?? ""), ("@grDate", DateValue("GRDate")), ("@party", Value("PartyCode")),
                ("@item", lines.FirstOrDefault()?.ItemCode), ("@qty", supplementary ? 0 : evaluation.Quantity),
                ("@pack", supplementary ? 0 : evaluation.Pack), ("@excisable", excisable), ("@exPer", Head("EXD", true)),
                ("@exAmt", Head("EXD")), ("@ecPer", Head("ECESS", true)), ("@ecAmt", Head("ECESS")), ("@cPer", Head("CESS", true)),
                ("@cAmt", Head("CESS")), ("@hPer", Head("HSCESS", true)), ("@hAmt", Head("HSCESS")), ("@site", site));
        }
        var displayQuantity = evaluation.Quantity.ToString(profile.Lines.QuantityScale == 3 ? "0.000" : "0.00", Invariant);
        var first = lines.FirstOrDefault();
        await Database.ExecuteAsync(connection, transaction, """
            INSERT dbo.FormLedger(DocId,V_SNo,V_Type,RecId,V_Date,SubCode,ISU_REC,AgtForm,FormNo,FormDate,FormAmt,ItemDesc,DisplayQty,
              BillAmt,Site_Code,U_Name,U_EntDt,PtyChNo,PtyChDt)
            VALUES(@id,0,@voucher,@reference,@date,@party,'R',@form,@formNo,@date,@net,@itemName,@display,@net,@site,@user,@today,@reference,@date)
            """, ct, ("@id", id), ("@voucher", voucher), ("@reference", reference.Trim()), ("@date", date), ("@party", Value("PartyCode")),
            ("@form", Value("FormCode")), ("@formNo", Value("Form31No") ?? ""), ("@net", evaluation.NetAmount),
            ("@itemName", first?.ItemName?.Trim() is { } name && name.Length > 200 ? name[..200] : first?.ItemName?.Trim() ?? ""),
            ("@display", $"{displayQuantity} {first?.Unit?.Trim()}".TrimEnd()), ("@site", site), ("@user", session.Username), ("@today", DateTime.Today));

        // Terms, line structures and header structure with ledger posting (FGTnC, FGSTR_LN, FGSTR).
        var saleColumns = await VoucherPosting.ColumnsAsync(connection, transaction, "Sale", ct);
        var detailColumns = await VoucherPosting.ColumnsAsync(connection, transaction, "SaleDetail", ct);
        await VoucherPosting.SaveTermsAsync(connection, transaction, id!, voucher, "Sale", evaluation.Terms, saleColumns, ct);
        await VoucherPosting.SaveLinesAsync(connection, transaction, id!, site, "SaleDetail",
            lines.Select(line => (IReadOnlyList<Dictionary<string, string?>>)line.Expenses).ToList(), detailColumns, ct);
        var narration = $"Bill No. {reference.Trim()}, Dt: {date.ToString("dd/MMM/yyyy", Invariant)} For Wgt. {displayQuantity}";
        await VoucherPosting.SaveHeaderAsync(connection, transaction, "Sale", evaluation.HeaderExpenses, evaluation.Allocations, saleColumns,
            new(id!, site, number, reference.Trim(), voucher, prefix, date, narration, Value("GRNo") as string,
                DateValue("GRDate") as DateTime?), ct);
        await Database.ExecuteAsync(connection, transaction, """
            INSERT webpoc.Command(CommandKey,Username,PayloadHash,DocId) VALUES(@key,@user,@hash,@id);
            INSERT webpoc.Audit(Username,Operation,RecordId) VALUES(@user,@operation,@id);
            """, ct, ("@key", commandKey), ("@user", session.Username), ("@hash", digest), ("@id", id),
            ("@operation", $"invoice-{profile.Id}.{(stored is null ? "create" : "update")}"));
        await transaction.CommitAsync(ct);
        return await GetAsync(session, profile, id!, ct);
    }

    public async Task DeleteAsync(SessionResponse session, SalesInvoiceProfile profile, string id, DeleteSalesInvoiceRequest request,
        CancellationToken ct)
    {
        var access = await AccessAsync(session, profile, ct);
        Require(access.Delete, $"{Name(profile)} Delete access is required in a writable workspace.");
        _ = await invoices.GetAsync(session, profile.Id, id, ct);
        if (string.IsNullOrWhiteSpace(id.Replace("0", "", StringComparison.Ordinal)))
            throw new ApiFault(422, "invalid_invoice_id", "Invalid DocId.");
        await using var connection = await database.OpenAsync(false, ct);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        await LockAsync(connection, transaction, session, ct);
        var stored = await LoadAsync(connection, transaction, session, profile, id, ct);
        if (stored.Version != request.Version) throw new ApiFault(409, "stale_invoice", "The invoice changed. Reload before deleting.");
        if (stored.LockReason is not null) throw new ApiFault(409, "invoice_locked", stored.LockReason);
        await Database.ExecuteAsync(connection, transaction, "DELETE dbo.ExciseTrn WHERE DocId=@id; DELETE dbo.FormLedger WHERE DocId=@id;", ct, ("@id", id));
        await VoucherPosting.DeleteHeaderAsync(connection, transaction, id, ct);
        await VoucherPosting.DeleteLinesAsync(connection, transaction, id, ct);
        await VoucherPosting.DeleteTermsAsync(connection, transaction, id, ct);
        await Database.ExecuteAsync(connection, transaction, $"""
            DELETE dbo.DataTrfd WHERE DocId=@id; {profile.Lines.DeleteStockSql}
            DELETE dbo.SaleDetail WHERE DocId=@id; DELETE dbo.Sale WHERE DocId=@id;
            INSERT webpoc.Audit(Username,Operation,RecordId) VALUES(@user,@operation,@id);
            """, ct, ("@id", id), ("@user", session.Username), ("@operation", $"invoice-{profile.Id}.delete"));
        await transaction.CommitAsync(ct);
    }
}
