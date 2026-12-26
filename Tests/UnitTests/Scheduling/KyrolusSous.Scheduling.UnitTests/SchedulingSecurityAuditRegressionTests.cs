using KyrolusSous.Scheduling.Abstractions;
using KyrolusSous.Scheduling.Core;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace KyrolusSous.Scheduling.UnitTests;

public sealed class SchedulingSecurityAuditRegressionTests
{
    private sealed class DummyJob : IKyrolusJob
    {
        public Task ExecuteAsync(KyrolusJobExecutionContext context) => Task.CompletedTask;
    }

    private sealed class FakeLockProvider : IKyrolusJobLockProvider
    {
        public ValueTask<IAsyncDisposable?> TryAcquireLockAsync(string lockKey, TimeSpan lockDuration, CancellationToken cancellationToken = default)
            => ValueTask.FromResult<IAsyncDisposable?>(null);
    }

    [Fact(DisplayName = "CronParser rejects out-of-range, invalid, and overflowing values")]
    public void CronParser_RejectsInvalidValues()
    {
        var now = new DateTimeOffset(2026, 1, 1, 10, 0, 0, TimeSpan.Zero);
        Should.Throw<FormatException>(() => KyrolusCronParser.GetNextOccurrence("60 * * * *", now));
        Should.Throw<FormatException>(() => KyrolusCronParser.GetNextOccurrence("-1 * * * *", now));
        Should.Throw<FormatException>(() => KyrolusCronParser.GetNextOccurrence("*/0 * * * *", now));
        Should.Throw<FormatException>(() => KyrolusCronParser.GetNextOccurrence("*/99 * * * *", now));
        Should.Throw<FormatException>(() => KyrolusCronParser.GetNextOccurrence("1,30 * * * *", now));
        Should.Throw<ArgumentOutOfRangeException>(() => KyrolusCronParser.GetNextOccurrences("* * * * *", now, KyrolusCronParser.MaxOccurrences + 1));
    }

    [Fact(DisplayName = "InMemoryJobLockProvider enforces exclusive ownership and validates inputs")]
    public async Task InMemoryJobLockProvider_EnforcesOwnership()
    {
        var provider = new KyrolusInMemoryJobLockProvider();
        await Should.ThrowAsync<ArgumentException>(async () => await provider.TryAcquireLockAsync(" ", TimeSpan.FromSeconds(5)));
        await Should.ThrowAsync<ArgumentOutOfRangeException>(async () => await provider.TryAcquireLockAsync("job:a", TimeSpan.Zero));

        var first = await provider.TryAcquireLockAsync("job:a", TimeSpan.FromMilliseconds(50));
        first.ShouldNotBeNull();
        (await provider.TryAcquireLockAsync("job:a", TimeSpan.FromSeconds(5))).ShouldBeNull();

        await Task.Delay(80);
        var second = await provider.TryAcquireLockAsync("job:a", TimeSpan.FromSeconds(5));
        second.ShouldNotBeNull();

        // Expired holder disposing must NOT remove the active holder's lock.
        await first!.DisposeAsync();
        (await provider.TryAcquireLockAsync("job:a", TimeSpan.FromSeconds(5))).ShouldBeNull();

        await second!.DisposeAsync();
        var third = await provider.TryAcquireLockAsync("job:a", TimeSpan.FromSeconds(5));
        third.ShouldNotBeNull();
        await third!.DisposeAsync();
    }

    [Fact(DisplayName = "InMemoryJobExecutionTracker bounds capacity and clamps limit")]
    public async Task InMemoryJobExecutionTracker_BoundsCapacityAndLimit()
    {
        var tracker = new KyrolusInMemoryJobExecutionTracker(maxRecords: 3, maxPageSize: 2);
        for (var i = 0; i < 5; i++)
        {
            await tracker.RecordExecutionStartAsync(new KyrolusJobExecutionRecord
            {
                JobName = $"job-{i}",
                StartedAtUtc = DateTimeOffset.UtcNow.AddSeconds(i)
            });
        }

        (await tracker.GetRecentExecutionsAsync(limit: 0)).ShouldBeEmpty();
        var recent = await tracker.GetRecentExecutionsAsync(limit: 100);
        recent.Count.ShouldBe(2);
        recent[0].JobName.ShouldBe("job-4");
    }

    [Fact(DisplayName = "AddKyrolusScheduling preserves pre-registered lock provider via TryAddSingleton")]
    public void AddKyrolusScheduling_PreservesExistingLockProvider()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IKyrolusJobLockProvider, FakeLockProvider>();
        services.AddKyrolusScheduling(s => s.ScheduleCronJob<DummyJob>("* * * * *"));

        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<IKyrolusJobLockProvider>().ShouldBeOfType<FakeLockProvider>();
    }

    [Fact(DisplayName = "ScheduleCronJob validates cron expression eagerly")]
    public void ScheduleCronJob_ValidatesCronEagerly()
    {
        var scheduler = new KyrolusJobScheduler();
        Should.Throw<FormatException>(() => scheduler.ScheduleCronJob<DummyJob>("99 * * * *"));
    }
}
