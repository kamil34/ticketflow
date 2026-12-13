using Npgsql;
using static TicketFlow.IntegrationTests.TestHelpers;

namespace TicketFlow.IntegrationTests;

/// <summary>What the app's database account can't do. That it can do enough is covered by all the other tests.</summary>
public class DatabaseAppUserTests(ApiFactory factory)
{
    [Theory]
    [InlineData("CREATE TABLE evil (id int)")]
    [InlineData("DROP TABLE tickets")]
    [InlineData("TRUNCATE tickets")]
    [InlineData("ALTER TABLE users ADD COLUMN evil text")]
    [InlineData("DROP TRIGGER audit_entries_append_only ON audit_entries")]
    [InlineData("ALTER TABLE audit_entries DISABLE TRIGGER ALL")]
    [InlineData("CREATE OR REPLACE FUNCTION audit_entries_append_only() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN RETURN NULL; END;'")]
    [InlineData("SELECT * FROM \"__EFMigrationsHistory\"")]
    [InlineData("CREATE ROLE evil")]
    [InlineData("SET ROLE postgres")]
    public async Task AppAccount_CannotChangeTheSchemaOrItsOwnRights(string sql)
    {
        var error = await Assert.ThrowsAsync<PostgresException>(() => AppAccount.ExecuteAsync(factory.AppConnectionString, sql));

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
    }

    [Fact]
    public async Task AppAccount_CannotGrantItselfMore()
    {
        await AppAccount.ExecuteAsync(factory.AppConnectionString, "GRANT ALL ON audit_entries TO ticketflow_app"); // only a warning in PostgreSQL

        var error = await Assert.ThrowsAsync<PostgresException>(() =>
            AppAccount.ExecuteAsync(factory.AppConnectionString, "DELETE FROM audit_entries"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
    }

    [Fact]
    public async Task ProvisioningAgain_ChangesThePasswordAndTakesExtraRightsBack()
    {
        const string name = "app \"quoted\" account"; // own account, so the other tests keep theirs
        await AppAccount.MigrateAsync(factory.OwnerConnectionString, seed: false, name, "first-password-1");
        await AppAccount.ExecuteAsync(factory.OwnerConnectionString, "GRANT ALL ON audit_entries TO \"app \"\"quoted\"\" account\"");

        await AppAccount.MigrateAsync(factory.OwnerConnectionString, seed: false, name, "second-password-2");

        var login = new NpgsqlConnectionStringBuilder(factory.OwnerConnectionString) { Username = name, Pooling = false };
        login.Password = "first-password-1";
        var old = await Assert.ThrowsAsync<PostgresException>(() => AppAccount.ExecuteAsync(login.ConnectionString, "SELECT 1"));
        Assert.Equal(PostgresErrorCodes.InvalidPassword, old.SqlState);

        login.Password = "second-password-2";
        await AppAccount.ExecuteAsync(login.ConnectionString, "SELECT 1 FROM events");
        var delete = await Assert.ThrowsAsync<PostgresException>(() => AppAccount.ExecuteAsync(login.ConnectionString, "DELETE FROM audit_entries"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, delete.SqlState);
    }

    [Theory]
    [InlineData("postgres", "long-enough-password")] // the owner itself
    [InlineData("new_account", "short")]
    [InlineData("new_account", "not-ascii-hasło-123")]
    public async Task PowerfulAccountOrWeakPassword_IsRefused(string name, string password) =>
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            AppAccount.MigrateAsync(factory.OwnerConnectionString, seed: false, name, password));

    [Fact]
    public async Task AccountThatCreatesRoles_IsRefused()
    {
        await AppAccount.ExecuteAsync(factory.OwnerConnectionString, "CREATE ROLE role_maker CREATEROLE");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            AppAccount.MigrateAsync(factory.OwnerConnectionString, seed: false, "role_maker", "long-enough-password"));
    }
}
