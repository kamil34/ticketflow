using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TicketFlow.Domain.Events;
using TicketFlow.Domain.Reservations;
using TicketFlow.Domain.Users;
using TicketFlow.Domain.Waitlist;

namespace TicketFlow.Infrastructure.Persistence.Configurations;

internal sealed class WaitlistEntryConfiguration : IEntityTypeConfiguration<WaitlistEntry>
{
    public void Configure(EntityTypeBuilder<WaitlistEntry> builder)
    {
        builder.ToTable("waitlist_entries");
        builder.HasKey(w => w.Id);
        builder.Property(w => w.Status).HasConversion<string>().HasMaxLength(16);
        builder.Ignore(w => w.IsActive);

        // xmin: an entry is offered at most once even when two worker replicas plan offers at the same time.
        builder.Property(w => w.Version).IsRowVersion();

        builder.HasOne<User>().WithMany().HasForeignKey(w => w.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Event>().WithMany().HasForeignKey(w => w.EventId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Reservation>().WithMany().HasForeignKey(w => w.OfferedReservationId).OnDelete(DeleteBehavior.Restrict);

        // Business rule enforced by the database: one active (waiting or offered) entry per user and event.
        builder.HasIndex(w => new { w.UserId, w.EventId })
            .IsUnique()
            .HasFilter("\"Status\" IN ('Waiting', 'Offered')")
            .HasDatabaseName("IX_waitlist_entries_one_active_per_user_event");

        // FIFO queue scan: WHERE EventId = @e AND Status = 'Waiting' ORDER BY JoinedAt.
        builder.HasIndex(w => new { w.EventId, w.Status, w.JoinedAt });

        // Reservation -> entry lookup when an offered reservation is confirmed / expires / is cancelled.
        // Unique: a reservation can be the offer of at most one entry.
        builder.HasIndex(w => w.OfferedReservationId).IsUnique();
    }
}
