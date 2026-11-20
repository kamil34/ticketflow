using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;
using TicketFlow.Application;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Common;
using TicketFlow.Application.Events;
using TicketFlow.Domain.Abstractions;

namespace TicketFlow.UnitTests.Application;

public sealed class CachingQueryHandlerTests : IDisposable
{
    private readonly ServiceProvider _services = new ServiceCollection().AddHybridCache().Services.BuildServiceProvider();
    private readonly CountingHandler _inner = new();

    private HybridCache Cache => _services.GetRequiredService<HybridCache>();

    private CachingQueryHandler<TestQuery, Payload> CreateSut() => new(_inner, Cache);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _services.Dispose();

    [Fact]
    public async Task Handle_SameKeyTwice_CallsInnerHandlerOnce()
    {
        var sut = CreateSut();

        var first = await sut.Handle(new TestQuery("k1"), Ct);
        var second = await sut.Handle(new TestQuery("k1"), Ct);

        Assert.Equal(1, _inner.Calls);
        Assert.Equal(first.Value, second.Value);
    }

    [Fact]
    public async Task Handle_DifferentKeys_AreCachedSeparately()
    {
        var sut = CreateSut();

        await sut.Handle(new TestQuery("k1"), Ct);
        await sut.Handle(new TestQuery("k2"), Ct);

        Assert.Equal(2, _inner.Calls);
    }

    [Fact]
    public async Task Handle_NullKey_BypassesCache()
    {
        var sut = CreateSut();

        await sut.Handle(new TestQuery(null), Ct);
        await sut.Handle(new TestQuery(null), Ct);

        Assert.Equal(2, _inner.Calls);
    }

    [Fact]
    public async Task Handle_FailedResult_IsReturnedButNotCached()
    {
        var sut = CreateSut();
        _inner.Fail = true;

        var failed = await sut.Handle(new TestQuery("k1"), Ct);
        _inner.Fail = false;
        var succeeded = await sut.Handle(new TestQuery("k1"), Ct);

        Assert.True(failed.IsFailure);
        Assert.Equal(CountingHandler.Failure, failed.Error);
        Assert.True(succeeded.IsSuccess);
        Assert.Equal(2, _inner.Calls);
    }

    [Fact]
    public async Task RemoveByTag_InvalidatesCachedEntries()
    {
        var sut = CreateSut();
        await sut.Handle(new TestQuery("k1"), Ct);

        await Cache.RemoveByTagAsync(TestQuery.Tag, Ct);
        var afterInvalidation = await sut.Handle(new TestQuery("k1"), Ct);

        Assert.Equal(2, _inner.Calls);
        Assert.Equal(2, afterInvalidation.Value.Version);
    }

    [Fact]
    public void GetEventsQuery_CachesBrowsePagesButNotSearches()
    {
        ICachedQuery browse = new GetEventsQuery(null, Page: 2, PageSize: 20);
        ICachedQuery search = new GetEventsQuery("rock");

        Assert.Equal("events:list:p2:s20", browse.CacheKey);
        Assert.Contains(EventCache.ListTag, browse.CacheTags);
        Assert.Null(search.CacheKey);
        Assert.Null(((ICachedQuery)new GetEventsQuery(null, Page: 6)).CacheKey); // deep pages bypass the cache
    }

    [Fact]
    public void AddApplication_WrapsOnlyCachedQueriesInDecorator()
    {
        var services = new ServiceCollection().AddApplication();

        var events = services.Single(d => d.ServiceType == typeof(IQueryHandler<GetEventsQuery, PagedResult<EventSummaryDto>>));
        var seatMap = services.Single(d => d.ServiceType == typeof(IQueryHandler<GetEventSeatMapQuery, EventSeatMapDto>));

        Assert.NotNull(events.ImplementationFactory); // decorator factory around GetEventsQueryHandler
        Assert.Equal("GetEventSeatMapQueryHandler", seatMap.ImplementationType?.Name);
        Assert.DoesNotContain(services, d => d.ImplementationType is { IsGenericTypeDefinition: true } t && t.Name.StartsWith("CachingQueryHandler", StringComparison.Ordinal));
    }

    internal sealed record TestQuery(string? Key) : ICachedQuery
    {
        public const string Tag = "test";

        public string? CacheKey => Key;
        public IReadOnlyCollection<string> CacheTags => [Tag];
        public TimeSpan CacheDuration => TimeSpan.FromMinutes(1);
    }

    internal sealed record Payload(int Version);

    private sealed class CountingHandler : IQueryHandler<TestQuery, Payload>
    {
        public static readonly Error Failure = Error.NotFound("Test.NotFound", "Nope");

        public int Calls { get; private set; }
        public bool Fail { get; set; }

        public Task<Result<Payload>> Handle(TestQuery query, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(Fail ? Result<Payload>.Failure(Failure) : Result<Payload>.Success(new Payload(Calls)));
        }
    }
}
