using Microsoft.AspNetCore.Mvc;
using Techno.Paper.Api.Services;

namespace Techno.Paper.Api.Endpoints;

public static class UserAdministrationEndpoints
{
    public static void MapUserAdministration(this WebApplication app)
    {
        var api = app.MapGroup("/api/user-administration").RequireAuthorization().WithTags("User administration");
        api.MapGet("/users", async (bool? permissions, string? search, int? page, HttpContext context,
            IIdentityService identity, IUserAdministrationService users, CancellationToken ct) =>
            TypedResults.Ok(await users.ListAsync(await identity.CurrentAsync(context, ct), permissions == true, search, page ?? 0, ct)))
            .WithSummary("Search ERP users");
        api.MapGet("/users/{username}", async (string username, HttpContext context, IIdentityService identity,
            IUserAdministrationService users, CancellationToken ct) =>
            TypedResults.Ok(await users.GetAsync(await identity.CurrentAsync(context, ct), username, ct)))
            .WithSummary("Read an ERP user profile");
        api.MapPost("/users", async (CreateManagedUserRequest request, HttpContext context, IIdentityService identity,
            IUserAdministrationService users, CancellationToken ct) =>
        {
            var user = await users.CreateAsync(await identity.CurrentAsync(context, ct), request, ct);
            return TypedResults.Created($"/api/user-administration/users/{Uri.EscapeDataString(user.Username)}", user);
        }).WithSummary("Create a shared Windows ERP user");
        api.MapPut("/users/{username}", async (string username, UpdateManagedUserRequest request, HttpContext context,
            IIdentityService identity, IUserAdministrationService users, CancellationToken ct) =>
            TypedResults.Ok(await users.UpdateAsync(await identity.CurrentAsync(context, ct), username, request, ct)))
            .WithSummary("Update an ERP profile and its current-company site access");
        api.MapDelete("/users/{username}", async (string username, [FromBody] DeleteManagedUserRequest request,
            HttpContext context, IIdentityService identity, IUserAdministrationService users, CancellationToken ct) =>
        {
            await users.DeleteAsync(await identity.CurrentAsync(context, ct), username, request, ct);
            return TypedResults.NoContent();
        }).WithSummary("Remove login access while retaining the shared ERP user key");
        api.MapPut("/users/{username}/password", async (string username, ResetManagedPasswordRequest request, HttpContext context,
            IIdentityService identity, IUserAdministrationService users, CancellationToken ct) =>
        {
            await users.ResetAsync(await identity.CurrentAsync(context, ct), username, request, ct);
            return TypedResults.NoContent();
        }).WithSummary("Set a new Windows-compatible password and revoke portal sessions");
        api.MapGet("/users/{username}/grants", async (string username, HttpContext context,
            IIdentityService identity, IUserAdministrationService users, CancellationToken ct) =>
            TypedResults.Ok(await users.GrantsAsync(await identity.CurrentAsync(context, ct), username, ct)))
            .WithSummary("Read menu permissions in the current company");
        api.MapPut("/users/{username}/grants", async (string username, UpdateManagedGrantRequest request, HttpContext context,
            IIdentityService identity, IUserAdministrationService users, CancellationToken ct) =>
        {
            await users.UpdateGrantAsync(await identity.CurrentAsync(context, ct), username, request, ct);
            return TypedResults.NoContent();
        }).WithSummary("Set or remove a single company menu permission");
    }
}
