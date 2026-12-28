using System.Diagnostics;
using KyrolusSous.Validation.Abstractions;
using KyrolusSous.Validation.Runtime;
using Microsoft.Extensions.DependencyInjection;

namespace KyrolusSous.Validation.Runtime.UnitTests;

public class ValidationSecurityAuditRegressionTests
{
    private sealed record CacheReqA(string CacheKey) : IKyrolusValidationCacheable
    {
        public KyrolusValidationCacheMode CacheMode => KyrolusValidationCacheMode.All;
        public TimeSpan? CacheTtl => TimeSpan.FromMinutes(1);
    }

    private sealed record CacheReqB(string CacheKey) : IKyrolusValidationCacheable
    {
        public KyrolusValidationCacheMode CacheMode => KyrolusValidationCacheMode.All;
        public TimeSpan? CacheTtl => TimeSpan.FromMinutes(1);
    }

    private sealed class ScopedValidator : IKyrolusRequestValidator<string>
    {
        public ValueTask<IReadOnlyList<KyrolusValidationFailure>> ValidateAsync(string request, CancellationToken cancellationToken = default)
            => ValueTask.FromResult<IReadOnlyList<KyrolusValidationFailure>>([]);
    }

    private sealed class WildcardFailingValidator : IKyrolusRequestValidator<WildcardReq>
    {
        public ValueTask<IReadOnlyList<KyrolusValidationFailure>> ValidateAsync(WildcardReq request, CancellationToken cancellationToken = default)
            => ValueTask.FromResult<IReadOnlyList<KyrolusValidationFailure>>(
                [new KyrolusValidationFailure("Name", "Required", RuleSet: "Admin", Groups: ["Security"])]);
    }

    private sealed record WildcardReq(string Name);

    [Fact(DisplayName = "Security: IKyrolusValidationEngine is registered as Scoped and works with ValidateScopes")]
    public void Engine_IsRegisteredAsScoped()
    {
        var services = new ServiceCollection();
        services.AddKyrolusValidationRuntime();
        services.AddScoped<IKyrolusRequestValidator<string>, ScopedValidator>();

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        using var scope = provider.CreateScope();
        var engine = scope.ServiceProvider.GetRequiredService<IKyrolusValidationEngine>();
        engine.ShouldNotBeNull();
    }

    [Fact(DisplayName = "Security: CacheKeyProvider isolates keys by request type and context")]
    public void CacheKeyProvider_IsolatesByTypeAndContext()
    {
        var provider = new KyrolusValidationCacheKeyProvider();
        var e1 = provider.GetCacheEntry(new CacheReqA("shared"), new KyrolusValidationContext(RuleSets: ["A"]));
        var e2 = provider.GetCacheEntry(new CacheReqB("shared"), new KyrolusValidationContext(RuleSets: ["A"]));
        var e3 = provider.GetCacheEntry(new CacheReqA("shared"), new KyrolusValidationContext(RuleSets: ["B"]));
        var e4 = provider.GetCacheEntry(new CacheReqA("shared"), new KyrolusValidationContext(RuleSets: ["A"], MinimumSeverity: KyrolusValidationSeverity.Error));

        e1.ShouldNotBeNull();
        e2.ShouldNotBeNull();
        e3.ShouldNotBeNull();
        e4.ShouldNotBeNull();
        e1.Key.ShouldNotBe(e2.Key);
        e1.Key.ShouldNotBe(e3.Key);
        e1.Key.ShouldNotBe(e4.Key);
    }

    [Fact(DisplayName = "Security: MemoryCacheStore bounds entries and clamps huge TTL")]
    public async Task MemoryCacheStore_BoundsEntriesAndClampsTtl()
    {
        var store = new KyrolusValidationMemoryCacheStore(maxEntries: 2);
        var failure = new[] { new KyrolusValidationFailure("P", "E") };

        await store.SetAsync("k1", failure, TimeSpan.MaxValue);
        await store.SetAsync("k2", failure, TimeSpan.FromMinutes(1));
        await store.SetAsync("k3", failure, TimeSpan.FromMinutes(1));

        (await store.TryGetAsync("k1")).ShouldNotBeNull();
        (await store.TryGetAsync("k2")).ShouldNotBeNull();
        (await store.TryGetAsync("k3")).ShouldBeNull();
    }

    [Fact(DisplayName = "Security: ApplyFilters honors wildcard '*' for RuleSets and Groups")]
    public async Task ApplyFilters_HonorsWildcardSelector()
    {
        var services = new ServiceCollection();
        services.AddKyrolusValidationRuntime();
        services.AddScoped<IKyrolusRequestValidator<WildcardReq>, WildcardFailingValidator>();

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();
        var engine = scope.ServiceProvider.GetRequiredService<IKyrolusValidationEngine>();

        var failures = await engine.ValidateAsync(
            new WildcardReq(""),
            new KyrolusValidationContext(RuleSets: ["*"], Groups: ["*"]));

        failures.Count.ShouldBe(1);
    }

    [Fact(DisplayName = "Security: ActivityTracer does not leak raw exception.Message")]
    public async Task ActivityTracer_UsesExceptionTypeNotRawMessage()
    {
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Kyrolus.Validation.SecurityTest",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData
        };
        ActivitySource.AddActivityListener(listener);

        var tracer = new KyrolusValidationActivityTracer("Kyrolus.Validation.SecurityTest");
        var ctx = new KyrolusValidationTraceContext(typeof(string), KyrolusValidationContext.Default);
        var activity = (Activity)tracer.Start(ctx)!;

        await tracer.StopAsync(ctx, activity, [], new InvalidOperationException("super-secret-value"));

        activity.Status.ShouldBe(ActivityStatusCode.Error);
        activity.StatusDescription.ShouldBe(typeof(InvalidOperationException).FullName);
        activity.StatusDescription!.ShouldNotContain("super-secret-value");
    }
}
