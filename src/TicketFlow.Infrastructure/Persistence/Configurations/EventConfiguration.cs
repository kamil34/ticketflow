using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TicketFlow.Domain.Events;

namespace TicketFlow.Infrastructure.Persistence.Configurations;

internal sealed class EventConfiguration : IEntityTypeConfiguration<Event>
{
    public void Configure(EntityTypeBuilder<Event> builder)
    {
        builder.ToTable("events");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Title).HasMaxLength(Event.TitleMaxLength);
        builder.Property(e => e.Venue).HasMaxLength(Event.VenueMaxLength);
        builder.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
        builder.Property(e => e.CancellationReason).HasMaxLength(Event.CancellationReasonMaxLength);
        builder.Property(e => e.Version).IsRowVersion(); // two admins cancelling at once: one wins
        builder.HasIndex(e => e.StartsAt);
    }
}

internal sealed class SeatConfiguration : IEntityTypeConfiguration<Seat>
{
    public void Configure(EntityTypeBuilder<Seat> builder)
    {
        builder.ToTable("seats");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Row).HasMaxLength(5);
        builder.Property(s => s.Status).HasConversion<string>().HasMaxLength(16);
        builder.Ignore(s => s.Label);

        // Maps to PostgreSQL's xmin system column -> optimistic concurrency without an extra column.
        builder.Property(s => s.Version).IsRowVersion();

        builder.HasOne<Event>().WithMany().HasForeignKey(s => s.EventId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(s => new { s.EventId, s.Row, s.Number }).IsUnique();
        builder.HasIndex(s => new { s.EventId, s.Status });
    }
}
