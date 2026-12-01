using Microsoft.AspNetCore.Http.HttpResults;
using Techno.Paper.Api.Services;

namespace Techno.Paper.Api.Endpoints;

public static class InvoiceEndpoints
{
    public static void MapInvoices(this WebApplication app)
    {
        var invoices = app.MapGroup("/api/invoices").RequireAuthorization();
        invoices.MapGet("", async (string? profile, string? search, int? page, int? pageSize, bool? oldestFirst,
            HttpContext context, IIdentityService identity, IInvoiceService service, CancellationToken ct) =>
            TypedResults.Ok(await service.ListAsync(await identity.CurrentAsync(context, ct), profile, search,
                page ?? 0, pageSize ?? 25, oldestFirst ?? false, ct)))
            .WithName("ListSalesInvoices")
            .WithSummary("Find authorized Sales Invoices")
            .WithDescription("Searches saved invoice references, buyer, voucher and serial number inside the active ERP context.");
        invoices.MapGet("/record", async (string id, string? profile, HttpContext context, IIdentityService identity,
            IInvoiceService service, CancellationToken ct) =>
            TypedResults.Ok(await service.GetAsync(await identity.CurrentAsync(context, ct), profile, id, ct)))
            .WithName("GetSalesInvoice")
            .WithSummary("Read a saved Sales Invoice")
            .WithDescription("Returns the saved header and lines. Historical SBO records do not infer a General or Other subtype.")
            .ProducesProblem(StatusCodes.Status404NotFound);
        invoices.MapGet("/{profile}/voucher-types", async (string profile, HttpContext context, IIdentityService identity,
            IInvoiceService service, CancellationToken ct) =>
            TypedResults.Ok(await service.VoucherTypesAsync(await identity.CurrentAsync(context, ct), SalesInvoiceProfiles.Find(profile).Id, ct)))
            .WithName("ListInvoiceVoucherTypes").WithSummary("List configured Windows invoice voucher types for an entry profile")
            .ProducesProblem(StatusCodes.Status403Forbidden);
        invoices.MapPost("/general/preview", async (GeneralInvoicePreviewRequest request, HttpContext context,
            IIdentityService identity, IInvoiceService service, CancellationToken ct) =>
            TypedResults.Ok(await service.PreviewGeneralAsync(await identity.CurrentAsync(context, ct), request, ct)))
            .WithName("PreviewGeneralInvoice")
            .WithSummary("Preview General invoice quantities and gross amounts")
            .WithDescription("Requires General invoice Add access. Does not reserve numbers, save, calculate tax or post.")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);


        // Other, Reel and Sheet entry share one route shape; {profile} selects the Windows form being reproduced.
        var entry = invoices.MapGroup("/{profile}");
        entry.MapGet("/new", async (string profile, string? voucher, HttpContext context, IIdentityService identity, ISalesInvoiceService service,
            CancellationToken ct) => TypedResults.Ok(await service.NewAsync(await identity.CurrentAsync(context, ct), SalesInvoiceProfiles.Find(profile), voucher, ct)))
            .WithName("NewSalesInvoice").WithSummary("Start a Sales Invoice (Other, Reel or Sheet) with Windows Add defaults")
            .WithDescription("Returns provisional numbers that are only allocated by Save, the selected voucher's tax structure and terms.")
            .ProducesProblem(StatusCodes.Status403Forbidden);
        entry.MapGet("/document", async (string profile, string id, HttpContext context, IIdentityService identity, ISalesInvoiceService service,
            CancellationToken ct) => TypedResults.Ok(await service.GetAsync(await identity.CurrentAsync(context, ct), SalesInvoiceProfiles.Find(profile), id, ct)))
            .WithName("GetSalesInvoiceDocument").WithSummary("Read an editable Sales Invoice")
            .ProducesProblem(StatusCodes.Status404NotFound);
        entry.MapPost("/calculate", async (string profile, string? id, SalesInvoiceRequest request, HttpContext context, IIdentityService identity,
            ISalesInvoiceService service, CancellationToken ct) =>
            TypedResults.Ok(await service.CalculateAsync(await identity.CurrentAsync(context, ct), SalesInvoiceProfiles.Find(profile), id, request, ct)))
            .WithName("CalculateSalesInvoice").WithSummary("Recalculate amounts, taxes, totals and credit without saving")
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
        entry.MapPost("", async (string profile, SalesInvoiceRequest request, HttpContext context, IIdentityService identity,
            ISalesInvoiceService service, CancellationToken ct) =>
        {
            var saved = await service.SaveAsync(await identity.CurrentAsync(context, ct), SalesInvoiceProfiles.Find(profile), null, request, ct);
            return TypedResults.Created($"/api/invoices/{saved.Profile}/document?id={Uri.EscapeDataString(saved.Id!)}", saved);
        }).WithName("CreateSalesInvoice").WithSummary("Save a new Sales Invoice with stock, tax form, terms and ledger posting")
            .WithDescription("Replays a matching idempotency key. Returns 409 confirmation_required with the pending confirmations when a Windows Yes/No prompt applies.")
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status422UnprocessableEntity);
        entry.MapPut("", async (string profile, string id, SalesInvoiceRequest request, HttpContext context, IIdentityService identity,
            ISalesInvoiceService service, CancellationToken ct) =>
            TypedResults.Ok(await service.SaveAsync(await identity.CurrentAsync(context, ct), SalesInvoiceProfiles.Find(profile), id, request, ct)))
            .WithName("UpdateSalesInvoice").WithSummary("Save changes to a Sales Invoice and repost it")
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status422UnprocessableEntity);
        entry.MapDelete("", async Task<NoContent> (string profile, string id, string version, HttpContext context, IIdentityService identity,
            ISalesInvoiceService service, CancellationToken ct) =>
        {
            await service.DeleteAsync(await identity.CurrentAsync(context, ct), SalesInvoiceProfiles.Find(profile), id, new DeleteSalesInvoiceRequest(version), ct);
            return TypedResults.NoContent();
        }).WithName("DeleteSalesInvoice").WithSummary("Delete a Sales Invoice and every posting it created")
            .ProducesProblem(StatusCodes.Status409Conflict);
        entry.MapGet("/orders", async (string profile, string party, HttpContext context, IIdentityService identity, ISalesInvoiceService service,
            CancellationToken ct) => TypedResults.Ok(await service.OrdersAsync(await identity.CurrentAsync(context, ct), SalesInvoiceProfiles.Find(profile), party, ct)))
            .WithName("ListSalesInvoiceOrders").WithSummary("Approved Other-type sales orders of the buyer with an open balance (Other only)");
        entry.MapPost("/order-lines", async (string profile, SalesInvoiceOrderLinesRequest request, HttpContext context, IIdentityService identity,
            ISalesInvoiceService service, CancellationToken ct) =>
            TypedResults.Ok(await service.OrderLinesAsync(await identity.CurrentAsync(context, ct), SalesInvoiceProfiles.Find(profile), request, ct)))
            .WithName("SalesInvoiceOrderLines").WithSummary("Open order balances as invoice lines with the order's tax values (Other only)");
        entry.MapGet("/reference", async (string profile, string kind, string key, string? id, string? date, HttpContext context,
            IIdentityService identity, ISalesInvoiceService service, CancellationToken ct) =>
            TypedResults.Ok(await service.ReferenceAsync(await identity.CurrentAsync(context, ct), SalesInvoiceProfiles.Find(profile), kind, key, id, date, ct)))
            .WithName("SalesInvoiceReferenceDefaults").WithSummary("Windows side effects of selecting a buyer, gate entry, delivery party, form or policy");
        entry.MapGet("/supplementary", async (string profile, string reference, HttpContext context, IIdentityService identity,
            ISalesInvoiceService service, CancellationToken ct) =>
            TypedResults.Ok(await service.SupplementaryAsync(await identity.CurrentAsync(context, ct), SalesInvoiceProfiles.Find(profile), reference, ct)))
            .WithName("SalesInvoiceSupplementary").WithSummary("Copy dispatch details, lines and tax structure from the reference invoice");
    }
}
