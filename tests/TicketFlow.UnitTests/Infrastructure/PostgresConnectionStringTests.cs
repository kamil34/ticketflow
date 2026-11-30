using Microsoft.Extensions.Configuration;
using Npgsql;
using TicketFlow.Infrastructure.Persistence;

namespace TicketFlow.UnitTests.Infrastructure;

public class PostgresConnectionStringTests
{
    [Fact]
    public void From_TurnsGssEncryptionOff_ByDefault()
    {
        var builder = PostgresConnectionString.From(Config("Host=db;Username=u;Password=p"));

        Assert.Equal(GssEncryptionMode.Disable, builder.GssEncryptionMode);
        Assert.Equal("db", builder.Host);
    }

    [Fact]
    public void From_KeepsAnExplicitGssSetting()
    {
        var builder = PostgresConnectionString.From(Config("Host=db;Gss Encryption Mode=Require"));

        Assert.Equal(GssEncryptionMode.Require, builder.GssEncryptionMode);
    }

    private static IConfiguration Config(string connectionString) =>
        new ConfigurationBuilder().AddInMemoryCollection([new("ConnectionStrings:Postgres", connectionString)]).Build();
}
