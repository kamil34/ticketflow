using TicketFlow.Api.Common;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Auth;

namespace TicketFlow.Api.Endpoints;

internal static class AuthEndpoints
{
    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/auth").WithTags("Auth");

        group.MapPost("/register", async (
                RegisterCommand command,
                ICommandHandler<RegisterCommand, AuthResponse> handler,
                CancellationToken ct) =>
            (await handler.Handle(command, ct)).Match(response => TypedResults.Ok(response)))
            .Validate<RegisterCommand>()
            .Produces<AuthResponse>()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequireRateLimiting(RateLimitPolicies.Auth)
            .WithSummary("Create a customer account and return an access token");

        group.MapPost("/login", async (
                LoginCommand command,
                ICommandHandler<LoginCommand, AuthResponse> handler,
                CancellationToken ct) =>
            (await handler.Handle(command, ct)).Match(response => TypedResults.Ok(response)))
            .Validate<LoginCommand>()
            .Produces<AuthResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .RequireRateLimiting(RateLimitPolicies.Auth)
            .WithSummary("Exchange credentials for a JWT access token");

        return app;
    }
}
