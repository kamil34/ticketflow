using TicketFlow.Api.Common;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Tickets;

namespace TicketFlow.Api.Endpoints;

internal static class TicketEndpoints
{
    public static IEndpointRouteBuilder MapTicketEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/tickets").WithTags("Tickets").RequireAuthorization();

        group.MapGet("/mine", async (
                IQueryHandler<GetMyTicketsQuery, IReadOnlyList<MyTicketDto>> handler,
                CancellationToken ct) =>
            (await handler.Handle(new GetMyTicketsQuery(), ct)).Match(tickets => TypedResults.Ok(tickets)))
            .Produces<IReadOnlyList<MyTicketDto>>()
            .WithSummary("Tickets of the current user, bought or received, with their QR tokens");

        group.MapPost("/{ticketId:guid}/transfer", async (
                Guid ticketId,
                TransferTicketRequest request,
                ICommandHandler<TransferTicketCommand, bool> handler,
                CancellationToken ct) =>
            (await handler.Handle(new TransferTicketCommand(ticketId, request.Email), ct)).Match(_ => TypedResults.NoContent()))
            .Validate<TransferTicketRequest>()
            .RequireRateLimiting(RateLimitPolicies.Reservations)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Pass a ticket on to another account: a new ticket and QR code for them, the old one stops working");

        return app;
    }
}
