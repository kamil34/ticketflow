using TicketFlow.Api.Common;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Reservations;

namespace TicketFlow.Api.Endpoints;

internal static class ReservationEndpoints
{
    public static IEndpointRouteBuilder MapReservationEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/reservations").WithTags("Reservations").RequireAuthorization();

        group.MapPost("/", async (
                CreateReservationCommand command,
                ICommandHandler<CreateReservationCommand, ReservationDto> handler,
                CancellationToken ct) =>
            (await handler.Handle(command, ct)).Match(r => TypedResults.Created($"/api/reservations/{r.Id}", r)))
            .Validate<CreateReservationCommand>()
            .WithIdempotency()
            .RequireRateLimiting(RateLimitPolicies.Reservations)
            .Produces<ReservationDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Hold seats for a limited time (409 when someone was faster)");

        group.MapGet("/mine", async (
                IQueryHandler<GetMyReservationsQuery, IReadOnlyList<ReservationDto>> handler,
                CancellationToken ct) =>
            (await handler.Handle(new GetMyReservationsQuery(), ct)).Match(list => TypedResults.Ok(list)))
            .Produces<IReadOnlyList<ReservationDto>>()
            .WithSummary("Reservations of the current user");

        group.MapPost("/{reservationId:guid}/confirm", async (
                Guid reservationId,
                ICommandHandler<ConfirmReservationCommand, ReservationDto> handler,
                CancellationToken ct) =>
            (await handler.Handle(new ConfirmReservationCommand(reservationId), ct)).Match(r => TypedResults.Ok(r)))
            .WithIdempotency()
            .Produces<ReservationDto>()
            .ProducesProblem(StatusCodes.Status410Gone)
            .WithSummary("Confirm (pay for) a pending reservation; tickets are issued asynchronously");

        group.MapPost("/{reservationId:guid}/cancel", async (
                Guid reservationId,
                ICommandHandler<CancelReservationCommand, ReservationDto> handler,
                CancellationToken ct) =>
            (await handler.Handle(new CancelReservationCommand(reservationId), ct)).Match(r => TypedResults.Ok(r)))
            .Produces<ReservationDto>()
            .WithSummary("Cancel a pending reservation and release its seats");

        group.MapGet("/{reservationId:guid}/tickets", async (
                Guid reservationId,
                IQueryHandler<GetReservationTicketsQuery, IReadOnlyList<TicketDto>> handler,
                CancellationToken ct) =>
            (await handler.Handle(new GetReservationTicketsQuery(reservationId), ct)).Match(t => TypedResults.Ok(t)))
            .Produces<IReadOnlyList<TicketDto>>()
            .WithSummary("Tickets issued for a confirmed reservation");

        return app;
    }
}
