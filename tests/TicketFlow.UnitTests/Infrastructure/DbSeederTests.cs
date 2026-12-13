using TicketFlow.Infrastructure.Persistence;

namespace TicketFlow.UnitTests.Infrastructure;

public class DbSeederTests
{
    [Fact]
    public void ThePublicDemoPassword_IsUsedInDevelopmentOnly()
    {
        Assert.Equal(DbSeeder.AdminPassword, DbSeeder.ResolvePassword("Seed:AdminPassword", null, DbSeeder.AdminPassword, isDevelopment: true));
        Assert.Null(DbSeeder.ResolvePassword("Seed:AdminPassword", null, DbSeeder.AdminPassword, isDevelopment: false));
        Assert.Null(DbSeeder.ResolvePassword("Seed:AdminPassword", "", DbSeeder.AdminPassword, isDevelopment: false));
    }

    [Fact]
    public void AConfiguredPassword_WinsEverywhere_ButMustBeLongEnough()
    {
        Assert.Equal("a-long-secret-1", DbSeeder.ResolvePassword("Seed:AdminPassword", "a-long-secret-1", DbSeeder.AdminPassword, isDevelopment: false));
        Assert.Throws<InvalidOperationException>(() => DbSeeder.ResolvePassword("Seed:AdminPassword", "short", DbSeeder.AdminPassword, isDevelopment: false));
    }
}
