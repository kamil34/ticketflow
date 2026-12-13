using System.Globalization;
using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Common;
using TicketFlow.Domain.Abstractions;
using TicketFlow.Domain.Reservations;
using TicketFlow.Domain.Tickets;

namespace TicketFlow.Application.Tickets;

/// <summary>Triggered by ReservationConfirmed. Idempotent: redelivered messages do not issue duplicate tickets.</summary>
public sealed record IssueTicketsCommand(Guid ReservationId);

internal sealed class IssueTicketsCommandHandler(IAppDbContext db, TimeProvider clock) : ICommandHandler<IssueTicketsCommand, int>
{
    public async Task<Result<int>> Handle(IssueTicketsCommand command, CancellationToken cancellationToken)
    {
        var reservation = await db.Reservations.SingleOrDefaultAsync(r => r.Id == command.ReservationId, cancellationToken);
        if (reservation is null)
        {
            return ReservationErrors.NotFound;
        }

        if (reservation.Status == ReservationStatus.Refunded)
        {
            return 0; // the event was cancelled and the payment refunded before the tickets were issued
        }

        var now = clock.GetUtcNow();
        var marked = reservation.MarkTicketsIssued(reservation.Items.Count, now);
        if (marked.IsFailure)
        {
            return marked.Error;
        }

        if (!marked.Value)
        {
            return 0; // already issued earlier
        }

        db.Tickets.AddRange(Ticket.IssueFor(reservation, now));
        await db.SaveChangesAsync(cancellationToken); // reservation xmin protects against two consumers racing
        return reservation.Items.Count;
    }
}

/// <summary>Triggered by TicketsIssued. Sends the confirmation e-mail with ticket codes.</summary>
public sealed record SendTicketsEmailCommand(Guid ReservationId);

internal sealed class SendTicketsEmailCommandHandler(IAppDbContext db, IEmailSender emailSender, EmailTime time)
    : ICommandHandler<SendTicketsEmailCommand, bool>
{
    public async Task<Result<bool>> Handle(SendTicketsEmailCommand command, CancellationToken cancellationToken)
    {
        var data = await db.Reservations.AsNoTracking()
            .Where(r => r.Id == command.ReservationId)
            .Join(db.Users, r => r.UserId, u => u.Id, (r, u) => new { r.EventId, r.Status, u.Email, u.DisplayName })
            .Join(db.Events, x => x.EventId, e => e.Id, (x, e) => new { x.Status, x.Email, x.DisplayName, e.Title, e.Venue, e.StartsAt })
            .SingleOrDefaultAsync(cancellationToken);
        if (data is null)
        {
            return ReservationErrors.NotFound;
        }

        if (data.Status == ReservationStatus.Refunded)
        {
            return false; // the event was cancelled meanwhile - the refund e-mail replaces this one
        }

        var tickets = await db.Tickets.AsNoTracking()
            .Where(t => t.ReservationId == command.ReservationId && t.TransferredFromTicketId == null) // the buyer's own tickets
            .OrderBy(t => t.SeatLabel)
            .ToListAsync(cancellationToken);

        var body = new StringBuilder()
            .Append(CultureInfo.InvariantCulture, $"<p>Hi {WebUtility.HtmlEncode(data.DisplayName)},</p>")
            .Append(CultureInfo.InvariantCulture, $"<p>Your tickets for <b>{WebUtility.HtmlEncode(data.Title)}</b> ")
            .Append(CultureInfo.InvariantCulture, $"({WebUtility.HtmlEncode(data.Venue)}, {time.Format(data.StartsAt)}):</p><ul>");
        foreach (var ticket in tickets)
        {
            body.Append(CultureInfo.InvariantCulture, $"<li>Seat {WebUtility.HtmlEncode(ticket.SeatLabel)} - code <code>{ticket.Code}</code></li>");
        }

        body.Append("</ul><p>See you there!</p>");

        await emailSender.SendAsync(data.Email, $"Your tickets: {data.Title}", body.ToString(), cancellationToken);
        return true;
    }
}
