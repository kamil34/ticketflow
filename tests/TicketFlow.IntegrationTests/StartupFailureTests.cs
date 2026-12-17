using System.Diagnostics;
using static TicketFlow.IntegrationTests.TestHelpers;

namespace TicketFlow.IntegrationTests;

/// <summary>
/// A process that can't start must exit with 1. An unhandled exception (exit code 134) would hang as PID 1 in a container.
/// </summary>
public class StartupFailureTests
{
    [Theory]
    [InlineData("TicketFlow.Api", "API terminated unexpectedly")]
    [InlineData("TicketFlow.Worker", "Worker terminated unexpectedly")]
    public async Task InvalidConfiguration_ExitsWithAnError(string project, string expectedLog)
    {
        // The app's own build output: the test's directory mixes the dependencies of both apps.
        var output = new DirectoryInfo(AppContext.BaseDirectory); // tests/<project>/bin/<configuration>/<framework>/
        var root = output.Parent!.Parent!.Parent!.Parent!.Parent!.FullName;
        var directory = Path.Combine(root, "src", project, "bin", output.Parent.Name, output.Name);
        var start = new ProcessStartInfo("dotnet", [Path.Combine(directory, $"{project}.dll")])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = directory,
        };
        start.Environment["App__TimeZone"] = "Nowhere/Land";
        start.Environment["ConnectionStrings__Postgres"] = "Host=localhost;Database=none;Username=none";
        start.Environment["Jwt__SigningKey"] = "startup-test-signing-key-0123456789abcdef";
        start.Environment["Tickets__SigningKey"] = "startup-test-ticket-key-0123456789abcdef";
        start.Environment["ASPNETCORE_URLS"] = "http://127.0.0.1:0";

        using var process = Process.Start(start)!;
        var log = process.StandardOutput.ReadToEndAsync(Ct);
        var errors = process.StandardError.ReadToEndAsync(Ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill();
            throw;
        }

        Assert.Contains(expectedLog, await log, StringComparison.Ordinal);
        Assert.Contains("App:TimeZone", await log, StringComparison.Ordinal);
        Assert.Equal(1, process.ExitCode);
        Assert.Equal("", await errors);
    }

    [Fact]
    public async Task Api_InProduction_RefusesTheExampleSigningKeys()
    {
        const string exampleKey = "k8s-example-signing-key-change-me-0123456789";
        var output = new DirectoryInfo(AppContext.BaseDirectory);
        var root = output.Parent!.Parent!.Parent!.Parent!.Parent!.FullName;
        var directory = Path.Combine(root, "src", "TicketFlow.Api", "bin", output.Parent.Name, output.Name);
        var start = new ProcessStartInfo("dotnet", [Path.Combine(directory, "TicketFlow.Api.dll")])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = directory,
        };
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        start.Environment["ConnectionStrings__Postgres"] = "Host=localhost;Database=none;Username=none";
        start.Environment["Jwt__SigningKey"] = exampleKey;
        start.Environment["Tickets__SigningKey"] = "startup-test-ticket-key-0123456789abcdef";
        start.Environment["ASPNETCORE_URLS"] = "http://127.0.0.1:0";

        using var process = Process.Start(start)!;
        var log = process.StandardOutput.ReadToEndAsync(Ct);
        var errors = process.StandardError.ReadToEndAsync(Ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill();
            throw;
        }

        Assert.Contains("Jwt:SigningKey is an example key", await log, StringComparison.Ordinal);
        Assert.DoesNotContain(exampleKey, await log, StringComparison.Ordinal);
        Assert.Equal(1, process.ExitCode);
        Assert.Equal("", await errors);
    }
}
