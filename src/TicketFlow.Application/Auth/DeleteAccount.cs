using FluentValidation;
using Microsoft.EntityFrameworkCore;
using TicketFlow.Application.Abstractions;
using TicketFlow.Domain.Abstractions;
using TicketFlow.Domain.Events;
using TicketFlow.Domain.Reservations;
using TicketFlow.Domain.Users;
using TicketFlow.Domain.Waitlist;

namespace TicketFlow.Application.Auth;

public sealed record DeleteAccountCommand(string CurrentPassword);

public sealed class DeleteAccountCommandValidator : AbstractValidator<DeleteAccountCommand>
{
    public DeleteAccountCommandValidator() => RuleFor(x => x.CurrentPassword).NotEmpty().MaximumLength(128);
}

/// <summary>
/// Removes the personal data of the current user's account (see <see cref="User.Delete"/>). Refused while something
/// is still open that needs the owner: a hold, a ticket to a coming event, tickets or money on their way.
/// </summary>
internal sealed class DeleteAccountCommandHandler(
    IAppDbContext db,
    ICurrentUser currentUser,
    IPasswordHasher passwordHasher,
    ILoginThrottle throttle,
    TimeProvider clock) : ICommandHandler<DeleteAccountCommand, bool>
{
    public async Task<Result<bool>> Handle(DeleteAccountCommand command, CancellationToken cancellationToken)
    {
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == currentUser.UserId && u.DeletedAt == null, cancellationToken);
        if (user is null)
        {
            return AccountErrors.Deleted;
        }

        if (user.Role != UserRole.Customer)
        {
            return AccountErrors.NotDeletable; // the audit log and the gate history need to say who it was
        }

        if (await throttle.BeginAttemptAsync(user.Email, cancellationToken) is { } blockedFor)
        {
            return UserErrors.TooManyAttempts(blockedFor);
        }

        if (!passwordHasher.Verify(user, command.CurrentPassword))
        {
            return AccountErrors.WrongPassword;
        }

        // Locked before looking for open matters: a ticket passed on to this account or a reservation made at this moment
        // either committed already (and is seen below) or waits and then finds the account deleted.
        var now = clock.GetUtcNow();
        await using var transaction = await db.BeginTransactionAsync(cancellationToken);
        if (!await db.LockActiveUserAsync(user.Id, UserRowLock.Exclusive, cancellationToken))
        {
            return AccountErrors.Deleted;
        }

        if (await OpenMatterAsync(user.Id, now, cancellationToken) is { } open)
        {
            return open;
        }

        // Sessions before the user row: a rotation locks its token first and the user second (foreign key), and the other
        // order here would be a deadlock. Again at the end for the successor of a rotation that was in progress.
        var sessions = db.RefreshTokens.Where(t => t.UserId == user.Id);
        await sessions.ExecuteDeleteAsync(cancellationToken);

        await throttle.ClearAsync(user.Email, cancellationToken); // also hides the old address
        user.Delete(now);
        foreach (var entry in await db.WaitlistEntries
            .Where(w => w.UserId == user.Id && w.Status == WaitlistStatus.Waiting)
            .ToListAsync(cancellationToken))
        {
            entry.Leave(now);
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return UserErrors.ConcurrentUpdate; // e.g. a waitlist offer was made at this moment
        }

        await sessions.ExecuteDeleteAsync(cancellationToken);
        await db.PasswordResetTokens.Where(t => t.UserId == user.Id).ExecuteDeleteAsync(cancellationToken);
        await db.EmailVerifications.Where(v => v.UserId == user.Id).ExecuteDeleteAsync(cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    private async Task<Error?> OpenMatterAsync(Guid userId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var reservations = db.Reservations.Where(r => r.UserId == userId);
        if (await reservations.AnyAsync(r => r.Status == ReservationStatus.Pending, cancellationToken))
        {
            return AccountErrors.HasPendingReservations;
        }

        var validTickets = db.Tickets.Where(t => t.UserId == userId && t.TransferredAt == null && t.CheckedInAt == null);
        if (await validTickets.AnyAsync(
            t => db.Events.Any(e => e.Id == t.EventId && e.Status != EventStatus.Cancelled && e.StartsAt > now), cancellationToken))
        {
            return AccountErrors.HasUpcomingTickets;
        }

        var openPayments = await reservations.AnyAsync(
            r => (r.Status == ReservationStatus.Confirmed
                    && (r.TicketsIssuedAt == null || db.Events.Any(e => e.Id == r.EventId && e.Status == EventStatus.Cancelled)))
                || (r.Status == ReservationStatus.Refunded && r.PaymentId != null && r.RefundIssuedAt == null),
            cancellationToken);
        return openPayments ? AccountErrors.HasOpenPayments : null;
    }
}
