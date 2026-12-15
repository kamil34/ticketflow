using Microsoft.EntityFrameworkCore;
using Npgsql;
using TicketFlow.Application.Abstractions;
using TicketFlow.Domain.Abstractions;
using TicketFlow.Domain.Audit;
using TicketFlow.Domain.Events;
using TicketFlow.Domain.Reservations;
using TicketFlow.Domain.Tickets;
using TicketFlow.Domain.Users;
using TicketFlow.Domain.Waitlist;
using TicketFlow.Infrastructure.Messaging;
using TicketFlow.Infrastructure.Outbox;
using TicketFlow.Infrastructure.Telemetry;

namespace TicketFlow.Infrastructure.Persistence;

public sealed class TicketFlowDbContext(DbContextOptions<TicketFlowDbContext> options) : DbContext(options), IAppDbContext
{
    public DbSet<User> Users => Set<User>();
    public DbSet<Event> Events => Set<Event>();
    public DbSet<Seat> Seats => Set<Seat>();
    public DbSet<Reservation> Reservations => Set<Reservation>();
    public DbSet<Ticket> Tickets => Set<Ticket>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<PasswordResetToken> PasswordResetTokens => Set<PasswordResetToken>();
    public DbSet<EmailVerification> EmailVerifications => Set<EmailVerification>();
    public DbSet<WaitlistEntry> WaitlistEntries => Set<WaitlistEntry>();
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    internal DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    internal DbSet<ProcessedMessage> ProcessedMessages => Set<ProcessedMessage>();

    // Domain events saved inside an explicit transaction; counted only when it commits (MetricsTransactionInterceptor).
    private readonly List<IDomainEvent> _uncommittedEvents = [];

    public Task<Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction> BeginTransactionAsync(CancellationToken cancellationToken = default) =>
        Database.BeginTransactionAsync(cancellationToken);

    public async Task<string?> LockPasswordHashAsync(Guid userId, CancellationToken cancellationToken = default) =>
        (await Database.SqlQuery<string>($"""SELECT "PasswordHash" AS "Value" FROM users WHERE "Id" = {userId} FOR SHARE""")
            .ToListAsync(cancellationToken)).SingleOrDefault();

    public async Task<bool> LockActiveUserAsync(Guid userId, UserRowLock mode, CancellationToken cancellationToken = default)
    {
        var rows = mode == UserRowLock.Exclusive
            ? Database.SqlQuery<int>($"""SELECT 1 AS "Value" FROM users WHERE "Id" = {userId} AND "DeletedAt" IS NULL FOR NO KEY UPDATE""")
            : Database.SqlQuery<int>($"""SELECT 1 AS "Value" FROM users WHERE "Id" = {userId} AND "DeletedAt" IS NULL FOR SHARE""");
        return (await rows.ToListAsync(cancellationToken)).Count == 1;
    }

    internal void OnTransactionStarted() => _uncommittedEvents.Clear();

    internal void OnTransactionCommitted()
    {
        BusinessMetrics.RecordCommitted(_uncommittedEvents);
        _uncommittedEvents.Clear();
    }

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        // Taken before saving: the outbox interceptor clears them while writing the outbox rows.
        var domainEvents = ChangeTracker.Entries<AggregateRoot>().SelectMany(e => e.Entity.DomainEvents).ToList();
        try
        {
            var saved = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
            if (Database.CurrentTransaction is null)
            {
                BusinessMetrics.RecordCommitted(domainEvents); // committed right now
            }
            else
            {
                // E.g. a consumer's inbox transaction: a later step may still roll it back, and the retry would count again.
                _uncommittedEvents.AddRange(domainEvents);
            }

            return saved;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } pg)
        {
            // Lets the Application layer react to duplicates without referencing Npgsql.
            throw new UniqueConstraintViolationException(pg.ConstraintName, ex);
        }
        catch (Exception ex) when (FindPostgresError(ex) is { SqlState: PostgresErrorCodes.DeadlockDetected })
        {
            // Two transactions updating the same rows in a different order: PostgreSQL aborts one of them. For the
            // caller that is simply a lost race, so it gets the same exception as an xmin mismatch and retries / answers 409.
            throw new DbUpdateConcurrencyException("Deadlock detected, the transaction lost a race with a concurrent one.", ex);
        }
    }

    // The deadlock may arrive wrapped by EF Core's execution strategy ("likely due to a transient failure").
    private static PostgresException? FindPostgresError(Exception? ex)
    {
        for (; ex is not null; ex = ex.InnerException)
        {
            if (ex is PostgresException pg)
            {
                return pg;
            }
        }

        return null;
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(TicketFlowDbContext).Assembly);

        foreach (var entityType in modelBuilder.Model.GetEntityTypes()
                     .Where(t => typeof(AggregateRoot).IsAssignableFrom(t.ClrType)))
        {
            modelBuilder.Entity(entityType.ClrType).Ignore(nameof(AggregateRoot.DomainEvents));
        }
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<decimal>().HavePrecision(10, 2);
        configurationBuilder.Properties<string>().HaveMaxLength(256);
    }
}
