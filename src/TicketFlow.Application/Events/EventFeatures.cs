using System.ComponentModel;
using System.Globalization;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Audit;
using TicketFlow.Application.Common;
using TicketFlow.Domain.Abstractions;
using TicketFlow.Domain.Audit;
using TicketFlow.Domain.Events;

namespace TicketFlow.Application.Events;

public sealed record EventSummaryDto(
    Guid Id, string Title, string Venue, DateTimeOffset StartsAt, int TotalSeats, int AvailableSeats, decimal MinPrice);

public sealed record SeatDto(Guid Id, string Row, int Number, decimal Price, SeatStatus Status);

public sealed record EventSeatMapDto(
    Guid Id, string Title, string Venue, DateTimeOffset StartsAt, IReadOnlyList<SeatDto> Seats,
    EventStatus Status = EventStatus.Scheduled, string? CancellationReason = null, uint Version = 0);

public static class EventCache
{
    /// <summary>Tag of every cached events list page; removed when the list changes in a way users must see at once.</summary>
    public const string ListTag = "events";

    /// <summary>Availability counts in the list may lag by this much (seat maps are always live).</summary>
    public static readonly TimeSpan ListDuration = TimeSpan.FromSeconds(30);

    /// <summary>Events and their seat layout are immutable after creation, so the layout can live long.</summary>
    public static readonly TimeSpan LayoutDuration = TimeSpan.FromMinutes(10);

    public static string LayoutKey(Guid eventId) => $"events:{eventId:N}:layout";
}

// ---------- Create event (admin) ----------

public sealed record CreateEventCommand(string Title, string Venue, DateTimeOffset StartsAt, IReadOnlyList<SeatRowDefinition> Rows);

public sealed class CreateEventCommandValidator : AbstractValidator<CreateEventCommand>
{
    public const int MaxRows = 50;

    public CreateEventCommandValidator()
    {
        // No control characters: the title also ends up in e-mail subjects, where a line break is rejected.
        RuleFor(x => x.Title).NotEmpty().MaximumLength(Event.TitleMaxLength).Must(NoControlCharacters)
            .WithMessage("Title must not contain line breaks or other control characters.");
        RuleFor(x => x.Venue).NotEmpty().MaximumLength(Event.VenueMaxLength).Must(NoControlCharacters)
            .WithMessage("Venue must not contain line breaks or other control characters.");
        RuleFor(x => x.Rows).NotEmpty().Must(rows => rows is null || rows.Count <= MaxRows)
            .WithMessage($"An event can have at most {MaxRows} rows.");
        RuleForEach(x => x.Rows).NotNull().ChildRules(row =>
        {
            row.RuleFor(r => r.Row).NotEmpty().MaximumLength(5);
            row.RuleFor(r => r.SeatCount).InclusiveBetween(1, 100);
            row.RuleFor(r => r.Price).GreaterThanOrEqualTo(0).PrecisionScale(10, 2, ignoreTrailingZeros: true);
        });
    }

    internal static bool NoControlCharacters(string? value) => value is null || !value.Any(char.IsControl);
}

internal sealed class CreateEventCommandHandler(IAppDbContext db, HybridCache cache, AuditTrail audit, TimeProvider clock)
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
        audit.Record(AuditActions.EventCreated, @event.Id, string.Create(CultureInfo.InvariantCulture,
            $"{@event.Title}, {@event.Venue}, {@event.StartsAt.UtcDateTime:yyyy-MM-dd HH:mm} UTC, {seats.Count} seats"));
        await db.SaveChangesAsync(cancellationToken);

        // A new event should show up in the list immediately, not after the TTL.
        await cache.RemoveByTagAsync(EventCache.ListTag, cancellationToken);

        return @event.Id;
    }
}

// ---------- Edit event (admin) ----------

/// <summary>Body of PUT /api/events/{eventId}.</summary>
/// <param name="Version">The event's version from the seat map the form was filled from: an edit based on stale data
/// is refused (409) instead of silently overwriting someone else's change. Optional for API clients.</param>
public sealed record UpdateEventRequest(string Title, string Venue, DateTimeOffset StartsAt, uint? Version = null);

public sealed class UpdateEventRequestValidator : AbstractValidator<UpdateEventRequest>
{
    public UpdateEventRequestValidator()
    {
        RuleFor(x => x.Title).NotEmpty().MaximumLength(Event.TitleMaxLength).Must(CreateEventCommandValidator.NoControlCharacters)
            .WithMessage("Title must not contain line breaks or other control characters.");
        RuleFor(x => x.Venue).NotEmpty().MaximumLength(Event.VenueMaxLength).Must(CreateEventCommandValidator.NoControlCharacters)
            .WithMessage("Venue must not contain line breaks or other control characters.");
    }
}

public sealed record UpdateEventCommand(Guid EventId, string Title, string Venue, DateTimeOffset StartsAt, uint? Version = null);

internal sealed class UpdateEventCommandHandler(IAppDbContext db, HybridCache cache, AuditTrail audit, TimeProvider clock)
    : ICommandHandler<UpdateEventCommand, bool>
{
    public async Task<Result<bool>> Handle(UpdateEventCommand command, CancellationToken cancellationToken)
    {
        var @event = await db.Events.SingleOrDefaultAsync(e => e.Id == command.EventId, cancellationToken);
        if (@event is null)
        {
            return EventErrors.NotFound;
        }

        if (command.Version is { } expected)
        {
            // xmin check against the version the admin saw, not only the one read in this request.
            db.Entry(@event).Property(e => e.Version).OriginalValue = expected;
        }

        var before = (@event.Title, @event.Venue, @event.StartsAt);
        var updated = @event.Update(command.Title, command.Venue, command.StartsAt, clock.GetUtcNow());
        if (updated.IsFailure)
        {
            return updated.Error!;
        }

        if (DescribeChanges(before, @event) is { Length: > 0 } changes)
        {
            audit.Record(AuditActions.EventUpdated, @event.Id, changes);
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken); // + EventRescheduled in the outbox when it moved
        }
        catch (DbUpdateConcurrencyException)
        {
            return EventErrors.ConcurrentUpdate; // another admin edited or cancelled it meanwhile (xmin)
        }

        // The list shows title, venue and date. (The seat map reads them live, so its layout cache can stay.)
        await cache.RemoveByTagAsync(EventCache.ListTag, cancellationToken);
        return true;
    }

    private static string DescribeChanges((string Title, string Venue, DateTimeOffset StartsAt) before, Event after)
    {
        List<string> changes = [];
        if (before.Title != after.Title)
        {
            changes.Add($"title: {before.Title} -> {after.Title}");
        }

        if (before.Venue != after.Venue)
        {
            changes.Add($"venue: {before.Venue} -> {after.Venue}");
        }

        if (before.StartsAt != after.StartsAt)
        {
            changes.Add(string.Create(CultureInfo.InvariantCulture,
                $"start: {before.StartsAt.UtcDateTime:yyyy-MM-dd HH:mm} -> {after.StartsAt.UtcDateTime:yyyy-MM-dd HH:mm} UTC"));
        }

        return string.Join("; ", changes);
    }
}

// ---------- Cancel event (admin) ----------

/// <summary>Body of POST /api/events/{eventId}/cancel.</summary>
public sealed record CancelEventRequest(string Reason);

public sealed class CancelEventRequestValidator : AbstractValidator<CancelEventRequest>
{
    public CancelEventRequestValidator() =>
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(Event.CancellationReasonMaxLength);
}

public sealed record CancelEventCommand(Guid EventId, string Reason);

internal sealed class CancelEventCommandHandler(IAppDbContext db, HybridCache cache, AuditTrail audit, TimeProvider clock)
    : ICommandHandler<CancelEventCommand, bool>
{
    public async Task<Result<bool>> Handle(CancelEventCommand command, CancellationToken cancellationToken)
    {
        var @event = await db.Events.SingleOrDefaultAsync(e => e.Id == command.EventId, cancellationToken);
        if (@event is null)
        {
            return EventErrors.NotFound;
        }

        var cancelled = @event.Cancel(command.Reason, clock.GetUtcNow());
        if (cancelled.IsFailure)
        {
            return cancelled.Error!;
        }

        audit.Record(AuditActions.EventCancelled, @event.Id, $"{@event.Title}: {@event.CancellationReason}");

        try
        {
            await db.SaveChangesAsync(cancellationToken); // + EventCancelled in the outbox, same transaction
        }
        catch (DbUpdateConcurrencyException)
        {
            // Another admin was faster: with a cancellation, or with an edit (then this one wasn't cancelled at all).
            var status = await db.Events.AsNoTracking().Where(e => e.Id == @event.Id).Select(e => e.Status).SingleAsync(cancellationToken);
            return status == EventStatus.Cancelled ? EventErrors.AlreadyCancelled : EventErrors.ConcurrentUpdate;
        }

        // The event must disappear from the list right away, not after the TTL.
        await cache.RemoveByTagAsync(EventCache.ListTag, cancellationToken);
        return true;
    }
}

// ---------- List events ----------

public sealed record GetEventsQuery(string? Search, int Page = 1, int PageSize = 20) : ICachedQuery
{
    public const int MaxPage = 1000;
    private const int MaxCachedPage = 5;

    // Explicit implementation: keeps these out of [AsParameters] binding and the OpenAPI document.
    // Only the browse pages (no search) are cached: they take nearly all traffic, while search terms are an
    // unbounded, user-controlled key space with a poor hit rate.
    // Deep pages are rare, so they are not cached either - otherwise every page number would be a new cache entry.
    string? ICachedQuery.CacheKey =>
        string.IsNullOrWhiteSpace(Search) && Page <= MaxCachedPage ? $"events:list:p{Page}:s{PageSize}" : null;

    IReadOnlyCollection<string> ICachedQuery.CacheTags => [EventCache.ListTag];

    TimeSpan ICachedQuery.CacheDuration => EventCache.ListDuration;
}

public sealed class GetEventsQueryValidator : AbstractValidator<GetEventsQuery>
{
    public GetEventsQueryValidator()
    {
        RuleFor(x => x.Page).InclusiveBetween(1, GetEventsQuery.MaxPage);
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
        var events = db.Events.AsNoTracking().Where(e => e.StartsAt > now && e.Status == EventStatus.Scheduled);

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            // Case-insensitive search kept provider-agnostic (translates to LOWER(...) LIKE ...).
            // % and _ typed by the user are matched literally, not as wildcards.
            var pattern = $"%{EscapeLike(query.Search.Trim().ToLowerInvariant())}%";
#pragma warning disable CA1304, CA1311 // Expression is translated to SQL LOWER(), not executed in .NET.
            events = events.Where(e => EF.Functions.Like(e.Title.ToLower(), pattern, LikeEscape) || EF.Functions.Like(e.Venue.ToLower(), pattern, LikeEscape));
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

    private const string LikeEscape = "\\";

    private static string EscapeLike(string value) =>
        value.Replace(LikeEscape, LikeEscape + LikeEscape, StringComparison.Ordinal)
            .Replace("%", LikeEscape + "%", StringComparison.Ordinal)
            .Replace("_", LikeEscape + "_", StringComparison.Ordinal);
}

// ---------- Seat map ----------

public sealed record GetEventSeatMapQuery(Guid EventId);

/// <summary>
/// The seat map is split into what never changes after creation (event header + seat layout: cached) and what
/// changes every second during a sale (seat statuses: always read from PostgreSQL). A stale status would let users
/// pick seats that are already gone and turn the seat map into a stream of 409s - correctness beats a cache hit here.
/// </summary>
internal sealed class GetEventSeatMapQueryHandler(IAppDbContext db, HybridCache cache) : IQueryHandler<GetEventSeatMapQuery, EventSeatMapDto>
{
    private static readonly HybridCacheEntryOptions LayoutOptions = new()
    {
        Expiration = EventCache.LayoutDuration,
        LocalCacheExpiration = EventCache.LayoutDuration,
    };

    public async Task<Result<EventSeatMapDto>> Handle(GetEventSeatMapQuery query, CancellationToken cancellationToken)
    {
        EventLayout layout;
        try
        {
            layout = await cache.GetOrCreateAsync(
                EventCache.LayoutKey(query.EventId),
                (db, query.EventId),
                static async (state, ct) => (await LoadLayoutAsync(state.db, state.EventId, ct)).ValueOrThrowUncached(),
                LayoutOptions,
                cancellationToken: cancellationToken);
        }
        catch (UncachedFailureException failure)
        {
            return failure.Error;
        }

        // Live, like the seat statuses: an edit or a cancellation must show at once on every replica (the layout
        // cache lives in each replica's memory too, and removing it on one doesn't reach the others).
        var state = await db.Events.AsNoTracking()
            .Where(e => e.Id == query.EventId)
            .Select(e => new { e.Title, e.Venue, e.StartsAt, e.Status, e.CancellationReason, e.Version })
            .SingleAsync(cancellationToken);

        // Narrow read (two columns, no join): the only part of the seat map that changes during a sale.
        var statuses = await db.Seats.AsNoTracking()
            .Where(s => s.EventId == query.EventId)
            .Select(s => new { s.Id, s.Status })
            .ToDictionaryAsync(s => s.Id, s => s.Status, cancellationToken);

        var seats = layout.Seats
            .Select(s => new SeatDto(s.Id, s.Row, s.Number, s.Price, statuses.GetValueOrDefault(s.Id, SeatStatus.Available)))
            .ToList();

        return new EventSeatMapDto(layout.Id, state.Title, state.Venue, state.StartsAt, seats, state.Status, state.CancellationReason, state.Version);
    }

    private static async Task<Result<EventLayout>> LoadLayoutAsync(IAppDbContext db, Guid eventId, CancellationToken ct)
    {
        var @event = await db.Events.AsNoTracking().SingleOrDefaultAsync(e => e.Id == eventId, ct);
        if (@event is null)
        {
            return EventErrors.NotFound;
        }

        var seats = await db.Seats.AsNoTracking()
            .Where(s => s.EventId == eventId)
            .OrderBy(s => s.Row).ThenBy(s => s.Number)
            .Select(s => new SeatLayout(s.Id, s.Row, s.Number, s.Price))
            .ToListAsync(ct);

        return new EventLayout(@event.Id, @event.Title, @event.Venue, @event.StartsAt, seats);
    }
}

// [ImmutableObject(true)] lets HybridCache hand out the same L1 instance instead of deserializing a defensive copy per hit.
[ImmutableObject(true)]
internal sealed record EventLayout(Guid Id, string Title, string Venue, DateTimeOffset StartsAt, IReadOnlyList<SeatLayout> Seats);

[ImmutableObject(true)]
internal sealed record SeatLayout(Guid Id, string Row, int Number, decimal Price);
