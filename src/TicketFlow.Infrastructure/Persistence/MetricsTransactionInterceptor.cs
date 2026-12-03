using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace TicketFlow.Infrastructure.Persistence;

/// <summary>Counts the business metrics of an explicit transaction when - and only if - it commits.</summary>
internal sealed class MetricsTransactionInterceptor : DbTransactionInterceptor
{
    public override DbTransaction TransactionStarted(DbConnection connection, TransactionEndEventData eventData, DbTransaction result)
    {
        (eventData.Context as TicketFlowDbContext)?.OnTransactionStarted();
        return result;
    }

    public override ValueTask<DbTransaction> TransactionStartedAsync(
        DbConnection connection, TransactionEndEventData eventData, DbTransaction result, CancellationToken cancellationToken = default)
    {
        (eventData.Context as TicketFlowDbContext)?.OnTransactionStarted();
        return ValueTask.FromResult(result);
    }

    public override void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData) =>
        (eventData.Context as TicketFlowDbContext)?.OnTransactionCommitted();

    public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        (eventData.Context as TicketFlowDbContext)?.OnTransactionCommitted();
        return Task.CompletedTask;
    }
}
