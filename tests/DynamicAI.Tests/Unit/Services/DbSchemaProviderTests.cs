using DynamicAi.Infrastructure.Services;
using FakeItEasy;
using FluentAssertions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace DynamicAI.Tests.Unit.Services;

public class DbSchemaProviderTests
{
    private readonly IMemoryCache _memoryCache;
    private readonly ILogger<DbSchemaProvider> _logger;
    private readonly IConfiguration _configuration;
    private readonly DbSchemaProvider _sut;

    public DbSchemaProviderTests()
    {
        _memoryCache = new MemoryCache(new MemoryCacheOptions());
        _logger = A.Fake<ILogger<DbSchemaProvider>>();
        _configuration = new ConfigurationBuilder().Build();
        _sut = new DbSchemaProvider(_configuration, _memoryCache, _logger);
    }

    private static Dictionary<string, HashSet<string>> CreateSampleSchema() =>
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["ContractViewWithPaid"] = new(StringComparer.OrdinalIgnoreCase)
            {
                "ContractID",
                "TotalOrder",
                "ComID"
            }
        };

    [Fact]
    public async Task GetSchemaMapAsync_MutatingReturnedDictionaryOrHashSet_DoesNotCorruptCachedEntry()
    {
        // Arrange
        var initial = CreateSampleSchema();
        _sut.UpdateSchemaCache(initial);

        // Mutate the input dictionary after UpdateSchemaCache
        initial["InjectedTable"] = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "FakeCol" };
        initial["ContractViewWithPaid"].Add("MutatedInputCol");

        // Act: retrieve and mutate the returned copy
        var firstFetch = await _sut.GetSchemaMapAsync();
        firstFetch["AnotherInjectedTable"] = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "BadCol" };
        firstFetch["ContractViewWithPaid"].Add("MutatedOutputCol");
        firstFetch["ContractViewWithPaid"].Remove("ContractID");

        // Assert: second fetch still has the exact original uncorrupted schema
        var secondFetch = await _sut.GetSchemaMapAsync();
        secondFetch.Should().ContainKey("ContractViewWithPaid");
        secondFetch.Should().NotContainKey("InjectedTable");
        secondFetch.Should().NotContainKey("AnotherInjectedTable");
        secondFetch["ContractViewWithPaid"].Should().BeEquivalentTo(new[] { "ContractID", "TotalOrder", "ComID" });
    }

    [Fact]
    public async Task GetSchemaMapAsync_AndUpdateSchemaCache_UnderConcurrentAccess_RemainThreadSafe()
    {
        // Arrange
        _sut.UpdateSchemaCache(CreateSampleSchema());

        // Act: run concurrent readers (mutating their own copies) and writers
        var tasks = Enumerable.Range(0, 40).Select(async i =>
        {
            if (i % 4 == 0)
            {
                var updated = CreateSampleSchema();
                updated[$"DynamicTable_{i}"] = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Id", "Name" };
                _sut.UpdateSchemaCache(updated);
            }
            else
            {
                var snapshot = await _sut.GetSchemaMapAsync();
                snapshot.Should().ContainKey("ContractViewWithPaid");
                // Mutate local copy aggressively to prove isolation
                snapshot["LocalMutation"] = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { $"Col_{i}" };
                snapshot["ContractViewWithPaid"].Clear();
            }
        });

        var act = async () => await Task.WhenAll(tasks);

        // Assert
        await act.Should().NotThrowAsync();
        var finalSnapshot = await _sut.GetSchemaMapAsync();
        finalSnapshot["ContractViewWithPaid"].Should().Contain(new[] { "ContractID", "TotalOrder", "ComID" });
        finalSnapshot.Should().NotContainKey("LocalMutation");
    }

    [Fact]
    public async Task GetSchemaForViewsAsync_WithEmptyViewList_ReturnsEmptyDictionary()
    {
        // Act
        var result = await _sut.GetSchemaForViewsAsync("Server=.;Database=Fake;", Array.Empty<string>());

        // Assert
        result.Should().BeEmpty();
    }

    [Fact]
    public async Task GetSchemaForViewsAsync_WhenFetchReturnsEmpty_DoesNotCacheAndSubsequentCallRefetches()
    {
        // Arrange
        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var emptySchema = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var populatedSchema = CreateSampleSchema();
        var sut = new TestableDbSchemaProvider(_configuration, memoryCache, _logger, emptySchema, populatedSchema);
        const string connectionString = "Server=.;Database=Fake;";
        var views = new[] { "ContractViewWithPaid" };

        // Act & Assert: first fetch returns empty and is NOT cached
        var firstResult = await sut.GetSchemaForViewsAsync(connectionString, views);
        firstResult.Should().BeEmpty();
        sut.FetchCallCount.Should().Be(1);
        memoryCache.Count.Should().Be(0);

        // Second fetch re-fetches instead of hitting cache, then caches the non-empty schema
        var secondResult = await sut.GetSchemaForViewsAsync(connectionString, views);
        secondResult.Should().ContainKey("ContractViewWithPaid");
        secondResult["ContractViewWithPaid"].Should().Contain(new[] { "ContractID", "TotalOrder", "ComID" });
        sut.FetchCallCount.Should().Be(2);
        memoryCache.Count.Should().Be(1);

        // Third fetch hits cache without re-fetching
        var thirdResult = await sut.GetSchemaForViewsAsync(connectionString, views);
        thirdResult.Should().ContainKey("ContractViewWithPaid");
        sut.FetchCallCount.Should().Be(2);
    }

    private sealed class TestableDbSchemaProvider : DbSchemaProvider
    {
        private readonly Queue<Dictionary<string, HashSet<string>>> _responses;

        public int FetchCallCount { get; private set; }

        public TestableDbSchemaProvider(
            IConfiguration configuration,
            IMemoryCache memoryCache,
            ILogger<DbSchemaProvider> logger,
            params Dictionary<string, HashSet<string>>[] responses)
            : base(configuration, memoryCache, logger)
        {
            _responses = new Queue<Dictionary<string, HashSet<string>>>(responses);
        }

        protected override Task<Dictionary<string, HashSet<string>>> FetchTargetedSchemaAsync(
            string connectionString,
            IList<string> viewNames,
            CancellationToken ct)
        {
            FetchCallCount++;
            var next = _responses.Count > 0
                ? _responses.Dequeue()
                : new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            return Task.FromResult(next);
        }
    }
}
