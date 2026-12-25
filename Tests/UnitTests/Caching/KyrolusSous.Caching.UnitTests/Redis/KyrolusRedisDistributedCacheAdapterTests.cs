namespace KyrolusSous.Caching.UnitTests.Redis;

public sealed class KyrolusRedisDistributedCacheAdapterTests
{
    [Fact(DisplayName = "KyrolusRedisDistributedCacheAdapter: Implements IDistributedCache methods correctly")]
    public async Task DistributedCacheAdapter_GetAndSet()
    {
        var muxer = Substitute.For<IConnectionMultiplexer>();
        var db = Substitute.For<IDatabase>();
        muxer.IsConnected.Returns(true);
        muxer.GetDatabase(Arg.Any<int>(), Arg.Any<object?>()).Returns(db);
        muxer.GetDatabase().Returns(db);

        var payload = Encoding.UTF8.GetBytes("SessionData");
        db.StringGetAsync(Arg.Any<RedisKey>(), Arg.Any<CommandFlags>()).Returns(Task.FromResult((RedisValue)payload));

        var adapter = new KyrolusRedisDistributedCacheAdapter(muxer);

        // GetAsync
        var result = await adapter.GetAsync("session:123");
        result.ShouldBe(payload);

        // SetAsync
        await adapter.SetAsync("session:123", payload, new DistributedCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10)
        });

        await db.Received().StringSetAsync(
            Arg.Any<RedisKey>(),
            Arg.Any<RedisValue>(),
            Arg.Any<Expiration>(),
            Arg.Any<ValueCondition>(),
            Arg.Any<CommandFlags>());

        // RemoveAsync
        await adapter.RemoveAsync("session:123");
        await db.Received().KeyDeleteAsync(Arg.Any<RedisKey[]>(), Arg.Any<CommandFlags>());
    }

    [Fact(DisplayName = "KyrolusRedisDistributedCacheAdapter: Implements IBufferDistributedCache for HybridCache zero-copy reads and multi-segment writes")]
    public async Task BufferDistributedCache_TryGetAndSetMultiSegment()
    {
        var muxer = Substitute.For<IConnectionMultiplexer>();
        var db = Substitute.For<IDatabase>();
        muxer.IsConnected.Returns(true);
        muxer.GetDatabase(Arg.Any<int>(), Arg.Any<object?>()).Returns(db);
        muxer.GetDatabase().Returns(db);

        var expected = Encoding.UTF8.GetBytes("HybridCachePayload");
        db.StringGet(Arg.Any<RedisKey>(), Arg.Any<CommandFlags>()).Returns((RedisValue)expected);
        db.StringGetAsync(Arg.Any<RedisKey>(), Arg.Any<CommandFlags>()).Returns(Task.FromResult((RedisValue)expected));

        IBufferDistributedCache adapter = new KyrolusRedisDistributedCacheAdapter(muxer);

        var syncWriter = new System.Buffers.ArrayBufferWriter<byte>();
        adapter.TryGet("hybrid:1", syncWriter).ShouldBeTrue();
        syncWriter.WrittenSpan.ToArray().ShouldBe(expected);

        var asyncWriter = new System.Buffers.ArrayBufferWriter<byte>();
        (await adapter.TryGetAsync("hybrid:1", asyncWriter)).ShouldBeTrue();
        asyncWriter.WrittenSpan.ToArray().ShouldBe(expected);

        // Multi-segment ReadOnlySequence write
        var first = new MemorySegment<byte>(Encoding.UTF8.GetBytes("Hybrid"));
        var last = first.Append(Encoding.UTF8.GetBytes("CachePayload"));
        var sequence = new System.Buffers.ReadOnlySequence<byte>(first, 0, last, last.Memory.Length);

        byte[]? capturedPayload = null;
        db.StringSetAsync(
                Arg.Any<RedisKey>(),
                Arg.Any<RedisValue>(),
                Arg.Any<Expiration>(),
                Arg.Any<ValueCondition>(),
                Arg.Any<CommandFlags>())
            .Returns(ci =>
            {
                capturedPayload = ((byte[]?)ci.Arg<RedisValue>())?.ToArray();
                return Task.FromResult(true);
            });

        await adapter.SetAsync("hybrid:2", sequence, new DistributedCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5)
        });

        capturedPayload.ShouldNotBeNull();
        Encoding.UTF8.GetString(capturedPayload!).ShouldBe("HybridCachePayload");
    }

    private sealed class MemorySegment<T> : System.Buffers.ReadOnlySequenceSegment<T>
    {
        public MemorySegment(ReadOnlyMemory<T> memory) => Memory = memory;

        public MemorySegment<T> Append(ReadOnlyMemory<T> memory)
        {
            var segment = new MemorySegment<T>(memory)
            {
                RunningIndex = RunningIndex + Memory.Length
            };
            Next = segment;
            return segment;
        }
    }
}
