using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.PostgreSql;
using TicketFlow.Application.Auth;
using TicketFlow.Infrastructure.Persistence;

[assembly: AssemblyFixture(typeof(TicketFlow.IntegrationTests.ApiFactory))]

namespace TicketFlow.IntegrationTests;

/// <summary>
/// Boots the real API in-memory against a real PostgreSQL started in Docker (Testcontainers).
/// No EF InMemory provider: xmin concurrency, jsonb and SKIP LOCKED only behave correctly on PostgreSQL.
/// </summary>
public sealed class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();

    /// <summary>The schema owner, for checks the app's own account isn't allowed to make.</summary>
    public string OwnerConnectionString => _postgres.GetConnectionString();

    public string AppConnectionString => AppAccount.ConnectionString(OwnerConnectionString);

    public async ValueTask InitializeAsync()
    {
        await _postgres.StartAsync();
        await AppAccount.MigrateAsync(OwnerConnectionString, seed: true);
        _ = Server; // force host start
    }

    public new async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        await _postgres.DisposeAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Postgres", AppConnectionString); // limited rights, as deployed
        builder.UseSetting("RabbitMq:Enabled", "false");
        builder.UseSetting("Jwt:SigningKey", "integration-tests-signing-key-0123456789abcdef");
        builder.UseSetting("Tickets:SigningKey", "integration-tests-ticket-qr-key-0123456789abcdef");
        builder.UseSetting("Database:MigrateOnStartup", "false");
        builder.UseSetting("RateLimiting:AuthPerMinute", "10000"); // tests register many users from one "IP"
        builder.UseSetting("RateLimiting:SessionPerMinute", "10000");
    }

    public async Task<HttpClient> CreateAuthenticatedClientAsync(string? email = null, string password = "Passw0rd!")
    {
        var client = CreateClient();
        email ??= $"user-{Guid.NewGuid():N}@test.local";

        var response = await client.PostAsJsonAsync("/api/auth/register", new RegisterCommand(email, password, "Test User"));
        if (!response.IsSuccessStatusCode)
        {
            response = await client.PostAsJsonAsync("/api/auth/login", new LoginCommand(email, password));
        }

        response.EnsureSuccessStatusCode();
        var auth = await response.Content.ReadFromJsonAsync<AuthResponse>(Json);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth!.AccessToken);
        return client;
    }

    /// <summary>As if the owner had opened the link from the e-mail.</summary>
    public Task<int> ConfirmEmailAsync(string email) => WithDbAsync(db =>
        db.Users.Where(u => u.Email == email).ExecuteUpdateAsync(s => s.SetProperty(u => u.EmailVerifiedAt, DateTimeOffset.UtcNow)));

    public async Task<HttpClient> CreateAdminClientAsync() =>
        await CreateAuthenticatedClientAsync(DbSeeder.AdminEmail, DbSeeder.AdminPassword);

    public async Task<T> WithDbAsync<T>(Func<TicketFlowDbContext, Task<T>> action)
    {
        await using var scope = Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<TicketFlowDbContext>());
    }

    /// <summary>Until a connection running such a query waits for a lock.</summary>
    public async Task WaitForBlockedQueryAsync(string pattern)
    {
        for (var i = 0; i < 100; i++)
        {
            var blocked = await WithDbAsync(db => db.Database.SqlQuery<int>(
                $"SELECT count(*)::int AS \"Value\" FROM pg_stat_activity WHERE wait_event_type = 'Lock' AND query ILIKE {pattern}").SingleAsync());
            if (blocked > 0)
            {
                return;
            }

            await Task.Delay(50);
        }

        Assert.Fail($"no query like {pattern} waited for a lock");
    }
}
