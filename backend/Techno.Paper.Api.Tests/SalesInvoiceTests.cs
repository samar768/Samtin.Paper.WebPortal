using System.Globalization;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Techno.Paper.Api.Domain;
using Techno.Paper.Api.Infrastructure;
using Techno.Paper.Api.Middleware;
using Techno.Paper.Api.Services;

namespace Techno.Paper.Api.Tests;

[Collection("Development database")]
public sealed class SalesInvoiceTests
{
    private static Dictionary<string, string?> Head(string head, string? account, string drcr, string amount, string? contra = null,
        string? accountName = null) => new(StringComparer.OrdinalIgnoreCase)
    {
        ["ExpCode"] = head, ["ExpShortCode"] = head, ["Account"] = account, ["DrCr"] = drcr, ["Amount"] = amount,
        ["ContraExp"] = contra, ["AccountName"] = accountName
    };

    [Fact]
    public void Ledger_aggregates_by_account_and_contra_like_the_windows_structure()
    {
        // SPExpense of a Windows-saved LGST-Other invoice and its three Ledger rows.
        var rows = new List<Dictionary<string, string?>>
        {
            Head("G", "HO5", "C", "21241", "NAMT", "Sales (Local)"), Head("INSU", "HO8", "C", "0", "NAMT"),
            Head("FRT", "HO15", "C", "0", "NAMT"), Head("CGST", "HO14", "C", "531.03", "NAMT"),
            Head("SGST", "HO14", "C", "531.03", "NAMT"), Head("TCS", "HO14", "C", "22", "NAMT"),
            Head("BAMT", null, "", "22325.06"), Head("ROFF", "HO5", "C", "-0.06", "NAMT"),
            Head("NAMT", "HO1133", "D", "22325", "G", "TopCem India.")
        };
        var ledger = VoucherPosting.BuildLedger(rows, []);
        Assert.Equal([("HO5", "HO1133", -21240.94m), ("HO14", "HO1133", -1084.06m), ("HO1133", "HO5", 22325m)],
            ledger.Select(line => (line.SubCode, line.ContraCode, line.Amount)));
        Assert.Equal("TopCem India.".PadRight(37) + "21,240.94".PadLeft(18) + " Dr",
            VoucherPosting.ContraText(ledger[0].ContraName, ledger[0].Amount, "Dr"));
        Assert.Equal("7,69,827.67", VoucherPosting.ContraText("", 769827.67m, "Dr").Trim()[..^3]);
    }

    [Fact]
    public void Posting_check_requires_accounts_full_splits_and_balance_like_windows()
    {
        Dictionary<string, string?> Row(string code, string? account, string side, string amount) =>
            new(Head(code, account, side, amount), StringComparer.OrdinalIgnoreCase) { ["Label"] = code };
        var rows = new List<Dictionary<string, string?>> { Row("G", "HO5", "C", "100"), Row("CGST", "HO14", "C", "9"),
            Row("BAMT", null, "", "109"), Row("NAMT", "HO1133", "D", "109") };
        SalesInvoiceService.ValidatePosting(rows, []);
        var split = new List<ExpenseAllocation> { new("CGST", "HO14", null, "4.5"), new("CGST", "HO15", null, "4.5") };
        SalesInvoiceService.ValidatePosting(rows, split);
        Assert.Equal("posting_split", Assert.Throws<ApiFault>(() =>
            SalesInvoiceService.ValidatePosting(rows, [new("CGST", "HO14", null, "4.5")])).Code);
        Assert.Equal("posting_account", Assert.Throws<ApiFault>(() =>
            SalesInvoiceService.ValidatePosting(rows, [new("CGST", "", null, "9")])).Code);
        // A split replaces the single account, so a split head may have no account of its own.
        rows[1]["Account"] = null;
        SalesInvoiceService.ValidatePosting(rows, split);
        Assert.Equal("posting_account", Assert.Throws<ApiFault>(() => SalesInvoiceService.ValidatePosting(rows, [])).Code);
        rows[1]["Account"] = "HO14";
        rows[3]["Amount"] = "110";
        Assert.Equal("posting_unbalanced", Assert.Throws<ApiFault>(() => SalesInvoiceService.ValidatePosting(rows, [])).Code);
        // Zero heads post nothing and need no account.
        rows[3]["Amount"] = "109";
        rows.Add(Row("INSU", null, "C", "0"));
        SalesInvoiceService.ValidatePosting(rows, []);

        Assert.True(SalesInvoiceService.ExpenseAccountEditable(Row("G", "HO5", "C", "1")));
        Assert.False(SalesInvoiceService.ExpenseAccountEditable(Row("BAMT", null, "", "1")));
        Assert.False(SalesInvoiceService.ExpenseAccountEditable(new(Row("TCS", "HO14", "C", "1")) { ["AcEditable"] = "n " }));
    }

    [Fact]
    public void Formula_accepts_the_windows_mixed_bracket_reference()
    {
        var rows = new List<Dictionary<string, string?>>
        {
            new() { ["SNo"] = "1", ["ExpShortCode"] = "G", ["FormulaString"] = "[G]", ["FullValue"] = "Y", ["Per"] = "0", ["Amount"] = "0" },
            new() { ["SNo"] = "2", ["ExpShortCode"] = "TCS", ["FormulaString"] = "[G]", ["FullValue"] = "N", ["Per"] = "1", ["Amount"] = "0" },
            new() { ["SNo"] = "3", ["ExpShortCode"] = "BAMT", ["FormulaString"] = "[G]+[TCS}", ["FullValue"] = "Y", ["Per"] = "0", ["Amount"] = "0" }
        };
        Assert.Equal(1010m, ExpenseCalculator.Number(ExpenseCalculator.Calculate(rows, [], 1000)[2], "Amount"));
    }

    [Fact]
    public void Static_windows_term_lists_are_parsed_without_executing_sql()
    {
        var definition = VoucherTermLookup.Parse("""
            Declare @temp table (Code int,Name Varchar(15))
            INSERT INTO @Temp values (1,'ROAD')
            INSERT INTO @Temp values(2,'RAIL')
            Select * from @temp
            """);
        Assert.NotNull(definition);
        Assert.Equal([("1", "ROAD"), ("2", "RAIL")], definition.StaticRows!);
        Assert.Null(VoucherTermLookup.Parse("Declare @t table(code varchar(1), name varchar(5)) Insert into @t values ('Y','Yes') Select * from @t; DROP TABLE dbo.Sale"));
        Assert.Null(VoucherTermLookup.Parse("Declare @t table(code varchar(1), name varchar(5)) Insert into @t values ('Y','Yes'+'x') Select * from @t"));
    }

    [Theory]
    [InlineData("'O-IGS','O-LGS'", new[] { "O-IGS", "O-LGS" })]
    [InlineData("'','HO18'", new[] { "", "HO18" })]
    [InlineData(null, new string[0])]
    public void Windows_quoted_lists_are_parsed_as_values(string? text, string[] expected) =>
        Assert.Equal(expected, SalesInvoiceService.QuotedList(text));

    [Fact]
    public void Quoted_lists_reject_sql_text() =>
        Assert.Equal(409, Assert.Throws<ApiFault>(() => SalesInvoiceService.QuotedList("'A') OR 1=1 --")).Status);

    [Fact]
    public void Sheet_ream_weight_uses_the_gsm_name_and_rounds_away_from_zero()
    {
        // FCalculateReamWeight: Math.Round(GSM × width × height × sheets / SheetConversion, RimWtRoff, AwayFromZero).
        Assert.Equal(0.03m, SheetLineModel.ReamWeight(1, 1, 1, 25, 1000, 2));
        Assert.Equal(115.9m, SheetLineModel.ReamWeight(InvoiceValues.Val("70 GSM"), 23, 36, 1, 500, 1));
        Assert.Equal(0m, InvoiceValues.Val(""));
    }

    /// <summary>Calculate payload that resubmits a loaded invoice exactly as the portal form does.</summary>
    private static SalesInvoiceRequest Replay(SalesInvoiceProfile profile, SalesInvoiceDocument document)
    {
        static List<Dictionary<string, string?>> Inputs(IEnumerable<Dictionary<string, string?>> rows) => rows.Select(row =>
        {
            var input = new Dictionary<string, string?> { ["SNo"] = row.GetValueOrDefault("SNo") };
            if (row.GetValueOrDefault("PerEditable") == "Y") input["Per"] = row.GetValueOrDefault("Per") ?? "0";
            if (row.GetValueOrDefault("AmtEditable") == "Y") input["Amount"] = row.GetValueOrDefault("Amount") ?? "0";
            return input;
        }).Where(input => input["SNo"] is not null && input.Count > 1).ToList();
        var keys = new[] { "V_Type", "V_Date", "RecId", "SerialNo", "PartyCode", "PartyAddress", "SupplimentYN", "RefInvNo", "Transporter",
            "GIDocId", "FormCode", "Form31No", "Excise", "FromPlace", "ToPlace", "VehicleNo", "Godown", "Consignee", "DeliveryAt", "Through",
            "PolicyNo", "GRNo", "GRDate", "PrepDate", "PrepTime", "RemDate", "RemTime", "Remark" }.Concat(profile.ExtraHeaderKeys);
        return new()
        {
            Version = document.Version,
            Header = keys.ToDictionary(key => key, key => document.Header.GetValueOrDefault(key)),
            Lines = document.Lines.Select(line => new SalesInvoiceLineInput
            {
                LineNumber = line.LineNumber, OrdDocId = line.OrdDocId, ItemCode = line.ItemCode, Description = line.Description,
                Pack = line.Pack, Qty = line.Qty, Rate = line.Rate, Amount = line.ItemType == "FT" ? line.Amount : null,
                Expenses = Inputs(line.Expenses),
                Paper = line.Paper is not { } paper ? null : new()
                {
                    BfCode = paper.BfCode, GsmCode = paper.GsmCode, Size = paper.Size, Height = paper.Height, SizeUnit = paper.SizeUnit,
                    ReelNo = paper.ReelNo, ReelFromDocId = paper.ReelFromDocId, Sheets = paper.Sheets, Reams = paper.Reams, Grain = paper.Grain
                }
            }).ToList(),
            HeaderExpenses = Inputs(document.HeaderExpenses),
            Terms = document.Terms.Select(term => term.ContainsKey("LookupId")
                ? new Dictionary<string, string?> { ["Code"] = term["Code"], ["ValueCode"] = term.GetValueOrDefault("ValueCode") }
                : new Dictionary<string, string?> { ["Code"] = term["Code"], ["Value"] = term.GetValueOrDefault("Value") }).ToList()
        };
    }

    private static PocOptions ApprovedOptions()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("PAPER_POC_INTEGRATION") == "1", "Approved development database.");
        var apiPath = Environment.GetEnvironmentVariable("PAPER_INVOICE_TEST_CONTENT_ROOT")
            ?? Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Techno.Paper.Api"));
        var options = new ConfigurationBuilder().AddJsonFile(Path.Combine(apiPath, "appsettings.json"))
            .AddJsonFile(Path.Combine(apiPath, "appsettings.Local.json")).Build().GetSection("Poc").Get<PocOptions>()!;
        Assert.Equal("EcoTech_main", new SqlConnectionStringBuilder(options.TransactionConnection).InitialCatalog);
        return options;
    }

    [Fact]
    public async Task Windows_posted_invoices_rebuild_to_the_same_ledger_and_header_totals()
    {
        var options = ApprovedOptions();
        var database = new Database(options);
        var ct = TestContext.Current.CancellationToken;
        await using var connection = await database.OpenAsync(false, ct);
        var documents = await Database.QueryAsync(connection, null, """
            SELECT TOP (200) s.DocId,s.NAmount FROM dbo.Sale s
            WHERE s.EntryType IN ('SBO','SB') AND EXISTS(SELECT 1 FROM dbo.Ledger l WHERE l.DocId=s.DocId)
              AND EXISTS(SELECT 1 FROM dbo.SPExpenseLine e WHERE e.DocId=s.DocId)
            ORDER BY s.V_Date DESC,s.DocId
            """, ct);
        Assert.NotEmpty(documents);
        var ledgerMismatch = new List<string>();
        var totalMismatch = new List<string>();
        foreach (var document in documents)
        {
            var id = document["DocId"]!;
            var header = await VoucherExpenseStore.LoadSnapshotAsync(connection, null, id, false, ct);
            var allocations = await VoucherExpenseStore.LoadAllocationsAsync(connection, null, id, ct);
            var posted = await Database.QueryAsync(connection, null,
                "SELECT SubCode,ContraSub,AmtDr,AmtCr,ContraText FROM dbo.Ledger WHERE DocId=@id ORDER BY V_SNo", ct, ("@id", id));
            var rebuilt = VoucherPosting.BuildLedger(header, allocations);
            static string Digits(string? text) => new((text ?? "").Where(c => !char.IsWhiteSpace(c) && c != ',').ToArray());
            var expected = posted.Select(row => (row["SubCode"]?.Trim() ?? "", row["ContraSub"]?.Trim() ?? "",
                decimal.Parse(row["AmtDr"]!, CultureInfo.InvariantCulture) - decimal.Parse(row["AmtCr"]!, CultureInfo.InvariantCulture),
                Digits(row["ContraText"]))).ToList();
            var actual = rebuilt.Select(line => (line.SubCode.Trim(), line.ContraCode.Trim(), decimal.Round(line.Amount, 2),
                Digits(VoucherPosting.ContraText(line.ContraName, line.Amount, line.Amount > 0 ? "Cr" : "Dr")))).ToList();
            if (!expected.Select(row => (row.Item1, row.Item2, decimal.Round(row.Item3, 2))).SequenceEqual(actual.Select(row => (row.Item1, row.Item2, row.Item3))))
                ledgerMismatch.Add(id);

            var lines = await VoucherExpenseStore.LoadSnapshotAsync(connection, null, id, true, ct);
            var byLine = lines.GroupBy(row => row["V_SNo"]).Select(group => group.ToList()).ToList();
            var recalculated = ExpenseCalculator.CalculateHeader(header, [], byLine.FirstOrDefault() ?? [], byLine, 0, false);
            var net = recalculated.FirstOrDefault(row => row["ExpShortCode"]?.Trim() == "NAMT");
            if (net is not null && Math.Abs(ExpenseCalculator.Number(net, "Amount") - decimal.Parse(document["NAmount"] ?? "0", CultureInfo.InvariantCulture)) > 0.01m)
                totalMismatch.Add(id);
        }
        Console.WriteLine($"Ledger parity: {documents.Count - ledgerMismatch.Count}/{documents.Count}; header parity: {documents.Count - totalMismatch.Count}/{documents.Count}");
        Assert.Empty(ledgerMismatch);
        Assert.Empty(totalMismatch);
    }

    [Fact]
    public async Task Other_invoice_add_edit_and_delete_post_like_windows_and_leave_nothing_behind()
    {
        var options = ApprovedOptions();
        Assert.SkipUnless(Environment.GetEnvironmentVariable("PAPER_INVOICE_WRITE_TESTS") == "1", "Approved development invoice writes.");
        Assert.True(options.DevelopmentWritesApproved);
        var database = new Database(options);
        var identity = new IdentityService(database, options, new CompanyContextService(database, options));
        var ct = TestContext.Current.CancellationToken;
        var session = await identity.DescribeAsync("SA", options.Company, options.Site, ct);
        var lookups = new LookupService(database, [new SalesInvoiceLookupAccessPolicy(database)], new MasterService(database, options));
        var invoices = new InvoiceService(database);
        var service = new SalesInvoiceService(database, options, invoices, lookups);
        async Task<string> First(string lookup, Dictionary<string, string?>? filters = null) =>
            (await lookups.SearchAsync(session, lookup, null, 0, ct, filters)).Options[0].Key;

        await using var connection = await database.OpenAsync(false, ct);
        const string voucher = "O-LGS";
        var start = await service.NewAsync(session, SalesInvoiceProfiles.Other, voucher, ct);
        Assert.Equal(voucher, start.Header["V_Type"]);
        Assert.False(start.Numbers.Final);
        var form = await First("sio-forms", new() { ["voucher"] = voucher });
        var scope = (await Database.QueryAsync(connection, null, "SELECT L_C FROM dbo.TaxForms WHERE Form_Code=@f", ct, ("@f", form)))[0]["L_C"]!;
        var party = await First("sio-buyers", new() { ["form-scope"] = scope.Trim().ToUpperInvariant() == "CENTRAL" ? "CENTRAL" : "LOCAL" });
        var items = (await lookups.SearchAsync(session, "sio-items", null, 0, ct)).Options.Select(option => option.Key).ToList();
        var item = (await Database.QueryAsync(connection, null, $"""
            SELECT TOP 1 Code FROM dbo.ItemMast WHERE Code IN ({string.Join(",", items.Select((_, i) => $"@i{i}"))})
              AND ISNULL(ItemType,'') NOT IN ('SV','FT') AND ISNULL(POMandatory,'N')<>'Y' ORDER BY Code
            """, ct, [.. items.Select((code, i) => ($"@i{i}", (object?)code))]))[0]["Code"]!;
        var terms = new List<Dictionary<string, string?>>();
        foreach (var term in start.Terms)
        {
            var entry = new Dictionary<string, string?> { ["Code"] = term["Code"] };
            if (term.GetValueOrDefault("LookupId") is { } lookupId) entry["ValueCode"] = await First(lookupId);
            else entry["Value"] = term["Editor"] switch
            {
                "decimal" or "integer" => "12", "date" => start.Header["V_Date"], _ => term["Value"] ?? "WEB TEST"
            };
            terms.Add(entry);
        }
        Dictionary<string, string?> Header() => new()
        {
            ["V_Type"] = voucher, ["V_Date"] = start.Header["V_Date"], ["PartyCode"] = party, ["SupplimentYN"] = "N",
            ["Transporter"] = null, ["FormCode"] = form, ["Excise"] = "I", ["FromPlace"] = start.Header["FromPlace"],
            ["VehicleNo"] = "web-test", ["PolicyNo"] = start.Header["PolicyNo"], ["Remark"] = "Portal integration test"
        };
        var header = Header();
        header["Transporter"] = await First("sio-transporters");
        header["Godown"] = await First("sio-godowns");
        header["ToPlace"] = await First("sio-cities");
        header["FromPlace"] ??= header["ToPlace"];
        SalesInvoiceRequest Request(string qty, string? lineNumber = null, string? version = null) => new()
        {
            IdempotencyKey = Guid.NewGuid().ToString(), Version = version, Header = header, Terms = terms,
            Lines = [new() { LineNumber = lineNumber, ItemCode = item, Description = "web test", Pack = "1", Qty = qty, Rate = "100" }]
        };
        string? id = null;
        try
        {
            var calculated = await service.CalculateAsync(session, SalesInvoiceProfiles.Other, null, Request("2.5"), ct);
            Assert.Equal("250.000", calculated.Lines[0].Amount);
            Assert.True(decimal.Parse(calculated.Totals.NetAmount, CultureInfo.InvariantCulture) > 0);
            var request = Request("2.5") with { Confirmations = calculated.Confirmations.Select(item => item.Code).ToList() };
            var saved = await service.SaveAsync(session, SalesInvoiceProfiles.Other, null, request, ct);
            id = saved.Id!;
            Assert.True(saved.Numbers.Final);
            Assert.Equal(saved.Id, (await service.SaveAsync(session, SalesInvoiceProfiles.Other, null, request, ct)).Id);
            async Task<Dictionary<string, string?>> Footprint() => (await Database.QueryAsync(connection, null, """
                SELECT (SELECT COUNT(*) FROM dbo.Sale WHERE DocId=@id) AS Sale,(SELECT COUNT(*) FROM dbo.SaleDetail WHERE DocId=@id) AS SaleDetail,
                  (SELECT COUNT(*) FROM dbo.Stock WHERE DocId=@id) AS Stock,(SELECT COUNT(*) FROM dbo.SPExpense WHERE DocId=@id) AS SPExpense,
                  (SELECT COUNT(*) FROM dbo.SPExpenseLine WHERE DocId=@id) AS SPExpenseLine,
                  (SELECT COUNT(*) FROM dbo.Term_Cond_Trans WHERE Ref_DocId=@id) AS Terms,
                  (SELECT COUNT(*) FROM dbo.FormLedger WHERE DocId=@id) AS FormLedger,(SELECT COUNT(*) FROM dbo.ExciseTrn WHERE DocId=@id) AS ExciseTrn,
                  (SELECT COUNT(*) FROM dbo.Ledger WHERE DocId=@id) AS Ledger,
                  (SELECT CONVERT(decimal(18,2),SUM(AmtDr)-SUM(AmtCr)) FROM dbo.Ledger WHERE DocId=@id) AS LedgerBalance,
                  (SELECT CONVERT(decimal(18,2),NAmount) FROM dbo.Sale WHERE DocId=@id) AS NAmount,
                  (SELECT CONVERT(decimal(18,2),SUM(AmtDr)) FROM dbo.Ledger WHERE DocId=@id AND SubCode=@party) AS PartyDebit,
                  (SELECT CONVERT(decimal(18,3),SUM(IssueQty)) FROM dbo.Stock WHERE DocId=@id) AS IssueQty,
                  (SELECT EntryType+'|'+SaleType FROM dbo.Sale WHERE DocId=@id) AS Kind
                """, ct, ("@id", id), ("@party", party)))[0];
            var footprint = await Footprint();
            var headerHeads = await VoucherExpenseStore.LoadTemplateAsync(connection, null, voucher, false, ct);
            var lineHeads = await VoucherExpenseStore.LoadTemplateAsync(connection, null, voucher, true, ct);
            Assert.Equal(("1", "1", "1", "1", "1"), (footprint["Sale"], footprint["SaleDetail"], footprint["Stock"], footprint["FormLedger"], footprint["ExciseTrn"]));
            Assert.Equal(headerHeads.Count.ToString(CultureInfo.InvariantCulture), footprint["SPExpense"]);
            Assert.Equal(lineHeads.Count.ToString(CultureInfo.InvariantCulture), footprint["SPExpenseLine"]);
            Assert.Equal(start.Terms.Count.ToString(CultureInfo.InvariantCulture), footprint["Terms"]);
            Assert.Equal("0.00", footprint["LedgerBalance"]);
            Assert.Equal(footprint["NAmount"], footprint["PartyDebit"]);
            Assert.Equal("2.500", footprint["IssueQty"]);
            Assert.Equal("SBO|O", footprint["Kind"]);

            var loaded = await service.GetAsync(session, SalesInvoiceProfiles.Other, id, ct);
            Assert.Equal(saved.Version, loaded.Version);
            header["RecId"] = loaded.Header["RecId"];
            header["SerialNo"] = loaded.Header["SerialNo"];
            var edited = await service.SaveAsync(session, SalesInvoiceProfiles.Other, id, Request("3", loaded.Lines[0].LineNumber, loaded.Version) with
            {
                Confirmations = loaded.Confirmations.Select(item => item.Code).Concat(["credit_limit", "policy_limit", "rate_missing", "gate_used"]).ToList()
            }, ct);
            Assert.Equal(id, edited.Id);
            footprint = await Footprint();
            Assert.Equal("3.000", footprint["IssueQty"]);
            Assert.Equal("0.00", footprint["LedgerBalance"]);
            Assert.Equal(footprint["NAmount"], footprint["PartyDebit"]);

            // Show: change an editable head's account and split another head across two accounts (FrmStructure / FrmStructureMA).
            var reloaded = await service.GetAsync(session, SalesInvoiceProfiles.Other, id, ct);
            Dictionary<string, string?> HeadOf(string code) => reloaded.HeaderExpenses.Single(row => row["ExpShortCode"]?.Trim() == code);
            var gross = HeadOf("G");
            var alternate = (await lookups.SearchAsync(session, SalesInvoiceService.AccountLookup, null, 0, ct)).Options
                .Select(option => option.Key).First(key => key != gross["Account"]?.Trim() && key != party);
            var splitHead = reloaded.HeaderExpenses.Where(row => row["ExpShortCode"]?.Trim() != "G" && SalesInvoiceService.ExpenseAccountEditable(row)
                    && ExpenseCalculator.Number(row, "Amount") > 0)
                .OrderBy(row => row["DrCr"]?.Trim() == "C" ? 0 : 1).First();
            var splitAmount = ExpenseCalculator.Number(splitHead, "Amount");
            var firstPart = ExpenseCalculator.Round(splitAmount / 2, 2);
            SalesInvoiceHeaderAccountInput Split(string? second) => new()
            {
                SNo = splitHead["SNo"], Account = splitHead["Account"],
                Allocations = [new() { Account = splitHead["Account"]!.Trim(), Amount = ExpenseCalculator.Text(firstPart) },
                    new() { Account = alternate, Amount = second }]
            };
            SalesInvoiceRequest AccountRequest(params SalesInvoiceHeaderAccountInput[] accounts) =>
                Request("3", reloaded.Lines[0].LineNumber, reloaded.Version) with
                {
                    HeaderAccounts = accounts,
                    Confirmations = ["credit_limit", "policy_limit", "rate_missing", "gate_used"]
                };
            var bill = HeadOf("BAMT");
            Assert.Equal("account_readonly", (await Assert.ThrowsAsync<ApiFault>(() => service.CalculateAsync(session, SalesInvoiceProfiles.Other, id,
                AccountRequest(new SalesInvoiceHeaderAccountInput { SNo = bill["SNo"], Account = alternate }), ct))).Code);
            Assert.Equal("posting_split", (await Assert.ThrowsAsync<ApiFault>(() => service.SaveAsync(session, SalesInvoiceProfiles.Other, id,
                AccountRequest(Split(ExpenseCalculator.Text(firstPart + 1))), ct))).Code);
            var withAccounts = AccountRequest(new SalesInvoiceHeaderAccountInput { SNo = gross["SNo"], Account = alternate },
                Split(ExpenseCalculator.Text(splitAmount - firstPart)));
            var preview = await service.CalculateAsync(session, SalesInvoiceProfiles.Other, id, withAccounts, ct);
            Assert.Equal(alternate, preview.HeaderExpenses.Single(row => row["SNo"] == gross["SNo"])["Account"]);
            Assert.False(string.IsNullOrWhiteSpace(preview.HeaderExpenses.Single(row => row["SNo"] == gross["SNo"])["AccountName"]));
            edited = await service.SaveAsync(session, SalesInvoiceProfiles.Other, id, withAccounts, ct);
            var posted = await Database.QueryAsync(connection, null, """
                SELECT (SELECT RTRIM(Account) FROM dbo.SPExpense WHERE DocId=@id AND ExpCode=@gross) AS GrossAccount,
                  (SELECT MA_YN FROM dbo.SPExpense WHERE DocId=@id AND ExpCode=@split) AS Split,
                  (SELECT COUNT(*) FROM dbo.SPExpenseMA WHERE DocId=@id AND ExpCode=@split) AS SplitRows,
                  (SELECT CONVERT(decimal(18,2),SUM(Amount)) FROM dbo.SPExpenseMA WHERE DocId=@id AND ExpCode=@split) AS SplitTotal,
                  (SELECT COUNT(*) FROM dbo.Ledger WHERE DocId=@id AND SubCode=@alternate) AS AlternateLedger,
                  (SELECT CONVERT(decimal(18,2),SUM(AmtDr)-SUM(AmtCr)) FROM dbo.Ledger WHERE DocId=@id) AS LedgerBalance
                """, ct, ("@id", id), ("@gross", gross["ExpCode"]), ("@split", splitHead["ExpCode"]), ("@alternate", alternate));
            Assert.Equal(alternate, posted[0]["GrossAccount"]);
            Assert.Equal(("Y", "2"), (posted[0]["Split"], posted[0]["SplitRows"]));
            Assert.Equal(ExpenseCalculator.Text(ExpenseCalculator.Round(splitAmount, 2)), posted[0]["SplitTotal"]);
            Assert.NotEqual("0", posted[0]["AlternateLedger"]);
            Assert.Equal("0.00", posted[0]["LedgerBalance"]);
            var reopened = await service.GetAsync(session, SalesInvoiceProfiles.Other, id, ct);
            Assert.Equal(alternate, reopened.HeaderExpenses.Single(row => row["ExpCode"] == gross["ExpCode"])["Account"]?.Trim());
            Assert.Equal(2, reopened.HeaderAllocations.Count(allocation => allocation.ExpenseCode.Trim() == splitHead["ExpCode"]?.Trim()));
            Assert.Equal(409, (await Assert.ThrowsAsync<ApiFault>(() =>
                service.DeleteAsync(session, SalesInvoiceProfiles.Other, id, new(loaded.Version!), ct))).Status);

            await service.DeleteAsync(session, SalesInvoiceProfiles.Other, id, new(edited.Version!), ct);
            footprint = await Footprint();
            Assert.All(new[] { "Sale", "SaleDetail", "Stock", "SPExpense", "SPExpenseLine", "Terms", "FormLedger", "ExciseTrn", "Ledger" },
                key => Assert.Equal("0", footprint[key]));
            Assert.Empty(await Database.QueryAsync(connection, null, "SELECT 1 AS Found FROM dbo.SPExpenseMA WHERE DocId=@id", ct, ("@id", id)));
            id = null;
        }
        finally
        {
            if (id is not null && (await Database.QueryAsync(connection, null, "SELECT 1 AS Found FROM dbo.Sale WHERE DocId=@id", ct, ("@id", id))).Count > 0)
                await service.DeleteAsync(session, SalesInvoiceProfiles.Other, id, new((await service.GetAsync(session, SalesInvoiceProfiles.Other, id, ct)).Version!), ct);
        }
    }

    private static async Task<(Database Database, SessionResponse Session, LookupService Lookups, SalesInvoiceService Service)> EngineAsync(
        PocOptions options, CancellationToken ct, string? company = null)
    {
        var database = new Database(options);
        var identity = new IdentityService(database, options, new CompanyContextService(database, options));
        var session = await identity.DescribeAsync("SA", company ?? options.Company, options.Site, ct);
        var lookups = new LookupService(database, [new SalesInvoiceLookupAccessPolicy(database)], new MasterService(database, options));
        return (database, session, lookups, new SalesInvoiceService(database, options, new InvoiceService(database), lookups));
    }

    /// <summary>A complete new-invoice header and terms from the first available lookup values.</summary>
    private static async Task<(SalesInvoiceDocument Start, Dictionary<string, string?> Header, List<Dictionary<string, string?>> Terms)> DraftAsync(
        SqlConnection connection, SessionResponse session, LookupService lookups, SalesInvoiceService service, SalesInvoiceProfile profile,
        string voucher, CancellationToken ct)
    {
        async Task<string> First(string lookup, Dictionary<string, string?>? filters = null) =>
            (await lookups.SearchAsync(session, lookup, null, 0, ct, filters)).Options[0].Key;
        var start = await service.NewAsync(session, profile, voucher, ct);
        var form = await First("sio-forms", new() { ["voucher"] = voucher });
        var scope = (await Database.QueryAsync(connection, null, "SELECT L_C FROM dbo.TaxForms WHERE Form_Code=@f", ct, ("@f", form)))[0]["L_C"]!;
        var terms = new List<Dictionary<string, string?>>();
        foreach (var term in start.Terms)
        {
            var entry = new Dictionary<string, string?> { ["Code"] = term["Code"] };
            if (term.GetValueOrDefault("LookupId") is { } lookupId) entry["ValueCode"] = await First(lookupId);
            else entry["Value"] = term["Editor"] switch { "decimal" or "integer" => "12", "date" => start.Header["V_Date"], _ => term["Value"] ?? "WEB TEST" };
            terms.Add(entry);
        }
        var header = new Dictionary<string, string?>
        {
            ["V_Type"] = voucher, ["V_Date"] = start.Header["V_Date"], ["SupplimentYN"] = "N", ["FormCode"] = form, ["Excise"] = "I",
            ["PartyCode"] = await First("sio-buyers", new() { ["form-scope"] = scope.Trim().ToUpperInvariant() == "CENTRAL" ? "CENTRAL" : "LOCAL" }),
            ["FromPlace"] = start.Header["FromPlace"], ["VehicleNo"] = "web-test", ["PolicyNo"] = start.Header["PolicyNo"],
            ["Remark"] = "Portal integration test", ["Transporter"] = await First("sio-transporters"),
            ["Godown"] = await First("sio-godowns"), ["ToPlace"] = await First("sio-cities")
        };
        header["FromPlace"] ??= header["ToPlace"];
        return (start, header, terms);
    }

    [Fact]
    public async Task Sheet_invoice_saves_a_fresh_sheet_row_with_ream_weight_and_reverses_it()
    {
        var options = ApprovedOptions();
        Assert.SkipUnless(Environment.GetEnvironmentVariable("PAPER_INVOICE_WRITE_TESTS") == "1", "Approved development invoice writes.");
        var ct = TestContext.Current.CancellationToken;
        var (database, session, lookups, service) = await EngineAsync(options, ct);
        var profile = SalesInvoiceProfiles.Sheet;
        await using var connection = await database.OpenAsync(false, ct);
        var (_, header, terms) = await DraftAsync(connection, session, lookups, service, profile, "L-GST", ct);
        string? item = null;
        foreach (var option in (await lookups.SearchAsync(session, "sis-items", null, 0, ct)).Options)
            if ((await Database.QueryAsync(connection, null, "SELECT POMandatory FROM dbo.ItemMast WHERE Code=@c", ct, ("@c", option.Key)))[0]["POMandatory"]?.Trim() != "Y")
            { item = option.Key; break; }
        Assert.NotNull(item);
        var gsm = (await Database.QueryAsync(connection, null, "SELECT TOP 1 Code,Name FROM dbo.GSMMast WHERE Name='70'", ct))[0];
        var settings = (await Database.QueryAsync(connection, null,
            "SELECT ISNULL(SheetConversion,1) AS Conversion,ISNULL(RimWtRoff,0) AS Decimals FROM dbo.Enviro WHERE Site_Code=@s", ct, ("@s", session.Site)))[0];
        var ream = SheetLineModel.ReamWeight(70, 23, 36, 500, decimal.Parse(settings["Conversion"]!, CultureInfo.InvariantCulture),
            (int)decimal.Parse(settings["Decimals"]!, CultureInfo.InvariantCulture));
        var weight = ream * 4 * 2;
        SalesInvoiceRequest Request(string? kanta, string? lineNumber = null, string? version = null) => new()
        {
            IdempotencyKey = Guid.NewGuid().ToString(), Version = version, Terms = terms, Header = new(header) { ["KantaWT"] = kanta },
            Lines = [new() { LineNumber = lineNumber, ItemCode = item, Pack = "2", Rate = "80", Description = "web test",
                Paper = new() { GsmCode = gsm["Code"], Size = "23", Height = "36", SizeUnit = "Inch", Sheets = "500", Reams = "4", Grain = "L" } }]
        };
        string? id = null;
        try
        {
            var line = Assert.Single((await service.CalculateAsync(session, profile, null, Request(null), ct)).Lines);
            Assert.Equal(weight.ToString("0.000", CultureInfo.InvariantCulture), line.Qty);
            Assert.Equal(ream.ToString("0.000", CultureInfo.InvariantCulture), line.Paper!.ReamWeight);
            Assert.Equal(422, (await Assert.ThrowsAsync<ApiFault>(() => service.SaveAsync(session, profile, null, Request("1") with
            {
                Confirmations = ["credit_limit", "policy_limit", "rate_missing", "gate_used"]
            }, ct))).Status);
            var saved = await service.SaveAsync(session, profile, null, Request(line.Qty) with
            {
                Confirmations = ["credit_limit", "policy_limit", "rate_missing", "gate_used"]
            }, ct);
            id = saved.Id!;
            async Task<Dictionary<string, string?>> Footprint() => (await Database.QueryAsync(connection, null, """
                SELECT (SELECT COUNT(*) FROM dbo.SaleDetail WHERE DocId=@id AND Reel=2 AND RimPerBndl=4 AND Sheets=500 AND Grain='L' AND SaleType='S') AS Detail,
                  (SELECT COUNT(*) FROM dbo.Stock WHERE DocId=@id AND IssueQty=@weight AND Reel=2 AND SaleType='S') AS Stock,
                  (SELECT EntryType+'|'+SaleType FROM dbo.Sale WHERE DocId=@id) AS Kind,
                  (SELECT CONVERT(decimal(18,2),SUM(AmtDr)-SUM(AmtCr)) FROM dbo.Ledger WHERE DocId=@id) AS LedgerBalance
                """, ct, ("@id", id), ("@weight", weight)))[0];
            var footprint = await Footprint();
            Assert.Equal(("1", "1", "SBS|S", "0.00"), (footprint["Detail"], footprint["Stock"], footprint["Kind"], footprint["LedgerBalance"]));
            await service.DeleteAsync(session, profile, id, new(saved.Version!), ct);
            footprint = await Footprint();
            Assert.Equal(("0", "0"), (footprint["Detail"], footprint["Stock"]));
            id = null;
        }
        finally
        {
            if (id is not null && (await Database.QueryAsync(connection, null, "SELECT 1 AS Found FROM dbo.Sale WHERE DocId=@id", ct, ("@id", id))).Count > 0)
                await service.DeleteAsync(session, profile, id, new((await service.GetAsync(session, profile, id, ct)).Version!), ct);
        }
    }

    [Fact]
    public async Task Windows_reel_invoices_reload_and_recalculate_to_their_saved_totals()
    {
        var options = ApprovedOptions();
        var ct = TestContext.Current.CancellationToken;
        // Company 25 (2021-22) is the latest development year holding Windows-saved Reel invoices. It is a closed (read-only)
        // year; Calculate writes nothing, so the test lifts the read-only flag to reach it.
        var (database, closedYear, _, service) = await EngineAsync(options, ct, "25");
        var session = closedYear with { ReadOnly = false };
        await using var connection = await database.OpenAsync(false, ct);
        var documents = await Database.QueryAsync(connection, null, """
            SELECT TOP (25) s.DocId,s.GAmount,s.NAmount,s.TotWeight,s.TotReels FROM dbo.Sale s
            WHERE s.EntryType='SB' AND s.Site_Code=@site AND s.V_Prefix=@prefix AND ISNULL(s.SupplimentYN,'N')='N'
              AND EXISTS(SELECT 1 FROM dbo.SPExpenseLine e WHERE e.DocId=s.DocId)
            ORDER BY s.V_Date DESC,s.DocId
            """, ct, ("@site", session.Site), ("@prefix", int.Parse(session.Prefix, CultureInfo.InvariantCulture)));
        Assert.SkipWhen(documents.Count == 0, "No Windows Reel invoices in the selected financial year.");
        var mismatches = new List<string>();
        foreach (var row in documents)
        {
            var loaded = await service.GetAsync(session, SalesInvoiceProfiles.Reel, row["DocId"]!, ct);
            Assert.All(loaded.Lines.Where(line => !line.Service), line => Assert.NotNull(line.Paper));
            var calculated = await service.CalculateAsync(session, SalesInvoiceProfiles.Reel, loaded.Id, Replay(SalesInvoiceProfiles.Reel, loaded), ct);
            static decimal N(string? value) => decimal.Parse(value ?? "0", CultureInfo.InvariantCulture);
            if (Math.Abs(N(calculated.Totals.Amount) - N(row["GAmount"])) > 0.01m || Math.Abs(N(calculated.Totals.NetAmount) - N(row["NAmount"])) > 0.01m ||
                N(calculated.Totals.Quantity) != decimal.Round(N(row["TotWeight"]), 3) || N(calculated.Totals.Count) != N(row["TotReels"]))
                mismatches.Add($"{row["DocId"]}: {calculated.Totals}");
        }
        Assert.Empty(mismatches);
    }

    [Fact]
    public async Task Reel_invoice_issues_a_stock_reel_through_production_detail_and_reverses_it()
    {
        var options = ApprovedOptions();
        Assert.SkipUnless(Environment.GetEnvironmentVariable("PAPER_INVOICE_WRITE_TESTS") == "1", "Approved development invoice writes.");
        var ct = TestContext.Current.CancellationToken;
        var (database, session, lookups, service) = await EngineAsync(options, ct);
        var profile = SalesInvoiceProfiles.Reel;
        async Task<string> First(string lookup, Dictionary<string, string?>? filters = null) =>
            (await lookups.SearchAsync(session, lookup, null, 0, ct, filters)).Options[0].Key;
        await using var connection = await database.OpenAsync(false, ct);
        Assert.True(await ReelLineModel.ProductionTablesAsync(connection, null, ct));
        var voucher = (await Database.QueryAsync(connection, null,
            "SELECT TOP 1 V_Type FROM dbo.Sale WHERE EntryType='SB' GROUP BY V_Type ORDER BY COUNT(*) DESC", ct))[0]["V_Type"]!.Trim();
        var (start, header, terms) = await DraftAsync(connection, session, lookups, service, profile, voucher, ct);
        Assert.Equal("P", start.Header["SaleType"]);
        header["SaleType"] = "P";
        var reel = await First("sir-reels");
        var separator = reel.IndexOf('/', StringComparison.Ordinal);
        SalesInvoiceRequest Request(string? weight, string? kanta, string? lineNumber = null, string? version = null) => new()
        {
            IdempotencyKey = Guid.NewGuid().ToString(), Version = version, Terms = terms,
            Header = new(header) { ["KantaWT"] = kanta },
            Lines = [new() { LineNumber = lineNumber, Qty = weight, Rate = "50", Description = "web test",
                Paper = new() { ReelFromDocId = reel[..separator], ReelNo = reel[(separator + 1)..] } }]
        };
        string? id = null;
        try
        {
            var calculated = await service.CalculateAsync(session, profile, null, Request(null, null), ct);
            var line = Assert.Single(calculated.Lines);
            Assert.Equal(reel[(separator + 1)..], line.Paper!.ReelNo);
            var weight = line.Qty!;
            Assert.Equal(decimal.Round(decimal.Parse(weight, CultureInfo.InvariantCulture) * 50, 2).ToString("0.00", CultureInfo.InvariantCulture), line.Amount);
            var request = Request(weight, weight) with { Confirmations = ["credit_limit", "policy_limit", "rate_missing", "gate_used", "order_quantity"] };
            var saved = await service.SaveAsync(session, profile, null, request, ct);
            id = saved.Id!;
            async Task<Dictionary<string, string?>> Footprint() => (await Database.QueryAsync(connection, null, """
                SELECT (SELECT COUNT(*) FROM dbo.SaleDetail WHERE DocId=@id AND ReelNo=@reel AND ReelFromDocId=@from) AS Detail,
                  (SELECT COUNT(*) FROM dbo.Prod_StockDetail WHERE DocId=@id AND ReelFromDocId=@from AND IssueQty=@weight) AS Production,
                  (SELECT COUNT(*) FROM dbo.Stock WHERE DocId=@id AND IssueQty=@weight) AS Stock,
                  (SELECT EntryType+'|'+SaleType FROM dbo.Sale WHERE DocId=@id) AS Kind,
                  (SELECT CONVERT(decimal(18,2),SUM(AmtDr)-SUM(AmtCr)) FROM dbo.Ledger WHERE DocId=@id) AS LedgerBalance,
                  (SELECT COUNT(*) FROM dbo.Ledger WHERE DocId=@id) AS Ledger
                """, ct, ("@id", id), ("@reel", reel[(separator + 1)..]), ("@from", reel[..separator]),
                ("@weight", decimal.Parse(weight, CultureInfo.InvariantCulture))))[0];
            var footprint = await Footprint();
            Assert.Equal(("1", "1", "1", "SB|P", "0.00"), (footprint["Detail"], footprint["Production"], footprint["Stock"], footprint["Kind"], footprint["LedgerBalance"]));
            Assert.NotEqual("0", footprint["Ledger"]);
            Assert.DoesNotContain((await lookups.SearchAsync(session, "sir-reels", null, 0, ct)).Options, option => option.Key == reel);
            Assert.Equal(422, (await Assert.ThrowsAsync<ApiFault>(() =>
                service.CalculateAsync(session, profile, null, Request(weight, weight), ct))).Status);

            var loaded = await service.GetAsync(session, profile, id, ct);
            header["RecId"] = loaded.Header["RecId"];
            header["SerialNo"] = loaded.Header["SerialNo"];
            var edited = await service.SaveAsync(session, profile, id, Request(weight, weight, loaded.Lines[0].LineNumber, loaded.Version) with
            {
                Confirmations = ["credit_limit", "policy_limit", "rate_missing", "gate_used", "order_quantity"]
            }, ct);
            Assert.Equal("1", (await Footprint())["Production"]);
            await service.DeleteAsync(session, profile, id, new(edited.Version!), ct);
            footprint = await Footprint();
            Assert.Equal(("0", "0", "0", "0"), (footprint["Detail"], footprint["Production"], footprint["Stock"], footprint["Ledger"]));
            id = null;
        }
        finally
        {
            if (id is not null && (await Database.QueryAsync(connection, null, "SELECT 1 AS Found FROM dbo.Sale WHERE DocId=@id", ct, ("@id", id))).Count > 0)
                await service.DeleteAsync(session, profile, id, new((await service.GetAsync(session, profile, id, ct)).Version!), ct);
        }
    }
}
