using System.Text.Json;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;
using TicketFlow.Api.Common;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Auth;

namespace TicketFlow.Api.Endpoints;

internal static class AccountEndpoints
{
    public static IEndpointRouteBuilder MapAccountEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPut("/api/account/profile", async (
                UpdateProfileCommand command,
                ICommandHandler<UpdateProfileCommand, UserDto> handler,
                CancellationToken ct) =>
            (await handler.Handle(command, ct)).Match(user => TypedResults.Ok(user)))
            .Validate<UpdateProfileCommand>()
            .RequireAuthorization()
            .WithTags("Account")
            .Produces<UserDto>()
            .WithSummary("Change the display name");

        app.MapPost("/api/account/email-verification", async (
                ICommandHandler<RequestEmailVerificationCommand, bool> handler,
                CancellationToken ct) =>
            (await handler.Handle(new RequestEmailVerificationCommand(), ct)).Match(_ => TypedResults.Accepted((string?)null)))
            .RequireAuthorization()
            .RequireRateLimiting(RateLimitPolicies.Auth)
            .WithTags("Account")
            .Produces(StatusCodes.Status202Accepted)
            .WithSummary("E-mail a link that confirms the address (at most one per 2 minutes)");

        app.MapPost("/api/account/email-verification/confirm", async (
                VerifyEmailCommand command,
                ICommandHandler<VerifyEmailCommand, bool> handler,
                CancellationToken ct) =>
            (await handler.Handle(command, ct)).Match(_ => TypedResults.NoContent()))
            .Validate<VerifyEmailCommand>()
            .RequireAuthorization()
            .RequireRateLimiting(RateLimitPolicies.Auth)
            .WithTags("Account")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .WithSummary("Confirm the address with the e-mailed token, signed in to the same account");

        app.MapGet("/api/account/export", async (
                IQueryHandler<ExportAccountDataQuery, AccountDataExport> handler,
                HttpContext http,
                CancellationToken ct) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return (await handler.Handle(new ExportAccountDataQuery(), ct)).Match(data => TypedResults.File(
                    JsonSerializer.SerializeToUtf8Bytes(data, http.RequestServices.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions),
                    "application/json", $"ticketflow-data-{data.ExportedAt:yyyy-MM-dd}.json"));
            })
            .RequireAuthorization()
            .RequireRateLimiting(RateLimitPolicies.Auth) // a heavy query: not something to call in a loop
            .WithTags("Account")
            .Produces<AccountDataExport>()
            .WithSummary("Everything stored about the account, as a JSON file");

        return app;
    }
}
