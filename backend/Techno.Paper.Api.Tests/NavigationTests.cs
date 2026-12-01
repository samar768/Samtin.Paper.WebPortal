using Microsoft.AspNetCore.Builder;
using Techno.Paper.Api.Domain;
using Techno.Paper.Api.Infrastructure;
using Techno.Paper.Api.Middleware;
using Techno.Paper.Api.Services;

namespace Techno.Paper.Api.Tests;

public sealed class NavigationTests
{
    [Fact]
    public async Task Permission_only_write_mode_grants_and_revokes_for_a_test_account()
    {
        var control = Environment.GetEnvironmentVariable("PAPER_POC_PERMISSION_TEST_CONTROL");
        Assert.SkipWhen(string.IsNullOrEmpty(control), "Requires an explicitly approved disposable control database.");
        var connectionString = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(control!);
        Assert.Equal("EcoTech_Comp", connectionString.InitialCatalog);
        var options = new PocOptions
        {
            ControlConnection = connectionString.ConnectionString,
            UserAdministrationAdministrator = "SA",
            EnableUserPermissionWrites = true
        };
        var database = new Database(options);
        var ct = TestContext.Current.CancellationToken;
        var session = new SessionResponse("SA", options.Company, "", options.Site, "", "", "", "",
            new(false, false, false, false, false, false, false, false));
        var host = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" }).Environment;
        var service = new UserAdministrationService(database, options, host);
        Assert.True((await service.ListAsync(session, true, null, 0, ct)).CanEditPermissions);
        Assert.False((await service.ListAsync(session with { ReadOnly = true }, true, null, 0, ct)).CanEditPermissions);

        var username = $"UT{Guid.NewGuid():N}"[..10].ToUpperInvariant();
        await using var connection = await database.OpenAsync(true, ct);
        await Database.ExecuteAsync(connection, null,
            "INSERT dbo.UserMast(Code,User_Name,Description,PassWd,Admin) VALUES(NULL,@user,'Portal permission test',NULL,'N')",
            ct, ("@user", username));
        try
        {
            const string menu = "OrderToolStripMenuItem";
            async Task<ManagedGrant> Grant() => Assert.Single(await service.GrantsAsync(session, username, ct),
                row => row.Module == "Sales" && row.Name == menu);
            var before = await Grant();
            Assert.False(before.Locked);
            Assert.Null(before.Active);
            await service.UpdateGrantAsync(session, username, new("Sales", menu, true, true, true, true, true, before.Version), ct);
            var granted = await Grant();
            Assert.True(granted.Active);
            Assert.Equal("AEDP", granted.Rights);
            await service.UpdateGrantAsync(session, username, new("Sales", menu, null, false, false, false, false, granted.Version), ct);
            Assert.Null((await Grant()).Active);
            var audit = await Database.QueryAsync(connection, null,
                "SELECT Operation FROM webpoc.UserAdministrationAudit WHERE TargetUser=@user", ct, ("@user", username));
            Assert.Equal(2, audit.Count);
        }
        finally
        {
            await Database.ExecuteAsync(connection, null, """
                DELETE dbo.User_Permission WHERE UserName=@user AND Comp_Code=@company AND MnuModule='Sales' AND MnuName='OrderToolStripMenuItem';
                DELETE dbo.UserMast WHERE User_Name=@user AND Description='Portal permission test';
                """, CancellationToken.None, ("@user", username), ("@company", options.Company));
        }
    }

    private static readonly HashSet<string> NoRestrictions = new(StringComparer.OrdinalIgnoreCase);
    private static MenuGrant Menu(string name, string parent = "", bool active = true,
        string module = "Sales", string placement = "Sales", int order = 1, string permission = "AEDP") =>
        new(module, name, name, parent, placement, order, permission, active);

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    public void Transaction_builder_uses_the_same_utility_menu_and_api_access_policy(bool metadataAdmin, bool readOnly, bool visible)
    {
        var session = new SessionResponse("tester", "26", "", "HO", "", "", "", "",
            new(true, false, false, false, false, false, metadataAdmin)) { ReadOnly = readOnly };
        var desktop = NavigationRules.Build([Menu("ExistingUtility", module: "Utility", placement: "UTILITY")], NoRestrictions);
        var result = NavigationRules.WithTransactionBuilder(desktop, session);
        var utility = Assert.Single(result.Modules);
        Assert.Contains(utility.Items, item => item.Key == "Utility:ExistingUtility");
        Assert.Equal(visible, utility.Items.Any(item => item.Implemented && item.Href == "/dashboard/utility/transaction-builder"));
    }

    [Fact]
    public void Placement_and_parent_relationships_match_desktop_not_execution_dll()
    {
        var result = NavigationRules.Build([
            Menu("Order"), Menu("MnuSaleOrder", "Order", order: 2),
            Menu("Extra", "Order", module: "Customized", order: 3)], NoRestrictions);
        var module = Assert.Single(result.Modules);
        Assert.Equal("Sales", module.Key);
        Assert.Equal("Sales:Order", module.Items[2].ParentKey);
        Assert.Equal("/dashboard/sale-order", module.Items[1].Href);
        Assert.True(module.Items[1].Implemented);
        Assert.False(module.Items[2].Implemented);
        Assert.Contains("menu=Customized%3AExtra", module.Items[2].Href);
    }

    [Fact]
    public void Inactive_or_system_restricted_ancestors_hide_their_descendants()
    {
        var rows = new[] { Menu("Order"), Menu("MnuSaleOrder", "Order") };
        Assert.Empty(NavigationRules.Build(rows, new HashSet<string> { "Sales:Order" }).Modules);
        Assert.Empty(NavigationRules.Build([Menu("Order", active: false), rows[1]], NoRestrictions).Modules);
    }

    [Fact]
    public void View_only_menu_is_visible_but_no_ungranted_module_is_invented()
    {
        var result = NavigationRules.Build([Menu("MnuSaleOrder", permission: "")], NoRestrictions);
        Assert.Single(result.Modules);
        Assert.Single(result.Modules[0].Items);
    }

    [Fact]
    public void Registered_master_routes_reuse_existing_menu_visibility_and_ancestor_restrictions()
    {
        var rows = new[] { Menu("General", module: "Master", placement: "Master"),
            Menu("MnuBFMaster", "General", module: "Master", placement: "Master") };
        var routes = new Dictionary<string, string> { ["Master:MnuBFMaster"] = "bf" };
        var item = Assert.Single(NavigationRules.Build(rows, NoRestrictions, routes).Modules[0].Items,
            item => item.Key == "Master:MnuBFMaster");
        Assert.True(item.Implemented);
        Assert.Equal("/dashboard/masters/bf", item.Href);
        Assert.Empty(NavigationRules.Build(rows, new HashSet<string> { "Master:General" }, routes).Modules);
    }

    [Fact]
    public void Conflicting_grants_are_not_merged_or_given_admin_bypass()
    {
        Assert.Throws<PolicyConflictException>(() =>
            NavigationRules.Build([Menu("Order"), Menu("Order", permission: "")], NoRestrictions));
    }

    [Fact]
    public void Orphan_is_hidden_with_warning_and_cycle_is_an_explicit_failure()
    {
        var orphan = NavigationRules.Build([Menu("Child", "Missing")], NoRestrictions);
        Assert.Empty(orphan.Modules);
        Assert.Single(orphan.Warnings);
        Assert.Throws<ApiFault>(() => NavigationRules.Build([Menu("One", "Two"), Menu("Two", "One")], NoRestrictions));
    }

    [Fact]
    public void Utility_user_administration_uses_its_own_desktop_parent_and_routes()
    {
        var rows = new[] { Menu("MnuManageUser", module: "Utility", placement: "Utility"),
            Menu("MnuUserMaster", "MnuManageUser", module: "Utility", placement: "Utility"),
            Menu("MnuUserPermission", "MnuManageUser", module: "Utility", placement: "Utility") };
        var menus = Assert.Single(NavigationRules.Build(rows, NoRestrictions).Modules).Items;
        Assert.Contains(menus, item => item.Href == "/dashboard/manage-users/users" && item.ParentKey == "Utility:MnuManageUser");
        Assert.Contains(menus, item => item.Href == "/dashboard/manage-users/permissions" && item.ParentKey == "Utility:MnuManageUser");
        Assert.Empty(NavigationRules.Build(rows, new HashSet<string> { "Utility:MnuManageUser" }).Modules);
    }

    [Fact]
    public void Sales_authorization_stops_when_its_parent_grant_is_removed_or_restricted()
    {
        var order = Menu("MnuSaleOrder", "Orders");
        var parent = Menu("Orders");
        Assert.True(NavigationRules.HasVisibleMenu(new([order, parent], NoRestrictions), "Sales", order.Name));
        Assert.False(NavigationRules.HasVisibleMenu(new([order], NoRestrictions), "Sales", order.Name));
        Assert.False(NavigationRules.HasVisibleMenu(new([order, parent], new HashSet<string> { "Sales:Orders" }), "Sales", order.Name));
    }

    [Fact]
    public void New_and_reset_passwords_round_trip_the_existing_Windows_compatible_verifier()
    {
        const string password = "Synthetic!2026-pass";
        var encoded = UserAdministrationRules.EncodePassword("TESTA", password);
        Assert.True(LegacyCredentials.Verify("TESTA", password, encoded));
        Assert.False(LegacyCredentials.Verify("TESTA", "TESTA", encoded));
        Assert.Throws<ApiFault>(() => UserAdministrationRules.EncodePassword("TESTA", "Testa123456789!"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("TESTA")]
    [InlineData("Synthetic!2026-pass")]
    public void Removed_accounts_do_not_authenticate(string password)
    {
        Assert.False(LegacyCredentials.Verify("TESTA", password, UserAdministrationRules.ArchivedCredential));
    }
}
