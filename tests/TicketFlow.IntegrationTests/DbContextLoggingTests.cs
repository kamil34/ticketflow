using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TicketFlow.Infrastructure.Persistence;

namespace TicketFlow.IntegrationTests;

/// <summary>
/// A request the browser abandons mid-SaveChanges rolls back cleanly, but EF logs the cancelled commit as an error
/// before throwing. Real failures are logged by the exception handlers anyway, so EF's copy must not be an error:
/// the E2E run fails on any ERR line in the logs.
/// </summary>
public class DbContextLoggingTests(ApiFactory factory)
{
    [Fact]
    public void TransactionErrors_AreLoggedAsWarnings()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TicketFlowDbContext>();

        var warnings = db.GetService<IDbContextOptions>().FindExtension<CoreOptionsExtension>()!.WarningsConfiguration;

        Assert.Equal(LogLevel.Warning, warnings.GetLevel(RelationalEventId.TransactionError));
    }
}
