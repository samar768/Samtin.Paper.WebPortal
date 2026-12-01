using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Techno.Paper.Api.Endpoints;
using Techno.Paper.Api.Infrastructure;
using Techno.Paper.Api.Middleware;
using Techno.Paper.Api.Services;

namespace Techno.Paper.Api.Tests;

[Collection("Development database")]
public sealed class DatabaseMasterTests
{
    [Fact]
    public async Task Master_delete_endpoint_builds_with_explicit_request_body()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddScoped<IIdentityService>(_ => throw new InvalidOperationException("Metadata validation must not execute services."));
        builder.Services.AddScoped<IMasterService>(_ => throw new InvalidOperationException("Metadata validation must not execute services."));
        await using var app = builder.Build();
        app.MapMasters();
        Assert.Single(((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>(), endpoint =>
                endpoint.RoutePattern.RawText == "/api/masters/{id}/records/{recordId}" &&
                endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Contains("DELETE"));
    }

    private static async Task<(Database Database, MasterService Masters, SessionResponse Session)> Services()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("PAPER_POC_INTEGRATION") == "1",
            "Only run against the explicitly approved development database.");
        var configuration = new ConfigurationBuilder().AddJsonFile(Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "Techno.Paper.Api", "appsettings.Local.json"))).Build();
        var options = configuration.GetSection("Poc").Get<PocOptions>()!;
        Assert.True(options.DevelopmentWritesApproved);
        var database = new Database(options);
        var identity = new IdentityService(database, options, new CompanyContextService(database, options));
        return (database, new MasterService(database, options),
            await identity.DescribeAsync("SA", "26", "HO", TestContext.Current.CancellationToken));
    }

    private static SaveMasterRequest Request(MasterFormResponse form, string name, string? command = null) =>
        new(form.Definition.Version, form.Record?.Version, command ?? Guid.NewGuid().ToString(),
            new() { [form.Definition.Fields[0].Key] = name });

    private static async Task Cleanup(Database database, string id, string table, IEnumerable<string> keys,
        string keyColumn = "Code", string nameColumn = "Name")
    {
        await using var connection = await database.OpenAsync(false, CancellationToken.None);
        foreach (var key in keys)
            await Database.ExecuteAsync(connection, null,
                $"""
                DELETE FROM dbo.[{table}] WHERE [{keyColumn}]=@key AND [{nameColumn}] LIKE 'master-test-%';
                DELETE FROM webpoc.MasterCommand WHERE MasterId=@master AND RecordId=@key;
                DELETE FROM webpoc.MasterAudit WHERE MasterId=@master AND RecordId=@key;
                """, CancellationToken.None, ("@key", key), ("@master", id));
    }

    [Theory]
    [InlineData("bf", "BFMast", "Code", "Name", 35, "global")]
    [InlineData("gsm", "GSMMast", "Code", "Name", 35, "global")]
    [InlineData("varity", "VarityMast", "Code", "Name", 25, "global")]
    [InlineData("godowns", "GodownMast", "GodCode", "GodName", 20, "site")]
    [InlineData("departments", "DepartmentMast", "Code", "Name", 35, "site")]
    [InlineData("classifications", "ClassificationMast", "Code", "Name", 30, "global")]
    [InlineData("item-makes", "ItemMakeMast", "Code", "Name", 35, "global")]
    [InlineData("quality-specifications", "SpecificationsMast", "Code", "Name", 35, "global")]
    [InlineData("rejection-reasons", "RejectionReasonMast", "Code", "Reason", 50, "site")]
    [InlineData("deductions", "DeductionMast", "Code", "Name", 35, "global")]
    [InlineData("machines", "MachineMast", "MachineCode", "Name", 35, "global")]
    public async Task Windows_master_rules_roundtrip_audit_idempotency_and_conflict(string id, string table,
        string keyColumn, string nameColumn, int length, string scope)
    {
        var (database, masters, session) = await Services();
        var ct = TestContext.Current.CancellationToken;
        var keys = new List<string>();
        var form = await masters.FormAsync(session, id, null, ct);
        Assert.Equal(length, Assert.Single(form.Definition.Fields).Length);
        Assert.Equal(scope, form.Definition.Scope);
        Assert.True(form.Definition.Fields[0].Required);
        Assert.Equal("invalid_field", (await Assert.ThrowsAsync<ApiFault>(() =>
            masters.SaveAsync(session, id, null, Request(form, new string('x', length + 1)), ct))).Code);
        var name = "master-test-" + Guid.NewGuid().ToString("N")[..5] + " x";
        var request = Request(form, $"  {name.Replace(" x", "  x")}  ");
        try
        {
            var saved = await masters.SaveAsync(session, id, null, request, ct);
            keys.Add(saved.Id);
            Assert.Matches(@"^HO\d{1,4}$", saved.Id);
            Assert.Equal(name, saved.Values[nameColumn]);
            Assert.Equal("SA", saved.RecordInfo.CreatedBy);
            Assert.Null(saved.RecordInfo.ModifiedBy);
            var replay = await masters.SaveAsync(session, id, null, request, ct);
            Assert.Equal(saved.Id, replay.Id); Assert.Equal(saved.Version, replay.Version);
            var duplicate = await Assert.ThrowsAsync<ApiFault>(() =>
                masters.SaveAsync(session, id, null, Request(form, name), ct));
            Assert.Equal("master_duplicate", duplicate.Code);
            var reused = await Assert.ThrowsAsync<ApiFault>(() =>
                masters.SaveAsync(session, id, null, request with { Values = new() { [nameColumn] = name + "x" } }, ct));
            Assert.Equal("master_command_reused", reused.Code);
            var editForm = await masters.FormAsync(session, id, saved.Id, ct);
            var edited = await masters.SaveAsync(session, id, saved.Id, Request(editForm, name + "x"), ct);
            Assert.NotEqual(saved.Version, edited.Version);
            Assert.Equal("SA", edited.RecordInfo.CreatedBy); Assert.Equal("SA", edited.RecordInfo.ModifiedBy);
            var conflict = await Assert.ThrowsAsync<ApiFault>(() =>
                masters.SaveAsync(session, id, saved.Id, Request(editForm, name + "y"), ct));
            Assert.Equal("master_conflict", conflict.Code);
            await using (var connection = await database.OpenAsync(false, ct))
            {
                var row = Assert.Single(await Database.QueryAsync(connection, null,
                    $"SELECT U_Name,U_AE,Transfered FROM dbo.[{table}] WHERE [{keyColumn}]=@key", ct, ("@key", saved.Id)));
                Assert.Equal("SA", row["U_Name"]); Assert.Equal("E", row["U_AE"]); Assert.Equal("N", row["Transfered"]);
            }
            Assert.Single((await masters.PrintAsync(session, id, name, ct)).Records);
            var staleDelete = await Assert.ThrowsAsync<ApiFault>(() => masters.DeleteAsync(session, id, saved.Id, new(saved.Version), ct));
            Assert.Equal("master_conflict", staleDelete.Code);
            await masters.DeleteAsync(session, id, saved.Id, new(edited.Version), ct);
            Assert.Empty((await masters.ListAsync(session, id, name, 0, ct)).Records);
            var after = await masters.SaveAsync(session, id, null, Request(form, name), ct);
            keys.Add(after.Id);
            Assert.NotEqual(saved.Id, after.Id);
            await using var auditConnection = await database.OpenAsync(false, ct);
            var audit = await Database.QueryAsync(auditConnection, null,
                "SELECT Operation FROM webpoc.MasterAudit WHERE MasterId=@master AND RecordId=@key ORDER BY Id",
                ct, ("@master", id), ("@key", saved.Id));
            Assert.Equal(new[] { "create", "edit", "delete" }, audit.Select(row => row["Operation"]));
        }
        finally { await Cleanup(database, id, table, keys, keyColumn, nameColumn); }
    }

    [Fact]
    public async Task Vat_master_accepts_shared_manual_codes_but_requires_them_and_rejects_duplicate_names()
    {
        var (database, masters, session) = await Services();
        var ct = TestContext.Current.CancellationToken;
        const string id = "vat-codes";
        var keys = new List<string>();
        var form = await masters.FormAsync(session, id, null, ct);
        var token = Guid.NewGuid().ToString("N")[..8];
        var name = "master-test-" + Guid.NewGuid().ToString("N")[..8];
        SaveMasterRequest VatRequest(string description, string? code) => Request(form, description) with
        {
            Values = new() { ["Name"] = description, ["ManualCode"] = code }
        };
        try
        {
            Assert.Equal("required_field", (await Assert.ThrowsAsync<ApiFault>(() =>
                masters.SaveAsync(session, id, null, VatRequest(name, "  "), ct))).Code);
            Assert.Equal("invalid_field", (await Assert.ThrowsAsync<ApiFault>(() =>
                masters.SaveAsync(session, id, null, VatRequest(name, new string('x', 11)), ct))).Code);
            var first = await masters.SaveAsync(session, id, null, VatRequest(name, $" {token} "), ct);
            keys.Add(first.Id);
            Assert.Equal(token, first.Values["ManualCode"]);
            var second = await masters.SaveAsync(session, id, null, VatRequest(name + "-second", token), ct);
            keys.Add(second.Id);
            Assert.Contains((await masters.ListAsync(session, id, token, 0, ct)).Records, row => row.Id == first.Id);
            Assert.Equal("master_duplicate", (await Assert.ThrowsAsync<ApiFault>(() =>
                masters.SaveAsync(session, id, null, VatRequest(name, token + "a"), ct))).Code);
            Assert.Equal("master_denied", (await Assert.ThrowsAsync<ApiFault>(() =>
                masters.PrintAsync(session, id, name, ct))).Code);
            var editForm = await masters.FormAsync(session, id, first.Id, ct);
            var edit = VatRequest(name + "-edit", token + "b") with
            {
                MetadataVersion = editForm.Definition.Version,
                Version = editForm.Record!.Version
            };
            var edited = await masters.SaveAsync(session, id, first.Id, edit, ct);
            Assert.NotEqual(first.Version, edited.Version);
            Assert.Equal(token + "b", edited.Values["ManualCode"]);
            Assert.Equal(edited.Id, Assert.Single((await masters.ListAsync(session, id, token + "b", 0, ct)).Records).Id);
            await masters.DeleteAsync(session, id, edited.Id, new(edited.Version), ct);
            Assert.Empty((await masters.ListAsync(session, id, token + "b", 0, ct)).Records);
        }
        finally { await Cleanup(database, id, "VatCodeMast", keys); }
    }

    [Fact]
    public async Task Item_group_roundtrip_protects_linked_type_and_deletion()
    {
        var (database, masters, session) = await Services();
        var ct = TestContext.Current.CancellationToken;
        const string master = "item-groups";
        var tag = Guid.NewGuid().ToString("N")[..10];
        var name = $"master-test-{tag}";
        var stockId = $"WEBGROUP{tag}";
        await using var db = await database.OpenAsync(false, ct);
        var categories = await Database.QueryAsync(db, null, """
            SELECT c.Code,c.[Type] FROM dbo.ItemCat c JOIN dbo.ItemType t ON t.Code=c.[Type]
            WHERE c.[Type] IN ('SM','FM') AND NULLIF(RTRIM(c.Name),'') IS NOT NULL ORDER BY c.Code
            """, ct);
        var sameType = categories.Where(row => row["Type"] == "SM").Take(2).Select(row => row["Code"]).ToArray();
        Assert.Equal(2, sameType.Length);
        var differentType = Assert.Single(categories, row => row["Type"] == "FM")["Code"];
        var options = new PocOptions();
        var navigation = await new NavigationService(database, options).GetAsync(session, ct);
        Assert.Contains(navigation.Modules.SelectMany(module => module.Items), item =>
            item.Key == "Master:MnuItemGroupMaster" && item.Implemented && item.Href == "/dashboard/masters/item-groups");
        var lookups = new LookupService(database, [new ItemGroupLookupAccessPolicy(database, options)], masters);
        Assert.Contains((await lookups.SearchAsync(session, "item-group-categories", sameType[0], 0, ct)).Options,
            option => option.Key == sameType[0]);
        var form = await masters.FormAsync(session, master, null, ct);
        SaveMasterRequest NewRequest(string description, string? category) => Request(form, description) with
        {
            Values = new() { ["Name"] = description, ["TarrifSHNo"] = tag, ["CatCode"] = category }
        };
        SaveMasterRequest EditRequest(MasterRecordResponse record, string? category) =>
            new(form.Definition.Version, record.Version, Guid.NewGuid().ToString(), new() { ["CatCode"] = category });
        string? key = null;
        var stockCreated = false;
        try
        {
            Assert.Equal("invalid_item_group_category", (await Assert.ThrowsAsync<ApiFault>(() =>
                masters.SaveAsync(session, master, null, NewRequest(name, "ZZZZZZ"), ct))).Code);
            var request = NewRequest(name, sameType[0]);
            var saved = await masters.SaveAsync(session, master, null, request, ct);
            key = saved.Id;
            Assert.StartsWith(session.Site, key);
            Assert.Equal(key, (await masters.SaveAsync(session, master, null, request, ct)).Id);
            Assert.Equal(key, Assert.Single((await masters.ListAsync(session, master, tag, 0, ct)).Records).Id);
            Assert.Equal(key, Assert.Single((await masters.PrintAsync(session, master, tag, ct)).Records).Id);
            Assert.Equal("master_duplicate", (await Assert.ThrowsAsync<ApiFault>(() =>
                masters.SaveAsync(session, master, null, NewRequest(name + "-dup", sameType[0]), ct))).Code);

            await Database.ExecuteAsync(db, null, "INSERT dbo.PhysicalStock(DocId,ItemGroup) VALUES(@id,'|' + @key + '|')",
                ct, ("@id", stockId), ("@key", key));
            stockCreated = true;
            var edited = await masters.SaveAsync(session, master, key, EditRequest(saved, sameType[1]), ct);
            Assert.Equal(sameType[1], edited.Values["CatCode"]);
            Assert.Equal("master_conflict", (await Assert.ThrowsAsync<ApiFault>(() =>
                masters.SaveAsync(session, master, key, EditRequest(saved, differentType), ct))).Code);
            Assert.Equal("item_group_type_in_use", (await Assert.ThrowsAsync<ApiFault>(() =>
                masters.SaveAsync(session, master, key, EditRequest(edited, differentType), ct))).Code);
            Assert.Equal("master_in_use", (await Assert.ThrowsAsync<ApiFault>(() =>
                masters.DeleteAsync(session, master, key, new(edited.Version), ct))).Code);

            await Database.ExecuteAsync(db, null, "DELETE dbo.PhysicalStock WHERE DocId=@id", ct, ("@id", stockId));
            stockCreated = false;
            var changed = await masters.SaveAsync(session, master, key, EditRequest(edited, differentType), ct);
            Assert.Equal(differentType, changed.Values["CatCode"]);
            Assert.False((await masters.ListAsync(session with { ReadOnly = true }, master, tag, 0, ct)).Definition.Capabilities.Add);
            await masters.DeleteAsync(session, master, key, new(changed.Version), ct);
            Assert.Empty((await masters.ListAsync(session, master, tag, 0, ct)).Records);
        }
        finally
        {
            if (stockCreated)
                await Database.ExecuteAsync(db, null, "DELETE dbo.PhysicalStock WHERE DocId=@id", CancellationToken.None, ("@id", stockId));
            if (key is not null) await Cleanup(database, master, "ItemGroup", [key]);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Item_master_roundtrip_preserves_dependent_data_and_rejects_stale_or_other_site_writes(bool paper)
    {
        var (database, masters, session) = await Services();
        var ct = TestContext.Current.CancellationToken;
        const string master = "item-master";
        var tag = Guid.NewGuid().ToString("N")[..10];
        var name = "master-test-" + tag;
        await using var connection = await database.OpenAsync(false, ct);
        var refs = Assert.Single(await Database.QueryAsync(connection, null,
            """
            SELECT (SELECT TOP(1) g.Code FROM dbo.ItemGroup g JOIN dbo.ItemCat c ON c.Code=g.CatCode
                WHERE c.Type=@category ORDER BY g.Code) AS GroupCode,
                (SELECT TOP(1) Code FROM dbo.TariffMast ORDER BY Code) AS Tariff,
                (SELECT TOP(1) Unit FROM dbo.UnitMast ORDER BY Unit) AS Unit,
                (SELECT TOP(1) Code FROM dbo.VarityMast WHERE LEN(LTRIM(RTRIM(Name)))>=3 ORDER BY Code) AS Variety,
                (SELECT TOP(1) LEFT(LTRIM(RTRIM(Name)),3) FROM dbo.VarityMast
                    WHERE LEN(LTRIM(RTRIM(Name)))>=3 ORDER BY Code) AS VarietyPrefix,
                (SELECT TOP(1) Code FROM dbo.GSMMast WHERE LTRIM(RTRIM(Name))='80' ORDER BY Code) AS Gsm
            """, ct, ("@category", paper ? "FM" : "SM")));
        var form = await masters.FormAsync(session, master, null, ct);
        Assert.True(form.Definition.Capabilities.Add);
        Assert.True(form.Definition.Capabilities.Edit);
        Assert.False(form.Definition.Capabilities.Delete);
        if (!paper)
        {
            var options = new PocOptions { EnableItemMaster = true };
            var policy = new ItemMasterLookupAccessPolicy(database, options);
            var lookup = new LookupService(database, [policy], masters);
            var groups = await lookup.SearchAsync(session, "item-master-groups", refs["GroupCode"], 0, ct);
            Assert.Contains(groups.Options, option => option.Key == refs["GroupCode"]);
            var navigation = await new NavigationService(database, options).GetAsync(session, ct);
            Assert.Contains(navigation.Modules.SelectMany(module => module.Items), item =>
                item.Key == "Master:MnuItemMaster" && item.Implemented && item.Href == "/dashboard/masters/item-master");
            options.EnableItemMaster = false;
            Assert.Equal(403, (await Assert.ThrowsAsync<ApiFault>(() =>
                lookup.SearchAsync(session, "item-master-groups", refs["GroupCode"], 0, ct))).Status);
        }
        var values = new Dictionary<string, string?>
        {
            ["Name"] = name,
            ["ItemGroup"] = refs["GroupCode"],
            ["TarrifSHNo"] = refs["Tariff"],
            ["SKU"] = refs["Unit"],
            ["LotNoYN"] = "N"
        };
        var width = Random.Shared.Next(1000, 10000).ToString();
        var length = Random.Shared.Next(1000, 10000).ToString();
        if (paper)
        {
            values["Varity"] = refs["Variety"]; values["GSM"] = refs["Gsm"]; values["SizeWidth"] = width;
            values["SizeLength"] = length; values["Grain"] = "S"; values["Sheets"] = "125"; values["RimWeight"] = "020";
        }
        var request = new SaveMasterRequest(form.Definition.Version, null, Guid.NewGuid().ToString(), values);
        string? key = null;
        var specCode = "ZT" + tag[..4];
        var specName = name + "-spec";
        try
        {
            var salesLookups = new LookupService(database, [new SalesLookupAccessPolicy(), new SalesInvoiceLookupAccessPolicy(database)], masters);
            Assert.Equal(master, (await salesLookups.DefinitionAsync(session, "items", ct)).Create?.MasterId);
            // Each invoice item help may create items of the category types it lists, with a matching group help.
            Assert.Equal("item-master-finished-groups", (await salesLookups.DefinitionAsync(session, "sis-items", ct)).Create?.FieldValueHelp?["ItemGroup"]);
            Assert.Equal("item-master-sale-groups", (await salesLookups.DefinitionAsync(session, "sir-items", ct)).Create?.FieldValueHelp?["ItemGroup"]);
            Assert.Null((await salesLookups.DefinitionAsync(session, "sio-items", ct)).Create?.FieldValueHelp);
            if (paper) request = request with { FromLookupId = "items" };
            else
            {
                foreach (var lookupId in new[] { "items", "sis-items", "sir-items" })
                {
                    var invalid = await Assert.ThrowsAsync<ApiFault>(() =>
                        masters.SaveAsync(session, master, null, request with { FromLookupId = lookupId }, ct));
                    Assert.Equal("invalid_item_field", invalid.Code);
                }
                Assert.Empty((await masters.ListAsync(session, master, name, 0, ct)).Records);
                request = request with { FromLookupId = "sio-items" };
            }
            var saved = await masters.SaveAsync(session, master, null, request, ct);
            key = saved.Id;
            Assert.StartsWith(session.Site, key);
            Assert.Equal(paper ? "FM" : "SM", saved.Values["ItemType"]);
            if (paper)
            {
                var expected = $"{refs["VarietyPrefix"]}080{width}{length}S125020";
                Assert.Equal(expected, saved.Values["ItemID"]);
                Assert.Equal(expected, saved.Values["ManualCode"]);
                var resolved = await salesLookups.ResolveAsync(session, "items", new([key]), ct);
                Assert.Equal(key, Assert.Single(resolved.Options).Key);
                Assert.Null((await salesLookups.DefinitionAsync(session with { ReadOnly = true }, "items", ct)).Create);
            }
            else
            {
                Assert.Matches("^[0-9]+$", saved.Values["ManualCode"]!);
                Assert.Equal(key, Assert.Single((await salesLookups.ResolveAsync(session, "sio-items", new([key]), ct)).Options).Key);
            }
            Assert.Equal(key, (await masters.SaveAsync(session, master, null, request, ct)).Id);
            Assert.Equal(key, Assert.Single((await masters.ListAsync(session, master, name, 0, ct)).Records).Id);
            await Database.ExecuteAsync(connection, null,
                """
                INSERT dbo.SpecificationsMast(Code,Name) VALUES(@spec,@specName);
                """, ct, ("@spec", specCode), ("@specName", specName));
            await Database.ExecuteAsync(connection, null,
                """
                UPDATE dbo.ItemMast SET QtyPerBOM=12 WHERE Code=@key;
                INSERT dbo.ItemSpeci(ItemCode,SpeciCode,Value) VALUES(@key,@spec,@value);
                """, ct, ("@key", key), ("@spec", specCode), ("@value", tag));
            var editForm = await masters.FormAsync(session, master, key, ct);
            var edit = new SaveMasterRequest(editForm.Definition.Version, editForm.Record!.Version, Guid.NewGuid().ToString(),
                new() { ["DispName"] = name + " display" });
            var edited = await masters.SaveAsync(session, master, key, edit, ct);
            Assert.Equal(name + " display", edited.Values["DispName"]);
            Assert.Equal(saved.Values["ItemID"], edited.Values["ItemID"]);
            var preserved = Assert.Single(await Database.QueryAsync(connection, null,
                """
                SELECT m.QtyPerBOM,m.SiteList,s.Value FROM dbo.ItemMast m JOIN dbo.ItemSpeci s ON s.ItemCode=m.Code
                WHERE m.Code=@key
                """, ct, ("@key", key)));
            Assert.Equal(tag, preserved["Value"]);
            Assert.Equal("12", preserved["QtyPerBOM"]);
            Assert.Equal($"|{session.Site}|", preserved["SiteList"]);
            Assert.Equal("master_conflict", (await Assert.ThrowsAsync<ApiFault>(() =>
                masters.SaveAsync(session, master, key, edit with { IdempotencyKey = Guid.NewGuid().ToString() }, ct))).Code);
            if (!paper)
            {
                var lookup = new LookupService(database,
                    [new ItemMasterLookupAccessPolicy(database, new() { EnableItemMaster = true })], masters);
                var vendor = (await lookup.SearchAsync(session, "item-master-vendors", null, 0, ct)).Options.First();
                Assert.Contains((await lookup.SearchAsync(session, "item-master-specifications", specName, 0, ct)).Options,
                    option => option.Key == specCode);
                SaveMasterRequest Details(string version, ItemDetailsChange details) =>
                    new(editForm.Definition.Version, version, Guid.NewGuid().ToString(), new(), details);
                var entry = new ItemVendor(vendor.Key, "1.25", "2.5", "Test vendor");
                var update = Details(edited.Version, new([entry], [new(specCode, "Changed")]));
                var updated = await masters.SaveAsync(session, master, key, update, ct);
                Assert.NotEqual(edited.Version, updated.Version);
                Assert.Equal(updated.Version, (await masters.SaveAsync(session, master, key, update, ct)).Version);
                var persisted = (await masters.FormAsync(session, master, key, ct)).ItemDetails!;
                Assert.Equal(entry, Assert.Single(persisted.Vendors));
                Assert.Equal(new ItemSpecification(specCode, "Changed"), Assert.Single(persisted.Specifications));
                Assert.Equal("master_conflict", (await Assert.ThrowsAsync<ApiFault>(() =>
                    masters.SaveAsync(session, master, key, Details(edited.Version, new([])), ct))).Code);
                Assert.Equal("invalid_item_details", (await Assert.ThrowsAsync<ApiFault>(() =>
                    masters.SaveAsync(session, master, key, Details(updated.Version, new([entry, entry])), ct))).Code);
                Assert.Equal("invalid_item_details", (await Assert.ThrowsAsync<ApiFault>(() =>
                    masters.SaveAsync(session, master, key, Details(updated.Version, new([], [new("ZZZZZZ", "Invalid")])), ct))).Code);
                var afterFailure = await masters.FormAsync(session, master, key, ct);
                Assert.Equal(updated.Version, afterFailure.Record!.Version);
                Assert.Equal(entry, Assert.Single(afterFailure.ItemDetails!.Vendors));
                var vendorEdited = await masters.SaveAsync(session, master, key,
                    Details(updated.Version, new([entry with { LandedRate = "3.75" }])), ct);
                var current = (await masters.FormAsync(session, master, key, ct)).ItemDetails!;
                Assert.Equal("3.75", Assert.Single(current.Vendors).LandedRate);
                Assert.Equal("Changed", Assert.Single(current.Specifications).Value);
                await masters.SaveAsync(session, master, key, Details(vendorEdited.Version, new([], [])), ct);
                var cleared = (await masters.FormAsync(session, master, key, ct)).ItemDetails!;
                Assert.Empty(cleared.Vendors);
                Assert.Empty(cleared.Specifications);
            }
            var otherSite = session with { Site = "D1", ReadOnly = true };
            Assert.Empty((await masters.ListAsync(otherSite, master, name, 0, ct)).Records);
            Assert.Equal(404, (await Assert.ThrowsAsync<ApiFault>(() => masters.FormAsync(otherSite, master, key, ct))).Status);
            Assert.Equal(403, (await Assert.ThrowsAsync<ApiFault>(() =>
                masters.SaveAsync(otherSite, master, key, edit with { IdempotencyKey = Guid.NewGuid().ToString() }, ct))).Status);
        }
        finally
        {
            if (key is not null)
            {
                await Database.ExecuteAsync(connection, null, """
                    DELETE FROM dbo.ItemSupp WHERE ItemCode=@key AND EXISTS(SELECT 1 FROM dbo.ItemMast WHERE Code=@key AND Name=@name);
                    DELETE FROM dbo.ItemSpeci WHERE ItemCode=@key AND SpeciCode=@spec;
                    """, CancellationToken.None, ("@key", key), ("@name", name), ("@spec", specCode));
                await Cleanup(database, master, "ItemMast", [key]);
            }
            await Database.ExecuteAsync(connection, null, "DELETE FROM dbo.SpecificationsMast WHERE Code=@key AND Name=@name",
                CancellationToken.None, ("@key", specCode), ("@name", specName));
        }
    }

    [Fact]
    public async Task Item_stock_summary_matches_desktop_item_query_for_a_moving_item()
    {
        var (database, masters, session) = await Services();
        var ct = TestContext.Current.CancellationToken;
        // The approved development copy has no movements in its currently selected financial year.
        session = session with { StartDate = "2020-04-01", EndDate = "2021-03-31" };
        await using var connection = await database.OpenAsync(false, ct);
        var expected = Assert.Single(await Database.QueryAsync(connection, null, """
            WITH Ledger AS (
                SELECT ItemCode, ROUND(SUM(ISNULL(RecQty,0)),7)-ROUND(SUM(ISNULL(IssueQty,0)),7) OQ,
                    SUM(CASE EType_IR WHEN 'R' THEN ROUND(ISNULL(FifoValue,0),7) ELSE 0 END)
                    -SUM(CASE EType_IR WHEN 'I' THEN ROUND(ISNULL(FifoValue,0),7) ELSE 0 END) OV,
                    0 RQ, 0 RV, 0 IQ, 0 IV
                FROM dbo.Stock WHERE Site_Code=@site AND V_Date<@from GROUP BY ItemCode
                UNION ALL
                SELECT ItemCode,0,0,ROUND(ISNULL(RecQty,0),7),
                    CASE EType_IR WHEN 'R' THEN ROUND(ISNULL(FifoValue,0),7) ELSE 0 END,
                    ROUND(ISNULL(IssueQty,0),7),CASE EType_IR WHEN 'I' THEN ROUND(ISNULL(FifoValue,0),7) ELSE 0 END
                FROM dbo.Stock WHERE Site_Code=@site AND V_Date BETWEEN @from AND @to
            )
            SELECT TOP (1) i.Code,i.SKU,SUM(OQ) OQ,SUM(OV) OV,SUM(RQ) RQ,SUM(RV) RV,SUM(IQ) IQ,SUM(IV) IV
            FROM Ledger l JOIN dbo.ItemMast i ON i.Code=l.ItemCode
            WHERE ISNULL(i.ItemNature,'')<>'N' AND CHARINDEX('|' + @site + '|',i.SiteList)>0
            GROUP BY i.Code,i.SKU HAVING SUM(RQ)>0 AND SUM(IQ)>0 ORDER BY ABS(SUM(OQ)) DESC,i.Code
            """, ct, ("@site", session.Site), ("@from", DateTime.Parse(session.StartDate, CultureInfo.InvariantCulture)),
            ("@to", DateTime.Parse(session.EndDate, CultureInfo.InvariantCulture))));
        var key = expected["Code"]!;
        Assert.True((await masters.FormAsync(session, "item-master", key, ct)).ItemDetails!.CanViewStock);
        var stock = await masters.ItemStockAsync(session, key, ct);
        Assert.Equal(session.Site, stock.Site);
        Assert.Equal(expected["SKU"], stock.Unit);
        string Display(string column, int digits) => double.Parse(expected[column]!, CultureInfo.InvariantCulture)
            .ToString($"F{digits}", CultureInfo.InvariantCulture);
        Assert.Equal(Display("OQ", 3), stock.OpeningQuantity);
        Assert.Equal(Display("OV", 2), stock.OpeningValue);
        Assert.Equal(Display("RQ", 3), stock.ReceivedQuantity);
        Assert.Equal(Display("RV", 2), stock.ReceivedValue);
        Assert.Equal(Display("IQ", 3), stock.IssuedQuantity);
        Assert.Equal(Display("IV", 2), stock.IssuedValue);
        decimal Number(string value) => decimal.Parse(value, CultureInfo.InvariantCulture);
        Assert.Equal(Number(Display("OQ", 3)) + Number(Display("RQ", 3)) - Number(Display("IQ", 3)), Number(stock.ClosingQuantity));
        Assert.Equal(Number(Display("OV", 2)) + Number(Display("RV", 2)) - Number(Display("IV", 2)), Number(stock.ClosingValue));
        Assert.Equal(403, (await Assert.ThrowsAsync<ApiFault>(() =>
            masters.ItemStockAsync(session with { Username = "NoSuchUser" }, key, ct))).Status);
        Assert.Equal(404, (await Assert.ThrowsAsync<ApiFault>(() =>
            masters.ItemStockAsync(session, "NOTFOUND", ct))).Status);
    }

    [Theory]
    [InlineData("godowns", "GodownMast", "GodCode", "GodName")]
    [InlineData("departments", "DepartmentMast", "Code", "Name")]
    [InlineData("rejection-reasons", "RejectionReasonMast", "Code", "Reason")]
    public async Task Site_masters_isolate_reads_prints_updates_deletes_and_duplicate_names(string id, string table,
        string keyColumn, string nameColumn)
    {
        var (database, masters, session) = await Services();
        var ct = TestContext.Current.CancellationToken;
        var form = await masters.FormAsync(session, id, null, ct);
        var name = "master-test-" + Guid.NewGuid().ToString("N")[..6];
        var keys = new List<string>();
        var foreignKey = "D1" + Random.Shared.Next(1000, 9999).ToString();
        try
        {
            var saved = await masters.SaveAsync(session, id, null, Request(form, name), ct);
            keys.Add(saved.Id);
            await using var connection = await database.OpenAsync(false, ct);
            await Database.ExecuteAsync(connection, null,
                $"INSERT INTO dbo.[{table}]([{keyColumn}],[{nameColumn}],Site_Code) VALUES(@key,@name,'D1')",
                ct, ("@key", foreignKey), ("@name", name));
            keys.Add(foreignKey);
            var row = Assert.Single(await Database.QueryAsync(connection, null,
                $"SELECT Site_Code FROM dbo.[{table}] WHERE [{keyColumn}]=@key", ct, ("@key", saved.Id)));
            Assert.Equal("HO", row["Site_Code"]);
            Assert.Equal(saved.Id, Assert.Single((await masters.ListAsync(session, id, name, 0, ct)).Records).Id);
            Assert.Equal(saved.Id, Assert.Single((await masters.PrintAsync(session, id, name, ct)).Records).Id);
            Assert.Equal(404, (await Assert.ThrowsAsync<ApiFault>(() => masters.FormAsync(session, id, foreignKey, ct))).Status);
            Assert.Equal(404, (await Assert.ThrowsAsync<ApiFault>(() =>
                masters.SaveAsync(session, id, foreignKey, Request(form, name + "x") with { Version = saved.Version }, ct))).Status);
            Assert.Equal(404, (await Assert.ThrowsAsync<ApiFault>(() =>
                masters.DeleteAsync(session, id, foreignKey, new(saved.Version), ct))).Status);
            Assert.Equal("master_duplicate", (await Assert.ThrowsAsync<ApiFault>(() =>
                masters.SaveAsync(session, id, null, Request(form, name), ct))).Code);
            var foreign = session with { Site = "D1", ReadOnly = true };
            Assert.Equal(foreignKey, Assert.Single((await masters.ListAsync(foreign, id, name, 0, ct)).Records).Id);
            Assert.False((await masters.ListAsync(foreign, id, name, 0, ct)).Definition.Capabilities.Add);
            Assert.Empty((await masters.AuditAsync(foreign, id, saved.Id, 0, ct)).Entries);
        }
        finally { await Cleanup(database, id, table, keys, keyColumn, nameColumn); }
    }

    [Fact]
    public async Task Configurable_audit_preserves_history_actor_time_and_key_history_without_logging_disabled_values()
    {
        var (database, masters, session) = await Services();
        var ct = TestContext.Current.CancellationToken;
        var keys = new List<string>();
        await using var connection = await database.OpenAsync(false, ct);
        var originalPolicy = Assert.Single(await Database.QueryAsync(connection, null,
            "SELECT CaptureAuditValues FROM webpoc.MasterRegistration WHERE Id='bf'", ct))["CaptureAuditValues"];
        var form = await masters.FormAsync(session, "bf", null, ct);
        var name = "master-test-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            var saved = await masters.SaveAsync(session, "bf", null, Request(form, name), ct);
            keys.Add(saved.Id);
            var created = Assert.Single((await masters.AuditAsync(session with { ReadOnly = true }, "bf", saved.Id, 0, ct)).Entries);
            Assert.True(created.ValuesCaptured);
            Assert.Null(created.Before); Assert.Equal(name, created.After!["Name"]);
            Assert.Equal("SA", created.Username); Assert.Equal("26", created.CompanyCode); Assert.Equal("HO", created.SiteCode);
            Assert.EndsWith("Z", created.OccurredAt);
            var nonAdministrator = new MasterService(database, new PocOptions
            {
                Company = session.Company,
                Site = session.Site,
                DevelopmentWritesApproved = true,
                MetadataAdministrator = "OTHER"
            });
            Assert.True((await nonAdministrator.ListAsync(session, "bf", null, 0, ct)).Definition.Capabilities.View);
            Assert.Equal(403, (await Assert.ThrowsAsync<ApiFault>(() =>
                nonAdministrator.AuditAsync(session, "bf", saved.Id, 0, ct))).Status);
            await Database.ExecuteAsync(connection, null, "UPDATE webpoc.MasterRegistration SET CaptureAuditValues=0 WHERE Id='bf'", ct);
            var off = await masters.FormAsync(session, "bf", saved.Id, ct);
            var offRequest = Request(off, name + "x");
            var edited = await masters.SaveAsync(session, "bf", saved.Id, offRequest, ct);
            var offEvents = (await masters.AuditAsync(session, "bf", saved.Id, 0, ct)).Entries;
            Assert.False(offEvents[0].ValuesCaptured); Assert.Null(offEvents[0].Before); Assert.Null(offEvents[0].After);
            Assert.True(offEvents[1].ValuesCaptured); Assert.Equal("SA", edited.RecordInfo.CreatedBy);
            var replay = await masters.SaveAsync(session, "bf", saved.Id, offRequest, ct);
            Assert.Equal(edited.Version, replay.Version);
            Assert.Equal(2, (await masters.AuditAsync(session, "bf", saved.Id, 0, ct)).Entries.Count);
            await masters.DeleteAsync(session, "bf", saved.Id, new(replay.Version), ct);
            var afterDelete = await masters.SaveAsync(session, "bf", null, Request(await masters.FormAsync(session, "bf", null, ct), name), ct);
            keys.Add(afterDelete.Id);
            Assert.NotEqual(saved.Id, afterDelete.Id);
            await Database.ExecuteAsync(connection, null, "UPDATE webpoc.MasterRegistration SET CaptureAuditValues=1 WHERE Id='bf'", ct);
            var on = await masters.FormAsync(session, "bf", afterDelete.Id, ct);
            await masters.SaveAsync(session, "bf", afterDelete.Id, Request(on, name + "y"), ct);
            var resumed = (await masters.AuditAsync(session, "bf", afterDelete.Id, 0, ct)).Entries[0];
            Assert.True(resumed.ValuesCaptured); Assert.Equal(name, resumed.Before!["Name"]); Assert.Equal(name + "y", resumed.After!["Name"]);
        }
        finally
        {
            await Cleanup(database, "bf", "BFMast", keys);
            await Database.ExecuteAsync(connection, null, "UPDATE webpoc.MasterRegistration SET CaptureAuditValues=@policy WHERE Id='bf'",
                CancellationToken.None, ("@policy", originalPolicy == "True"));
        }
    }

    [Theory]
    [InlineData("bf")]
    [InlineData("gsm")]
    public async Task Master_permissions_are_independent_of_Sales_and_protect_fields_and_read_only_contexts(string id)
    {
        var (_, masters, session) = await Services();
        var ct = TestContext.Current.CancellationToken;
        var withoutSales = session with { Capabilities = new(false, false, false, false, false, false, false) };
        var form = await masters.FormAsync(withoutSales, id, null, ct);
        Assert.True(form.Definition.Capabilities.Add);
        Assert.NotNull(await masters.LookupCreateAsync(withoutSales, id, ct));
        Assert.Null(await masters.LookupCreateAsync(session, "order-types", ct));
        var denied = await Assert.ThrowsAsync<ApiFault>(() => masters.FormAsync(session with { Username = "NO-MASTER" }, id, null, ct));
        Assert.Equal(403, denied.Status);
        var readOnly = session with { ReadOnly = true };
        Assert.False((await masters.ListAsync(readOnly, id, null, 0, ct)).Definition.Capabilities.Add);
        Assert.Null(await masters.LookupCreateAsync(readOnly, id, ct));
        Assert.Equal(403, (await Assert.ThrowsAsync<ApiFault>(() => masters.FormAsync(readOnly, id, null, ct))).Status);
        Assert.Equal("required_field", (await Assert.ThrowsAsync<ApiFault>(() =>
            masters.SaveAsync(session, id, null, Request(form, "   "), ct))).Code);
        Assert.Equal("invalid_field", (await Assert.ThrowsAsync<ApiFault>(() =>
            masters.SaveAsync(session, id, null, Request(form, new string('x', 36)), ct))).Code);
        var forged = Request(form, "master-test-forged") with { Values = new() { ["Name"] = "master-test-forged", ["Code"] = "HO9999" } };
        Assert.Equal("unknown_master_field", (await Assert.ThrowsAsync<ApiFault>(() =>
            masters.SaveAsync(session, id, null, forged, ct))).Code);
    }

    [Fact]
    public async Task Configured_lookup_advertises_master_and_resolves_a_new_reference()
    {
        var (database, masters, session) = await Services();
        var ct = TestContext.Current.CancellationToken;
        const string lookupId = "bf";
        var lookups = new LookupService(database, [new SalesLookupAccessPolicy()], masters);
        var definition = await lookups.DefinitionAsync(session, lookupId, ct);
        Assert.Equal(lookupId, definition.Create?.MasterId);
        var form = await masters.FormAsync(session, definition.Create!.MasterId, null, ct);
        var name = "master-test-" + Guid.NewGuid().ToString("N")[..10];
        var saved = await masters.SaveAsync(session, definition.Create.MasterId, null, Request(form, name), ct);
        try
        {
            var resolved = await lookups.ResolveAsync(session, lookupId, new([saved.Id]), ct);
            Assert.Empty(resolved.MissingKeys);
            var option = Assert.Single(resolved.Options);
            Assert.Equal(saved.Id, option.Key);
            Assert.Contains(name, option.Label);
            Assert.Null((await lookups.DefinitionAsync(session with { ReadOnly = true }, lookupId, ct)).Create);
        }
        finally { await Cleanup(database, lookupId, "BFMast", [saved.Id]); }
    }

    [Fact]
    public async Task Sales_header_party_lookups_share_customer_account_creation_and_resolve_at_current_site()
    {
        var (database, masters, session) = await Services();
        var ct = TestContext.Current.CancellationToken;
        const string master = "customer-accounts";
        string[] ids = ["parties", "consignees", "delivery-parties"];
        string[] invoiceIds = ["sio-buyers", "sio-consignees", "sio-delivery"];
        var lookups = new LookupService(database,
            [new SalesLookupAccessPolicy(), new SalesInvoiceLookupAccessPolicy(database), new CustomerAccountLookupAccessPolicy(database, new()
                { DevelopmentWritesApproved = true, Company = session.Company, Site = session.Site })], masters);
        foreach (var id in ids.Concat(invoiceIds))
        {
            Assert.Equal(master, (await lookups.DefinitionAsync(session, id, ct)).Create?.MasterId);
            Assert.Null((await lookups.DefinitionAsync(session with { ReadOnly = true }, id, ct)).Create);
        }
        Assert.Null((await lookups.DefinitionAsync(session, "yes-no", ct)).Create);
        await using var db = await database.OpenAsync(false, ct);
        var group = Assert.Single(await Database.QueryAsync(db, null, """
                SELECT TOP (1) GroupCode,GroupNature FROM dbo.AcGroup WHERE Nature='Customer'
                AND NULLIF(RTRIM(GroupNature),'') IS NOT NULL ORDER BY GroupCode
                """, ct));
        var form = await masters.FormAsync(session, master, null, ct);
        Assert.Contains((await lookups.SearchAsync(session, "customer-account-groups", group["GroupCode"], 0, ct)).Options,
            option => option.Key == group["GroupCode"]);
        var tag = Guid.NewGuid().ToString("N")[..10];
        var name = "master-test-" + tag;
        var values = new Dictionary<string, string?> { ["Name"] = name, ["DisplayName"] = name, ["ManualCode"] = tag, ["GroupCode"] = group["GroupCode"] };
        SaveMasterRequest RequestFor(Dictionary<string, string?> fields) =>
            new(form.Definition.Version, null, Guid.NewGuid().ToString(), fields);
        Assert.Equal("invalid_customer_group", (await Assert.ThrowsAsync<ApiFault>(() =>
            masters.SaveAsync(session, master, null, RequestFor(new(values) { ["GroupCode"] = "NO-SUCH" }), ct))).Code);
        Assert.Equal("W", form.Definition.Defaults["Location"]);
        Assert.Equal("invalid_customer_location", (await Assert.ThrowsAsync<ApiFault>(() =>
            masters.SaveAsync(session, master, null, RequestFor(new(values) { ["Location"] = "X" }), ct))).Code);
        var request = RequestFor(values);
        var saved = await masters.SaveAsync(session, master, null, request, ct);
        try
        {
            Assert.Equal(saved.Id, (await masters.SaveAsync(session, master, null, request, ct)).Id);
            foreach (var id in ids)
            {
                var match = Assert.Single((await lookups.ResolveAsync(session, id, new([saved.Id]), ct)).Options);
                Assert.Equal(saved.Id, match.Key);
                Assert.Empty((await lookups.ResolveAsync(session with { Site = "D1", ReadOnly = true }, id, new([saved.Id]), ct)).Options);
            }
            // FrmAccountMaster defaults Location to W, so the new customer is a buyer for local against forms only.
            Assert.Single((await lookups.ResolveAsync(session, "sio-buyers",
                new([saved.Id], new Dictionary<string, string?> { ["form-scope"] = "LOCAL" }), ct)).Options);
            Assert.Empty((await lookups.ResolveAsync(session, "sio-buyers",
                new([saved.Id], new Dictionary<string, string?> { ["form-scope"] = "CENTRAL" }), ct)).Options);
            foreach (var id in invoiceIds.Skip(1)) Assert.Single((await lookups.ResolveAsync(session, id, new([saved.Id]), ct)).Options);
            var stored = Assert.Single(await Database.QueryAsync(db, null, """
                    SELECT s.GroupNature,s.Nature,s.SiteList,s.Location FROM dbo.SubGroup s
                    JOIN dbo.SubGroup2 d ON d.SubCode=s.SubCode WHERE s.SubCode=@key
                    """, ct, ("@key", saved.Id)));
            Assert.Equal(group["GroupNature"], stored["GroupNature"]);
            Assert.Equal("Customer", stored["Nature"]);
            Assert.Equal($"|{session.Site}|", stored["SiteList"]);
            Assert.Equal("W", stored["Location"]);
            Assert.Equal("W", stored["Location"]);
            Assert.Equal("master_duplicate", (await Assert.ThrowsAsync<ApiFault>(() =>
                masters.SaveAsync(session, master, null, RequestFor(new(values) { ["Name"] = name + "-other" }), ct))).Code);
        }
        finally
        {
            await Database.ExecuteAsync(db, null, """
                    DELETE d FROM dbo.SubGroup2 d JOIN dbo.SubGroup s ON s.SubCode=d.SubCode WHERE s.SubCode=@key AND s.Name=@name
                    """, CancellationToken.None, ("@key", saved.Id), ("@name", name));
            await Cleanup(database, master, "SubGroup", [saved.Id], "SubCode");
        }
    }

    [Theory]
    [InlineData("bf", "BFMast")]
    [InlineData("gsm", "GSMMast")]
    public async Task Concurrent_master_creates_do_not_duplicate_names_or_partially_write_audit(string id, string table)
    {
        var (database, masters, session) = await Services();
        var ct = TestContext.Current.CancellationToken;
        var form = await masters.FormAsync(session, id, null, ct);
        var name = "master-test-" + Guid.NewGuid().ToString("N")[..12];
        var keys = new List<string>();
        try
        {
            var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
            {
                try { return (Record: await masters.SaveAsync(session, id, null, Request(form, name), ct), Fault: (ApiFault?)null); }
                catch (ApiFault fault) { return (Record: (MasterRecordResponse?)null, Fault: fault); }
            }));
            var saved = Assert.Single(results, result => result.Record is not null).Record!;
            keys.Add(saved.Id);
            Assert.Equal(409, Assert.Single(results, result => result.Fault is not null).Fault!.Status);
            Assert.Single((await masters.ListAsync(session, id, name, 0, ct)).Records);
            await using var connection = await database.OpenAsync(false, ct);
            Assert.Single(await Database.QueryAsync(connection, null,
                "SELECT Id FROM webpoc.MasterAudit WHERE MasterId=@master AND RecordId=@key",
                ct, ("@master", id), ("@key", saved.Id)));
        }
        finally { await Cleanup(database, id, table, keys); }
    }

    [Theory]
    [InlineData("bf", "BFMast", "BF")]
    [InlineData("gsm", "GSMMast", "GSM")]
    public async Task Referenced_masters_cannot_be_deleted_and_no_audit_is_written_on_failure(string id, string table, string field)
    {
        var (database, masters, session) = await Services();
        var ct = TestContext.Current.CancellationToken;
        await using var connection = await database.OpenAsync(false, ct);
        var referenced = Assert.Single(await Database.QueryAsync(connection, null,
            $"SELECT TOP (1) m.Code FROM dbo.[{table}] m WHERE EXISTS(SELECT 1 FROM dbo.SOrdDet d WHERE d.[{field}]=m.Code)", ct));
        var key = referenced["Code"]!;
        var form = await masters.FormAsync(session, id, key, ct);
        var before = await Database.QueryAsync(connection, null,
            "SELECT Id FROM webpoc.MasterAudit WHERE MasterId=@master AND RecordId=@key", ct, ("@master", id), ("@key", key));
        Assert.Equal("master_in_use", (await Assert.ThrowsAsync<ApiFault>(() =>
            masters.DeleteAsync(session, id, key, new(form.Record!.Version), ct))).Code);
        Assert.Equal(form.Record!.Version, (await masters.FormAsync(session, id, key, ct)).Record!.Version);
        var after = await Database.QueryAsync(connection, null,
            "SELECT Id FROM webpoc.MasterAudit WHERE MasterId=@master AND RecordId=@key", ct, ("@master", id), ("@key", key));
        Assert.Equal(before.Count, after.Count);
    }

    [Fact]
    public async Task Reviewed_scalar_revisions_persist_new_fields_reject_stale_forms_and_preserve_hidden_values()
    {
        var (database, masters, session) = await Services();
        var ct = TestContext.Current.CancellationToken;
        var keys = new List<string>();
        var original = await masters.FormAsync(session, "bf", null, ct);
        var revision = original.Definition.Revision + 1;
        var name = "master-test-" + Guid.NewGuid().ToString("N")[..12];
        await using var connection = await database.OpenAsync(false, ct);
        var shape = Assert.Single(await Database.QueryAsync(connection, null,
            "SELECT COL_LENGTH('dbo.BFMast','WebPocMasterTestNote') AS Length", ct));
        Assert.Null(shape["Length"]);
        try
        {
            await Database.ExecuteAsync(connection, null,
                """
                SET XACT_ABORT ON;
                BEGIN TRAN;
                ALTER TABLE dbo.BFMast ADD WebPocMasterTestNote varchar(60) NULL;
                INSERT INTO webpoc.MasterDefinition(MasterId,Revision,Title,TableName,KeyColumn,NameColumn,MenuModule,MenuName,Handler,PublishedBy,Scope)
                  SELECT MasterId,@revision,Title,TableName,KeyColumn,NameColumn,MenuModule,MenuName,Handler,'integration-test',Scope
                  FROM webpoc.MasterDefinition WHERE MasterId='bf' AND Revision=@original;
                INSERT INTO webpoc.MasterField(MasterId,Revision,ColumnName,Label,Position,Required,DefaultValue,MaxLength)
                  SELECT MasterId,@revision,ColumnName,Label,Position,Required,DefaultValue,MaxLength FROM webpoc.MasterField
                  WHERE MasterId='bf' AND Revision=@original;
                INSERT INTO webpoc.MasterField(MasterId,Revision,ColumnName,Label,Position,Required,DefaultValue)
                  VALUES('bf',@revision,'WebPocMasterTestNote','Pilot note',20,0,'Default note');
                UPDATE webpoc.MasterRegistration SET ActiveRevision=@revision WHERE Id='bf';
                COMMIT;
                """, ct, ("@revision", revision), ("@original", original.Definition.Revision));
            var updated = await masters.FormAsync(session, "bf", null, ct);
            Assert.Equal("Default note", updated.Definition.Defaults["WebPocMasterTestNote"]);
            Assert.Equal("master_metadata_changed", (await Assert.ThrowsAsync<ApiFault>(() =>
                masters.SaveAsync(session, "bf", null, Request(original, name), ct))).Code);
            var request = Request(updated, name);
            request.Values["WebPocMasterTestNote"] = "Stored value";
            var saved = await masters.SaveAsync(session, "bf", null, request, ct);
            keys.Add(saved.Id);
            Assert.Equal("Stored value", saved.Values["WebPocMasterTestNote"]);
            await Database.ExecuteAsync(connection, null,
                """
                BEGIN TRAN;
                INSERT INTO webpoc.MasterDefinition(MasterId,Revision,Title,TableName,KeyColumn,NameColumn,MenuModule,MenuName,Handler,PublishedBy,Scope)
                  SELECT MasterId,@next,Title,TableName,KeyColumn,NameColumn,MenuModule,MenuName,Handler,'integration-test',Scope
                  FROM webpoc.MasterDefinition WHERE MasterId='bf' AND Revision=@revision;
                INSERT INTO webpoc.MasterField(MasterId,Revision,ColumnName,Label,Position,Required,DefaultValue,MaxLength)
                  SELECT MasterId,@next,ColumnName,Label,Position,Required,DefaultValue,MaxLength FROM webpoc.MasterField
                  WHERE MasterId='bf' AND Revision=@revision AND ColumnName<>'WebPocMasterTestNote';
                UPDATE webpoc.MasterRegistration SET ActiveRevision=@next WHERE Id='bf';
                COMMIT;
                """, ct, ("@revision", revision), ("@next", revision + 1));
            var hidden = await masters.FormAsync(session, "bf", saved.Id, ct);
            Assert.DoesNotContain(hidden.Definition.Fields, field => field.Key == "WebPocMasterTestNote");
            await masters.SaveAsync(session, "bf", saved.Id, Request(hidden, name + "x"), ct);
            var stored = Assert.Single(await Database.QueryAsync(connection, null,
                "SELECT WebPocMasterTestNote FROM dbo.BFMast WHERE Code=@key", ct, ("@key", saved.Id)));
            Assert.Equal("Stored value", stored["WebPocMasterTestNote"]);
        }
        finally
        {
            await Cleanup(database, "bf", "BFMast", keys);
            await Database.ExecuteAsync(connection, null,
                """
                SET XACT_ABORT ON;
                BEGIN TRAN;
                UPDATE webpoc.MasterRegistration SET ActiveRevision=@original WHERE Id='bf';
                DELETE FROM webpoc.MasterField WHERE MasterId='bf' AND Revision IN (@revision,@next);
                DELETE FROM webpoc.MasterDefinition WHERE MasterId='bf' AND Revision IN (@revision,@next) AND PublishedBy='integration-test';
                IF COL_LENGTH('dbo.BFMast','WebPocMasterTestNote') IS NOT NULL
                    ALTER TABLE dbo.BFMast DROP COLUMN WebPocMasterTestNote;
                COMMIT;
                """, CancellationToken.None, ("@original", original.Definition.Revision),
                ("@revision", revision), ("@next", revision + 1));
        }
    }
}
