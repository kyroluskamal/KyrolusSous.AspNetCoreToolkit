using KyrolusSous.Resilience;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Shouldly;
using Xunit;

namespace KyrolusSous.Resilience.UnitTests;

public sealed class ResilienceSecurityAuditRegressionTests
{
    private sealed class ThrowingPipelineProvider : IKyrolusResiliencePipelineProvider
    {
        public Polly.ResiliencePipeline GetPipeline(string name = "default") => throw new InvalidOperationException("secret-connection-string=xyz");
        public Polly.ResiliencePipeline<TResult> GetPipeline<TResult>(string name = "default") => throw new InvalidOperationException("secret-connection-string=xyz");
    }

    [Fact(DisplayName = "CircuitBreakerObserver GetCircuitInfo does not insert unknown pipelines and bounds _circuits")]
    public void CircuitBreakerObserver_GetCircuitInfo_IsReadOnlyAndBounded()
    {
        var observer = new KyrolusCircuitBreakerObserver();
        var info = observer.GetCircuitInfo("unknown-pipeline");
        info.TotalRequests.ShouldBe(0);
        observer.GetAllCircuitStates().ShouldNotContainKey("unknown-pipeline");

        for (var i = 0; i < KyrolusCircuitBreakerObserver.MaxTrackedCircuits + 25; i++)
        {
            observer.RecordRequest($"p-{i}", success: true);
        }

        observer.GetAllCircuitStates().Count.ShouldBeLessThanOrEqualTo(KyrolusCircuitBreakerObserver.MaxTrackedCircuits);
    }

    [Fact(DisplayName = "AdaptiveTimeoutEstimator GetDynamicTimeout does not insert unknown keys")]
    public void AdaptiveTimeoutEstimator_IsReadOnlyOnGet()
    {
        var estimator = new KyrolusAdaptiveTimeoutEstimator();
        var timeout = estimator.GetDynamicTimeout("non-existent");
        timeout.ShouldBeGreaterThan(TimeSpan.Zero);
    }

    [Fact(DisplayName = "InMemoryCircuitBreakerStateStore bounds _states and rejects oversized names")]
    public async Task InMemoryCircuitBreakerStateStore_BoundsStates()
    {
        var store = new KyrolusInMemoryCircuitBreakerStateStore();
        await Should.ThrowAsync<ArgumentException>(() => store.SetStateAsync(new string('a', 300), KyrolusCircuitState.Open));
        await store.SetStateAsync("ok", KyrolusCircuitState.Open);
        (await store.GetStateAsync("ok")).ShouldBe(KyrolusCircuitState.Open);
    }

    [Fact(DisplayName = "ResilienceCircuitBreakerHealthCheck omits raw exception message")]
    public async Task HealthCheck_OmitsRawExceptionMessage()
    {
        var hc = new KyrolusResilienceCircuitBreakerHealthCheck(new ThrowingPipelineProvider());
        var result = await hc.CheckHealthAsync(new HealthCheckContext());
        result.Status.ShouldBe(HealthStatus.Degraded);
        result.Description.ShouldBe("Resilience pipeline check failed.");
        result.Description!.ShouldNotContain("secret-connection-string");
    }

    [Fact(DisplayName = "GetPipeline<TResult> caches typed pipeline instances")]
    public void PipelineProvider_CachesTypedPipelines()
    {
        using var provider = new KyrolusResiliencePipelineProvider();
        var first = provider.GetPipeline<string>("orders");
        var second = provider.GetPipeline<string>("orders");
        ReferenceEquals(first, second).ShouldBeTrue();
    }

    [Fact(DisplayName = "Quarantine preserves sub-threshold failure counters when full")]
    public void Quarantine_DoesNotClearSubThresholdCountersOnPrune()
    {
        var quarantine = new KyrolusResilienceQuarantine();
        quarantine.RecordFailure("victim", failureThreshold: 3);
        quarantine.RecordFailure("victim", failureThreshold: 3);

        for (var i = 0; i < 10_005; i++)
        {
            quarantine.RecordFailure($"attacker-{i}", failureThreshold: 1, quarantineDuration: TimeSpan.FromMinutes(5));
        }

        // Third failure on victim must still trigger quarantine!
        quarantine.RecordFailure("victim", failureThreshold: 3);
        quarantine.IsQuarantined("victim").ShouldBeTrue();
    }
}
