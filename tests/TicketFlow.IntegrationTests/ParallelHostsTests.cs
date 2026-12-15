using Microsoft.AspNetCore.Mvc.Testing;

namespace TicketFlow.IntegrationTests;

public class ParallelHostsTests(ApiFactory factory)
{
    /// <summary>Hosts starting at the same time must not share a logger: building the second one failed with "The logger is already frozen".</summary>
    [Fact]
    public async Task HostsStartedAtTheSameTime_AllStart()
    {
        var hosts = Enumerable.Range(0, 8).Select(_ => factory.WithWebHostBuilder(_ => { })).ToList();
        try
        {
            await Task.WhenAll(hosts.Select(host => Task.Run(() => host.Server)));
        }
        finally
        {
            foreach (var host in hosts)
            {
                await host.DisposeAsync();
            }
        }
    }
}
