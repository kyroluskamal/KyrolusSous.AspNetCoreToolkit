using System.Collections.Concurrent;

namespace KyrolusSous.Resilience;

/// <summary>
/// In-memory default implementation of <see cref="IKyrolusCircuitBreakerStateStore"/>.
/// </summary>
public class KyrolusInMemoryCircuitBreakerStateStore : IKyrolusCircuitBreakerStateStore
{
    public const int MaxTrackedStates = 1_024;

    private readonly ConcurrentDictionary<string, KyrolusCircuitState> _states = new(StringComparer.OrdinalIgnoreCase);

    public event Action<string, KyrolusCircuitState>? OnRemoteStateChanged;

    public Task<KyrolusCircuitState> GetStateAsync(string pipelineName, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(pipelineName))
        {
            return Task.FromResult(KyrolusCircuitState.Closed);
        }

        var state = _states.TryGetValue(pipelineName, out var s) ? s : KyrolusCircuitState.Closed;
        return Task.FromResult(state);
    }

    public Task SetStateAsync(string pipelineName, KyrolusCircuitState state, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipelineName);
        if (pipelineName.Length > ResilienceSecurityHelper.DefaultMaxKeyLength)
        {
            throw new ArgumentException($"Pipeline name exceeds maximum length of {ResilienceSecurityHelper.DefaultMaxKeyLength}.", nameof(pipelineName));
        }

        if (!_states.ContainsKey(pipelineName) && _states.Count >= MaxTrackedStates)
        {
            return Task.CompletedTask;
        }

        _states.AddOrUpdate(pipelineName, state, (_, _) => state);
        OnRemoteStateChanged?.Invoke(pipelineName, state);
        return Task.CompletedTask;
    }
}
