using Microsoft.Extensions.Options;

namespace KyrolusSous.Caching.UnitTests.Redis;

public sealed class KyrolusRedisAsyncOptionsValidatorTests
{
    [Fact(DisplayName = "KyrolusRedisAsyncOptionsValidator: Validates options and pings Redis asynchronously when verifyConnectivity is enabled")]
    public async Task ValidateAsync_PingsRedisAndSucceeds()
    {
        var muxer = Substitute.For<IConnectionMultiplexer>();
        var db = Substitute.For<IDatabase>();
        muxer.GetDatabase(Arg.Any<int>(), Arg.Any<object?>()).Returns(db);
        muxer.GetDatabase().Returns(db);
        db.PingAsync(Arg.Any<CommandFlags>()).Returns(Task.FromResult(TimeSpan.FromMilliseconds(2)));

        var options = Options.Create(new KyrolusRedisCacheOptions { DefaultTtl = TimeSpan.FromMinutes(5) });
        var validator = new KyrolusRedisAsyncOptionsValidator(options, muxer, verifyConnectivity: true);

        var result = await validator.ValidateAsync(Options.DefaultName, options.Value, CancellationToken.None);
        result.Succeeded.ShouldBeTrue();
        await db.Received(1).PingAsync(Arg.Any<CommandFlags>());
    }

    [Fact(DisplayName = "KyrolusRedisAsyncOptionsValidator: Fails cleanly when options are invalid")]
    public async Task ValidateAsync_FailsWhenOptionsInvalid()
    {
        var options = Options.Create(new KyrolusRedisCacheOptions { BatchSize = 0 });
        var validator = new KyrolusRedisAsyncOptionsValidator(options);

        var result = await validator.ValidateAsync(Options.DefaultName, options.Value, CancellationToken.None);
        result.Failed.ShouldBeTrue();

        await Should.ThrowAsync<OptionsValidationException>(() => validator.ValidateAsync(CancellationToken.None));
    }
}
