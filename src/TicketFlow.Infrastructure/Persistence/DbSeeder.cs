using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TicketFlow.Application.Abstractions;
using TicketFlow.Domain.Events;
using TicketFlow.Domain.Users;

namespace TicketFlow.Infrastructure.Persistence;

/// <summary>Demo data for local development (admin, customer and gate staff accounts and a few events).</summary>
public sealed class DbSeeder(TicketFlowDbContext db, IPasswordHasher passwordHasher, TimeProvider clock, ILogger<DbSeeder> logger)
{
    public const string AdminEmail = "admin@ticketflow.local";
    public const string AdminPassword = "Admin123!";
    public const string DemoEmail = "demo@ticketflow.local";
    public const string DemoPassword = "Demo1234!";

    public const string StaffEmail = "staff@ticketflow.local";
    public const string StaffPassword = "Staff123!";

    public async Task SeedAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow();

        if (!await db.Users.AnyAsync(cancellationToken))
        {
            AddUser(AdminEmail, "Admin", UserRole.Admin, AdminPassword, now);
            AddUser(DemoEmail, "Demo User", UserRole.Customer, DemoPassword, now);

            AddEvent("Symfonia Nowego Swiata", "Filharmonia Narodowa, Warszawa", now.AddDays(14),
                [new("A", 12, 249m), new("B", 14, 199m), new("C", 14, 199m), new("D", 16, 149m), new("E", 16, 99m)], now);
            AddEvent(".NET Conf Poland - afterparty", "Klub Hydrozagadka, Warszawa", now.AddDays(30),
                [new("A", 10, 59m), new("B", 10, 59m), new("C", 10, 39m)], now);
            AddEvent("Stand-up: Koniec Sprintu", "Teatr Capitol, Wroclaw", now.AddDays(45),
                [new("A", 8, 129m), new("B", 10, 109m), new("C", 12, 89m), new("D", 12, 89m)], now);
            logger.LogInformation("Seeding demo data: {Admin} / {Demo}", AdminEmail, DemoEmail);
        }

        // The staff account came with the check-in feature - checked on its own so existing dev databases get it too.
        if (!await db.Users.AnyAsync(u => u.Email == StaffEmail, cancellationToken))
        {
            AddUser(StaffEmail, "Gate Staff", UserRole.Staff, StaffPassword, now);
            logger.LogInformation("Seeding gate staff account: {Staff}", StaffEmail);
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private void AddUser(string email, string name, UserRole role, string password, DateTimeOffset now)
    {
        var user = User.Create(email, name, role, now);
        user.SetPasswordHash(passwordHasher.Hash(user, password));
        db.Users.Add(user);
    }

    private void AddEvent(string title, string venue, DateTimeOffset startsAt, SeatRowDefinition[] rows, DateTimeOffset now)
    {
        var (@event, seats) = Event.Create(title, venue, startsAt, rows, now).Value;
        db.Events.Add(@event);
        db.Seats.AddRange(seats);
    }
}
