using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TicketFlow.Domain.Events;
using TicketFlow.Domain.Reservations;
using TicketFlow.Domain.Tickets;
using TicketFlow.Domain.Users;

namespace TicketFlow.Infrastructure.Persistence.Configurations;

internal sealed class ReservationConfiguration : IEntityTypeConfiguration<Reservation>
{
    public void Configure(EntityTypeBuilder<Reservation> builder)
    {
        builder.ToTable("reservations");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Status).HasConversion<string>().HasMaxLength(16);
        builder.Property(r => r.Version).IsRowVersion();
        builder.Property(r => r.CheckoutSessionId).HasMaxLength(255);
        builder.Property(r => r.PaymentId).HasMaxLength(255);
        // Reconciliation: provider refunds that weren't accepted yet. Partial, so it only holds those few rows
        // (simulated payments have no PaymentId and never need a provider refund).
        builder.HasIndex(r => r.RefundedAt)
            .HasFilter("\"Status\" = 'Refunded' AND \"PaymentId\" IS NOT NULL AND \"RefundIssuedAt\" IS NULL")
            .HasDatabaseName("IX_reservations_refund_not_issued");
        builder.Ignore(r => r.TotalPrice);
        builder.Ignore(r => r.SeatIds);

        // Seat snapshot stored as a jsonb column - always read/written together with the reservation.
        builder.OwnsMany(r => r.Items, items =>
        {
            items.ToJson();
            items.Property(i => i.SeatLabel).HasMaxLength(10);
        });
        builder.Navigation(r => r.Items).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasOne<User>().WithMany().HasForeignKey(r => r.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Event>().WithMany().HasForeignKey(r => r.EventId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(r => r.UserId);
        // Business rule enforced by the database: at most one pending reservation per user and event.
        builder.HasIndex(r => new { r.UserId, r.EventId })
            .IsUnique()
            .HasFilter("\"Status\" = 'Pending'")
            .HasDatabaseName("IX_reservations_one_pending_per_user_event");
        // Supports the expiry job: WHERE Status = 'Pending' AND ExpiresAt <= now.
        builder.HasIndex(r => new { r.Status, r.ExpiresAt });
    }
}

internal sealed class TicketConfiguration : IEntityTypeConfiguration<Ticket>
{
    public void Configure(EntityTypeBuilder<Ticket> builder)
    {
        builder.ToTable("tickets");
        builder.HasKey(t => t.Id);
        builder.Property(t => t.Code).HasMaxLength(Ticket.CodeLength);
        builder.Property(t => t.SeatLabel).HasMaxLength(10);
        builder.HasIndex(t => t.Code).IsUnique();
        // A seat has one valid ticket - last line of defence against duplicate issuing. Partial: a ticket that was
        // passed on stays as history next to the recipient's new one.
        builder.HasIndex(t => t.SeatId).IsUnique().HasFilter("\"TransferredAt\" IS NULL");
        builder.HasIndex(t => t.UserId); // "my tickets"
        builder.HasIndex(t => t.ReservationId);
        builder.HasIndex(t => t.EventId); // gate counter: tickets / checked-in per event

        // xmin: two gates scanning the same ticket -> the second UPDATE matches 0 rows -> 409.
        builder.Property(t => t.Version).IsRowVersion();
        builder.Ignore(t => t.IsCheckedIn);
        builder.HasOne<User>().WithMany().HasForeignKey(t => t.CheckedInBy).OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Reservation>().WithMany().HasForeignKey(t => t.ReservationId).OnDelete(DeleteBehavior.Restrict);
    }
}
