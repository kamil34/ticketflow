using Microsoft.EntityFrameworkCore;
using TicketFlow.Application.Abstractions;
using TicketFlow.Domain.Abstractions;
using TicketFlow.Domain.Events;
using TicketFlow.Domain.Reservations;
using TicketFlow.Domain.Users;
using TicketFlow.Domain.Waitlist;

namespace TicketFlow.Application.Auth;

/// <summary>Everything stored about the current user, as one file (GDPR access and portability).</summary>
public sealed record AccountDataExport(
    DateTimeOffset ExportedAt,
    AccountProfile Account,
    IReadOnlyList<ExportedSession> Sessions,
    IReadOnlyList<ExportedReservation> Reservations,
    IReadOnlyList<ExportedTicket> Tickets,
    IReadOnlyList<ExportedWaitlistEntry> Waitlist,
    IReadOnlyList<ExportedAuditEntry> AuditLog);

public sealed record AccountProfile(
    Guid Id, string Email, string DisplayName, UserRole Role, DateTimeOffset CreatedAt, DateTimeOffset? EmailVerifiedAt);

public sealed record ExportedSession(DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, DateTimeOffset? RevokedAt, string? IpAddress, string? UserAgent);

public sealed record ExportedReservation(
    Guid Id, string Event, DateTimeOffset EventStartsAt, ReservationStatus Status, DateTimeOffset CreatedAt,
    DateTimeOffset? ConfirmedAt, DateTimeOffset? RefundedAt, decimal TotalPrice, IReadOnlyList<ReservationItem> Seats);

/// <summary>No QR token: a file lying around must not get anyone in.</summary>
public sealed record ExportedTicket(
    Guid Id, string Event, DateTimeOffset EventStartsAt, string SeatLabel, decimal Price, string Code, DateTimeOffset IssuedAt,
    DateTimeOffset? CheckedInAt, DateTimeOffset? TransferredAt, bool Received);

public sealed record ExportedWaitlistEntry(string Event, WaitlistStatus Status, int RequestedSeats, DateTimeOffset JoinedAt, DateTimeOffset? ClosedAt);

public sealed record ExportedAuditEntry(DateTimeOffset OccurredAt, string Action, string Details, string? IpAddress);

public sealed record ExportAccountDataQuery;

internal sealed class ExportAccountDataQueryHandler(IAppDbContext db, ICurrentUser currentUser, TimeProvider clock)
    : IQueryHandler<ExportAccountDataQuery, AccountDataExport>
{
    public async Task<Result<AccountDataExport>> Handle(ExportAccountDataQuery query, CancellationToken cancellationToken)
    {
        var userId = currentUser.UserId;
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId && u.DeletedAt == null, cancellationToken);
        if (user is null)
        {
            return AccountErrors.Deleted;
        }

        var sessions = await db.RefreshTokens.AsNoTracking()
            .Where(t => t.UserId == userId)
            .OrderBy(t => t.CreatedAt)
            .Select(t => new ExportedSession(t.CreatedAt, t.ExpiresAt, t.RevokedAt, t.CreatedByIp, t.UserAgent))
            .ToListAsync(cancellationToken);

        var reservations = await db.Reservations.AsNoTracking()
            .Where(r => r.UserId == userId)
            .Join(db.Events, r => r.EventId, e => e.Id, (r, e) => new { Reservation = r, e.Title, e.StartsAt })
            .OrderBy(x => x.Reservation.CreatedAt)
            .ToListAsync(cancellationToken);

        var tickets = await db.Tickets.AsNoTracking()
            .Where(t => t.UserId == userId)
            .Join(db.Events, t => t.EventId, e => e.Id, (t, e) => new { Ticket = t, e.Title, e.StartsAt })
            .OrderBy(x => x.Ticket.IssuedAt)
            .Select(x => new ExportedTicket(
                x.Ticket.Id, x.Title, x.StartsAt, x.Ticket.SeatLabel, x.Ticket.Price, x.Ticket.Code, x.Ticket.IssuedAt,
                x.Ticket.CheckedInAt, x.Ticket.TransferredAt, x.Ticket.TransferredFromTicketId != null))
            .ToListAsync(cancellationToken);

        var waitlist = await db.WaitlistEntries.AsNoTracking()
            .Where(w => w.UserId == userId)
            .Join(db.Events, w => w.EventId, e => e.Id, (w, e) => new ExportedWaitlistEntry(e.Title, w.Status, w.RequestedSeats, w.JoinedAt, w.ClosedAt))
            .ToListAsync(cancellationToken);

        var audit = await db.AuditEntries.AsNoTracking()
            .Where(a => a.ActorId == userId)
            .OrderBy(a => a.OccurredAt)
            .Select(a => new ExportedAuditEntry(a.OccurredAt, a.Action, a.Details, a.IpAddress))
            .ToListAsync(cancellationToken);

        return new AccountDataExport(
            clock.GetUtcNow(),
            new AccountProfile(user.Id, user.Email, user.DisplayName, user.Role, user.CreatedAt, user.EmailVerifiedAt),
            sessions,
            reservations.Select(x => new ExportedReservation(
                x.Reservation.Id, x.Title, x.StartsAt, x.Reservation.Status, x.Reservation.CreatedAt, x.Reservation.ConfirmedAt,
                x.Reservation.RefundedAt, x.Reservation.TotalPrice, x.Reservation.Items)).ToList(),
            tickets,
            waitlist,
            audit);
    }
}
