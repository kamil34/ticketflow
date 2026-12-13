using System.Globalization;
using System.Net;
using Microsoft.EntityFrameworkCore;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Common;
using TicketFlow.Domain.Abstractions;
using TicketFlow.Domain.Events;
using TicketFlow.Domain.Reservations;

namespace TicketFlow.Application.Events;

/// <summary>EventRescheduled: tell everyone with a paid reservation where and when the event is now.</summary>
public sealed record SendRescheduleEmailsCommand(Guid EventId, DateTimeOffset OldStartsAt, string OldVenue);

internal sealed class SendRescheduleEmailsCommandHandler(IAppDbContext db, IEmailSender emailSender, EmailTime time)
    : ICommandHandler<SendRescheduleEmailsCommand, int>
{
    public async Task<Result<int>> Handle(SendRescheduleEmailsCommand command, CancellationToken cancellationToken)
    {
        var @event = await db.Events.AsNoTracking().SingleOrDefaultAsync(e => e.Id == command.EventId, cancellationToken);
        if (@event is null)
        {
            return EventErrors.NotFound;
        }

        if (@event.IsCancelled)
        {
            return 0; // cancelled meanwhile - the cancellation e-mail is the one that matters
        }

        // Current data from the database, not from the message: two quick edits still end with the right e-mail.
        // Everyone who will come: holders of valid tickets (also tickets passed on to them) and buyers whose tickets
        // aren't issued yet.
        var holderIds = db.Tickets
            .Where(t => t.EventId == command.EventId && t.TransferredAt == null)
            .Select(t => t.UserId);
        var buyerIds = db.Reservations
            .Where(r => r.EventId == command.EventId && r.Status == ReservationStatus.Confirmed && r.TicketsIssuedAt == null)
            .Select(r => r.UserId);
        var recipients = await db.Users.AsNoTracking()
            .Where(u => holderIds.Contains(u.Id) || buyerIds.Contains(u.Id))
            .Select(u => new { u.Email, u.DisplayName })
            .ToListAsync(cancellationToken);

        foreach (var recipient in recipients)
        {
            var body = string.Create(CultureInfo.InvariantCulture, $"""
                <p>Hi {WebUtility.HtmlEncode(recipient.DisplayName)},</p>
                <p><b>{WebUtility.HtmlEncode(@event.Title)}</b> has been moved. Your tickets stay valid.</p>
                <p>Now: <b>{time.Format(@event.StartsAt)}, {WebUtility.HtmlEncode(@event.Venue)}</b><br>
                Before: {time.Format(command.OldStartsAt)}, {WebUtility.HtmlEncode(command.OldVenue)}</p>
                """);
            await emailSender.SendAsync(recipient.Email, $"New date or venue: {@event.Title}", body, cancellationToken);
        }

        return recipients.Count;
    }
}
