using FluentValidation;
using Microsoft.EntityFrameworkCore;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Common;
using TicketFlow.Domain.Abstractions;
using TicketFlow.Domain.Events;

namespace TicketFlow.Application.Events;

public sealed record EventSummaryDto(
    Guid Id, string Title, string Venue, DateTimeOffset StartsAt, int TotalSeats, int AvailableSeats, decimal MinPrice);

public sealed record SeatDto(Guid Id, string Row, int Number, decimal Price, SeatStatus Status);

public sealed record EventSeatMapDto(Guid Id, string Title, string Venue, DateTimeOffset StartsAt, IReadOnlyList<SeatDto> Seats);

// ---------- Create event (admin) ----------

public sealed record CreateEventCommand(string Title, string Venue, DateTimeOffset StartsAt, IReadOnlyList<SeatRowDefinition> Rows);

public sealed class CreateEventCommandValidator : AbstractValidator<CreateEventCommand>
{
    public CreateEventCommandValidator()
    {
        RuleFor(x => x.Title).NotEmpty().MaximumLength(Event.TitleMaxLength);
        RuleFor(x => x.Venue).NotEmpty().MaximumLength(Event.VenueMaxLength);
        RuleFor(x => x.Rows).NotEmpty();
        RuleForEach(x => x.Rows).ChildRules(row =>
        {
            row.RuleFor(r => r.Row).NotEmpty().MaximumLength(5);
            row.RuleFor(r => r.SeatCount).InclusiveBetween(1, 100);
            row.RuleFor(r => r.Price).GreaterThanOrEqualTo(0).PrecisionScale(10, 2, ignoreTrailingZeros: true);
        });
    }
}

internal sealed class CreateEventCommandHandler(IAppDbContext db, TimeProvider clock)
    : ICommandHandler<CreateEventCommand, Guid>
{
    public async Task<Result<Guid>> Handle(CreateEventCommand command, CancellationToken cancellationToken)
    {
        var result = Event.Create(command.Title, command.Venue, command.StartsAt, command.Rows, clock.GetUtcNow());
        if (result.IsFailure)
        {
            return result.Error;
        }

        var (@event, seats) = result.Value;
        db.Events.Add(@event);
        db.Seats.AddRange(seats);
        await db.SaveChangesAsync(cancellationToken);

        return @event.Id;
    }
}

// ---------- List events ----------

public sealed record GetEventsQuery(string? Search, int Page = 1, int PageSize = 20);

public sealed class GetEventsQueryValidator : AbstractValidator<GetEventsQuery>
{
    public GetEventsQueryValidator()
    {
        RuleFor(x => x.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.PageSize).InclusiveBetween(1, 100);
        RuleFor(x => x.Search).MaximumLength(100);
    }
}

internal sealed class GetEventsQueryHandler(IAppDbContext db, TimeProvider clock)
    : IQueryHandler<GetEventsQuery, PagedResult<EventSummaryDto>>
{
    public async Task<Result<PagedResult<EventSummaryDto>>> Handle(GetEventsQuery query, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var events = db.Events.AsNoTracking().Where(e => e.StartsAt > now);

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            // Case-insensitive search kept provider-agnostic (translates to LOWER(...) LIKE ...).
            var pattern = $"%{query.Search.Trim().ToLowerInvariant()}%";
#pragma warning disable CA1304, CA1311 // Expression is translated to SQL LOWER(), not executed in .NET.
            events = events.Where(e => EF.Functions.Like(e.Title.ToLower(), pattern) || EF.Functions.Like(e.Venue.ToLower(), pattern));
#pragma warning restore CA1304, CA1311
        }

        var total = await events.CountAsync(cancellationToken);

        var items = await events
            .OrderBy(e => e.StartsAt)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .Select(e => new EventSummaryDto(
                e.Id,
                e.Title,
                e.Venue,
                e.StartsAt,
                db.Seats.Count(s => s.EventId == e.Id),
                db.Seats.Count(s => s.EventId == e.Id && s.Status == SeatStatus.Available),
                db.Seats.Where(s => s.EventId == e.Id).Min(s => (decimal?)s.Price) ?? 0))
            .ToListAsync(cancellationToken);

        return new PagedResult<EventSummaryDto>(items, query.Page, query.PageSize, total);
    }
}

// ---------- Seat map ----------

public sealed record GetEventSeatMapQuery(Guid EventId);

internal sealed class GetEventSeatMapQueryHandler(IAppDbContext db) : IQueryHandler<GetEventSeatMapQuery, EventSeatMapDto>
{
    public async Task<Result<EventSeatMapDto>> Handle(GetEventSeatMapQuery query, CancellationToken cancellationToken)
    {
        var @event = await db.Events.AsNoTracking().SingleOrDefaultAsync(e => e.Id == query.EventId, cancellationToken);
        if (@event is null)
        {
            return EventErrors.NotFound;
        }

        var seats = await db.Seats.AsNoTracking()
            .Where(s => s.EventId == query.EventId)
            .OrderBy(s => s.Row).ThenBy(s => s.Number)
            .Select(s => new SeatDto(s.Id, s.Row, s.Number, s.Price, s.Status))
            .ToListAsync(cancellationToken);

        return new EventSeatMapDto(@event.Id, @event.Title, @event.Venue, @event.StartsAt, seats);
    }
}
