using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using TicketFlow.Api.Auth;

namespace TicketFlow.IntegrationTests;

/// <summary>The example keys from the repository are public: outside Development they must stop the API.</summary>
public class SigningKeysValidatorTests
{
    private const string OwnJwtKey = "own-random-jwt-key-6f1c0a9e4b7d2c8e5a3f";
    private const string OwnTicketsKey = "own-random-ticket-key-9d2e7b1a4c8f3e6d0b5a";
    private const string ExampleJwtKey = "k8s-example-signing-key-change-me-0123456789";
    private const string ExampleTicketsKey = "dev-only-ticket-qr-key-please-change-0123456789";

    private static Microsoft.Extensions.Options.ValidateOptionsResult Validate(
        string environment, string jwtKey, string ticketsKey, bool allowExamples = false)
    {
        var settings = new Dictionary<string, string?> { ["Tickets:SigningKey"] = ticketsKey };
        if (allowExamples)
        {
            settings[SigningKeysValidator.AllowExampleKeysSetting] = "true";
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var validator = new SigningKeysValidator(new Environment(environment), configuration);
        return validator.Validate(null, new JwtOptions { SigningKey = jwtKey });
    }

    [Fact]
    public void Production_WithOwnKeys_Starts() =>
        Assert.True(Validate("Production", OwnJwtKey, OwnTicketsKey).Succeeded);

    [Theory]
    [InlineData(ExampleJwtKey, OwnTicketsKey, "Jwt:SigningKey")]
    [InlineData(OwnJwtKey, ExampleTicketsKey, "Tickets:SigningKey")]
    [InlineData("K8S-EXAMPLE-SIGNING-KEY-CHANGE-ME-0123456789", OwnTicketsKey, "Jwt:SigningKey")]
    public void Production_WithAnExampleKey_Fails(string jwtKey, string ticketsKey, string setting)
    {
        var result = Validate("Production", jwtKey, ticketsKey);

        Assert.True(result.Failed);
        Assert.Contains(setting, result.FailureMessage, StringComparison.Ordinal);
        Assert.DoesNotContain(jwtKey, result.FailureMessage, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(ticketsKey, result.FailureMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Testing")]
    public void DevelopmentAndTests_AcceptExampleKeys(string environment) =>
        Assert.True(Validate(environment, ExampleJwtKey, ExampleTicketsKey).Succeeded);

    [Fact]
    public void Production_AcceptsExampleKeys_OnlyWhenAllowedExplicitly() =>
        Assert.True(Validate("Production", ExampleJwtKey, ExampleTicketsKey, allowExamples: true).Succeeded);

    [Theory]
    [InlineData("Development")]
    [InlineData("Production")]
    public void SameKeyForJwtAndTickets_Fails(string environment)
    {
        var result = Validate(environment, OwnJwtKey, OwnJwtKey);

        Assert.True(result.Failed);
        Assert.Contains("must be different", result.FailureMessage, StringComparison.Ordinal);
    }

    private sealed class Environment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "TicketFlow.Api";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
