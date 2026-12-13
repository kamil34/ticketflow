using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using TicketFlow.Api.Common;

namespace TicketFlow.IntegrationTests;

public sealed class ClientAbortTests
{
    [Fact]
    public async Task RequestAbortedByTheClient_IsReportedAs499()
    {
        var context = new DefaultHttpContext { RequestAborted = new CancellationToken(canceled: true) };

        await Pipeline(new OperationCanceledException())(context);

        Assert.Equal(StatusCodes.Status499ClientClosedRequest, context.Response.StatusCode);
    }

    [Fact]
    public async Task CancellationOnTheServerSide_IsStillAnError()
    {
        var context = new DefaultHttpContext(); // the client is waiting

        await Assert.ThrowsAsync<OperationCanceledException>(() => Pipeline(new OperationCanceledException())(context));
    }

    [Fact]
    public async Task RealFailure_IsNotHiddenByAnAbort()
    {
        var context = new DefaultHttpContext { RequestAborted = new CancellationToken(canceled: true) };

        await Assert.ThrowsAsync<InvalidOperationException>(() => Pipeline(new InvalidOperationException())(context));
    }

    private static RequestDelegate Pipeline(Exception exception)
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        var app = new ApplicationBuilder(services);
        app.UseClientAborts();
        app.Run(_ => throw exception);
        return app.Build();
    }
}
