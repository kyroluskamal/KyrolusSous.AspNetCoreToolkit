using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Threading.RateLimiting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly;
using Polly.CircuitBreaker;
using Polly.Fallback;
using Polly.Hedging;
using Polly.Retry;
using Polly.Timeout;

namespace KyrolusSous.Resilience;

public class KyrolusResiliencePipelineProvider : IKyrolusResiliencePipelineProvider, IDisposable
{
    public const int MaxCachedPipelines = 256;

    private static readonly ActivitySource ActivitySource = new("KyrolusSous.Resilience", "1.0.0");

    private readonly IOptionsMonitor<KyrolusResilienceOptions>? _optionsMonitor;
    private readonly KyrolusResilienceOptions _staticOptions;
    private readonly ILogger<KyrolusResiliencePipelineProvider>? _logger;
    private readonly IReadOnlyDictionary<string, IKyrolusCustomPipelineConfigurator> _customConfigurators;
    private readonly IKyrolusCircuitBreakerObserver? _circuitObserver;
    private readonly IKyrolusTransientExceptionEvaluator _transientEvaluator;
    private readonly IKyrolusFallbackRegistry? _fallbackRegistry;
    private readonly IKyrolusAdaptiveConcurrencyLimiter? _adaptiveLimiter;
    private readonly ConcurrentDictionary<string, ResiliencePipeline> _pipelines = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<(string Name, Type ResultType), object> _typedPipelines = new();
    private readonly ConcurrentDictionary<string, ConcurrentBag<CircuitBreakerManualControl>> _manualControls = new(StringComparer.OrdinalIgnoreCase);
    private readonly IDisposable? _changeSubscription;

    public KyrolusResiliencePipelineProvider(
        IOptionsMonitor<KyrolusResilienceOptions>? optionsMonitor = null,
        IOptions<KyrolusResilienceOptions>? options = null,
        IEnumerable<IKyrolusCustomPipelineConfigurator>? customConfigurators = null,
        IKyrolusCircuitBreakerObserver? circuitObserver = null,
        IKyrolusTransientExceptionEvaluator? transientEvaluator = null,
        IKyrolusFallbackRegistry? fallbackRegistry = null,
        IKyrolusAdaptiveConcurrencyLimiter? adaptiveLimiter = null,
        ILogger<KyrolusResiliencePipelineProvider>? logger = null)
    {
        _optionsMonitor = optionsMonitor;
        _staticOptions = options?.Value ?? new KyrolusResilienceOptions();
        _logger = logger;
        _circuitObserver = circuitObserver;
        _transientEvaluator = transientEvaluator ?? new KyrolusDefaultTransientExceptionEvaluator();
        _fallbackRegistry = fallbackRegistry;
        _adaptiveLimiter = adaptiveLimiter;

        _customConfigurators = customConfigurators?
            .ToDictionary(c => c.Name, c => c, StringComparer.OrdinalIgnoreCase)
            ?? new Dictionary<string, IKyrolusCustomPipelineConfigurator>(StringComparer.OrdinalIgnoreCase);

        if (_circuitObserver is not null)
        {
            _circuitObserver.OnCircuitStateChanged += OnObserverCircuitStateChanged;
        }

        if (_optionsMonitor is not null)
        {
            _changeSubscription = _optionsMonitor.OnChange(OnOptionsChanged);
        }
    }

    private KyrolusResilienceOptions CurrentOptions => _optionsMonitor?.CurrentValue ?? _staticOptions;

    public ResiliencePipeline GetPipeline(string name = "default")
    {
        var normalized = NormalizePipelineName(name);
        if (_pipelines.TryGetValue(normalized, out var existing))
        {
            return existing;
        }

        if (_pipelines.Count >= MaxCachedPipelines)
        {
            return _pipelines.GetOrAdd("default", CreatePipeline);
        }

        return _pipelines.GetOrAdd(normalized, CreatePipeline);
    }

    public ResiliencePipeline<TResult> GetPipeline<TResult>(string name = "default")
    {
        var normalized = NormalizePipelineName(name);
        var key = (normalized.ToLowerInvariant(), typeof(TResult));
        if (_typedPipelines.TryGetValue(key, out var existing))
        {
            return (ResiliencePipeline<TResult>)existing;
        }

        if (_typedPipelines.Count >= MaxCachedPipelines)
        {
            var defaultKey = ("default", typeof(TResult));
            return (ResiliencePipeline<TResult>)_typedPipelines.GetOrAdd(defaultKey, _ => CreateTypedPipeline<TResult>("default"));
        }

        return (ResiliencePipeline<TResult>)_typedPipelines.GetOrAdd(key, _ => CreateTypedPipeline<TResult>(normalized));
    }

    private ResiliencePipeline<TResult> CreateTypedPipeline<TResult>(string name)
    {
        var safeName = ResilienceSecurityHelper.SanitizeForLog(name);
        var options = CurrentOptions;
        var builder = new ResiliencePipelineBuilder<TResult>();
        var manualControl = RegisterManualControl(name);

        // 1. Fallback Strategy (if registered for this pipeline and result type)
        if (_fallbackRegistry is not null && _fallbackRegistry.TryGetFallback<TResult>(name, out var fallback))
        {
            builder.AddFallback(new FallbackStrategyOptions<TResult>
            {
                ShouldHandle = new PredicateBuilder<TResult>().Handle<Exception>(),
                FallbackAction = async args =>
                {
                    _logger?.LogInformation("Executing fallback strategy for pipeline '{Pipeline}'.", safeName);
                    var ex = args.Outcome.Exception ?? new InvalidOperationException("Resilience failure");
                    var res = await fallback!(ex, args.Context.CancellationToken);
                    return Outcome.FromResult(res);
                }
            });
        }

        // 2. Hedging (Speculative Parallel Execution)
        if (options.Hedging.Enabled)
        {
            builder.AddHedging(new HedgingStrategyOptions<TResult>
            {
                MaxHedgedAttempts = options.Hedging.MaxHedgedAttempts,
                Delay = TimeSpan.FromMilliseconds(options.Hedging.DelayMs),
                ShouldHandle = new PredicateBuilder<TResult>()
                    .Handle<Exception>(e => _transientEvaluator.IsTransient(e)),
                OnHedging = _ =>
                {
                    KyrolusResilienceMetrics.HedgedAttemptsTotal.Add(1, new KeyValuePair<string, object?>("pipeline", safeName));
                    return ValueTask.CompletedTask;
                }
            });
        }

        // 3. Retry Strategy
        builder.AddRetry(new RetryStrategyOptions<TResult>
        {
            ShouldHandle = new PredicateBuilder<TResult>()
                .Handle<Exception>(e => _transientEvaluator.IsTransient(e)),
            MaxRetryAttempts = options.Retry.MaxRetryAttempts,
            Delay = TimeSpan.FromMilliseconds(options.Retry.InitialDelayMs),
            BackoffType = DelayBackoffType.Exponential,
            UseJitter = options.Retry.UseJitter,
            OnRetry = args =>
            {
                KyrolusResilienceMetrics.RetriesTotal.Add(1, new KeyValuePair<string, object?>("pipeline", safeName));

                using var activity = ActivitySource.StartActivity("Resilience.Retry");
                activity?.SetTag("resilience.pipeline", safeName);
                activity?.SetTag("resilience.attempt", args.AttemptNumber);

                _logger?.LogWarning("Resilience retry on '{Pipeline}' attempt {Attempt}. ErrorType: {ErrorType}",
                    safeName, args.AttemptNumber, args.Outcome.Exception?.GetType().Name ?? "Unknown");
                return ValueTask.CompletedTask;
            }
        });

        // 4. Circuit Breaker
        builder.AddCircuitBreaker(new CircuitBreakerStrategyOptions<TResult>
        {
            ManualControl = manualControl,
            ShouldHandle = new PredicateBuilder<TResult>()
                .Handle<Exception>(e => _transientEvaluator.IsTransient(e)),
            FailureRatio = options.CircuitBreaker.FailureRatio,
            MinimumThroughput = options.CircuitBreaker.MinimumThroughput,
            SamplingDuration = TimeSpan.FromSeconds(options.CircuitBreaker.SamplingDurationSeconds),
            BreakDuration = TimeSpan.FromSeconds(options.CircuitBreaker.BreakDurationSeconds),
            OnOpened = args =>
            {
                if (_circuitObserver is KyrolusCircuitBreakerObserver observer)
                {
                    observer.SetCircuitState(name, KyrolusCircuitState.Open);
                }

                using var activity = ActivitySource.StartActivity("Resilience.CircuitBreaker.Opened");
                activity?.SetTag("resilience.pipeline", safeName);
                activity?.SetTag("resilience.break_duration", args.BreakDuration.TotalSeconds);

                _logger?.LogError("Circuit breaker opened for '{Pipeline}'. Breaking for {BreakDuration}s.",
                    safeName, args.BreakDuration.TotalSeconds);
                return ValueTask.CompletedTask;
            },
            OnClosed = _ =>
            {
                if (_circuitObserver is KyrolusCircuitBreakerObserver observer)
                {
                    observer.SetCircuitState(name, KyrolusCircuitState.Closed);
                }

                _logger?.LogInformation("Circuit breaker closed for '{Pipeline}'. Normal operation resumed.", safeName);
                return ValueTask.CompletedTask;
            },
            OnHalfOpened = _ =>
            {
                if (_circuitObserver is KyrolusCircuitBreakerObserver observer)
                {
                    observer.SetCircuitState(name, KyrolusCircuitState.HalfOpen);
                }

                _logger?.LogInformation("Circuit breaker half-opened for '{Pipeline}'. Trialing requests.", safeName);
                return ValueTask.CompletedTask;
            }
        });

        // 5. Timeout
        builder.AddTimeout(new TimeoutStrategyOptions
        {
            Timeout = TimeSpan.FromSeconds(options.Timeout.TotalTimeoutSeconds)
        });

        return builder.Build();
    }

    private ResiliencePipeline CreatePipeline(string name)
    {
        if (_customConfigurators.TryGetValue(name, out var customConfigurator))
        {
            var customBuilder = new ResiliencePipelineBuilder();
            customConfigurator.Configure(customBuilder);
            return customBuilder.Build();
        }

        return name.ToLowerInvariant() switch
        {
            "database" => CreateDatabasePipeline(),
            "external_service" => CreateExternalServicePipeline(),
            "messaging" => CreateMessagingPipeline(),
            "bulkhead" => CreateBulkheadPipeline(),
            _ => CreateDefaultPipeline(name)
        };
    }

    private ResiliencePipeline CreateDefaultPipeline(string name)
    {
        var safeName = ResilienceSecurityHelper.SanitizeForLog(name);
        var options = CurrentOptions;
        var builder = new ResiliencePipelineBuilder();
        var manualControl = RegisterManualControl(name);

        // 1. Retry
        builder.AddRetry(new RetryStrategyOptions
        {
            ShouldHandle = new PredicateBuilder().Handle<Exception>(e => _transientEvaluator.IsTransient(e)),
            MaxRetryAttempts = options.Retry.MaxRetryAttempts,
            Delay = TimeSpan.FromMilliseconds(options.Retry.InitialDelayMs),
            BackoffType = DelayBackoffType.Exponential,
            UseJitter = options.Retry.UseJitter,
            OnRetry = args =>
            {
                KyrolusResilienceMetrics.RetriesTotal.Add(1, new KeyValuePair<string, object?>("pipeline", safeName));

                using var activity = ActivitySource.StartActivity("Resilience.Retry");
                activity?.SetTag("resilience.pipeline", safeName);
                activity?.SetTag("resilience.attempt", args.AttemptNumber);

                _logger?.LogWarning("Resilience retry on '{Pipeline}' attempt {Attempt}. ErrorType: {ErrorType}",
                    safeName, args.AttemptNumber, args.Outcome.Exception?.GetType().Name ?? "Unknown");
                return ValueTask.CompletedTask;
            }
        });

        // 2. Circuit Breaker
        builder.AddCircuitBreaker(new CircuitBreakerStrategyOptions
        {
            ManualControl = manualControl,
            ShouldHandle = new PredicateBuilder().Handle<Exception>(e => _transientEvaluator.IsTransient(e)),
            FailureRatio = options.CircuitBreaker.FailureRatio,
            MinimumThroughput = options.CircuitBreaker.MinimumThroughput,
            SamplingDuration = TimeSpan.FromSeconds(options.CircuitBreaker.SamplingDurationSeconds),
            BreakDuration = TimeSpan.FromSeconds(options.CircuitBreaker.BreakDurationSeconds),
            OnOpened = args =>
            {
                if (_circuitObserver is KyrolusCircuitBreakerObserver observer)
                {
                    observer.SetCircuitState(name, KyrolusCircuitState.Open);
                }

                using var activity = ActivitySource.StartActivity("Resilience.CircuitBreaker.Opened");
                activity?.SetTag("resilience.pipeline", safeName);

                _logger?.LogError("Circuit breaker opened for '{Pipeline}'. Breaking for {BreakDuration}s.",
                    safeName, args.BreakDuration.TotalSeconds);
                return ValueTask.CompletedTask;
            },
            OnClosed = _ =>
            {
                if (_circuitObserver is KyrolusCircuitBreakerObserver observer)
                {
                    observer.SetCircuitState(name, KyrolusCircuitState.Closed);
                }

                _logger?.LogInformation("Circuit breaker closed for '{Pipeline}'. Normal operation resumed.", safeName);
                return ValueTask.CompletedTask;
            },
            OnHalfOpened = _ =>
            {
                if (_circuitObserver is KyrolusCircuitBreakerObserver observer)
                {
                    observer.SetCircuitState(name, KyrolusCircuitState.HalfOpen);
                }

                _logger?.LogInformation("Circuit breaker half-opened for '{Pipeline}'. Trialing requests.", safeName);
                return ValueTask.CompletedTask;
            }
        });

        // 3. Timeout
        builder.AddTimeout(new TimeoutStrategyOptions
        {
            Timeout = TimeSpan.FromSeconds(options.Timeout.TotalTimeoutSeconds)
        });

        return builder.Build();
    }

    private ResiliencePipeline CreateDatabasePipeline()
    {
        return new ResiliencePipelineBuilder()
            .AddRetry(new RetryStrategyOptions
            {
                ShouldHandle = new PredicateBuilder().Handle<Exception>(e => _transientEvaluator.IsTransient(e)),
                MaxRetryAttempts = 3,
                Delay = TimeSpan.FromMilliseconds(50),
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true
            })
            .AddTimeout(new TimeoutStrategyOptions
            {
                Timeout = TimeSpan.FromSeconds(15)
            })
            .Build();
    }

    private ResiliencePipeline CreateExternalServicePipeline()
    {
        return new ResiliencePipelineBuilder()
            .AddRetry(new RetryStrategyOptions
            {
                ShouldHandle = new PredicateBuilder().Handle<Exception>(e => _transientEvaluator.IsTransient(e)),
                MaxRetryAttempts = 3,
                Delay = TimeSpan.FromMilliseconds(500),
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true
            })
            .AddCircuitBreaker(new CircuitBreakerStrategyOptions
            {
                ManualControl = RegisterManualControl("external_service"),
                ShouldHandle = new PredicateBuilder().Handle<Exception>(e => _transientEvaluator.IsTransient(e)),
                FailureRatio = 0.5,
                MinimumThroughput = 5,
                SamplingDuration = TimeSpan.FromSeconds(10),
                BreakDuration = TimeSpan.FromSeconds(30),
                OnOpened = _ =>
                {
                    if (_circuitObserver is KyrolusCircuitBreakerObserver observer)
                    {
                        observer.SetCircuitState("external_service", KyrolusCircuitState.Open);
                    }
                    return ValueTask.CompletedTask;
                },
                OnClosed = _ =>
                {
                    if (_circuitObserver is KyrolusCircuitBreakerObserver observer)
                    {
                        observer.SetCircuitState("external_service", KyrolusCircuitState.Closed);
                    }
                    return ValueTask.CompletedTask;
                }
            })
            .AddTimeout(new TimeoutStrategyOptions
            {
                Timeout = TimeSpan.FromSeconds(10)
            })
            .Build();
    }

    private ResiliencePipeline CreateMessagingPipeline()
    {
        return new ResiliencePipelineBuilder()
            .AddRetry(new RetryStrategyOptions
            {
                ShouldHandle = new PredicateBuilder().Handle<Exception>(e => _transientEvaluator.IsTransient(e)),
                MaxRetryAttempts = 5,
                Delay = TimeSpan.FromSeconds(1),
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true
            })
            .Build();
    }

    private ResiliencePipeline CreateBulkheadPipeline()
    {
        var options = CurrentOptions;
        return new ResiliencePipelineBuilder()
            .AddConcurrencyLimiter(new ConcurrencyLimiterOptions
            {
                PermitLimit = options.RateLimiter.PermitLimit,
                QueueLimit = options.RateLimiter.QueueLimit
            })
            .Build();
    }

    private CircuitBreakerManualControl RegisterManualControl(string name)
    {
        var control = new CircuitBreakerManualControl();
        var bag = _manualControls.GetOrAdd(name, _ => []);
        bag.Add(control);

        if (_circuitObserver?.GetCircuitState(name) == KyrolusCircuitState.Open)
        {
            _ = control.IsolateAsync().ContinueWith(
                t => _logger?.LogError(t.Exception, "Failed to apply initial isolated state for pipeline '{Pipeline}'.", ResilienceSecurityHelper.SanitizeForLog(name)),
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted,
                TaskScheduler.Default);
        }

        return control;
    }

    private void OnObserverCircuitStateChanged(string pipelineName, KyrolusCircuitState newState)
    {
        if (!_manualControls.TryGetValue(pipelineName, out var controls))
        {
            return;
        }

        foreach (var control in controls)
        {
            Task op = newState switch
            {
                KyrolusCircuitState.Open => control.IsolateAsync(),
                KyrolusCircuitState.Closed => control.CloseAsync(),
                _ => Task.CompletedTask
            };

            if (!op.IsCompletedSuccessfully)
            {
                _ = op.ContinueWith(
                    t => _logger?.LogError(t.Exception, "Failed to synchronize manual circuit state for pipeline '{Pipeline}'.", ResilienceSecurityHelper.SanitizeForLog(pipelineName)),
                    CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted,
                    TaskScheduler.Default);
            }
        }
    }

    private static string NormalizePipelineName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "default";
        }

        return ResilienceSecurityHelper.NormalizeBoundedKey(name.Trim());
    }

    private void OnOptionsChanged(KyrolusResilienceOptions newOptions)
    {
        _logger?.LogInformation("Resilience configuration changed in real-time. Invalidating pipeline cache for zero-downtime reload.");
        _pipelines.Clear();
        _typedPipelines.Clear();
        _manualControls.Clear();
    }

    public void Dispose()
    {
        if (_circuitObserver is not null)
        {
            _circuitObserver.OnCircuitStateChanged -= OnObserverCircuitStateChanged;
        }

        _changeSubscription?.Dispose();
        GC.SuppressFinalize(this);
    }
}
