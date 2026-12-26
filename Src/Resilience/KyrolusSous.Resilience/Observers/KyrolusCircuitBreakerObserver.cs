using System.Collections.Concurrent;
using System.Threading.Channels;

namespace KyrolusSous.Resilience;

/// <summary>
/// Thread-safe implementation of <see cref="IKyrolusCircuitBreakerObserver"/> tracking live circuit states, statistics, manual overrides, and alerts.
/// </summary>
public class KyrolusCircuitBreakerObserver : IKyrolusCircuitBreakerObserver
{
    public const int MaxTrackedCircuits = 1_024;
    private const int NotificationQueueCapacity = 1_024;

    private sealed class CircuitMetadata
    {
        public KyrolusCircuitState State { get; set; } = KyrolusCircuitState.Closed;
        public DateTimeOffset LastStateChangeUtc { get; set; } = DateTimeOffset.UtcNow;
        public long TotalRequests;
        public long TotalFailures;
    }

    private sealed record NotificationItem(string PipelineName, KyrolusCircuitState NewState, bool Broadcast, bool PublishAlert);

    private readonly ConcurrentDictionary<string, CircuitMetadata> _circuits = new(StringComparer.OrdinalIgnoreCase);
    private readonly IKyrolusCircuitBreakerStateStore? _stateStore;
    private readonly IKyrolusResilienceAlertSink? _alertSink;
    private readonly Channel<NotificationItem>? _notifications;

    public event Action<string, KyrolusCircuitState>? OnCircuitStateChanged;

    public KyrolusCircuitBreakerObserver(
        IKyrolusCircuitBreakerStateStore? stateStore = null,
        IKyrolusResilienceAlertSink? alertSink = null)
    {
        _stateStore = stateStore;
        _alertSink = alertSink;

        if (_stateStore is not null)
        {
            _stateStore.OnRemoteStateChanged += (name, state) =>
            {
                SetLocalCircuitState(name, state, broadcast: false);
            };
        }

        if (_stateStore is not null || _alertSink is not null)
        {
            _notifications = Channel.CreateBounded<NotificationItem>(new BoundedChannelOptions(NotificationQueueCapacity)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = false
            });
            _ = ProcessNotificationsAsync(_notifications.Reader);
        }
    }

    public KyrolusCircuitState GetCircuitState(string pipelineName = "default")
    {
        if (string.IsNullOrWhiteSpace(pipelineName))
        {
            return KyrolusCircuitState.Closed;
        }

        return _circuits.TryGetValue(pipelineName, out var meta) ? meta.State : KyrolusCircuitState.Closed;
    }

    public KyrolusCircuitBreakerInfo GetCircuitInfo(string pipelineName = "default")
    {
        if (string.IsNullOrWhiteSpace(pipelineName) || !_circuits.TryGetValue(pipelineName, out var meta))
        {
            return new KyrolusCircuitBreakerInfo(
                PipelineName: ResilienceSecurityHelper.SanitizeForLog(pipelineName),
                State: KyrolusCircuitState.Closed,
                LastStateChangeUtc: DateTimeOffset.MinValue,
                TotalRequests: 0,
                TotalFailures: 0,
                FailureRatio: 0.0);
        }

        var totalReq = Interlocked.Read(ref meta.TotalRequests);
        var totalFail = Interlocked.Read(ref meta.TotalFailures);
        var ratio = totalReq > 0 ? (double)totalFail / totalReq : 0.0;

        return new KyrolusCircuitBreakerInfo(
            PipelineName: pipelineName,
            State: meta.State,
            LastStateChangeUtc: meta.LastStateChangeUtc,
            TotalRequests: totalReq,
            TotalFailures: totalFail,
            FailureRatio: Math.Round(ratio, 4));
    }

    public IReadOnlyDictionary<string, KyrolusCircuitState> GetAllCircuitStates()
    {
        return _circuits.ToDictionary(kvp => kvp.Key, kvp => kvp.Value.State, StringComparer.OrdinalIgnoreCase);
    }

    public void ForceOpen(string pipelineName)
    {
        SetCircuitState(pipelineName, KyrolusCircuitState.Open);
    }

    public void ForceClose(string pipelineName)
    {
        SetCircuitState(pipelineName, KyrolusCircuitState.Closed);
    }

    public void Reset(string pipelineName)
    {
        if (!string.IsNullOrWhiteSpace(pipelineName) && _circuits.TryGetValue(pipelineName, out var meta))
        {
            Interlocked.Exchange(ref meta.TotalRequests, 0);
            Interlocked.Exchange(ref meta.TotalFailures, 0);
        }
        SetCircuitState(pipelineName, KyrolusCircuitState.Closed);
    }

    public void RecordRequest(string pipelineName, bool success)
    {
        if (!TryNormalizePipelineName(pipelineName, out var normalized))
        {
            return;
        }

        if (!_circuits.TryGetValue(normalized, out var meta))
        {
            if (_circuits.Count >= MaxTrackedCircuits)
            {
                return;
            }

            meta = _circuits.GetOrAdd(normalized, _ => new CircuitMetadata());
        }

        Interlocked.Increment(ref meta.TotalRequests);
        if (!success)
        {
            Interlocked.Increment(ref meta.TotalFailures);
        }
    }

    public void SetCircuitState(string pipelineName, KyrolusCircuitState newState)
    {
        SetLocalCircuitState(pipelineName, newState, broadcast: true);
    }

    private void SetLocalCircuitState(string pipelineName, KyrolusCircuitState newState, bool broadcast)
    {
        if (!TryNormalizePipelineName(pipelineName, out var normalized))
        {
            return;
        }

        if (!_circuits.ContainsKey(normalized) && _circuits.Count >= MaxTrackedCircuits)
        {
            return;
        }

        var stateChanged = false;
        _circuits.AddOrUpdate(
            normalized,
            addValueFactory: _ =>
            {
                stateChanged = true;
                return new CircuitMetadata
                {
                    State = newState,
                    LastStateChangeUtc = DateTimeOffset.UtcNow
                };
            },
            updateValueFactory: (_, meta) =>
            {
                if (meta.State != newState)
                {
                    meta.State = newState;
                    meta.LastStateChangeUtc = DateTimeOffset.UtcNow;
                    stateChanged = true;
                }
                return meta;
            });

        if (stateChanged)
        {
            OnCircuitStateChanged?.Invoke(normalized, newState);

            var publishAlert = _alertSink is not null && newState == KyrolusCircuitState.Open;
            var shouldBroadcast = broadcast && _stateStore is not null;
            if ((publishAlert || shouldBroadcast) && _notifications is not null)
            {
                _notifications.Writer.TryWrite(new NotificationItem(normalized, newState, shouldBroadcast, publishAlert));
            }
        }
    }

    private async Task ProcessNotificationsAsync(ChannelReader<NotificationItem> reader)
    {
        await foreach (var item in reader.ReadAllAsync().ConfigureAwait(false))
        {
            if (item.PublishAlert && _alertSink is not null)
            {
                try
                {
                    var safeName = ResilienceSecurityHelper.SanitizeForLog(item.PipelineName);
                    await _alertSink.PublishAlertAsync(new KyrolusResilienceAlert(
                        safeName,
                        item.NewState,
                        $"Circuit breaker tripped to OPEN on pipeline '{safeName}'.",
                        DateTimeOffset.UtcNow)).ConfigureAwait(false);
                }
                catch
                {
                    // Never allow alert sink failures to tear down background notification draining.
                }
            }

            if (item.Broadcast && _stateStore is not null)
            {
                try
                {
                    await _stateStore.SetStateAsync(item.PipelineName, item.NewState).ConfigureAwait(false);
                }
                catch
                {
                    // Never allow state store failures to tear down background notification draining.
                }
            }
        }
    }

    private static bool TryNormalizePipelineName(string? pipelineName, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(pipelineName))
        {
            return false;
        }

        var trimmed = pipelineName.Trim();
        if (trimmed.Length > ResilienceSecurityHelper.DefaultMaxKeyLength)
        {
            return false;
        }

        normalized = trimmed;
        return true;
    }
}
