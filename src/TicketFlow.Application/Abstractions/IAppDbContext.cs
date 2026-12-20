using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using TicketFlow.Domain.Audit;
using TicketFlow.Domain.Events;
using TicketFlow.Domain.Reservations;
using TicketFlow.Domain.Tickets;
using TicketFlow.Domain.Users;
using TicketFlow.Domain.Waitlist;

namespace TicketFlow.Application.Abstractions;

/// <summary>
/// Pragmatic choice: handlers use EF Core directly (DbContext already is a Unit of Work + Repository),
/// instead of wrapping it in generic repositories that would only hide LINQ.
/// </summary>
public interface IAppDbContext
{
    DbSet<User> Users { get; }
    DbSet<Event> Events { get; }
    DbSet<Seat> Seats { get; }
    DbSet<Reservation> Reservations { get; }
    DbSet<Ticket> Tickets { get; }
    DbSet<RefreshToken> RefreshTokens { get; }
    DbSet<PasswordResetToken> PasswordResetTokens { get; }
    DbSet<EmailVerification> EmailVerifications { get; }
    DbSet<WaitlistEntry> WaitlistEntries { get; }
    DbSet<AuditEntry> AuditEntries { get; }

    /// <summary>Lets a handler drop the state of a failed SaveChanges before retrying with fresh data (optimistic concurrency).</summary>
    ChangeTracker ChangeTracker { get; }

    /// <summary>Access to an entity's tracking info, e.g. to check a row version the client sent.</summary>
    EntityEntry<TEntity> Entry<TEntity>(TEntity entity) where TEntity : class;

    /// <summary>For the few handlers whose writes include ExecuteUpdate/ExecuteDelete next to SaveChanges.</summary>
    Task<Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction> BeginTransactionAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// The user's current password hash, with the row locked until the transaction ends (FOR SHARE): a password change
    /// either happened before, and the hash shows it, or waits for this transaction. Null for an unknown user.
    /// </summary>
    Task<string?> LockPasswordHashAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Locks the user's row until the transaction ends; false when there is no such account or it was deleted.
    /// <see cref="UserRowLock.Share"/> for something that needs the account to stay (a reservation, a received ticket),
    /// <see cref="UserRowLock.Exclusive"/> for deleting it: one waits for the other, so neither misses the other's change.
    /// </summary>
    Task<bool> LockActiveUserAsync(Guid userId, UserRowLock mode, CancellationToken cancellationToken = default);

    /// <summary>Saves the tracked changes in one transaction (domain events go to the outbox in the same one).</summary>
    /// <exception cref="UniqueConstraintViolationException">A unique index was violated (e.g. a concurrent duplicate insert).</exception>
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}

/// <summary>How <see cref="IAppDbContext.LockActiveUserAsync"/> locks the user's row.</summary>
public enum UserRowLock
{
    /// <summary>FOR SHARE: many at once, but not together with <see cref="Exclusive"/>.</summary>
    Share,

    /// <summary>
    /// FOR NO KEY UPDATE: waits for and blocks <see cref="Share"/>, but not the foreign key checks of inserts that point to the
    /// user (a refresh token rotation), which would otherwise deadlock with it.
    /// </summary>
    Exclusive,
}

/// <summary>Provider-neutral translation of a unique index violation (PostgreSQL 23505), raised by the infrastructure.</summary>
public sealed class UniqueConstraintViolationException(string? constraintName, Exception innerException)
    : Exception($"Unique constraint '{constraintName}' was violated.", innerException)
{
    public string? ConstraintName { get; } = constraintName;
}
