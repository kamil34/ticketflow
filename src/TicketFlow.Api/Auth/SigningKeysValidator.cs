using Microsoft.Extensions.Options;
using TicketFlow.Infrastructure.Tickets;

namespace TicketFlow.Api.Auth;

/// <summary>
/// The example keys in the repository (appsettings.Development.json, docker-compose.yml, deploy/k8s) are public:
/// with one of them anybody can sign an admin JWT or a valid ticket QR code. Outside Development and the tests the
/// API refuses to start with them. The values are never written to the log.
/// </summary>
internal sealed class SigningKeysValidator(IHostEnvironment environment, IConfiguration configuration)
    : IValidateOptions<JwtOptions>
{
    private static readonly string[] ExampleMarkers = ["change-me", "please-change"];

    public const string AllowExampleKeysSetting = "Security:AllowExampleKeys";

    public ValidateOptionsResult Validate(string? name, JwtOptions options)
    {
        var ticketsKey = configuration[$"{TicketTokenOptions.SectionName}:SigningKey"] ?? string.Empty;
        var failures = new List<string>();

        if (options.SigningKey.Length > 0 && string.Equals(options.SigningKey, ticketsKey, StringComparison.Ordinal))
        {
            failures.Add("Jwt:SigningKey and Tickets:SigningKey must be different keys.");
        }

        var examplesAllowed = environment.IsDevelopment() || environment.IsEnvironment("Testing")
            || configuration.GetValue<bool>(AllowExampleKeysSetting);
        if (!examplesAllowed)
        {
            if (IsExample(options.SigningKey))
            {
                failures.Add("Jwt:SigningKey is an example key from the repository. Set your own random key (32+ characters).");
            }

            if (IsExample(ticketsKey))
            {
                failures.Add("Tickets:SigningKey is an example key from the repository. Set your own random key (32+ characters).");
            }
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static bool IsExample(string key) =>
        ExampleMarkers.Any(marker => key.Contains(marker, StringComparison.OrdinalIgnoreCase));
}
