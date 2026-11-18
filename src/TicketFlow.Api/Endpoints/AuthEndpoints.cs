using TicketFlow.Api.Auth;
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
                ICommandHandler<RegisterCommand, AuthSession> handler,
                HttpContext http,
                CancellationToken ct) =>
            (await handler.Handle(command, ct)).Match(http.SignIn))
            .Validate<RegisterCommand>()
            .Produces<AuthResponse>()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequireRateLimiting(RateLimitPolicies.Auth)
            .WithSummary("Create a customer account; returns an access token and sets the refresh token cookie");

        group.MapPost("/login", async (
                LoginCommand command,
                ICommandHandler<LoginCommand, AuthSession> handler,
                HttpContext http,
                CancellationToken ct) =>
            (await handler.Handle(command, ct)).Match(http.SignIn))
            .Validate<LoginCommand>()
            .Produces<AuthResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .RequireRateLimiting(RateLimitPolicies.Auth)
            .WithSummary("Exchange credentials for a short-lived access token; sets the refresh token cookie");

        group.MapPost("/refresh", async (
                ICommandHandler<RefreshSessionCommand, AuthSession> handler,
                HttpContext http,
                CancellationToken ct) =>
            {
                var result = await handler.Handle(new RefreshSessionCommand(http.ReadRefreshToken()), ct);
                if (result.IsFailure)
                {
                    http.DeleteRefreshToken();
                }

                return result.Match(http.SignIn);
            })
            .AddEndpointFilter<RequireCsrfHeaderFilter>()
            .Produces<AuthResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithSummary($"Rotate the refresh token cookie and return a new access token (requires the {RequireCsrfHeaderFilter.HeaderName} header)");

        group.MapPost("/logout", async (
                ICommandHandler<LogoutCommand, bool> handler,
                HttpContext http,
                CancellationToken ct) =>
            {
                await handler.Handle(new LogoutCommand(http.ReadRefreshToken()), ct);
                http.DeleteRefreshToken();
                return TypedResults.NoContent();
            })
            .AddEndpointFilter<RequireCsrfHeaderFilter>()
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Revoke the refresh token family of this session and clear the cookie");

        return app;
    }
}
