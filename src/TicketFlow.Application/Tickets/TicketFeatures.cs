using System.Globalization;
using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using TicketFlow.Application.Abstractions;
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

internal sealed class SendTicketsEmailCommandHandler(IAppDbContext db, IEmailSender emailSender)
    : ICommandHandler<SendTicketsEmailCommand, bool>
{
    public async Task<Result<bool>> Handle(SendTicketsEmailCommand command, CancellationToken cancellationToken)
    {
        var data = await db.Reservations.AsNoTracking()
            .Where(r => r.Id == command.ReservationId)
            .Join(db.Users, r => r.UserId, u => u.Id, (r, u) => new { r.EventId, u.Email, u.DisplayName })
            .Join(db.Events, x => x.EventId, e => e.Id, (x, e) => new { x.Email, x.DisplayName, e.Title, e.Venue, e.StartsAt })
            .SingleOrDefaultAsync(cancellationToken);
        if (data is null)
        {
            return ReservationErrors.NotFound;
        }

        var tickets = await db.Tickets.AsNoTracking()
            .Where(t => t.ReservationId == command.ReservationId)
            .OrderBy(t => t.SeatLabel)
            .ToListAsync(cancellationToken);

        var body = new StringBuilder()
            .Append(CultureInfo.InvariantCulture, $"<p>Hi {WebUtility.HtmlEncode(data.DisplayName)},</p>")
            .Append(CultureInfo.InvariantCulture, $"<p>Your tickets for <b>{WebUtility.HtmlEncode(data.Title)}</b> ")
            .Append(CultureInfo.InvariantCulture, $"({WebUtility.HtmlEncode(data.Venue)}, {data.StartsAt:yyyy-MM-dd HH:mm} UTC):</p><ul>");
        foreach (var ticket in tickets)
        {
            body.Append(CultureInfo.InvariantCulture, $"<li>Seat {ticket.SeatLabel} - code <code>{ticket.Code}</code></li>");
        }

        body.Append("</ul><p>See you there!</p>");

        // Events created before titles were validated may still contain line breaks, which a mail subject rejects.
        var subject = $"Your tickets: {string.Concat(data.Title.Select(c => char.IsControl(c) ? ' ' : c))}";
        await emailSender.SendAsync(data.Email, subject, body.ToString(), cancellationToken);
        return true;
    }
}
