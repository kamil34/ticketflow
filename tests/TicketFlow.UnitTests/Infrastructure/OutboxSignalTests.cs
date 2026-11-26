using TicketFlow.Infrastructure.Outbox;

namespace TicketFlow.UnitTests.Infrastructure;

public sealed class OutboxSignalTests : IDisposable
{
    private readonly OutboxSignal _signal = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _signal.Dispose();

    [Fact]
    public async Task WaitAsync_WithoutNotification_TimesOut()
    {
        Assert.False(await _signal.WaitAsync(TimeSpan.FromMilliseconds(20), Ct));
    }

    [Fact]
    public async Task Notify_BeforeWait_IsNotLost()
    {
        _signal.Notify();

        Assert.True(await _signal.WaitAsync(TimeSpan.FromSeconds(5), Ct));
    }

    [Fact]
    public async Task Notify_ManyTimesWhileBusy_WakesUpOnce()
    {
        for (var i = 0; i < 5; i++)
        {
            _signal.Notify();
        }

        Assert.True(await _signal.WaitAsync(TimeSpan.FromSeconds(5), Ct));
        Assert.False(await _signal.WaitAsync(TimeSpan.FromMilliseconds(20), Ct));
    }

    [Fact]
    public async Task Notify_WhileWaiting_WakesTheWaiter()
    {
        var waiting = _signal.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        _signal.Notify();

        Assert.True(await waiting.WaitAsync(TimeSpan.FromSeconds(5), Ct));
    }
}
