using TicketFlow.Api.Auth;
using TicketFlow.Api.Common;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Common;
using TicketFlow.Application.Events;

namespace TicketFlow.Api.Endpoints;

internal static class EventEndpoints
{
    public static IEndpointRouteBuilder MapEventEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/events").WithTags("Events");

        group.MapGet("/", async (
                [AsParameters] GetEventsQuery query,
                IQueryHandler<GetEventsQuery, PagedResult<EventSummaryDto>> handler,
                CancellationToken ct) =>
            (await handler.Handle(query, ct)).Match(page => TypedResults.Ok(page)))
            .Validate<GetEventsQuery>()
            .Produces<PagedResult<EventSummaryDto>>()
            .WithSummary("List upcoming events with seat availability");

        group.MapGet("/{eventId:guid}/seats", async (
                Guid eventId,
                IQueryHandler<GetEventSeatMapQuery, EventSeatMapDto> handler,
                CancellationToken ct) =>
            (await handler.Handle(new GetEventSeatMapQuery(eventId), ct)).Match(map => TypedResults.Ok(map)))
            .Produces<EventSeatMapDto>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Seat map of an event (live updates are pushed via the /hubs/events SignalR hub)");

        group.MapPost("/", async (
                CreateEventCommand command,
                ICommandHandler<CreateEventCommand, Guid> handler,
                CancellationToken ct) =>
            (await handler.Handle(command, ct)).Match(id => TypedResults.Created($"/api/events/{id}/seats", new { id })))
            .Validate<CreateEventCommand>()
            .RequireAuthorization(AuthConstants.AdminPolicy)
            .Produces(StatusCodes.Status201Created)
            .WithSummary("Create an event with its seat layout (admin only)");

        group.MapPut("/{eventId:guid}", async (
                Guid eventId,
                UpdateEventRequest request,
                ICommandHandler<UpdateEventCommand, bool> handler,
                CancellationToken ct) =>
            (await handler.Handle(new UpdateEventCommand(eventId, request.Title, request.Venue, request.StartsAt, request.Version), ct))
                .Match(_ => TypedResults.NoContent()))
            .Validate<UpdateEventRequest>()
            .RequireAuthorization(AuthConstants.AdminPolicy)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Edit title, venue and start (admin); buyers get an e-mail when the date or venue changes");

        group.MapPost("/{eventId:guid}/cancel", async (
                Guid eventId,
                CancelEventRequest request,
                ICommandHandler<CancelEventCommand, bool> handler,
                CancellationToken ct) =>
            (await handler.Handle(new CancelEventCommand(eventId, request.Reason), ct)).Match(_ => TypedResults.NoContent()))
            .Validate<CancelEventRequest>()
            .RequireAuthorization(AuthConstants.AdminPolicy)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Cancel an event (admin): pending reservations are cancelled, paid ones refunded, the waitlist closed");

        return app;
    }
}
