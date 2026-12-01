using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Techno.Paper.Api.Infrastructure;
using Techno.Paper.Api.Middleware;
using Techno.Paper.Api.Services;

namespace Techno.Paper.Api.Tests;

[Collection("Development database")]
public sealed class InvoiceTests
{
    [Fact]
    public void Invoice_navigation_uses_the_same_workspace_with_independent_visible_menus()
    {
        MenuGrant Menu(string name, string parent = "") =>
            new("Sales", name, name, parent, "Sales", 1, "", true);
        var navigation = NavigationRules.Build(
            [Menu("Root"), Menu("MnuSaleInvoicegeneral", "Root"), Menu("MnuSaleInvoiceOther", "Root"), Menu("MnuSaleOrder", "Root")],
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Sales:MnuSaleInvoiceOther" });
        var items = Assert.Single(navigation.Modules).Items;
        var general = Assert.Single(items, item => item.Key == "Sales:MnuSaleInvoicegeneral");
        Assert.True(general.Implemented);
        Assert.Equal("/dashboard/sale-invoice?profile=general", general.Href);
        Assert.DoesNotContain(items, item => item.Key == "Sales:MnuSaleInvoiceOther");
        Assert.Contains(items, item => item.Href == "/dashboard/sale-order");
    }

    [Theory]
    [InlineData("SB", "reel")]
    [InlineData("SBS", "sheet")]
    [InlineData("SBO", "unresolved")]
    public void Legacy_entry_type_does_not_invent_the_sbo_workflow(string entryType, string classification) =>
        Assert.Equal(classification, InvoiceService.Classification(entryType));

    [Theory]
    [InlineData("A", false, false, true)]
    [InlineData("", false, false, false)]
    [InlineData("A", true, false, false)]
    [InlineData("A", false, true, false)]
    public void Draft_requires_its_own_visible_add_grant_in_a_writable_context(string permission, bool readOnly, bool restricted, bool expected)
    {
        var session = new SessionResponse("tester", "26", "", "HO", "", "", "", "",
            new(true, true, false, false, false, false, false)) { ReadOnly = readOnly };
        MenuGrant Menu(string name, string rights, string parent = "") =>
            new("Sales", name, name, parent, "Sales", 1, rights, true);
        var restrictions = new HashSet<string>();
        if (restricted) restrictions.Add("Sales:MnuSaleInvoicegeneral");
        var access = new MenuAccess([Menu("Root", ""), Menu("MnuSaleOrder", "A", "Root"),
            Menu("MnuSaleInvoicegeneral", permission, "Root")], restrictions);
        Assert.Equal(expected, InvoiceService.CanDraft(session, access, "general"));
        Assert.False(InvoiceService.CanDraft(session, access, "other"));
        var otherAccess = new MenuAccess([Menu("Root", ""), Menu("MnuSaleInvoiceOther", "A", "Root")], new HashSet<string>());
        Assert.False(InvoiceService.CanDraft(session, otherAccess, "general"));
        Assert.Equal(!readOnly, InvoiceService.CanDraft(session, otherAccess, "other"));
    }

    [Fact]
    public void General_preview_rounds_before_accumulating_gross_and_applies_secondary_scale()
    {
        var line = InvoiceService.CalculateGeneralLine(new("ITEM", 1.005m, 0.1m), 1m, 0);
        Assert.Equal(1.00m, line.SecondaryQuantity);
        Assert.Equal(0.101m, line.Gross);
        Assert.Equal(1.005m, InvoiceService.CalculateGeneralLine(new("ITEM", 1.005m, 0m), 1m, 3).SecondaryQuantity);
        var mild = InvoiceService.CalculateGeneralLine(new("ITEM", 1m, 0.004m), 0m, 0);
        Assert.Null(mild.SecondaryQuantity);
        Assert.Equal(0m, InvoiceService.GeneralGross([mild, mild]));
    }

    private static PocOptions ApprovedOptions()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("PAPER_POC_INTEGRATION") == "1", "Approved read-only development database.");
        var apiPath = Environment.GetEnvironmentVariable("PAPER_INVOICE_TEST_CONTENT_ROOT")
            ?? Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Techno.Paper.Api"));
        var options = new ConfigurationBuilder().AddJsonFile(Path.Combine(apiPath, "appsettings.json"))
            .AddJsonFile(Path.Combine(apiPath, "appsettings.Local.json")).Build().GetSection("Poc").Get<PocOptions>()!;
        Assert.Equal("EcoTech_Comp", new SqlConnectionStringBuilder(options.ControlConnection).InitialCatalog);
        Assert.Equal("EcoTech_main", new SqlConnectionStringBuilder(options.TransactionConnection).InitialCatalog);
        return options;
    }

    [Fact]
    public async Task General_lookup_keys_are_accepted_by_preview_but_unavailable_keys_and_contexts_are_rejected()
    {
        var options = ApprovedOptions();
        var database = new Database(options);
        var identity = new IdentityService(database, options, new CompanyContextService(database, options));
        var ct = TestContext.Current.CancellationToken;
        var session = await identity.DescribeAsync("SA", options.Company, options.Site, ct);
        var invoices = new InvoiceService(database);
        var lookup = new LookupService(database, [], new MasterService(database, options));
        const string itemLookup = "invoice-general-items";
        const string buyerLookup = "invoice-general-buyers-local";
        Assert.True((await invoices.ListAsync(session, "general", null, 0, 10, false, ct)).AddProfiles.Contains("general"));
        var item = (await lookup.SearchAsync(session, itemLookup, null, 0, ct)).Options.First();
        var buyer = (await lookup.SearchAsync(session, buyerLookup, null, 0, ct)).Options.First();
        var request = new GeneralInvoicePreviewRequest(buyer.Key, "local", [new(item.Key, 1.125m, 2m), new(item.Key, 2m, 3m)]);
        var preview = await invoices.PreviewGeneralAsync(session, request, ct);
        Assert.Equal(8.25m, preview.Gross);
        Assert.Equal(new[] { 2.25m, 6m }, preview.Lines.Select(line => line.Gross));
        Assert.Equal(422, (await Assert.ThrowsAsync<ApiFault>(() =>
            invoices.PreviewGeneralAsync(session, request with { Lines = [null] }, ct))).Status);
        Assert.Equal(422, (await Assert.ThrowsAsync<ApiFault>(() =>
            invoices.PreviewGeneralAsync(session, request with { Lines = [new("~NOT-ITEM~", 1m, 2m)] }, ct))).Status);
        var readOnly = session with { ReadOnly = true };
        Assert.Equal(403, (await Assert.ThrowsAsync<ApiFault>(() => invoices.PreviewGeneralAsync(readOnly, request, ct))).Status);
        Assert.Equal(403, (await Assert.ThrowsAsync<ApiFault>(() => lookup.SearchAsync(readOnly, itemLookup, null, 0, ct))).Status);
        Assert.True((await invoices.ListAsync(session, "other", null, 0, 10, false, ct)).AddProfiles.Contains("other"));
        var configured = new LookupService(database, [new SalesInvoiceLookupAccessPolicy(database)], new MasterService(database, options));
        var otherItems = await configured.SearchAsync(session, "sio-items", null, 0, ct);
        Assert.Equal(new[] { "Name", "ManualCode", "SKU" }, otherItems.Definition.Columns.Select(column => column.Key));
        Assert.Contains(otherItems.Options, option => option.Key == item.Key);
        Assert.Contains((await configured.SearchAsync(session, "sio-buyers", null, 0, ct,
            new Dictionary<string, string?> { ["form-scope"] = "LOCAL" })).Options, option => option.Key == buyer.Key);
        Assert.Equal(400, (await Assert.ThrowsAsync<ApiFault>(() => configured.SearchAsync(session, "sio-buyers", null, 0, ct))).Status);
        Assert.Equal(400, (await Assert.ThrowsAsync<ApiFault>(() => configured.SearchAsync(session, "sio-items", null, 0, ct,
            new Dictionary<string, string?> { ["unknown"] = "x" }))).Status);
    }

    [Fact]
    public async Task Other_vouchers_match_Windows_and_load_the_selected_configuration()
    {
        var options = ApprovedOptions();
        var database = new Database(options);
        var identity = new IdentityService(database, options, new CompanyContextService(database, options));
        var ct = TestContext.Current.CancellationToken;
        var session = await identity.DescribeAsync("SA", options.Company, options.Site, ct);
        var service = new InvoiceService(database);
        await using var connection = await database.OpenAsync(false, ct);
        var expected = await Database.QueryAsync(connection, null, """
            SELECT V_Type, Description FROM dbo.Voucher_Type
            WHERE Category IN ('INV','INVW') AND ISNULL(ActiveYN,'')<>'N'
            ORDER BY Description,V_Type
            """, ct);
        var vouchers = await service.VoucherTypesAsync(session, "other", ct);
        Assert.NotEmpty(vouchers);
        Assert.Equal(expected.Select(row => (row["V_Type"]!.Trim(), row["Description"]?.Trim())),
            vouchers.Select(voucher => (voucher.Code, (string?)voucher.Label)));
        Console.WriteLine($"Windows Other voucher lookup: {vouchers.Count} configured options.");
        foreach (var voucher in vouchers)
            Console.WriteLine($"{voucher.Code}: {voucher.Label}");
        var foundExpenses = false;
        var lookups = new LookupService(database, [new SalesInvoiceLookupAccessPolicy(database)], new MasterService(database, options));
        var other = new SalesInvoiceService(database, options, service, lookups);
        foreach (var voucher in vouchers)
        {
            var setup = await other.NewAsync(session, SalesInvoiceProfiles.Other, voucher.Code, ct);
            Assert.All(setup.Terms, row => Assert.Equal(voucher.Code, row["VType"]?.Trim()));
            Assert.All(setup.Terms, row => Assert.NotEqual("unsupported", row["Editor"]));
            Assert.All(setup.Terms.Where(row => row["Editor"] == "lookup"), row => Assert.False(string.IsNullOrEmpty(row.GetValueOrDefault("LookupId"))));
            foundExpenses |= setup.HeaderExpenses.Count > 0;
        }
        Assert.True(foundExpenses);
        Assert.Equal(403, (await Assert.ThrowsAsync<ApiFault>(() =>
            service.VoucherTypesAsync(session with { ReadOnly = true }, "other", ct))).Status);
        Assert.Equal(422, (await Assert.ThrowsAsync<ApiFault>(() => other.NewAsync(session, SalesInvoiceProfiles.Other, "~BAD~", ct))).Status);
    }

    [Fact]
    public async Task Saved_invoices_are_paged_and_scoped_without_writing_or_classifying_sbo()
    {
        var options = ApprovedOptions();
        var database = new Database(options);
        var companies = new CompanyContextService(database, options);
        var identity = new IdentityService(database, options, companies);
        var invoices = new InvoiceService(database);
        var ct = TestContext.Current.CancellationToken;
        var contexts = await companies.OptionsAsync("SA", ct);
        foreach (var context in contexts.Where(row => row.Available && row.Sites.Any(site => site.Code == "HO")))
        {
            var session = await identity.DescribeAsync("SA", context.Company, "HO", ct);
            var listing = await invoices.ListAsync(session, "general", null, 0, 10, false, ct);
            if (listing.Rows.Count == 0) continue;
            Assert.All(listing.Rows, row => Assert.Equal("SBO", row["EntryType"]));
            Assert.Contains(listing.Profiles, profile => profile.Id == "other");
            var row = listing.Rows[0];
            var id = row["DocId"]!;
            var record = await invoices.GetAsync(session, "general", id, ct);
            Assert.Equal("unresolved", record.Classification);
            Assert.Equal(row["DocId"], record.Header["DocId"]);
            Assert.NotEmpty(record.Lines);
            var other = await invoices.GetAsync(session, "other", id, ct);
            Assert.Equal("unresolved", other.Classification);
            Assert.Equal(record.Header["DocId"], other.Header["DocId"]);
            Assert.Equal(record.Lines.Count, other.Lines.Count);
            var searched = await invoices.ListAsync(session, "other", row["RecId"], 0, 100, false, ct);
            Assert.Contains(searched.Rows, candidate => candidate["DocId"] == id);
            Assert.Equal(404, (await Assert.ThrowsAsync<ApiFault>(() => invoices.GetAsync(session, "reel", id, ct))).Status);
            Assert.Equal(404, (await Assert.ThrowsAsync<ApiFault>(() => invoices.GetAsync(session with { Site = "D1" }, "general", id, ct))).Status);
            Assert.Equal(403, (await Assert.ThrowsAsync<ApiFault>(() =>
                invoices.ListAsync(session with { Username = "NOINVTST" }, null, null, 0, 10, false, ct))).Status);
            return;
        }
        Assert.Fail("No development financial context contained a General/Other invoice fixture.");
    }
}
