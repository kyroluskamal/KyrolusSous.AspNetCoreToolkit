namespace KyrolusSous.RabbitMQ.Runtime.RateLimiting;

/// <summary>
/// Abstraction for rate-limiting message consumption.
/// </summary>
public interface IKyrolusConsumerRateLimiter
{
    ValueTask AcquireAsync(int permits = 1, CancellationToken cancellationToken = default);
    bool TryAcquire(int permits = 1);
}

/// <summary>
/// High-efficiency Token Bucket rate limiter for message consumers.
/// </summary>
public class KyrolusTokenBucketRateLimiter : IKyrolusConsumerRateLimiter
{
    private readonly double _capacity;
    private readonly double _refillRatePerSecond;
    private double _availableTokens;
    private DateTimeOffset _lastRefillTime;
    private readonly SemaphoreSlim _lock = new(1, 1);

    public KyrolusTokenBucketRateLimiter(double maxTokensPerSecond, double? burstCapacity = null)
    {
        if (double.IsNaN(maxTokensPerSecond) || double.IsInfinity(maxTokensPerSecond) || maxTokensPerSecond <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxTokensPerSecond), maxTokensPerSecond, "Refill rate must be a finite positive number.");
        }

        var capacity = burstCapacity ?? maxTokensPerSecond;
        if (double.IsNaN(capacity) || double.IsInfinity(capacity) || capacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity), capacity, "Burst capacity must be a finite positive number.");
        }

        _refillRatePerSecond = Math.Max(0.1, maxTokensPerSecond);
        _capacity = Math.Max(1.0, capacity);
        _availableTokens = _capacity;
        _lastRefillTime = DateTimeOffset.UtcNow;
    }

    private void Refill()
    {
        var now = DateTimeOffset.UtcNow;
        var elapsedSeconds = (now - _lastRefillTime).TotalSeconds;
        if (elapsedSeconds > 0)
        {
            _availableTokens = Math.Min(_capacity, _availableTokens + elapsedSeconds * _refillRatePerSecond);
            _lastRefillTime = now;
        }
    }

    public async ValueTask AcquireAsync(int permits = 1, CancellationToken cancellationToken = default)
    {
        if (permits <= 0 || permits > _capacity)
        {
            throw new ArgumentOutOfRangeException(nameof(permits), permits, $"Permits must be between 1 and {_capacity}.");
        }

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            TimeSpan delay;
            await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                Refill();
                if (_availableTokens >= permits)
                {
                    _availableTokens -= permits;
                    return;
                }

                var missingTokens = permits - _availableTokens;
                var waitTimeSeconds = missingTokens / _refillRatePerSecond;
                delay = TimeSpan.FromSeconds(Math.Max(0.01, waitTimeSeconds));
            }
            finally
            {
                _lock.Release();
            }

            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
        }
    }

    public bool TryAcquire(int permits = 1)
    {
        if (permits <= 0 || permits > _capacity)
        {
            throw new ArgumentOutOfRangeException(nameof(permits), permits, $"Permits must be between 1 and {_capacity}.");
        }

        _lock.Wait();
        try
        {
            Refill();
            if (_availableTokens >= permits)
            {
                _availableTokens -= permits;
                return true;
            }

            return false;
        }
        finally
        {
            _lock.Release();
        }
    }
}

internal static class CancellationTokenExtensions
{
    public static void ThrowIfIfCancellationRequested(this CancellationToken ct, CancellationToken _)
    {
        ct.ThrowIfCancellationRequested();
    }
}
