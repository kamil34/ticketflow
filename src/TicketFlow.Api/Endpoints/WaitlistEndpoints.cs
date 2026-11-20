using TicketFlow.Api.Common;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Waitlist;

namespace TicketFlow.Api.Endpoints;

internal static class WaitlistEndpoints
{
    public static IEndpointRouteBuilder MapWaitlistEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/events/{eventId:guid}/waitlist").WithTags("Waitlist").RequireAuthorization();

        group.MapPost("/", async (
                Guid eventId,
                JoinWaitlistRequest request,
                ICommandHandler<JoinWaitlistCommand, WaitlistEntryDto> handler,
                CancellationToken ct) =>
            (await handler.Handle(new JoinWaitlistCommand(eventId, request.RequestedSeats), ct))
                .Match(entry => TypedResults.Created($"/api/events/{eventId}/waitlist/me", entry)))
            .Validate<JoinWaitlistRequest>()
            .RequireRateLimiting(RateLimitPolicies.Reservations)
            .Produces<WaitlistEntryDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Join the waitlist of a sold-out event (409 when seats are still available or already joined)");

        group.MapGet("/me", async (
                Guid eventId,
                IQueryHandler<GetMyWaitlistEntryQuery, WaitlistEntryDto> handler,
                CancellationToken ct) =>
            (await handler.Handle(new GetMyWaitlistEntryQuery(eventId), ct)).Match(entry => TypedResults.Ok(entry)))
            .Produces<WaitlistEntryDto>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("My active waitlist entry with my position in the queue (404 when not on the list)");

        group.MapDelete("/", async (
                Guid eventId,
                ICommandHandler<LeaveWaitlistCommand, bool> handler,
                CancellationToken ct) =>
            (await handler.Handle(new LeaveWaitlistCommand(eventId), ct)).Match(_ => TypedResults.NoContent()))
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Leave the waitlist (409 when an offer is pending - cancel that reservation to decline it)");

        return app;
    }
}
