using Techno.Paper.Api.Domain;
using Techno.Paper.Api.Infrastructure;
using Techno.Paper.Api.Middleware;
using Techno.Paper.Api.Services;

namespace Techno.Paper.Api.Tests;

public sealed class ListingPreferencesTests
{
    [Fact]
    public void Defaults_preserve_existing_listing_and_return_independent_columns()
    {
        var defaults = ListingPolicy.Defaults();
        ListingPolicy.Validate(defaults);
        Assert.Equal(25, defaults.PageSize);
        Assert.Equal("date", defaults.SortColumn);
        Assert.Equal("desc", defaults.SortDirection);
        Assert.Equal(5, defaults.Columns.Count);
        Assert.All(defaults.Columns, column => Assert.True(column.Visible));
        Assert.NotSame(defaults.Columns, ListingPolicy.Defaults().Columns);
    }

    [Fact]
    public void Customization_accepts_reordering_hidden_columns_and_bounded_page_sizes()
    {
        var settings = ListingPolicy.Defaults();
        ListingPolicy.Validate(settings with
        {
            Columns = settings.Columns.Reverse().Select(c => c with { Visible = c.Id == "buyer", Width = 240 }).ToArray(),
            Density = "comfortable", PageSize = 100, SortColumn = "gross", SortDirection = "asc"
        });
    }

    [Fact]
    public void Invalid_settings_never_silently_replace_saved_preferences()
    {
        var settings = ListingPolicy.Defaults();
        ListingPreferences[] invalid =
        [
            settings with { SchemaVersion = 2 },
            settings with { Columns = [] },
            settings with { Columns = settings.Columns.Select(_ => settings.Columns[0]).ToArray() },
            settings with { Columns = settings.Columns.Select(c => c with { Visible = false }).ToArray() },
            settings with { Columns = settings.Columns.Select(c => c with { Width = 10000 }).ToArray() },
            settings with { Columns = settings.Columns.Select(c => c with { Id = "DocId" }).ToArray() },
            settings with { PageSize = 10000 },
            settings with { SortColumn = "date; DELETE FROM dbo.SOrd" },
            settings with { SortDirection = "descending" },
            settings with { Density = "unknown" }
        ];
        foreach (var value in invalid)
            Assert.Equal(400, Assert.Throws<ApiFault>(() => ListingPolicy.Validate(value)).Status);
    }

    [Theory]
    [InlineData("reference", "asc", "s.RecId ASC,s.DocId DESC")]
    [InlineData("date", "desc", "s.V_Date DESC,s.DocId DESC")]
    [InlineData("gross", "asc", "s.GAmount ASC,s.DocId DESC")]
    public void Sorting_uses_allowlisted_SQL_and_a_stable_tiebreaker(string key, string direction, string expected) =>
        Assert.Equal(expected, ListingPolicy.OrderBy(key, direction));

    [Fact]
    public void Invalid_sort_and_paging_are_rejected_before_SQL()
    {
        Assert.Throws<ApiFault>(() => ListingPolicy.OrderBy("s.DocId", "asc"));
        Assert.Throws<ApiFault>(() => ListingPolicy.OrderBy("date", "desc; DROP TABLE x"));
        Assert.Throws<ApiFault>(() => ListingPolicy.ValidatePageSize(26));
    }

    [Fact]
    public async Task Export_requires_view_and_print_and_rejects_invalid_status_before_sql()
    {
        var orders = new OrderService(null!, null!, new PocOptions(), null!, null!);
        var ct = TestContext.Current.CancellationToken;
        var session = ListingSession();
        Assert.Equal(403, (await Assert.ThrowsAsync<ApiFault>(() =>
            orders.ExportAsync(session with { Capabilities = session.Capabilities with { Print = false } }, "", "date", "desc", null, ct))).Status);
        Assert.Equal(403, (await Assert.ThrowsAsync<ApiFault>(() =>
            orders.ExportAsync(session with { Capabilities = session.Capabilities with { View = false } }, "", "date", "desc", null, ct))).Status);
        Assert.Equal(400, (await Assert.ThrowsAsync<ApiFault>(() =>
            orders.ListAsync(session, "", 0, ct, state: "unknown"))).Status);
    }

    [Fact]
    public async Task Close_requires_writable_approval_context_and_a_reason_and_command_before_sql()
    {
        var orders = new OrderService(null!, null!, new PocOptions { DevelopmentWritesApproved = true }, null!, null!);
        var ct = TestContext.Current.CancellationToken;
        var session = ListingSession();
        var request = new CloseOrderRequest("v1", "reason", Guid.NewGuid());
        Assert.Equal(403, (await Assert.ThrowsAsync<ApiFault>(() =>
            orders.CloseAsync(session with { ReadOnly = true }, "sample", request, ct))).Status);
        Assert.Equal(403, (await Assert.ThrowsAsync<ApiFault>(() =>
            orders.CloseReasonsAsync(session with { Capabilities = session.Capabilities with { Approve = false } }, "sample", ct))).Status);
        Assert.Equal(422, (await Assert.ThrowsAsync<ApiFault>(() =>
            orders.CloseAsync(session, "sample", request with { ReasonCode = "" }, ct))).Status);
        Assert.Equal(422, (await Assert.ThrowsAsync<ApiFault>(() =>
            orders.CloseAsync(session, "sample", request with { CommandId = Guid.Empty }, ct))).Status);
    }

    private static SessionResponse ListingSession() =>
        new("APPROVER", "TEST", "Test", "01", "2026", "26", "2026-01-01", "2026-12-31",
            new(true, false, false, false, true, false, false, true));
}
