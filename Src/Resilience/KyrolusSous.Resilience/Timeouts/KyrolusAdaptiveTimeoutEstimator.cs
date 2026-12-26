using System.Collections.Concurrent;

namespace KyrolusSous.Resilience;

/// <summary>
/// Thread-safe adaptive timeout estimator calculating dynamic thresholds using moving average and standard deviation (μ + 3σ).
/// </summary>
public class KyrolusAdaptiveTimeoutEstimator : IKyrolusAdaptiveTimeoutEstimator
{
    public const int MaxTrackedPipelines = 1_024;

    private sealed class PipelineStats
    {
        public double MeanMs = 500.0;
        public double VarianceMs = 10000.0;
        public long SampleCount = 0;
        public readonly Lock Lock = new();
    }

    private readonly ConcurrentDictionary<string, PipelineStats> _stats = new(StringComparer.OrdinalIgnoreCase);

    public TimeSpan MinTimeout { get; set; } = TimeSpan.FromMilliseconds(100);
    public TimeSpan MaxTimeout { get; set; } = TimeSpan.FromSeconds(30);

    public TimeSpan GetDynamicTimeout(string pipelineName = "default")
    {
        var key = NormalizePipelineName(pipelineName);
        if (!_stats.TryGetValue(key, out var stat))
        {
            return ComputeTimeout(500.0, 10000.0);
        }

        double mean, variance;
        lock (stat.Lock)
        {
            mean = stat.MeanMs;
            variance = stat.VarianceMs;
        }

        return ComputeTimeout(mean, variance);
    }

    public void RecordDuration(string pipelineName, TimeSpan duration)
    {
        var key = NormalizePipelineName(pipelineName);
        if (!_stats.TryGetValue(key, out var stat))
        {
            if (_stats.Count >= MaxTrackedPipelines)
            {
                return;
            }

            stat = _stats.GetOrAdd(key, _ => new PipelineStats());
        }

        var sampleMs = duration.TotalMilliseconds;

        lock (stat.Lock)
        {
            stat.SampleCount++;
            var alpha = Math.Min(0.2, 1.0 / Math.Max(1, stat.SampleCount)); // Exponential smoothing

            var diff = sampleMs - stat.MeanMs;
            stat.MeanMs += alpha * diff;
            stat.VarianceMs = (1.0 - alpha) * (stat.VarianceMs + (alpha * diff * diff));
        }
    }

    private TimeSpan ComputeTimeout(double mean, double variance)
    {
        var stdDev = Math.Sqrt(Math.Max(0, variance));
        var timeoutMs = mean + (3.0 * stdDev);
        return TimeSpan.FromMilliseconds(Math.Clamp(timeoutMs, MinTimeout.TotalMilliseconds, MaxTimeout.TotalMilliseconds));
    }

    private static string NormalizePipelineName(string? pipelineName)
    {
        if (string.IsNullOrWhiteSpace(pipelineName))
        {
            return "default";
        }

        return ResilienceSecurityHelper.NormalizeBoundedKey(pipelineName.Trim());
    }
}
