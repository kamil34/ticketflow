using Microsoft.Extensions.Caching.Hybrid;
using TicketFlow.Application.Abstractions;
using TicketFlow.Domain.Abstractions;

namespace TicketFlow.Application.Common;

/// <summary>
/// Marks a query whose whole response may be served from <see cref="HybridCache"/> (in-memory L1, Redis L2 when configured).
/// <see cref="CachingQueryHandler{TQuery,TResponse}"/> is registered around its handler automatically.
/// </summary>
public interface ICachedQuery
{
    /// <summary>Null bypasses the cache for this particular request (e.g. long-tail search terms).</summary>
    string? CacheKey { get; }

    IReadOnlyCollection<string> CacheTags { get; }

    TimeSpan CacheDuration { get; }
}

/// <summary>
/// Decorator: the wrapped handler stays unaware of caching. HybridCache also gives stampede protection -
/// concurrent misses for one key run the inner handler once. Failed results are never cached.
/// </summary>
internal sealed class CachingQueryHandler<TQuery, TResponse>(IQueryHandler<TQuery, TResponse> inner, HybridCache cache)
    : IQueryHandler<TQuery, TResponse>
    where TQuery : ICachedQuery
{
    public async Task<Result<TResponse>> Handle(TQuery query, CancellationToken cancellationToken)
    {
        if (query.CacheKey is not { } key)
        {
            return await inner.Handle(query, cancellationToken);
        }

        try
        {
            return await cache.GetOrCreateAsync(
                key,
                (inner, query),
                static async (state, ct) => (await state.inner.Handle(state.query, ct)).ValueOrThrowUncached(),
                new HybridCacheEntryOptions { Expiration = query.CacheDuration, LocalCacheExpiration = query.CacheDuration },
                query.CacheTags,
                cancellationToken);
        }
        catch (UncachedFailureException failure)
        {
            return Result<TResponse>.Failure(failure.Error);
        }
    }
}

/// <summary>
/// HybridCache caches whatever the factory returns, so a business failure (e.g. NotFound) escapes the factory as an
/// exception instead - nothing is stored, and the caller turns it back into a Result. Not caching misses also keeps
/// random-id probing from filling the cache.
/// </summary>
#pragma warning disable CA1032, CA1064 // internal control-flow exception, never leaves the Application layer
internal sealed class UncachedFailureException(Error error) : Exception(error.Code)
#pragma warning restore CA1032, CA1064
{
    public Error Error { get; } = error;
}

internal static class UncachedFailureExtensions
{
    public static T ValueOrThrowUncached<T>(this Result<T> result) =>
        result.IsSuccess ? result.Value : throw new UncachedFailureException(result.Error);
}
