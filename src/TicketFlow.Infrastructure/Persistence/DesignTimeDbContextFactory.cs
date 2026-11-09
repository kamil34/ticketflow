using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace TicketFlow.Infrastructure.Persistence;

/// <summary>Used only by `dotnet ef` tooling to create migrations.</summary>
internal sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<TicketFlowDbContext>
{
    public TicketFlowDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<TicketFlowDbContext>()
            .UseNpgsql("Host=localhost;Database=ticketflow;Username=ticketflow;Password=ticketflow")
            .Options;
        return new TicketFlowDbContext(options);
    }
}
