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

        group.MapPost("/password-reset", async (
                RequestPasswordResetCommand command,
                ICommandHandler<RequestPasswordResetCommand, bool> handler,
                CancellationToken ct) =>
            (await handler.Handle(command, ct)).Match(_ => TypedResults.Accepted((string?)null)))
            .Validate<RequestPasswordResetCommand>()
            .Produces(StatusCodes.Status202Accepted)
            .RequireRateLimiting(RateLimitPolicies.Auth)
            .WithSummary("E-mail a password reset link; 202 whether the account exists or not");

        group.MapPost("/password-reset/confirm", async (
                ResetPasswordCommand command,
                ICommandHandler<ResetPasswordCommand, bool> handler,
                CancellationToken ct) =>
            (await handler.Handle(command, ct)).Match(_ => TypedResults.NoContent()))
            .Validate<ResetPasswordCommand>()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .RequireRateLimiting(RateLimitPolicies.Auth)
            .WithSummary("Set a new password with the e-mailed token; ends every session of the account");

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
            .RequireRateLimiting(RateLimitPolicies.Session)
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
            .RequireRateLimiting(RateLimitPolicies.Session)
            .AddEndpointFilter<RequireCsrfHeaderFilter>()
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Revoke the refresh token family of this session and clear the cookie");

        // Under /api/auth because they need this browser's refresh cookie (its path is /api/auth).
        group.MapPost("/change-password", async (
                ChangePasswordRequest request,
                ICommandHandler<ChangePasswordCommand, PasswordChangedDto> handler,
                HttpContext http,
                CancellationToken ct) =>
            (await handler.Handle(new ChangePasswordCommand(request.CurrentPassword, request.NewPassword, http.ReadRefreshToken()), ct))
                .Match(changed => TypedResults.Ok(changed)))
            .Validate<ChangePasswordRequest>()
            .AddEndpointFilter<RequireCsrfHeaderFilter>()
            .RequireAuthorization()
            .RequireRateLimiting(RateLimitPolicies.Auth)
            .Produces<PasswordChangedDto>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .WithSummary("Change the password (current one required); every other session ends, this one stays");

        group.MapPost("/logout-everywhere", async (
                ICommandHandler<LogoutEverywhereCommand, int> handler,
                HttpContext http,
                CancellationToken ct) =>
            {
                await handler.Handle(new LogoutEverywhereCommand(), ct);
                http.DeleteRefreshToken();
                return TypedResults.NoContent();
            })
            .RequireRateLimiting(RateLimitPolicies.Session)
            .AddEndpointFilter<RequireCsrfHeaderFilter>()
            .RequireAuthorization()
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("End every session of the account, this one included");

        group.MapPost("/delete-account", async (
                DeleteAccountCommand command,
                ICommandHandler<DeleteAccountCommand, bool> handler,
                HttpContext http,
                CancellationToken ct) =>
            (await handler.Handle(command, ct)).Match(_ =>
            {
                http.DeleteRefreshToken();
                return TypedResults.NoContent();
            }))
            .Validate<DeleteAccountCommand>()
            .AddEndpointFilter<RequireCsrfHeaderFilter>()
            .RequireAuthorization()
            .RequireRateLimiting(RateLimitPolicies.Auth)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Delete the account and its personal data (current password required)");

        group.MapGet("/sessions", async (
                IQueryHandler<GetSessionsQuery, IReadOnlyList<SessionDto>> handler,
                HttpContext http,
                CancellationToken ct) =>
            {
                http.Response.Headers.CacheControl = "no-store"; // addresses and devices
                return (await handler.Handle(new GetSessionsQuery(http.ReadRefreshToken()), ct)).Match(sessions => TypedResults.Ok(sessions));
            })
            .RequireAuthorization()
            .RequireRateLimiting(RateLimitPolicies.Session)
            .Produces<IReadOnlyList<SessionDto>>()
            .WithSummary("Where the account is signed in");

        group.MapDelete("/sessions/{sessionId:guid}", async (
                Guid sessionId,
                ICommandHandler<EndSessionCommand, int> handler,
                CancellationToken ct) =>
            (await handler.Handle(new EndSessionCommand(sessionId), ct)).Match(_ => TypedResults.NoContent()))
            .RequireRateLimiting(RateLimitPolicies.Session)
            .AddEndpointFilter<RequireCsrfHeaderFilter>()
            .RequireAuthorization()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("End one session of the account");

        return app;
    }
}
