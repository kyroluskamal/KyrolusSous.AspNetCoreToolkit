using System.Collections.Concurrent;
using System.Globalization;
using KyrolusSous.Scheduling.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace KyrolusSous.Scheduling.Core;

public static class KyrolusCronParser
{
    public const int MaxOccurrences = 1_000;

    public static DateTimeOffset? GetNextOccurrence(string cronExpression, DateTimeOffset baseTimeUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cronExpression);

        var parts = cronExpression.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 5)
        {
            throw new FormatException($"Invalid cron expression '{cronExpression}'. Expected at least 5 fields: minute hour day-of-month month day-of-week.");
        }

        // Standard 5-field cron: min hour dom month dow
        var minutePart = parts[0];

        if (minutePart.StartsWith("*/", StringComparison.Ordinal))
        {
            if (!int.TryParse(minutePart[2..], NumberStyles.None, CultureInfo.InvariantCulture, out var interval) || interval is < 1 or > 59)
            {
                throw new FormatException($"Invalid cron minute interval '{minutePart}'. Expected an integer between 1 and 59.");
            }

            var nextMin = ((baseTimeUtc.Minute / interval) + 1) * interval;
            var addedMinutes = nextMin - baseTimeUtc.Minute;
            return baseTimeUtc.AddMinutes(addedMinutes).AddSeconds(-baseTimeUtc.Second);
        }

        if (minutePart == "*")
        {
            return baseTimeUtc.AddMinutes(1).AddSeconds(-baseTimeUtc.Second);
        }

        if (int.TryParse(minutePart, NumberStyles.None, CultureInfo.InvariantCulture, out var targetMin) && targetMin is >= 0 and <= 59)
        {
            var next = baseTimeUtc.AddMinutes(1).AddSeconds(-baseTimeUtc.Second);
            while (next.Minute != targetMin)
            {
                next = next.AddMinutes(1);
            }
            return next;
        }

        throw new FormatException($"Unsupported or invalid cron minute field '{minutePart}'. Expected '*', '*/n' (1-59), or 'n' (0-59).");
    }

    public static IReadOnlyList<DateTimeOffset> GetNextOccurrences(string cronExpression, DateTimeOffset baseTimeUtc, int count)
    {
        if (count is < 0 or > MaxOccurrences)
        {
            throw new ArgumentOutOfRangeException(nameof(count), count, $"Count must be between 0 and {MaxOccurrences}.");
        }

        var occurrences = new List<DateTimeOffset>(count);
        var current = baseTimeUtc;

        for (var i = 0; i < count; i++)
        {
            var next = GetNextOccurrence(cronExpression, current);
            if (!next.HasValue) break;

            occurrences.Add(next.Value);
            current = next.Value;
        }

        return occurrences;
    }
}

public sealed class KyrolusInMemoryJobLockProvider : IKyrolusJobLockProvider
{
    private sealed record LockEntry(Guid OwnerToken, DateTimeOffset ExpiresAtUtc);

    private sealed class LockReleaser(Action onRelease) : IAsyncDisposable
    {
        private int _disposed;
        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                onRelease();
            }
            return ValueTask.CompletedTask;
        }
    }

    private readonly ConcurrentDictionary<string, LockEntry> _activeLocks = new(StringComparer.Ordinal);

    public ValueTask<IAsyncDisposable?> TryAcquireLockAsync(string lockKey, TimeSpan lockDuration, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(lockKey);
        if (lockDuration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(lockDuration), lockDuration, "Lock duration must be positive.");
        }

        var now = DateTimeOffset.UtcNow;
        var candidate = new LockEntry(Guid.NewGuid(), now + lockDuration);

        PruneExpired(now);

        var installed = _activeLocks.AddOrUpdate(
            lockKey,
            _ => candidate,
            (_, existing) => existing.ExpiresAtUtc <= now ? candidate : existing);

        if (installed.OwnerToken == candidate.OwnerToken)
        {
            IAsyncDisposable releaser = new LockReleaser(() =>
                _activeLocks.TryRemove(new KeyValuePair<string, LockEntry>(lockKey, candidate)));
            return ValueTask.FromResult<IAsyncDisposable?>(releaser);
        }

        return ValueTask.FromResult<IAsyncDisposable?>(null);
    }

    private void PruneExpired(DateTimeOffset now)
    {
        if (_activeLocks.Count < 1_024)
        {
            return;
        }

        foreach (var pair in _activeLocks)
        {
            if (pair.Value.ExpiresAtUtc <= now)
            {
                _activeLocks.TryRemove(pair);
            }
        }
    }
}

public sealed class KyrolusInMemoryJobExecutionTracker(
    int maxRecords = KyrolusInMemoryJobExecutionTracker.DefaultMaxRecords,
    int maxPageSize = KyrolusInMemoryJobExecutionTracker.DefaultMaxPageSize) : IKyrolusJobExecutionTracker
{
    public const int DefaultMaxRecords = 10_000;
    public const int DefaultMaxPageSize = 1_000;

    private readonly List<KyrolusJobExecutionRecord> _records = [];
    private readonly Lock _lock = new();
    private readonly int _maxRecords = maxRecords > 0 ? maxRecords : DefaultMaxRecords;
    private readonly int _maxPageSize = maxPageSize > 0 ? maxPageSize : DefaultMaxPageSize;

    public Task RecordExecutionStartAsync(KyrolusJobExecutionRecord record, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        lock (_lock)
        {
            _records.Add(record);
            if (_records.Count > _maxRecords)
            {
                _records.RemoveRange(0, _records.Count - _maxRecords);
            }
        }
        return Task.CompletedTask;
    }

    public Task RecordExecutionEndAsync(string recordId, bool succeeded, string? errorMessage = null, CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            var idx = _records.FindIndex(r => string.Equals(r.Id, recordId, StringComparison.Ordinal));
            if (idx >= 0)
            {
                _records[idx] = _records[idx] with
                {
                    CompletedAtUtc = DateTimeOffset.UtcNow,
                    Succeeded = succeeded,
                    ErrorMessage = errorMessage
                };
            }
        }
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<KyrolusJobExecutionRecord>> GetRecentExecutionsAsync(int limit = 50, CancellationToken cancellationToken = default)
    {
        if (limit <= 0)
        {
            return Task.FromResult<IReadOnlyList<KyrolusJobExecutionRecord>>([]);
        }

        var boundedLimit = Math.Min(limit, _maxPageSize);
        lock (_lock)
        {
            return Task.FromResult<IReadOnlyList<KyrolusJobExecutionRecord>>(
                _records.OrderByDescending(r => r.StartedAtUtc).Take(boundedLimit).ToList());
        }
    }
}

public sealed class KyrolusJobScheduler : IKyrolusJobScheduler
{
    private readonly Lock _sync = new();
    private readonly List<KyrolusJobScheduleRegistration> _jobs = [];
    private readonly List<KyrolusOneShotJobRegistration> _oneShotJobs = [];

    public void ScheduleCronJob<TJob>(string cronExpression, string? jobName = null, bool useDistributedLock = true) where TJob : class, IKyrolusJob
    {
        _ = KyrolusCronParser.GetNextOccurrence(cronExpression, DateTimeOffset.UtcNow);
        var registration = new KyrolusJobScheduleRegistration
        {
            JobName = jobName ?? typeof(TJob).Name,
            JobType = typeof(TJob),
            CronExpression = cronExpression,
            UseDistributedLock = useDistributedLock
        };

        lock (_sync)
        {
            _jobs.Add(registration);
        }
    }

    public void ScheduleOneShotJob<TJob>(DateTimeOffset fireAtUtc, string? jobName = null) where TJob : class, IKyrolusJob
    {
        var registration = new KyrolusOneShotJobRegistration
        {
            JobName = jobName ?? typeof(TJob).Name,
            JobType = typeof(TJob),
            FireAtUtc = fireAtUtc
        };

        lock (_sync)
        {
            _oneShotJobs.Add(registration);
        }
    }

    public IReadOnlyList<KyrolusJobScheduleRegistration> GetRegisteredJobs()
    {
        lock (_sync)
        {
            return _jobs.ToArray();
        }
    }

    public IReadOnlyList<KyrolusOneShotJobRegistration> GetRegisteredOneShotJobs()
    {
        lock (_sync)
        {
            return _oneShotJobs.ToArray();
        }
    }

    public async Task<bool> TriggerJobNowAsync(string jobName, IServiceProvider serviceProvider, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobName);
        ArgumentNullException.ThrowIfNull(serviceProvider);

        KyrolusJobScheduleRegistration? jobReg;
        lock (_sync)
        {
            jobReg = _jobs.FirstOrDefault(j => string.Equals(j.JobName, jobName, StringComparison.OrdinalIgnoreCase));
        }

        if (jobReg is null) return false;

        IAsyncDisposable? jobLock = null;
        var lockProvider = serviceProvider.GetService<IKyrolusJobLockProvider>();
        var tracker = serviceProvider.GetService<IKyrolusJobExecutionTracker>();

        try
        {
            if (jobReg.UseDistributedLock && lockProvider is not null)
            {
                jobLock = await lockProvider.TryAcquireLockAsync($"job:{jobReg.JobName}", jobReg.LockDuration, cancellationToken).ConfigureAwait(false);
                if (jobLock is null)
                {
                    return false;
                }
            }

            using var scope = serviceProvider.CreateScope();
            if (scope.ServiceProvider.GetService(jobReg.JobType) is IKyrolusJob jobInstance)
            {
                var record = new KyrolusJobExecutionRecord
                {
                    JobName = jobReg.JobName,
                    StartedAtUtc = DateTimeOffset.UtcNow
                };

                if (tracker is not null)
                {
                    await tracker.RecordExecutionStartAsync(record, cancellationToken).ConfigureAwait(false);
                }

                try
                {
                    var context = new KyrolusJobExecutionContext
                    {
                        JobName = jobReg.JobName,
                        ScheduledFireTimeUtc = DateTimeOffset.UtcNow,
                        ActualFireTimeUtc = DateTimeOffset.UtcNow,
                        CancellationToken = cancellationToken
                    };

                    await jobInstance.ExecuteAsync(context).ConfigureAwait(false);
                    if (tracker is not null)
                    {
                        await tracker.RecordExecutionEndAsync(record.Id, succeeded: true, cancellationToken: cancellationToken).ConfigureAwait(false);
                    }
                    return true;
                }
                catch (Exception ex)
                {
                    if (tracker is not null)
                    {
                        await tracker.RecordExecutionEndAsync(record.Id, succeeded: false, errorMessage: ex.GetType().Name, cancellationToken: cancellationToken).ConfigureAwait(false);
                    }
                    throw;
                }
            }

            return false;
        }
        finally
        {
            if (jobLock is not null)
            {
                await jobLock.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}

public sealed class KyrolusJobSchedulerBackgroundService(
    IServiceProvider serviceProvider,
    IKyrolusJobScheduler scheduler,
    IKyrolusJobLockProvider lockProvider,
    IKyrolusJobExecutionTracker? tracker = null,
    ILogger<KyrolusJobSchedulerBackgroundService>? logger = null) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger?.LogInformation("Kyrolus Job Scheduler Background Service started.");

        var initialJobs = scheduler.GetRegisteredJobs();
        if (lockProvider is KyrolusInMemoryJobLockProvider && initialJobs.Any(j => j.UseDistributedLock))
        {
            logger?.LogWarning(
                "One or more jobs specify UseDistributedLock=true, but KyrolusInMemoryJobLockProvider is registered. " +
                "Locks will only apply within this process; register a distributed lock provider (e.g., AddKyrolusRedisJobLock) for multi-instance deployments.");
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            var registered = scheduler.GetRegisteredJobs();
            var now = DateTimeOffset.UtcNow;

            foreach (var jobReg in registered)
            {
                DateTimeOffset? nextRun;
                try
                {
                    nextRun = KyrolusCronParser.GetNextOccurrence(jobReg.CronExpression, now.AddMinutes(-1));
                }
                catch (Exception ex)
                {
                    logger?.LogError(ex, "Invalid cron expression for scheduled job {JobName}. Skipping.", jobReg.JobName);
                    continue;
                }

                if (nextRun.HasValue && Math.Abs((nextRun.Value - now).TotalSeconds) < 60)
                {
                    _ = ExecuteJobSafeAsync(jobReg, stoppingToken);
                }
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private async Task ExecuteJobSafeAsync(KyrolusJobScheduleRegistration jobReg, CancellationToken cancellationToken)
    {
        IAsyncDisposable? jobLock = null;
        KyrolusJobExecutionRecord? record = null;

        try
        {
            if (jobReg.UseDistributedLock)
            {
                jobLock = await lockProvider.TryAcquireLockAsync($"job:{jobReg.JobName}", jobReg.LockDuration, cancellationToken).ConfigureAwait(false);
                if (jobLock is null)
                {
                    logger?.LogDebug("Skipping job {JobName} execution - lock held by another instance.", jobReg.JobName);
                    return;
                }
            }

            using var scope = serviceProvider.CreateScope();
            if (scope.ServiceProvider.GetService(jobReg.JobType) is IKyrolusJob jobInstance)
            {
                record = new KyrolusJobExecutionRecord
                {
                    JobName = jobReg.JobName,
                    StartedAtUtc = DateTimeOffset.UtcNow
                };

                if (tracker is not null)
                {
                    await tracker.RecordExecutionStartAsync(record, cancellationToken).ConfigureAwait(false);
                }

                var context = new KyrolusJobExecutionContext
                {
                    JobName = jobReg.JobName,
                    ScheduledFireTimeUtc = DateTimeOffset.UtcNow,
                    ActualFireTimeUtc = DateTimeOffset.UtcNow,
                    CancellationToken = cancellationToken
                };

                await jobInstance.ExecuteAsync(context).ConfigureAwait(false);

                if (tracker is not null)
                {
                    await tracker.RecordExecutionEndAsync(record.Id, succeeded: true, cancellationToken: cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "Error executing scheduled job {JobName}.", jobReg.JobName);
            if (tracker is not null && record is not null)
            {
                await tracker.RecordExecutionEndAsync(record.Id, succeeded: false, errorMessage: ex.GetType().Name, cancellationToken: cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            if (jobLock != null)
            {
                await jobLock.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddKyrolusScheduling(this IServiceCollection services, Action<IKyrolusJobScheduler>? configure = null)
    {
        var scheduler = new KyrolusJobScheduler();
        configure?.Invoke(scheduler);

        services.TryAddSingleton<IKyrolusJobScheduler>(scheduler);
        services.TryAddSingleton<IKyrolusJobLockProvider, KyrolusInMemoryJobLockProvider>();
        services.TryAddSingleton<IKyrolusJobExecutionTracker, KyrolusInMemoryJobExecutionTracker>();
        services.AddHostedService<KyrolusJobSchedulerBackgroundService>();
        return services;
    }
}