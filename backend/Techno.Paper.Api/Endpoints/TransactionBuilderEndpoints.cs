using Techno.Paper.Api.Services;

namespace Techno.Paper.Api.Endpoints;

public static class TransactionBuilderEndpoints
{
    public static void MapTransactionBuilder(this WebApplication app)
    {
        var api = app.MapGroup("/api/transaction-builder").RequireAuthorization().WithTags("Transaction Builder");
        api.MapGet("/sales-order", async (HttpContext context, IIdentityService identity,
            ITransactionBuilderService builder, CancellationToken ct) =>
            TypedResults.Ok(await builder.GetAsync(await identity.CurrentAsync(context, ct), ct)))
            .WithName("GetSalesOrderDefinition").WithSummary("Discover Sales Order fields and read the published definition");
        api.MapPost("/sales-order/preview", async (PreviewBuilderRuleRequest request, HttpContext context,
            IIdentityService identity, ITransactionBuilderService builder, CancellationToken ct) =>
            TypedResults.Ok(await builder.PreviewAsync(await identity.CurrentAsync(context, ct), request, ct)))
            .WithName("PreviewSalesOrderRule").WithSummary("Evaluate a draft rule against a sample without writing");
        api.MapPut("/sales-order", async (PublishBuilderRequest request, HttpContext context, IIdentityService identity,
            ITransactionBuilderService builder, CancellationToken ct) =>
            TypedResults.Ok(await builder.PublishAsync(await identity.CurrentAsync(context, ct), request, ct)))
            .WithName("PublishSalesOrderDefinition").WithSummary("Publish the complete Sales Order field and rule definition");
    }
}
