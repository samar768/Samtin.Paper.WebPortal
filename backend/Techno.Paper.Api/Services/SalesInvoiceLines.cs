using System.Globalization;
using Microsoft.Data.SqlClient;
using Techno.Paper.Api.Domain;
using Techno.Paper.Api.Infrastructure;
using Techno.Paper.Api.Middleware;

namespace Techno.Paper.Api.Services;

/// <summary>Enviro switches read by the Windows invoice forms.</summary>
internal sealed record InvoiceSettings(string TemporaryLimit, string BillingSite, bool BookNumbers, string CreditCheck, string PolicyCheck,
    bool MaintainReelNo, bool FreshForbidden, decimal KantaExcess, decimal KantaShortage, decimal SheetConversion, int ReamWeightDecimals);

/// <summary>An item as validated for a line.</summary>
internal sealed record InvoiceItem(string Code, string Name, string? Sku, string Type, bool OrderRequired)
{
    internal bool IsService => Type is InvoiceValues.Service or InvoiceValues.Freight;
}

/// <summary>Reel/Sheet attributes after validation, in SaleDetail units.</summary>
internal sealed record PaperValues(string? BfCode, string? BfName, string? GsmCode, string? GsmName, decimal Size, decimal Height,
    string? SizeUnit, decimal SizeCm, decimal SizeInch, string? ReelNo, string? ReelFromDocId, decimal Sheets, decimal Reams,
    decimal ReamWeight, decimal CalculatedWeight, string? Grain);

/// <summary>A reel or bundle chosen from production stock (Windows Stk help).</summary>
internal sealed record StockPick(string DocId, string ReelNo, string ItemCode, string? BfCode, string? GsmCode, decimal Size, decimal Height,
    string? SizeUnit, decimal SizeCm, decimal SizeInch, decimal Sheets, decimal Reams, decimal ReamWeight, decimal Bundles,
    decimal Remaining, string? Grain);

/// <summary>Validated quantities of one goods row.</summary>
internal sealed record LineMeasure(decimal Pack, decimal Qty, decimal Rate, decimal Amount, PaperValues? Paper);

/// <summary>An evaluated invoice row. Pack is SaleDetail.Reel and Qty is SaleDetail.Qty.</summary>
internal sealed record InvoiceLine(string? LineNumber, string? OrdDocId, string? OrderNo, string ItemCode, string ItemName,
    string ItemType, bool OrderRequired, string? Unit, string Description, decimal Pack, decimal Qty, decimal Rate,
    decimal Amount, List<Dictionary<string, string?>> Expenses, PaperValues? Paper)
{
    internal bool IsService => ItemType is InvoiceValues.Service or InvoiceValues.Freight;
}

internal sealed record InvoiceLineContext(SqlConnection Connection, SqlTransaction? Transaction, SessionResponse Session,
    InvoiceSettings Settings, IReadOnlyDictionary<string, string?> Header, string? DocumentId, bool Complete,
    Func<string, string, IReadOnlyDictionary<string, string?>?, string, string, Task> RequireLookup, CancellationToken Ct);

/// <summary>The document being posted; line models add SaleDetail and stock rows for it.</summary>
internal sealed class InvoicePosting(SqlConnection connection, SqlTransaction transaction, string id, string voucher, string reference,
    DateTime date, string? party, string? godown, string grNo, string site, bool supplementary, string saleType, CancellationToken ct)
{
    internal SqlConnection Connection { get; } = connection;
    internal SqlTransaction Transaction { get; } = transaction;
    internal string Id { get; } = id;
    internal string Voucher { get; } = voucher;
    internal string Reference { get; } = reference;
    internal DateTime Date { get; } = date;
    internal string? Party { get; } = party;
    internal string? Godown { get; } = godown;
    internal string GrNo { get; } = grNo;
    internal string Site { get; } = site;
    internal bool Supplementary { get; } = supplementary;
    internal string SaleType { get; } = saleType;
    internal CancellationToken Ct { get; } = ct;
}

internal static class InvoiceValues
{
    internal const string Service = "SV";
    internal const string Freight = "FT";
    internal static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    internal static string? Date(string? value) => value is { Length: >= 10 } ? value[..10] : null;
    internal static string Text(decimal value, int places = 2) =>
        ExpenseCalculator.Round(value, places).ToString(places == 0 ? "0" : "0." + new string('0', places), Invariant);
    internal static decimal Decimal(string? value) =>
        decimal.TryParse(value, NumberStyles.Float, Invariant, out var number) ? number : 0;
    internal static string? Trimmed(string? value) => value?.Trim() is { Length: > 0 } text ? text : null;

    internal static decimal Parse(string? value, int scale, string path, string label, bool allowNegative = false)
    {
        if (string.IsNullOrWhiteSpace(value)) return 0;
        if (!decimal.TryParse(value.Trim(), NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, Invariant, out var number) ||
            decimal.Round(number, scale) != number || Math.Abs(number) >= 10_000_000_000m || !allowNegative && number < 0)
            throw ApiFault.At(422, "invalid_number", scale == 0 ? $"{label} must be a whole number." : $"{label} must be a number with up to {scale} decimal places.", path);
        return number;
    }

    /// <summary>VB Val(): the leading number of a text such as the GSM name "70".</summary>
    internal static decimal Val(string? text)
    {
        var value = text?.TrimStart() ?? "";
        var length = 0;
        while (length < value.Length && (char.IsDigit(value[length]) || value[length] == '.' && !value[..length].Contains('.'))) length++;
        return decimal.TryParse(value[..length], NumberStyles.AllowDecimalPoint, Invariant, out var number) ? number : 0;
    }
}

/// <summary>
/// What one invoice form does with its grid rows: validation and amounts of goods rows, the identity that must not repeat,
/// and the SaleDetail and stock rows written on Save. Service (SV) and freight (FT) rows are handled by the engine for every form.
/// </summary>
internal abstract class InvoiceLineModel
{
    /// <summary>Line amount decimals (Other qty × rate at 3, Reel/Sheet weight × rate at 2).</summary>
    internal abstract int AmountScale { get; }
    /// <summary>Running quantity/weight total decimals.</summary>
    internal abstract int QuantityScale { get; }
    internal abstract int PackScale { get; }

    internal virtual Task<StockPick?> PickAsync(InvoiceLineContext context, SalesInvoicePaperInput? paper,
        IReadOnlyDictionary<string, string?>? saved, string path) => Task.FromResult<StockPick?>(null);

    internal abstract Task<LineMeasure> MeasureAsync(InvoiceLineContext context, SalesInvoiceLineInput input, InvoiceItem item,
        IReadOnlyDictionary<string, string?>? saved, StockPick? pick, string path);

    /// <summary>The identity of a row that must not repeat, with the Windows message.</summary>
    internal abstract (string? Key, string Message) UniqueKey(InvoiceLine line);

    internal virtual PaperValues? FromStored(IReadOnlyDictionary<string, string?> row) => null;

    internal virtual Task<IReadOnlyList<SalesInvoiceConfirmation>> CheckAsync(InvoiceLineContext context, IReadOnlyList<InvoiceLine> lines) =>
        Task.FromResult<IReadOnlyList<SalesInvoiceConfirmation>>([]);

    internal abstract Task SaveLineAsync(InvoicePosting posting, int number, InvoiceLine line, decimal landedValue);
    internal virtual Task CompleteAsync(InvoicePosting posting) => Task.CompletedTask;
    /// <summary>Stock rows removed before reposting or on Delete.</summary>
    internal virtual string DeleteStockSql => "DELETE dbo.Stock WHERE DocId=@id;";

    internal static SalesInvoicePaper? Describe(PaperValues? paper) => paper is null ? null : new(paper.BfCode, paper.BfName,
        paper.GsmCode, paper.GsmName, InvoiceValues.Text(paper.Size, 3), InvoiceValues.Text(paper.Height, 3), paper.SizeUnit,
        InvoiceValues.Text(paper.SizeCm, 3), InvoiceValues.Text(paper.SizeInch, 3), paper.ReelNo, paper.ReelFromDocId,
        InvoiceValues.Text(paper.Sheets, 0), InvoiceValues.Text(paper.Reams, 0), InvoiceValues.Text(paper.ReamWeight, 3),
        InvoiceValues.Text(paper.CalculatedWeight, 3), paper.Grain);

    protected static PaperValues StoredPaper(IReadOnlyDictionary<string, string?> row) => new(
        InvoiceValues.Trimmed(row.GetValueOrDefault("BF")), row.GetValueOrDefault("BFName"),
        InvoiceValues.Trimmed(row.GetValueOrDefault("GSM")), row.GetValueOrDefault("GSMName"),
        InvoiceValues.Decimal(row.GetValueOrDefault("SizeReel")), InvoiceValues.Decimal(row.GetValueOrDefault("SizeHeight")),
        InvoiceValues.Trimmed(row.GetValueOrDefault("SizeUnit")), InvoiceValues.Decimal(row.GetValueOrDefault("SizeCM")),
        InvoiceValues.Decimal(row.GetValueOrDefault("SizeInch")), InvoiceValues.Trimmed(row.GetValueOrDefault("ReelNo")),
        InvoiceValues.Trimmed(row.GetValueOrDefault("ReelFromDocId")), InvoiceValues.Decimal(row.GetValueOrDefault("Sheets")),
        InvoiceValues.Decimal(row.GetValueOrDefault("RimPerBndl")), InvoiceValues.Decimal(row.GetValueOrDefault("RimWeight")),
        0, InvoiceValues.Trimmed(row.GetValueOrDefault("Grain")));

    protected static bool Same(IReadOnlyDictionary<string, string?>? saved, string column, string? value) =>
        saved is not null && string.Equals(saved.GetValueOrDefault(column)?.Trim() ?? "", value ?? "", StringComparison.OrdinalIgnoreCase);

    /// <summary>A BF or GSM entered by hand must come from its help list (FHPGD_BF, FHPGD_GSM).</summary>
    protected static async Task<(string? Code, string? Name)> MasterAsync(InvoiceLineContext context, string table, string lookup,
        string? code, IReadOnlyDictionary<string, string?>? saved, string column, string path, string label)
    {
        if (code is null) return (null, null);
        if (!Same(saved, column, code)) await context.RequireLookup(lookup, code, null, path, label);
        var rows = await Database.QueryAsync(context.Connection, context.Transaction, $"SELECT Name FROM dbo.{table} WHERE Code=@code",
            context.Ct, ("@code", code));
        return (code, rows.FirstOrDefault()?["Name"]?.Trim());
    }

    /// <summary>Windows Delete key on the help cell: the unit list is MM, Inch or CM.</summary>
    protected static string? SizeUnit(string? value, string path) => InvoiceValues.Trimmed(value)?.ToUpperInvariant() switch
    {
        null => null,
        "MM" => "MM",
        "INCH" => "Inch",
        "CM" => "CM",
        _ => throw ApiFault.At(422, "invalid_lookup", "Select MM, Inch or CM.", path)
    };

    protected static ApiFault Required(string label, string path) => ApiFault.At(422, "required_field", $"Please fill {label}.", path);

    /// <summary>
    /// Shared reel/bundle stock rule (FHPGD_Reel, FHPGD_BundleNo): owned stock of this site from a production or sale-return
    /// voucher with a balance, not already issued by another document.
    /// </summary>
    protected static async Task<Dictionary<string, string?>> StockRowAsync(InvoiceLineContext context, string table, string categories,
        string docId, string reelNo, string path, string label)
    {
        var rows = await Database.QueryAsync(context.Connection, context.Transaction, $"""
            SELECT TOP (2) st.DocId,st.ReelNo,st.ItemCode,st.BF,st.GSM,st.SizeReel,st.SizeHeight,st.SizeUnit,st.SizeCM,st.SizeInch,
              st.Sheets,st.RimPerBndl,st.RimWeight,st.Reel,st.Grain,ISNULL(st.RecQty,0)-ISNULL(st.IssueQty,0) AS Remaining,
              CASE WHEN ISNULL(st.OwnYN,'N')<>'N' AND st.Site_Code=@site
                AND st.V_Type IN (SELECT V_Type FROM dbo.Voucher_Type WHERE Category IN ({categories})) THEN 1 ELSE 0 END AS Eligible,
              (SELECT COUNT(*) FROM dbo.{table} s1 WHERE s1.ReelFromDocId=st.DocId AND s1.ReelNo=st.ReelNo AND s1.DocId<>@id) AS Issued
            FROM dbo.{table} st WHERE st.DocId=@doc AND st.ReelNo=@reel
            """, context.Ct, ("@doc", docId), ("@reel", reelNo), ("@site", context.Session.Site), ("@id", context.DocumentId ?? ""));
        if (rows.Count != 1 || rows[0]["Eligible"] != "1")
            throw ApiFault.At(422, "invalid_lookup", $"Select an available {label} from stock.", path);
        if (rows[0]["Issued"] != "0")
            throw ApiFault.At(422, "stock_issued", $"{label[..1].ToUpperInvariant()}{label[1..]} {reelNo} has already been invoiced.", path);
        return rows[0];
    }
}

/// <summary>FrmSaleInvoiceOther: pack, quantity and rate; amount = qty × rate at 3 decimals; one Stock issue per row.</summary>
internal sealed class OtherLineModel : InvoiceLineModel
{
    internal override int AmountScale => 3;
    internal override int QuantityScale => 2;
    internal override int PackScale => 2;

    internal override Task<LineMeasure> MeasureAsync(InvoiceLineContext context, SalesInvoiceLineInput input, InvoiceItem item,
        IReadOnlyDictionary<string, string?>? saved, StockPick? pick, string path)
    {
        var pack = InvoiceValues.Parse(input.Pack, 2, $"{path}.Pack", "Pack");
        var qty = InvoiceValues.Parse(input.Qty, 3, $"{path}.Qty", "Qty");
        var rate = InvoiceValues.Parse(input.Rate, 5, $"{path}.Rate", "Rate");
        if (context.Complete && qty <= 0) throw ApiFault.At(422, "required_field", "Please fill Qty.", $"{path}.Qty");
        return Task.FromResult(new LineMeasure(pack, qty, rate, ExpenseCalculator.Round(qty * rate, 3), null));
    }

    internal override (string? Key, string Message) UniqueKey(InvoiceLine line) => (line.ItemCode, "Duplicate item.");

    internal override async Task SaveLineAsync(InvoicePosting posting, int number, InvoiceLine line, decimal landedValue)
    {
        await Database.ExecuteAsync(posting.Connection, posting.Transaction, """
            INSERT dbo.SaleDetail(DocId,V_Type,RecId,V_SNo,V_Date,PartyCode,Reel,OrdDocID,ItemCode,ItemDesc,Qty,Rate,Amount,
              Site_Code,SaleType,LandedValue_Ac,LandedRate_Ac)
            VALUES(@id,@voucher,@reference,@line,@date,@party,@pack,@order,@item,@description,@qty,@rate,@amount,
              @site,@saleType,@landed,@landedRate)
            """, posting.Ct, ("@id", posting.Id), ("@voucher", posting.Voucher), ("@reference", posting.Reference), ("@line", number),
            ("@date", posting.Date), ("@party", posting.Party), ("@pack", line.Pack), ("@order", line.OrdDocId), ("@item", line.ItemCode),
            ("@description", line.Description), ("@qty", line.Qty), ("@rate", line.Rate), ("@amount", line.Amount), ("@site", posting.Site),
            ("@saleType", posting.SaleType), ("@landed", landedValue), ("@landedRate", landedValue / (line.Qty > 0 ? line.Qty : 1)));
        if (posting.Supplementary || line.IsService) return;
        await Database.ExecuteAsync(posting.Connection, posting.Transaction, """
            INSERT dbo.Stock(DocId,V_Type,RecId,V_SNo,V_Date,PartyCode,Godown,Remark,SOrdDocID,ItemCode,Reel,
              RecQty,IssueQty,LandedRate,LandedValue,Site_Code,SaleType,EType_IR,LedgerRefDocId,PtyBillNo)
            VALUES(@id,@voucher,@reference,@line,@date,@party,@godown,@description,@order,@item,@pack,
              0,@qty,@rate,@amount,@site,@saleType,'I',@id,@grNo)
            """, posting.Ct, ("@id", posting.Id), ("@voucher", posting.Voucher), ("@reference", posting.Reference), ("@line", number),
            ("@date", posting.Date), ("@party", posting.Party), ("@godown", posting.Godown), ("@description", line.Description),
            ("@order", line.OrdDocId), ("@item", line.ItemCode), ("@pack", line.Pack), ("@qty", line.Qty), ("@rate", line.Rate),
            ("@amount", line.Amount), ("@site", posting.Site), ("@saleType", posting.SaleType), ("@grNo", posting.GrNo));
    }
}

/// <summary>
/// FrmSaleInvoiceReel: BF, GSM, size and unit with weight × rate at 2 decimals. Reels are picked from production stock or
/// entered as fresh; Item Type Sheet (S) adds bundles. Issues go to Prod_StockDetail and are summarised into Stock when the
/// production tables are in use (FRetProductionTableRecord), otherwise straight into Stock.
/// </summary>
internal sealed class ReelLineModel : InvoiceLineModel
{
    internal override int AmountScale => 2;
    internal override int QuantityScale => 3;
    internal override int PackScale => 0;
    internal override string DeleteStockSql => "DELETE dbo.Prod_StockDetail WHERE DocId=@id; DELETE dbo.Stock WHERE DocId=@id;";

    /// <summary>Windows uses Prod_StockDetail when production entries exist there, or when no production exists anywhere.</summary>
    internal static async Task<bool> ProductionTablesAsync(SqlConnection connection, SqlTransaction? transaction, CancellationToken ct)
    {
        var rows = await Database.QueryAsync(connection, transaction, """
            SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.Prod_Stock p JOIN dbo.Voucher_Type v ON v.V_Type=p.V_Type WHERE v.Category IN ('DLYP','DLYPS'))
              OR NOT EXISTS(SELECT 1 FROM dbo.Stock p JOIN dbo.Voucher_Type v ON v.V_Type=p.V_Type WHERE v.Category IN ('DLYP','DLYPS'))
              THEN 1 ELSE 0 END AS Production
            """, ct);
        return rows[0]["Production"] == "1";
    }

    internal override async Task<StockPick?> PickAsync(InvoiceLineContext context, SalesInvoicePaperInput? paper,
        IReadOnlyDictionary<string, string?>? saved, string path)
    {
        if (InvoiceValues.Trimmed(paper?.ReelFromDocId) is not { } doc) return null;
        var reel = InvoiceValues.Trimmed(paper!.ReelNo) ?? throw ApiFault.At(422, "invalid_lookup", "Select an available reel from stock.", $"{path}.ReelNo");
        if (doc.Length > 21 || reel.Length > 18) throw ApiFault.At(422, "invalid_lookup", "Select an available reel from stock.", $"{path}.ReelNo");
        var table = await ProductionTablesAsync(context.Connection, context.Transaction, context.Ct) ? "Prod_StockDetail" : "Stock";
        var row = await StockRowAsync(context, table, "'DLYP','SLRTN'", doc, reel, $"{path}.ReelNo", "reel");
        return new(doc, reel, row["ItemCode"]!.Trim(), InvoiceValues.Trimmed(row["BF"]), InvoiceValues.Trimmed(row["GSM"]),
            InvoiceValues.Decimal(row["SizeReel"]), 0, InvoiceValues.Trimmed(row["SizeUnit"]), InvoiceValues.Decimal(row["SizeCM"]),
            InvoiceValues.Decimal(row["SizeInch"]), 0, 0, 0, InvoiceValues.Decimal(row["Reel"]), InvoiceValues.Decimal(row["Remaining"]), null);
    }

    internal override async Task<LineMeasure> MeasureAsync(InvoiceLineContext context, SalesInvoiceLineInput input, InvoiceItem item,
        IReadOnlyDictionary<string, string?>? saved, StockPick? pick, string path)
    {
        var paper = input.Paper ?? new SalesInvoicePaperInput();
        var sheetType = context.Header.GetValueOrDefault("SaleType") == "S";
        var (bf, bfName) = await MasterAsync(context, "BFMast", "sip-bf", pick?.BfCode ?? InvoiceValues.Trimmed(paper.BfCode), saved, "BF",
            $"{path}.BF", "BF");
        var (gsm, gsmName) = await MasterAsync(context, "GSMMast", "sip-gsm", pick?.GsmCode ?? InvoiceValues.Trimmed(paper.GsmCode), saved,
            "GSM", $"{path}.GSM", "GSM");
        var size = InvoiceValues.Parse(paper.Size, 3, $"{path}.Size", "Size");
        if (size == 0 && pick is not null) size = pick.Size;
        var unit = pick?.SizeUnit ?? SizeUnit(paper.SizeUnit, $"{path}.SizeUnit");
        var weight = InvoiceValues.Parse(input.Qty, 3, $"{path}.Qty", "Weight");
        if (weight == 0 && pick is not null) weight = pick.Remaining;
        var rate = InvoiceValues.Parse(input.Rate, 5, $"{path}.Rate", "Rate");
        var bundles = sheetType ? InvoiceValues.Parse(input.Pack, 0, $"{path}.Pack", "Bundles") : 0;
        // Reel No. is typed only when Enviro.MaintainReelNo is Y; a picked reel brings its own number.
        var reelNo = pick?.ReelNo ?? (context.Settings.MaintainReelNo ? InvoiceValues.Trimmed(paper.ReelNo) : null);
        if (reelNo?.Length > 18) throw ApiFault.At(422, "field_length", "Reel No. must not exceed 18 characters.", $"{path}.ReelNo");
        var savedPaper = saved is null ? null : StoredPaper(saved);
        var keepConversion = pick is null && savedPaper is not null && savedPaper.Size == size && savedPaper.SizeUnit == unit;
        if (context.Complete)
        {
            if (context.Settings.FreshForbidden && reelNo is null)
                throw ApiFault.At(422, "fresh_stock", "You can't make invoice from fresh stock.", $"{path}.ReelNo");
            if (bf is null) throw Required("BF", $"{path}.BF");
            if (size <= 0) throw Required("Size", $"{path}.Size");
            if (unit is null) throw Required("Unit", $"{path}.SizeUnit");
            if (sheetType && bundles <= 0) throw Required("Bundles", $"{path}.Pack");
            if (gsm is null) throw Required("GSM", $"{path}.GSM");
            if (weight <= 0) throw Required("Weight", $"{path}.Qty");
        }
        // FCheckReelNoPendancy: the invoiced weight may not exceed the reel's production balance.
        if (pick is not null && weight > pick.Remaining)
            throw ApiFault.At(422, "reel_weight_exceeded",
                $"Reel {pick.ReelNo} weight {InvoiceValues.Text(weight, 3)} is greater than its production weight {InvoiceValues.Text(pick.Remaining, 3)}.",
                $"{path}.Qty");
        var values = new PaperValues(bf, bfName, gsm, gsmName, size, 0, unit, pick?.SizeCm ?? (keepConversion ? savedPaper!.SizeCm : 0),
            pick?.SizeInch ?? (keepConversion ? savedPaper!.SizeInch : 0), reelNo, pick?.DocId, 0, 0, 0, 0, null);
        // Reel type counts one reel per row; Sheet type counts its bundles (SaleDetail.Reel is at least 1).
        return new(sheetType ? bundles : 1, weight, rate, ExpenseCalculator.Round(weight * rate, 2), values);
    }

    internal override (string? Key, string Message) UniqueKey(InvoiceLine line) =>
        (line.Paper?.ReelNo is { } reel ? $"{line.Paper.ReelFromDocId}|{reel}" : null, "Duplicate Reel No.");

    internal override PaperValues? FromStored(IReadOnlyDictionary<string, string?> row) => StoredPaper(row);

    // FPendingSORDvsInvoicedQtyCheck: order-linked weights may not exceed the order (Qty − AdjReelQty + Tl_ExcessQty) without confirmation.
    internal override async Task<IReadOnlyList<SalesInvoiceConfirmation>> CheckAsync(InvoiceLineContext context, IReadOnlyList<InvoiceLine> lines)
    {
        var linked = lines.Where(line => line.OrdDocId is not null && !line.IsService).ToList();
        if (!context.Complete || linked.Count == 0) return [];
        var parameters = new List<(string, object?)> { ("@id", context.DocumentId ?? "") };
        var values = linked.Select((line, index) =>
        {
            parameters.AddRange([($"@o{index}", line.OrdDocId), ($"@i{index}", line.ItemCode), ($"@u{index}", line.Paper?.SizeUnit ?? ""),
                ($"@g{index}", line.Paper?.GsmCode ?? ""), ($"@b{index}", line.Paper?.BfCode ?? ""), ($"@s{index}", (double)(line.Paper?.Size ?? 0)),
                ($"@w{index}", line.Qty)]);
            return $"(@o{index},@i{index},@u{index},@g{index},@b{index},@s{index},@w{index})";
        });
        var rows = await Database.QueryAsync(context.Connection, context.Transaction, $"""
            WITH Current(OrdDocID,ItemCode,SizeUnit,GSM,BF,SizeWidth,Weight) AS (SELECT * FROM (VALUES {string.Join(",", values)}) v(a,b,c,d,e,f,g)),
            Keys AS (SELECT DISTINCT OrdDocID,ItemCode,GSM,BF,SizeWidth,SizeUnit FROM Current),
            Totals AS (
              SELECT OrdDocID,ItemCode,SizeUnit,GSM,BF,SizeWidth,0 AS Ordered,0 AS Invoiced,Weight AS CurrentWeight FROM Current
              UNION ALL
              SELECT k.OrdDocID,k.ItemCode,k.SizeUnit,k.GSM,k.BF,k.SizeWidth,0,ISNULL(sd.Qty,0),0 FROM dbo.SaleDetail sd
              JOIN Keys k ON k.OrdDocID=sd.OrdDocID AND k.ItemCode=sd.ItemCode AND k.GSM=ISNULL(sd.GSM,'') AND k.BF=ISNULL(sd.BF,'')
                AND k.SizeWidth=TRY_CONVERT(float,sd.SizeReel) AND k.SizeUnit=ISNULL(sd.SizeUnit,'')
              LEFT JOIN dbo.Voucher_Type vt ON vt.V_Type=sd.V_Type
              WHERE sd.DocId<>@id AND ISNULL(vt.Category,'')<>'SLRTN'
                AND NOT EXISTS(SELECT 1 FROM dbo.SaleDetail_Cancelled c WHERE c.DocId=sd.DocId)
              UNION ALL
              SELECT k.OrdDocID,k.ItemCode,k.SizeUnit,k.GSM,k.BF,k.SizeWidth,(ISNULL(so.Qty,0)-ISNULL(so.AdjReelQty,0))+ISNULL(so.Tl_ExcessQty,0),0,0
              FROM dbo.SOrdDet so
              JOIN Keys k ON k.OrdDocID=so.DocId AND k.ItemCode=so.ItemCode AND k.GSM=ISNULL(so.GSM,'') AND k.BF=ISNULL(so.BF,'')
                AND k.SizeWidth=so.SizeReel AND k.SizeUnit=ISNULL(so.SizeUnit,''))
            SELECT MAX(o.RecId) AS OrderNo,MAX(i.Name) AS ItemName,t.SizeWidth,t.SizeUnit,
              SUM(t.CurrentWeight)+SUM(t.Invoiced)-SUM(t.Ordered) AS Exceeding
            FROM Totals t LEFT JOIN dbo.SOrd o ON o.DocId=t.OrdDocID LEFT JOIN dbo.ItemMast i ON i.Code=t.ItemCode
            GROUP BY t.OrdDocID,t.ItemCode,t.SizeUnit,t.GSM,t.SizeWidth,t.BF
            HAVING SUM(t.CurrentWeight)+SUM(t.Invoiced)-SUM(t.Ordered)>0
            """, context.Ct, [.. parameters]);
        return rows.Count == 0 ? [] :
        [
            new("order_quantity", "Following invoice qty is exceeding the order qty: " + string.Join("; ", rows.Select(row =>
                $"Order {row["OrderNo"]}, {row["ItemName"]} {row["SizeWidth"]} {row["SizeUnit"]} by {InvoiceValues.Text(InvoiceValues.Decimal(row["Exceeding"]), 3)}")) +
                ". Do you want to continue?")
        ];
    }

    internal override async Task SaveLineAsync(InvoicePosting posting, int number, InvoiceLine line, decimal landedValue)
    {
        var paper = line.Paper;
        var reels = line.IsService ? 0 : line.Pack == 0 ? 1 : line.Pack;
        await Database.ExecuteAsync(posting.Connection, posting.Transaction, """
            INSERT dbo.SaleDetail(DocId,V_Type,RecId,V_SNo,V_Date,OrdDocID,PartyCode,ItemCode,ItemDesc,BF,SizeCM,SizeInch,
              GSM,ReelFromDocId,Qty,Reel,Rate,Amount,ReelNo,Site_Code,SizeReel,SizeHeight,SizeUnit,SaleType,LandedValue_Ac,LandedRate_Ac,ItemType)
            VALUES(@id,@voucher,@reference,@line,@date,@order,@party,@item,@description,@bf,@cm,@inch,
              @gsm,@from,@qty,@reels,@rate,@amount,@reel,@site,@size,@height,@unit,@saleType,@landed,@landedRate,@type)
            """, posting.Ct, ("@id", posting.Id), ("@voucher", posting.Voucher), ("@reference", posting.Reference), ("@line", number),
            ("@date", posting.Date), ("@order", line.OrdDocId), ("@party", posting.Party), ("@item", line.ItemCode),
            ("@description", line.Description), ("@bf", paper?.BfCode), ("@cm", paper?.SizeCm ?? 0), ("@inch", paper?.SizeInch ?? 0),
            ("@gsm", paper?.GsmCode), ("@from", paper?.ReelFromDocId), ("@qty", line.Qty), ("@reels", reels), ("@rate", line.Rate),
            ("@amount", line.Amount), ("@reel", paper?.ReelNo ?? ""), ("@site", posting.Site),
            ("@size", InvoiceValues.Text(paper?.Size ?? 0, 3)), ("@height", paper?.Height ?? 0), ("@unit", paper?.SizeUnit ?? ""),
            ("@saleType", posting.SaleType), ("@landed", landedValue), ("@landedRate", landedValue / (line.Qty > 0 ? line.Qty : 1)),
            ("@type", InvoiceValues.Trimmed(line.ItemType)));
        if (posting.Supplementary || line.IsService) return;
        var table = await ProductionTablesAsync(posting.Connection, posting.Transaction, posting.Ct) ? "Prod_StockDetail" : "Stock";
        await Database.ExecuteAsync(posting.Connection, posting.Transaction, $"""
            INSERT dbo.{table}(DocId,V_Type,RecId,V_SNo,V_Date,SOrdDocID,PartyCode,Godown,Remark,ItemCode,BF,SizeCM,SizeInch,
              GSM,ReelFromDocId,RecQty,IssueQty,Reel,LandedRate,LandedValue,ReelNo,Site_Code,SizeReel,SizeHeight,SizeUnit,SaleType,
              EType_IR,LedgerRefDocId,PtyBillNo)
            VALUES(@id,@voucher,@reference,@line,@date,@order,@party,@godown,@description,@item,@bf,@cm,@inch,
              @gsm,@from,0,@qty,@reels,@rate,@amount,@reel,@site,@size,@height,@unit,@saleType,'I',@id,@grNo)
            """, posting.Ct, ("@id", posting.Id), ("@voucher", posting.Voucher), ("@reference", posting.Reference), ("@line", number),
            ("@date", posting.Date), ("@order", line.OrdDocId), ("@party", posting.Party), ("@godown", posting.Godown),
            ("@description", line.Description), ("@item", line.ItemCode), ("@bf", paper?.BfCode), ("@cm", paper?.SizeCm ?? 0),
            ("@inch", paper?.SizeInch ?? 0), ("@gsm", paper?.GsmCode), ("@from", paper?.ReelFromDocId), ("@qty", line.Qty),
            ("@reels", reels), ("@rate", line.Rate), ("@amount", line.Amount), ("@reel", paper?.ReelNo ?? ""), ("@site", posting.Site),
            ("@size", paper?.Size ?? 0), ("@height", paper?.Height ?? 0), ("@unit", paper?.SizeUnit ?? ""), ("@saleType", posting.SaleType),
            ("@grNo", posting.GrNo));
    }

    // BlnProdNewVersion: Stock receives one summary row per item/BF/GSM/size/sheet group of the reel issues.
    internal override async Task CompleteAsync(InvoicePosting posting)
    {
        if (!await ProductionTablesAsync(posting.Connection, posting.Transaction, posting.Ct)) return;
        await Database.ExecuteAsync(posting.Connection, posting.Transaction, """
            INSERT dbo.Stock(DocId,V_Type,RecId,V_SNo,V_Date,SizeReel,SizeHeight,RimWeight,RimPerBndl,Sheets,SizeUnit,GSM,
              BF,Grain,SaleType,PartyCode,ItemCode,RecQty,IssueQty,Reel,LandedRate,LandedValue,SizeCM,SizeInch,Godown,OwnYN,EType_IR,Remark,Site_Code)
            SELECT MAX(DocId),MAX(V_Type),MAX(RecId),
              ROW_NUMBER() OVER(PARTITION BY DocId ORDER BY DocId,MAX(ItemCode),MAX(BF),MAX(GSM),MAX(SizeReel),MAX(SizeHeight),MAX(SizeUnit),
                ISNULL(Grain,''),MAX(Sheets),MAX(RimWeight),MAX(RimPerBndl)),
              MAX(V_Date),MAX(SizeReel),MAX(SizeHeight),MAX(RimWeight),MAX(RimPerBndl),MAX(Sheets),MAX(SizeUnit),MAX(GSM),
              MAX(BF),MAX(Grain),MAX(SaleType),MAX(PartyCode),ItemCode,SUM(ISNULL(RecQty,0)),SUM(ISNULL(IssueQty,0)),SUM(Reel),
              MAX(LandedRate),MAX(LandedValue),MAX(SizeCM),MAX(SizeInch),MAX(Godown),MAX(OwnYN),MAX(EType_IR),MAX(Remark),MAX(Site_Code)
            FROM dbo.Prod_StockDetail WHERE DocId=@id
            GROUP BY DocId,ItemCode,ISNULL(BF,''),ISNULL(GSM,''),ISNULL(SizeReel,0),ISNULL(SizeHeight,0),SizeUnit,ISNULL(Grain,''),
              ISNULL(Sheets,0),ISNULL(RimWeight,0),ISNULL(RimPerBndl,0)
            """, posting.Ct, ("@id", posting.Id));
    }
}

/// <summary>
/// FrmSaleInvoiceSheet: width × height sheets in reams and bundles. Ream weight = GSM × width × height × sheets / Enviro.SheetConversion
/// rounded to Enviro.RimWtRoff; weight defaults to ream weight × reams × bundles; amount = weight × rate at 2 decimals.
/// A bundle picked from stock brings all its attributes; one Stock issue per row.
/// </summary>
internal sealed class SheetLineModel : InvoiceLineModel
{
    internal override int AmountScale => 2;
    internal override int QuantityScale => 3;
    internal override int PackScale => 0;

    internal static decimal ReamWeight(decimal gsm, decimal width, decimal height, decimal sheets, decimal conversion, int decimals) =>
        Math.Round(gsm * width * height * sheets / (conversion == 0 ? 1 : conversion), Math.Clamp(decimals, 0, 6), MidpointRounding.AwayFromZero);

    internal override async Task<StockPick?> PickAsync(InvoiceLineContext context, SalesInvoicePaperInput? paper,
        IReadOnlyDictionary<string, string?>? saved, string path)
    {
        if (InvoiceValues.Trimmed(paper?.ReelFromDocId) is not { } doc) return null;
        var bundle = InvoiceValues.Trimmed(paper!.ReelNo) ?? throw ApiFault.At(422, "invalid_lookup", "Select an available bundle from stock.", $"{path}.ReelNo");
        if (doc.Length > 21 || bundle.Length > 18) throw ApiFault.At(422, "invalid_lookup", "Select an available bundle from stock.", $"{path}.ReelNo");
        var row = await StockRowAsync(context, "Stock", "'DLYPS','SLRTN'", doc, bundle, $"{path}.ReelNo", "bundle");
        return new(doc, bundle, row["ItemCode"]!.Trim(), InvoiceValues.Trimmed(row["BF"]), InvoiceValues.Trimmed(row["GSM"]),
            InvoiceValues.Decimal(row["SizeReel"]), InvoiceValues.Decimal(row["SizeHeight"]), InvoiceValues.Trimmed(row["SizeUnit"]),
            InvoiceValues.Decimal(row["SizeCM"]), InvoiceValues.Decimal(row["SizeInch"]), InvoiceValues.Decimal(row["Sheets"]),
            InvoiceValues.Decimal(row["RimPerBndl"]), InvoiceValues.Decimal(row["RimWeight"]), InvoiceValues.Decimal(row["Reel"]),
            InvoiceValues.Decimal(row["Remaining"]), InvoiceValues.Trimmed(row["Grain"]));
    }

    internal override async Task<LineMeasure> MeasureAsync(InvoiceLineContext context, SalesInvoiceLineInput input, InvoiceItem item,
        IReadOnlyDictionary<string, string?>? saved, StockPick? pick, string path)
    {
        var paper = input.Paper ?? new SalesInvoicePaperInput();
        var rate = InvoiceValues.Parse(input.Rate, 5, $"{path}.Rate", "Rate");
        var (bf, bfName) = await MasterAsync(context, "BFMast", "sip-bf", pick?.BfCode ?? InvoiceValues.Trimmed(paper.BfCode), saved, "BF",
            $"{path}.BF", "BF");
        var (gsm, gsmName) = await MasterAsync(context, "GSMMast", "sip-gsm", pick?.GsmCode ?? InvoiceValues.Trimmed(paper.GsmCode), saved,
            "GSM", $"{path}.GSM", "GSM");
        // A picked bundle is read-only except its rate (FHPGD_BundleNo locks the row).
        decimal width, height, sheets, reams, bundles, weight;
        string? unit, grain;
        if (pick is not null)
            (width, height, unit, sheets, reams, bundles, weight, grain) =
                (pick.Size, pick.Height, pick.SizeUnit, pick.Sheets, pick.Reams, pick.Bundles, pick.Remaining, pick.Grain);
        else
        {
            width = InvoiceValues.Parse(paper.Size, 3, $"{path}.Size", "Width");
            height = InvoiceValues.Parse(paper.Height, 3, $"{path}.Height", "Height");
            unit = SizeUnit(paper.SizeUnit, $"{path}.SizeUnit");
            sheets = InvoiceValues.Parse(paper.Sheets, 0, $"{path}.Sheets", "No. of Sheets");
            reams = InvoiceValues.Parse(paper.Reams, 0, $"{path}.Reams", "No. of Reams");
            bundles = InvoiceValues.Parse(input.Pack, 0, $"{path}.Pack", "Bundles");
            weight = InvoiceValues.Parse(input.Qty, 3, $"{path}.Qty", "Weight");
            grain = InvoiceValues.Trimmed(paper.Grain)?.ToUpperInvariant() switch
            {
                null => null, "S" => "S", "L" => "L",
                _ => throw ApiFault.At(422, "invalid_lookup", "Select Short or Long grain.", $"{path}.Grain")
            };
        }
        var reamWeight = ReamWeight(InvoiceValues.Val(gsmName), width, height, sheets, context.Settings.SheetConversion,
            context.Settings.ReamWeightDecimals);
        var calculated = ExpenseCalculator.Round(reamWeight * reams * bundles, 3);
        if (weight == 0) weight = calculated;
        if (context.Complete)
        {
            if (width <= 0) throw Required("Width", $"{path}.Size");
            if ((reams > 0 || sheets > 0) && height <= 0) throw Required("Height", $"{path}.Height");
            if (unit is null) throw Required("Unit", $"{path}.SizeUnit");
            if (height > 0 && sheets <= 0) throw Required("No. of Sheets", $"{path}.Sheets");
            if (height > 0 && reams <= 0) throw Required("No. of Reams", $"{path}.Reams");
            if (bundles == 0) throw Required("Bundles", $"{path}.Pack");
            if (gsm is null) throw Required("GSM", $"{path}.GSM");
            if (weight <= 0) throw Required("Weight", $"{path}.Qty");
        }
        var savedPaper = saved is null ? null : StoredPaper(saved);
        var keepConversion = pick is null && savedPaper is not null && savedPaper.Size == width && savedPaper.SizeUnit == unit;
        var values = new PaperValues(bf, bfName, gsm, gsmName, width, height, unit, pick?.SizeCm ?? (keepConversion ? savedPaper!.SizeCm : 0),
            pick?.SizeInch ?? (keepConversion ? savedPaper!.SizeInch : 0), pick?.ReelNo, pick?.DocId, sheets, reams, reamWeight, calculated, grain);
        return new(bundles, weight, rate, ExpenseCalculator.Round(weight * rate, 2), values);
    }

    internal override (string? Key, string Message) UniqueKey(InvoiceLine line) =>
        (line.Paper?.ReelFromDocId is { } doc ? $"{doc}|{line.Paper.ReelNo}" : null, "Duplicate bundle no.");

    internal override PaperValues? FromStored(IReadOnlyDictionary<string, string?> row)
    {
        var paper = StoredPaper(row);
        var bundles = InvoiceValues.Decimal(row.GetValueOrDefault("Reel"));
        return paper with { CalculatedWeight = ExpenseCalculator.Round(paper.ReamWeight * paper.Reams * bundles, 3) };
    }

    internal override async Task SaveLineAsync(InvoicePosting posting, int number, InvoiceLine line, decimal landedValue)
    {
        var paper = line.Paper;
        var bundles = line.Pack == 0 ? 1 : line.Pack;
        object?[] values =
        [
            posting.Id, posting.Voucher, posting.Reference, number, posting.Date, line.OrdDocId, posting.Party, line.ItemCode,
            paper?.BfCode, paper?.SizeCm ?? 0, paper?.SizeInch ?? 0, paper?.GsmCode, line.Qty, bundles, line.Rate, line.Amount,
            posting.Site, paper?.SizeUnit ?? "", paper?.Height ?? 0, paper?.ReamWeight ?? 0, paper?.Reams ?? 0, paper?.Sheets ?? 0,
            paper?.ReelNo ?? "", paper?.ReelFromDocId, line.Description, paper?.Grain ?? ""
        ];
        (string, object?)[] Parameters(params (string, object?)[] extra) =>
            [.. values.Select((value, index) => ($"@p{index}", value)), .. extra];
        await Database.ExecuteAsync(posting.Connection, posting.Transaction, """
            INSERT dbo.SaleDetail(DocId,V_Type,RecId,V_SNo,V_Date,OrdDocID,PartyCode,ItemCode,BF,SizeCM,SizeInch,GSM,Qty,Reel,Rate,Amount,
              Site_Code,SizeUnit,SizeHeight,RimWeight,RimPerbndl,Sheets,ReelNo,ReelFromDocId,ItemDesc,Grain,SizeReel,SaleType,LandedValue_Ac,LandedRate_Ac)
            VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7,@p8,@p9,@p10,@p11,@p12,@p13,@p14,@p15,
              @p16,@p17,@p18,@p19,@p20,@p21,@p22,@p23,@p24,@p25,@size,'S',@landed,@landedRate)
            """, posting.Ct, Parameters(("@size", InvoiceValues.Text(paper?.Size ?? 0, 3)), ("@landed", landedValue),
            ("@landedRate", landedValue / (line.Qty > 0 ? line.Qty : 1))));
        if (posting.Supplementary) return;
        await Database.ExecuteAsync(posting.Connection, posting.Transaction, """
            INSERT dbo.Stock(DocId,V_Type,RecId,V_SNo,V_Date,SOrdDocID,PartyCode,ItemCode,BF,SizeCM,SizeInch,GSM,IssueQty,Reel,LandedRate,LandedValue,
              Site_Code,SizeUnit,SizeHeight,RimWeight,RimPerbndl,Sheets,ReelNo,ReelFromDocId,Remark,Grain,SizeReel,RecQty,Godown,SaleType,
              EType_IR,LedgerRefDocId,PtyBillNo)
            VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7,@p8,@p9,@p10,@p11,@p12,@p13,@p14,@p15,
              @p16,@p17,@p18,@p19,@p20,@p21,@p22,@p23,@p24,@p25,@size,0,@godown,'S','I',@p0,@grNo)
            """, posting.Ct, Parameters(("@size", paper?.Size ?? 0), ("@godown", posting.Godown), ("@grNo", posting.GrNo)));
    }
}
