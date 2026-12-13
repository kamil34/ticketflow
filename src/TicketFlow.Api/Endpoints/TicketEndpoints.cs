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

        group.MapGet("/{ticketId:guid}/calendar.ics", async (
                Guid ticketId,
                IQueryHandler<GetTicketCalendarQuery, CalendarFile> handler,
                CancellationToken ct) =>
            (await handler.Handle(new GetTicketCalendarQuery(ticketId), ct))
                .Match(file => TypedResults.File(System.Text.Encoding.UTF8.GetBytes(file.Content), "text/calendar; charset=utf-8", file.FileName)))
            .Produces(StatusCodes.Status200OK, contentType: "text/calendar")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("The ticket's event as an .ics file (Google, Apple, Outlook calendars)");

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
