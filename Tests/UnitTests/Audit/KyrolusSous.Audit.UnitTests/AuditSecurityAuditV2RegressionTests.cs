using KyrolusSous.Audit.Abstractions;
using KyrolusSous.Audit.Core;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace KyrolusSous.Audit.UnitTests;

public sealed class AuditSecurityAuditV2RegressionTests
{
    private sealed class LegacyAuditStore : IKyrolusAuditStore
    {
        public Task SaveAuditEntriesAsync(IEnumerable<KyrolusAuditEntry> entries, CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public Task<IReadOnlyList<KyrolusAuditEntry>> GetEntityHistoryAsync(string entityName, string entityId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<KyrolusAuditEntry>>([]);

        public Task<IReadOnlyList<KyrolusAuditEntry>> GetUserActivityAsync(string userId, int limit = 50, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<KyrolusAuditEntry>>([]);
    }

    private sealed class LegacyAuditWriter : IKyrolusAuditWriter
    {
        public Task WriteAsync(KyrolusAuditEntry entry, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task WriteManyAsync(IEnumerable<KyrolusAuditEntry> entries, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task LogActionAsync(string entityName, string entityId, KyrolusAuditAction action, IReadOnlyList<KyrolusPropertyChange>? changes = null, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task LogCreateAsync<TEntity>(TEntity entity, string entityId, CancellationToken cancellationToken = default) where TEntity : class => Task.CompletedTask;
        public Task LogUpdateAsync<TEntity>(TEntity original, TEntity updated, string entityId, CancellationToken cancellationToken = default) where TEntity : class => Task.CompletedTask;
        public Task LogDeleteAsync<TEntity>(TEntity entity, string entityId, CancellationToken cancellationToken = default) where TEntity : class => Task.CompletedTask;
    }

    [Fact(DisplayName = "Default Interface Implementations Fail Closed When Not Overridden")]
    public async Task Default_Interface_Implementations_Fail_Closed()
    {
        IKyrolusAuditStore store = new LegacyAuditStore();
        await Should.ThrowAsync<NotSupportedException>(() => store.GetEntityHistoryAsync("Order", "1", "tenant-a"));
        await Should.ThrowAsync<NotSupportedException>(() => store.GetUserActivityAsync("user-1", "tenant-a"));

        IKyrolusAuditWriter writer = new LegacyAuditWriter();
        await Should.ThrowAsync<NotSupportedException>(() => writer.LogActionAsync("Order", "1", KyrolusAuditAction.Read, null, "reason", null));
    }

    [Fact(DisplayName = "Hash Chain Uses Canonical Encoding Including Metadata And Rejects Boundary Collisions")]
    public void Hash_Chain_Uses_Canonical_Encoding_And_Covers_All_Fields()
    {
        var baseEntry = new KyrolusAuditEntry
        {
            Id = "id-1",
            EntityName = "Order",
            EntityId = "a|b",
            Action = KyrolusAuditAction.Read,
            UserId = "u1",
            UserName = "alice",
            TenantId = "t1",
            IpAddress = "127.0.0.1",
            UserAgent = "agent",
            CorrelationId = "corr-1",
            TraceId = "trace-1",
            Reason = "c",
            Metadata = new Dictionary<string, string?> { ["Path"] = "/orders/1" },
            TimestampUtc = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            Changes = []
        };

        var collided = baseEntry with { EntityId = "a", Reason = "b|c" };
        KyrolusAuditHashChain.ComputeHash(baseEntry, null).ShouldNotBe(KyrolusAuditHashChain.ComputeHash(collided, null));

        var tamperedIp = baseEntry with { IpAddress = "10.0.0.99" };
        KyrolusAuditHashChain.ComputeHash(baseEntry, null).ShouldNotBe(KyrolusAuditHashChain.ComputeHash(tamperedIp, null));

        var tamperedMeta = baseEntry with { Metadata = new Dictionary<string, string?> { ["Path"] = "/admin" } };
        KyrolusAuditHashChain.ComputeHash(baseEntry, null).ShouldNotBe(KyrolusAuditHashChain.ComputeHash(tamperedMeta, null));
    }

    [Fact(DisplayName = "InMemory Audit Store Safe Pagination Handles Large Page Without Overflow")]
    public async Task InMemory_Audit_Store_Safe_Pagination_Handles_Large_Page()
    {
        var store = new KyrolusInMemoryAuditStore();
        await store.SaveAuditEntriesAsync([
            new KyrolusAuditEntry { EntityName = "Order", EntityId = "1", Action = KyrolusAuditAction.Create, TimestampUtc = DateTimeOffset.UtcNow }
        ]);

        var result = await store.QueryAsync(new KyrolusAuditQuery { Page = int.MaxValue, PageSize = 50 });
        result.Items.ShouldBeEmpty();
        result.TotalCount.ShouldBe(1);
    }

    [Fact(DisplayName = "Audit Writer Sanitizes Entity Fields Masks Sensitive Metadata And Keywords")]
    public async Task Audit_Writer_Sanitizes_And_Masks_Fields()
    {
        var store = new KyrolusInMemoryAuditStore();
        var writer = new KyrolusAuditWriter(store);

        await writer.LogActionAsync(
            "Order\r\nForged",
            "id-1\u001b[31m",
            KyrolusAuditAction.Update,
            [
                new KyrolusPropertyChange { PropertyName = "Social_Security", OriginalValue = "123", NewValue = "456" },
                new KyrolusPropertyChange { PropertyName = "Api-Key", OriginalValue = "old", NewValue = "new" },
                new KyrolusPropertyChange { PropertyName = "SharedAccessSignature", OriginalValue = "s1", NewValue = "s2" },
                new KyrolusPropertyChange { PropertyName = "AccessKey", OriginalValue = "k1", NewValue = "k2" }
            ],
            reason: "check\r\nline",
            metadata: new Dictionary<string, string?> { ["api-key"] = "secret-val", ["Path"] = "/orders\r\n1" });

        var saved = (await store.QueryAsync(new KyrolusAuditQuery())).Items.Single();
        saved.EntityName.ShouldBe("OrderForged");
        saved.EntityId.ShouldBe("id-1[31m");
        saved.Reason.ShouldBe("checkline");
        saved.Changes.ShouldAllBe(c => Equals(c.NewValue, "***MASKED***"));
        saved.Metadata!["api-key"].ShouldBe("***MASKED***");
        saved.Metadata!["Path"].ShouldBe("/orders1");
    }

    [Fact(DisplayName = "Scoped Audit Writers Share Hash Chain Across Requests")]
    public async Task Scoped_Audit_Writers_Share_Hash_Chain_Across_Requests()
    {
        var services = new ServiceCollection();
        services.AddKyrolusAudit(opts => opts.EnableHashChain = true);
        using var provider = services.BuildServiceProvider();

        using (var scope1 = provider.CreateScope())
        {
            var writer = scope1.ServiceProvider.GetRequiredService<IKyrolusAuditWriter>();
            await writer.LogActionAsync("Order", "1", KyrolusAuditAction.Create);
        }

        using (var scope2 = provider.CreateScope())
        {
            var writer = scope2.ServiceProvider.GetRequiredService<IKyrolusAuditWriter>();
            await writer.LogActionAsync("Order", "2", KyrolusAuditAction.Update);
        }

        var store = provider.GetRequiredService<IKyrolusAuditStore>();
        var ordered = (await store.QueryAsync(new KyrolusAuditQuery { PageSize = 10 })).Items
            .OrderBy(e => e.TimestampUtc)
            .ToList();

        ordered.Count.ShouldBe(2);
        KyrolusAuditHashChain.VerifyChain(ordered).ShouldBeTrue();
    }

    [Fact(DisplayName = "Endpoint Filter Classifies IStatusCodeHttpResult 403 As AccessDenied")]
    public async Task Endpoint_Filter_Classifies_Forbid_IResult_As_AccessDenied()
    {
        var services = new ServiceCollection();
        services.AddKyrolusAudit();
        using var sp = services.BuildServiceProvider();
        var httpContext = new DefaultHttpContext { RequestServices = sp };
        var filter = new KyrolusAuditAccessEndpointFilter("SecretDoc", KyrolusAuditAction.Read);
        var invocation = new DefaultEndpointFilterInvocationContext(httpContext);

        await filter.InvokeAsync(invocation, _ => ValueTask.FromResult<object?>(Results.Forbid()));

        var store = sp.GetRequiredService<IKyrolusAuditStore>();
        var entry = (await store.QueryAsync(new KyrolusAuditQuery())).Items.Single();
        entry.Action.ShouldBe(KyrolusAuditAction.AccessDenied);
        entry.Metadata!["StatusCode"].ShouldBe("403");
    }
}
