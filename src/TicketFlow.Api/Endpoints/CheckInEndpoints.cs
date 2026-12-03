using TicketFlow.Api.Auth;
using TicketFlow.Api.Common;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Tickets;
using TicketFlow.Infrastructure.Telemetry;

namespace TicketFlow.Api.Endpoints;

/// <summary>Venue gate: staff scan QR codes and watch the live attendance counter.</summary>
internal static class CheckInEndpoints
{
    public static IEndpointRouteBuilder MapCheckInEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api").WithTags("Check-in").RequireAuthorization(AuthConstants.StaffPolicy);

        group.MapPost("/check-in", async (
                CheckInTicketCommand command,
                ICommandHandler<CheckInTicketCommand, CheckInResultDto> handler,
                CancellationToken ct) =>
            {
                var result = await handler.Handle(command, ct);
                BusinessMetrics.RecordCheckIn(result.IsSuccess ? "admitted" : result.Error!.Code);
                return result.Match(r => TypedResults.Ok(r));
            })
            .Validate<CheckInTicketCommand>()
            .Produces<CheckInResultDto>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Admit a ticket holder (409 Ticket.AlreadyCheckedIn / WrongEvent / CheckInNotOpen / CheckInClosed)");

        group.MapGet("/check-in/events", async (
                IQueryHandler<GetCheckInEventsQuery, IReadOnlyList<CheckInEventDto>> handler,
                CancellationToken ct) =>
            (await handler.Handle(new GetCheckInEventsQuery(), ct)).Match(list => TypedResults.Ok(list)))
            .Produces<IReadOnlyList<CheckInEventDto>>()
            .WithSummary("Events a gate can be opened for (incl. ones that started less than the check-in window ago)");

        group.MapGet("/events/{eventId:guid}/check-in-stats", async (
                Guid eventId,
                IQueryHandler<GetCheckInStatsQuery, CheckInStatsDto> handler,
                CancellationToken ct) =>
            (await handler.Handle(new GetCheckInStatsQuery(eventId), ct)).Match(stats => TypedResults.Ok(stats)))
            .Produces<CheckInStatsDto>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Checked-in vs. total tickets of an event (gate live counter)");

        return app;
    }
}
