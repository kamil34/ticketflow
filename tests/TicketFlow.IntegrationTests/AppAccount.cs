using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Npgsql;
using TicketFlow.Application;
using TicketFlow.Infrastructure;

namespace TicketFlow.IntegrationTests;

/// <summary>
/// Migrates as the owner, like the migration job, and creates the account the tests then run with. So every
/// integration test also proves that the app's limited rights are enough.
/// </summary>
internal static class AppAccount
{
    public const string Name = "ticketflow_app";
    public const string Password = "integration-tests-app-account";

    public static string ConnectionString(string owner) =>
        new NpgsqlConnectionStringBuilder(owner) { Username = Name, Password = Password }.ConnectionString;

    public static async Task MigrateAsync(string owner, bool seed, string name = Name, string password = Password)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Postgres"] = owner,
            ["RabbitMq:Enabled"] = "false",
            ["Database:AppUser:Name"] = name,
            ["Database:AppUser:Password"] = password,
        }).Build();

        await using var services = new ServiceCollection()
            .AddSingleton<IConfiguration>(configuration)
            .AddSingleton<IHostEnvironment>(new TestingEnvironment())
            .AddLogging()
            .AddApplication()
            .AddInfrastructure(configuration)
            .BuildServiceProvider();
        await services.MigrateDatabaseAsync(seed);
    }

    public static async Task<int> ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestHelpers.Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteNonQueryAsync(TestHelpers.Ct);
    }

    private sealed class TestingEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Testing"; // the seeder uses the public demo passwords
        public string ApplicationName { get; set; } = "TicketFlow.IntegrationTests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
