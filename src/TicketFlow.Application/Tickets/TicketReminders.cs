using System.Globalization;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Common;
using TicketFlow.Domain.Abstractions;
using TicketFlow.Domain.Events;
using TicketFlow.Domain.Tickets;

namespace TicketFlow.Application.Tickets;

/// <summary>Finds ticket holders to remind of an event that starts soon. The worker handles each one in its own transaction.</summary>
public sealed record GetHoldersToRemindQuery(int BatchSize = 200);

public sealed record HolderToRemind(Guid EventId, Guid UserId);

/// <summary>Marks the holder's tickets as reminded and puts the reminder into the outbox. False: nothing left to do.</summary>
public sealed record RemindTicketHolderCommand(Guid EventId, Guid UserId);

/// <summary>TicketReminderDue: the e-mail itself.</summary>
public sealed record SendTicketReminderEmailCommand(Guid EventId, Guid UserId, DateTimeOffset StartsAt);

internal sealed class GetHoldersToRemindQueryHandler(IAppDbContext db, TimeProvider clock)
    : IQueryHandler<GetHoldersToRemindQuery, IReadOnlyList<HolderToRemind>>
{
    public async Task<Result<IReadOnlyList<HolderToRemind>>> Handle(GetHoldersToRemindQuery query, CancellationToken cancellationToken)
    {
        // Same rules as Ticket.Remind, which has the final say.
        var now = clock.GetUtcNow();
        var after = now + Ticket.CheckInOpensBeforeStart;
        var until = now + Ticket.ReminderBeforeStart;
        var window = Ticket.ReminderBeforeStart;

        return await db.Events.AsNoTracking()
            .Where(e => e.Status == EventStatus.Scheduled && e.StartsAt > after && e.StartsAt <= until)
            .Join(db.Tickets, e => e.Id, t => t.EventId, (e, t) => new { Event = e, Ticket = t })
            .Where(x => x.Ticket.TransferredAt == null && x.Ticket.CheckedInAt == null
                && (x.Ticket.RemindedFor == null || x.Ticket.RemindedFor != x.Event.StartsAt)
                && x.Ticket.IssuedAt + window <= x.Event.StartsAt)
            .GroupBy(x => new { x.Event.Id, x.Ticket.UserId, x.Event.StartsAt })
            .OrderBy(g => g.Key.StartsAt)
            .Select(g => new HolderToRemind(g.Key.Id, g.Key.UserId))
            .Take(query.BatchSize)
            .ToListAsync(cancellationToken);
    }
}

internal sealed class RemindTicketHolderCommandHandler(IAppDbContext db, TimeProvider clock)
    : ICommandHandler<RemindTicketHolderCommand, bool>
{
    public async Task<Result<bool>> Handle(RemindTicketHolderCommand command, CancellationToken cancellationToken)
    {
        var @event = await db.Events.AsNoTracking().SingleOrDefaultAsync(e => e.Id == command.EventId, cancellationToken);
        if (@event is null)
        {
            return EventErrors.NotFound;
        }

        var tickets = await db.Tickets
            .Where(t => t.EventId == command.EventId && t.UserId == command.UserId && t.TransferredAt == null)
            .OrderBy(t => t.Id)
            .ToListAsync(cancellationToken);
        if (!Ticket.Remind(tickets, @event, clock.GetUtcNow()))
        {
            return false;
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken); // + TicketReminderDue in the outbox, same transaction
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            return false; // another worker replica was faster, or a ticket was just passed on - the next run looks again
        }
    }
}

internal sealed class SendTicketReminderEmailCommandHandler(
    IAppDbContext db, IEmailSender emailSender, IOptions<AppOptions> options, TimeProvider clock)
    : ICommandHandler<SendTicketReminderEmailCommand, bool>
{
    public async Task<Result<bool>> Handle(SendTicketReminderEmailCommand command, CancellationToken cancellationToken)
    {
        var @event = await db.Events.AsNoTracking().SingleOrDefaultAsync(e => e.Id == command.EventId, cancellationToken);
        if (@event is null)
        {
            return EventErrors.NotFound;
        }

        // The message may be late (retries): no reminder of something cancelled, moved (that gets its own) or already on.
        if (@event.IsCancelled || @event.StartsAt != command.StartsAt || @event.HasStarted(clock.GetUtcNow()))
        {
            return false;
        }

        var seats = await db.Tickets.AsNoTracking()
            .Where(t => t.EventId == command.EventId && t.UserId == command.UserId && t.TransferredAt == null)
            .OrderBy(t => t.SeatLabel)
            .Select(t => t.SeatLabel)
            .ToListAsync(cancellationToken);
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == command.UserId, cancellationToken);
        if (seats.Count == 0 || user is null)
        {
            return false; // passed on meanwhile
        }

        // No ticket codes here: the link leads to the tickets, and only the holder can open them.
        var body = string.Create(CultureInfo.InvariantCulture, $"""
            <p>Hi {WebUtility.HtmlEncode(user.DisplayName)},</p>
            <p><b>{WebUtility.HtmlEncode(@event.Title)}</b> is coming up: <b>{@event.StartsAt.UtcDateTime:yyyy-MM-dd HH:mm} UTC, {WebUtility.HtmlEncode(@event.Venue)}</b>.</p>
            <p>Your seats: <b>{WebUtility.HtmlEncode(string.Join(", ", seats))}</b>. The gates open {Ticket.CheckInOpensBeforeStart.TotalHours:0} hours before the start.</p>
            <p>Your QR codes are under <a href="{WebUtility.HtmlEncode(options.Value.PublicWebUrl.TrimEnd('/'))}/tickets">My tickets</a>.</p>
            """);
        await emailSender.SendAsync(user.Email, $"Coming up: {@event.Title}", body, cancellationToken);
        return true;
    }
}
