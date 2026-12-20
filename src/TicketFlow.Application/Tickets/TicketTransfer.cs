using System.Globalization;
using System.Net;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Common;
using TicketFlow.Domain.Abstractions;
using TicketFlow.Domain.Events;
using TicketFlow.Domain.Tickets;
using TicketFlow.Domain.Users;

namespace TicketFlow.Application.Tickets;

/// <summary>Body of POST /api/tickets/{ticketId}/transfer.</summary>
public sealed record TransferTicketRequest(string Email);

public sealed class TransferTicketRequestValidator : AbstractValidator<TransferTicketRequest>
{
    public TransferTicketRequestValidator() => RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(User.EmailMaxLength);
}

public sealed record TransferTicketCommand(Guid TicketId, string RecipientEmail);

/// <summary>Passes one of the current user's tickets on to another account (see <see cref="Ticket.TransferTo"/>).</summary>
internal sealed class TransferTicketCommandHandler(IAppDbContext db, ICurrentUser currentUser, TimeProvider clock)
    : ICommandHandler<TransferTicketCommand, bool>
{
    public async Task<Result<bool>> Handle(TransferTicketCommand command, CancellationToken cancellationToken)
    {
        // Someone else's ticket answers NotFound, like reservations: its existence is none of the caller's business.
        var ticket = await db.Tickets.SingleOrDefaultAsync(
            t => t.Id == command.TicketId && t.UserId == currentUser.UserId, cancellationToken);
        if (ticket is null)
        {
            return TicketErrors.NotFound;
        }

        // Only to accounts with a confirmed address: anyone can register with a friend's e-mail and wait for the ticket.
        // This does tell a signed-in ticket holder whether an e-mail has an account - accepted for a feature you use
        // with people you know; the endpoint is rate limited.
        var email = User.NormalizeEmail(command.RecipientEmail);
        var recipientId = await db.Users
            .Where(u => u.Email == email && (u.EmailVerifiedAt != null || u.Id == currentUser.UserId)) // yourself: a clearer error below
            .Select(u => (Guid?)u.Id)
            .SingleOrDefaultAsync(cancellationToken);

        // The recipient's account must not be deleted while the ticket is on its way to it.
        await using var transaction = await db.BeginTransactionAsync(cancellationToken);
        if (recipientId is null || !await db.LockActiveUserAsync(recipientId.Value, UserRowLock.Share, cancellationToken))
        {
            return TicketErrors.RecipientNotFound;
        }

        var @event = await db.Events.AsNoTracking().SingleAsync(e => e.Id == ticket.EventId, cancellationToken);
        var transferred = ticket.TransferTo(recipientId.Value, @event, clock.GetUtcNow());
        if (transferred.IsFailure)
        {
            return transferred.Error!;
        }

        db.Tickets.Add(transferred.Value);
        try
        {
            // xmin on the ticket: a gate scanning it at the same moment, or a second transfer, makes one of them fail.
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            var winner = await db.Tickets.AsNoTracking()
                .Where(t => t.Id == ticket.Id)
                .Select(t => t.CheckedInAt)
                .SingleAsync(cancellationToken);
            return winner is { } checkedInAt ? TicketErrors.AlreadyCheckedIn(checkedInAt) : TicketErrors.Transferred;
        }

        await transaction.CommitAsync(cancellationToken);
        return true;
    }
}

// ---------- My tickets ----------

public sealed record MyTicketDto(
    Guid TicketId,
    Guid EventId,
    string EventTitle,
    string Venue,
    DateTimeOffset StartsAt,
    EventStatus EventStatus,
    string Code,
    string SeatLabel,
    decimal Price,
    DateTimeOffset? CheckedInAt,
    string QrToken,
    string? ReceivedFrom);

public sealed record GetMyTicketsQuery;

/// <summary>Every ticket the user can get in with: bought ones and received ones, not the ones passed on.</summary>
internal sealed class GetMyTicketsQueryHandler(IAppDbContext db, ICurrentUser currentUser, ITicketTokenService tokens)
    : IQueryHandler<GetMyTicketsQuery, IReadOnlyList<MyTicketDto>>
{
    public async Task<Result<IReadOnlyList<MyTicketDto>>> Handle(GetMyTicketsQuery query, CancellationToken cancellationToken)
    {
        var rows = await db.Tickets.AsNoTracking()
            .Where(t => t.UserId == currentUser.UserId && t.TransferredAt == null)
            .Join(db.Events, t => t.EventId, e => e.Id, (t, e) => new { Ticket = t, Event = e })
            .OrderBy(x => x.Event.StartsAt).ThenBy(x => x.Ticket.SeatLabel)
            .Select(x => new
            {
                x.Ticket,
                x.Event.Title,
                x.Event.Venue,
                x.Event.StartsAt,
                x.Event.Status,
                From = db.Tickets.Where(p => p.Id == x.Ticket.TransferredFromTicketId)
                    .Join(db.Users, p => p.UserId, u => u.Id, (p, u) => u.DisplayName)
                    .FirstOrDefault(),
            })
            .ToListAsync(cancellationToken);

        return rows.Select(r => new MyTicketDto(
                r.Ticket.Id, r.Ticket.EventId, r.Title, r.Venue, r.StartsAt, r.Status, r.Ticket.Code, r.Ticket.SeatLabel,
                r.Ticket.Price, r.Ticket.CheckedInAt, tokens.CreateToken(r.Ticket.Id, r.Ticket.EventId), r.From))
            .ToList();
    }
}

// ---------- E-mail to the recipient (worker) ----------

public sealed record SendTicketTransferredEmailCommand(Guid NewTicketId);

internal sealed class SendTicketTransferredEmailCommandHandler(IAppDbContext db, IEmailSender emailSender, EmailTime time)
    : ICommandHandler<SendTicketTransferredEmailCommand, bool>
{
    public async Task<Result<bool>> Handle(SendTicketTransferredEmailCommand command, CancellationToken cancellationToken)
    {
        var data = await db.Tickets.AsNoTracking()
            .Where(t => t.Id == command.NewTicketId)
            .Join(db.Users, t => t.UserId, u => u.Id, (t, u) => new { Ticket = t, u.Email, u.DisplayName })
            .Join(db.Events, x => x.Ticket.EventId, e => e.Id, (x, e) => new { x.Ticket, x.Email, x.DisplayName, e.Title, e.Venue, e.StartsAt })
            .SingleOrDefaultAsync(cancellationToken);
        if (data is null)
        {
            return TicketErrors.NotFound;
        }

        if (data.Ticket.IsTransferred)
        {
            return false; // already passed on again - the next holder gets their own e-mail
        }

        var from = await db.Tickets.AsNoTracking()
            .Where(t => t.Id == data.Ticket.TransferredFromTicketId)
            .Join(db.Users, t => t.UserId, u => u.Id, (t, u) => u.DisplayName)
            .FirstOrDefaultAsync(cancellationToken) ?? "Someone";

        var body = string.Create(CultureInfo.InvariantCulture, $"""
            <p>Hi {WebUtility.HtmlEncode(data.DisplayName)},</p>
            <p>{WebUtility.HtmlEncode(from)} passed a ticket on to you: <b>{WebUtility.HtmlEncode(data.Title)}</b>
            ({WebUtility.HtmlEncode(data.Venue)}, {time.Format(data.StartsAt)}), seat <b>{WebUtility.HtmlEncode(data.Ticket.SeatLabel)}</b>,
            code <code>{data.Ticket.Code}</code>.</p>
            <p>Your QR code is under "My tickets" in TicketFlow.</p>
            """);
        await emailSender.SendAsync(data.Email, $"A ticket for you: {data.Title}", body, cancellationToken);
        return true;
    }
}
