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

        return app;
    }
}
