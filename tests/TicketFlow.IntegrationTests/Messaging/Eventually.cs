using System.Diagnostics;

namespace TicketFlow.IntegrationTests.Messaging;

/// <summary>Polls a condition instead of sleeping for a fixed time: fast when things work, bounded when they do not.</summary>
internal static class Eventually
{
    public static async Task<T> UntilAsync<T>(Func<Task<T?>> probe, string because, TimeSpan? timeout = null) where T : class
    {
        var limit = timeout ?? TimeSpan.FromSeconds(20);
        var stopwatch = Stopwatch.StartNew();
        while (true)
        {
            var result = await probe();
            if (result is not null)
            {
                return result;
            }

            if (stopwatch.Elapsed > limit)
            {
                Assert.Fail($"Timed out after {limit.TotalSeconds:0}s waiting until {because}.");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100), TestHelpers.Ct);
        }
    }

    public static Task UntilAsync(Func<Task<bool>> condition, string because, TimeSpan? timeout = null) =>
        UntilAsync<object>(async () => await condition() ? true : null, because, timeout);

    public static Task UntilAsync(Func<bool> condition, string because, TimeSpan? timeout = null) =>
        UntilAsync(() => Task.FromResult(condition()), because, timeout);
}
