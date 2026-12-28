using System.Security.Claims;
using KyrolusSous.Audit.Abstractions;
using KyrolusSous.Audit.Core;
using KyrolusSous.Audit.EntityFramework;
using KyrolusSous.Audit.Logger;
using KyrolusSous.Audit.Marten;
using Marten;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;
using Shouldly;
using Xunit;

namespace KyrolusSous.Audit.UnitTests;

[KyrolusAuditable]
public class AuditedCustomer
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;

    [KyrolusAuditIgnore]
    public string InternalSecret { get; set; } = string.Empty;
}

[KyrolusAuditable(Enabled = false)]
public class DisabledAuditEntity
{
    public int Id { get; set; }
    public string Value { get; set; } = string.Empty;
}

public class PartiallyAuditedEntity
{
    public int Id { get; set; }

    [KyrolusAuditable]
    public string TrackedField { get; set; } = string.Empty;

    public string UntrackedField { get; set; } = string.Empty;
}

[KyrolusAuditable]
public class CompositeKeyEntity
{
    public string KeyA { get; set; } = string.Empty;
    public string KeyB { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;
}

public class TestAuditDbContext(DbContextOptions<TestAuditDbContext> options, KyrolusAuditDbContextInterceptor interceptor) : DbContext(options)
{
    private readonly KyrolusAuditDbContextInterceptor _interceptor = interceptor;

    public DbSet<AuditedCustomer> Customers => Set<AuditedCustomer>();
    public DbSet<DisabledAuditEntity> DisabledEntities => Set<DisabledAuditEntity>();
    public DbSet<PartiallyAuditedEntity> PartialEntities => Set<PartiallyAuditedEntity>();
    public DbSet<CompositeKeyEntity> CompositeEntities => Set<CompositeKeyEntity>();

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        optionsBuilder.AddInterceptors(_interceptor);
        base.OnConfiguring(optionsBuilder);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<CompositeKeyEntity>().HasKey(e => new { e.KeyA, e.KeyB });
        base.OnModelCreating(modelBuilder);
    }
}

public sealed class StaticAuditContextProvider(
    string? userId = null,
    string? userName = null,
    string? tenantId = null,
    string? ipAddress = null,
    string? userAgent = null) : IKyrolusAuditContextProvider
{
    public string? GetCurrentUserId() => userId;
    public string? GetCurrentUserName() => userName;
    public string? GetCurrentTenantId() => tenantId;
    public string? GetCurrentIpAddress() => ipAddress;
    public string? GetCurrentUserAgent() => userAgent;
}

public sealed class ThrowingAuditStore : IKyrolusAuditStore
{
    public Task SaveAuditEntriesAsync(IEnumerable<KyrolusAuditEntry> entries, CancellationToken cancellationToken = default)
        => throw new InvalidOperationException("store unavailable");

    public Task<IReadOnlyList<KyrolusAuditEntry>> GetEntityHistoryAsync(string entityName, string entityId, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<KyrolusAuditEntry>>([]);

    public Task<IReadOnlyList<KyrolusAuditEntry>> GetUserActivityAsync(string userId, int limit = 50, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<KyrolusAuditEntry>>([]);
}

public sealed class AuditTests
{
    [Fact(DisplayName = "Audit DbContext Interceptor Tracks Insert And Update Correctly")]
    public async Task AuditInterceptor_TracksInsertAndUpdate_Correctly()
    {
        var auditStore = new KyrolusInMemoryAuditStore();
        var interceptor = new KyrolusAuditDbContextInterceptor(auditStore);

        var options = new DbContextOptionsBuilder<TestAuditDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        using (var db = new TestAuditDbContext(options, interceptor))
        {
            var customer = new AuditedCustomer
            {
                Name = "Kyrolus",
                Email = "kyrolus@example.com",
                PasswordHash = "secret-hash-1",
                InternalSecret = "Hidden"
            };

            db.Customers.Add(customer);
            await db.SaveChangesAsync();
        }

        var historyAfterInsert = await auditStore.GetEntityHistoryAsync("AuditedCustomer", "1");
        historyAfterInsert.Count.ShouldBe(1);
        historyAfterInsert[0].Action.ShouldBe(KyrolusAuditAction.Create);
        historyAfterInsert[0].Changes.Any(c => c.PropertyName == "Name" && (string?)c.NewValue == "Kyrolus").ShouldBeTrue();
        historyAfterInsert[0].Changes.Any(c => c.PropertyName == "InternalSecret").ShouldBeFalse();
        historyAfterInsert[0].Changes.First(c => c.PropertyName == "PasswordHash").NewValue.ShouldBe(KyrolusAuditOptions.DefaultMaskedValue);

        using (var db = new TestAuditDbContext(options, interceptor))
        {
            var customer = await EntityFrameworkQueryableExtensions.FirstAsync(db.Customers);
            customer.Name = "Kyrolus Kamal";
            await db.SaveChangesAsync();
        }

        var historyAfterUpdate = await auditStore.GetEntityHistoryAsync("AuditedCustomer", "1");
        historyAfterUpdate.Count.ShouldBe(2);
        historyAfterUpdate[0].Action.ShouldBe(KyrolusAuditAction.Update);
        var nameChange = historyAfterUpdate[0].Changes.First(c => c.PropertyName == "Name");
        nameChange.OriginalValue.ShouldBe("Kyrolus");
        nameChange.NewValue.ShouldBe("Kyrolus Kamal");
    }

    [Fact(DisplayName = "Audit InMemory store enforces max capacity, TTL, and clamps limit")]
    public async Task InMemoryStore_BoundsCapacityAndLimit()
    {
        var store = new KyrolusInMemoryAuditStore(
            contextProvider: null,
            options: new KyrolusAuditOptions
            {
                MaxInMemoryEntries = 3,
                MaxPageSize = 2
            });

        for (var i = 0; i < 5; i++)
        {
            await store.SaveAuditEntriesAsync([
                new KyrolusAuditEntry
                {
                    EntityName = "Item",
                    EntityId = i.ToString(),
                    Action = KyrolusAuditAction.Create,
                    UserId = "u1",
                    TimestampUtc = DateTimeOffset.UtcNow.AddSeconds(i)
                }
            ]);
        }

        (await store.GetUserActivityAsync("u1", limit: 0)).Count.ShouldBe(0);
        (await store.GetUserActivityAsync("u1", limit: 100)).Count.ShouldBe(2);
        (await store.GetEntityHistoryAsync("Item", "0")).Count.ShouldBe(0);
        (await store.GetEntityHistoryAsync("Item", "4")).Count.ShouldBe(1);
    }

    [Fact(DisplayName = "Audit InMemory store isolates reads by tenant")]
    public async Task InMemoryStore_FiltersByTenant()
    {
        var store = new KyrolusInMemoryAuditStore();
        await store.SaveAuditEntriesAsync([
            new KyrolusAuditEntry { EntityName = "Order", EntityId = "1", Action = KyrolusAuditAction.Create, UserId = "u1", TenantId = "tenant-a" },
            new KyrolusAuditEntry { EntityName = "Order", EntityId = "1", Action = KyrolusAuditAction.Create, UserId = "u1", TenantId = "tenant-b" }
        ]);

        var tenantAHistory = await store.GetEntityHistoryAsync("Order", "1", "tenant-a");
        tenantAHistory.Count.ShouldBe(1);
        tenantAHistory[0].TenantId.ShouldBe("tenant-a");

        var tenantBActivity = await store.GetUserActivityAsync("u1", "tenant-b", limit: 10);
        tenantBActivity.Count.ShouldBe(1);
        tenantBActivity[0].TenantId.ShouldBe("tenant-b");
    }

    [Fact(DisplayName = "Audit interceptor respects Enabled=false and property-level opt-in")]
    public async Task AuditInterceptor_RespectsAttributeSemantics()
    {
        var auditStore = new KyrolusInMemoryAuditStore();
        var interceptor = new KyrolusAuditDbContextInterceptor(auditStore);
        var options = new DbContextOptionsBuilder<TestAuditDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        using (var db = new TestAuditDbContext(options, interceptor))
        {
            db.DisabledEntities.Add(new DisabledAuditEntity { Value = "skip-me" });
            db.PartialEntities.Add(new PartiallyAuditedEntity { TrackedField = "yes", UntrackedField = "no" });
            await db.SaveChangesAsync();
        }

        (await auditStore.GetEntityHistoryAsync(nameof(DisabledAuditEntity), "1")).ShouldBeEmpty();
        var partialHistory = await auditStore.GetEntityHistoryAsync(nameof(PartiallyAuditedEntity), "1");
        partialHistory.Count.ShouldBe(1);
        partialHistory[0].Changes.Select(c => c.PropertyName).ShouldBe(["TrackedField"]);
    }

    [Fact(DisplayName = "Audit interceptor tracks synchronous SaveChanges and sanitizes metadata")]
    public async Task AuditInterceptor_SynchronousSaveChanges_AndSanitizesMetadata()
    {
        var auditStore = new KyrolusInMemoryAuditStore();
        var context = new StaticAuditContextProvider(
            userId: "u1\r\nforged",
            userName: "alice",
            tenantId: "tenant-1",
            ipAddress: "127.0.0.1",
            userAgent: new string('A', 600));
        var interceptor = new KyrolusAuditDbContextInterceptor(
            auditStore,
            context,
            options: Options.Create(new KyrolusAuditOptions { MaxMetadataLength = 32 }));

        var options = new DbContextOptionsBuilder<TestAuditDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        using (var db = new TestAuditDbContext(options, interceptor))
        {
            db.Customers.Add(new AuditedCustomer { Name = "Sync", Email = "sync@example.com" });
            db.SaveChanges();
        }

        var history = await auditStore.GetEntityHistoryAsync(nameof(AuditedCustomer), "1", "tenant-1");
        history.Count.ShouldBe(1);
        history[0].UserId.ShouldBe("u1forged");
        history[0].UserAgent!.Length.ShouldBe(32);
    }

    [Fact(DisplayName = "Audit interceptor fails closed when store throws by default")]
    public async Task AuditInterceptor_FailsClosedOnStoreError()
    {
        var interceptor = new KyrolusAuditDbContextInterceptor(new ThrowingAuditStore());
        var options = new DbContextOptionsBuilder<TestAuditDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        using var db = new TestAuditDbContext(options, interceptor);
        db.Customers.Add(new AuditedCustomer { Name = "FailClosed", Email = "fc@example.com" });
        await Should.ThrowAsync<InvalidOperationException>(() => db.SaveChangesAsync());
    }

    [Fact(DisplayName = "Audit interceptor encodes composite keys unambiguously")]
    public async Task AuditInterceptor_EncodesCompositeKeysUnambiguously()
    {
        var auditStore = new KyrolusInMemoryAuditStore();
        var interceptor = new KyrolusAuditDbContextInterceptor(auditStore);
        var options = new DbContextOptionsBuilder<TestAuditDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        using (var db = new TestAuditDbContext(options, interceptor))
        {
            db.CompositeEntities.Add(new CompositeKeyEntity { KeyA = "a,b", KeyB = "c", Note = "first" });
            db.CompositeEntities.Add(new CompositeKeyEntity { KeyA = "a", KeyB = "b,c", Note = "second" });
            await db.SaveChangesAsync();
        }

        var first = await auditStore.GetEntityHistoryAsync(nameof(CompositeKeyEntity), "[\"a,b\",\"c\"]");
        var second = await auditStore.GetEntityHistoryAsync(nameof(CompositeKeyEntity), "[\"a\",\"b,c\"]");
        first.Count.ShouldBe(1);
        first[0].Changes.First(c => c.PropertyName == "Note").NewValue.ShouldBe("first");
        second.Count.ShouldBe(1);
        second[0].Changes.First(c => c.PropertyName == "Note").NewValue.ShouldBe("second");
    }

    [Fact(DisplayName = "KyrolusAuditWriter tracks Create, Update diff, and Delete without EF Core")]
    public async Task AuditWriter_TracksLifecycleWithoutEfCore()
    {
        var store = new KyrolusInMemoryAuditStore();
        var context = new StaticAuditContextProvider(userId: "u42", userName: "omar", tenantId: "t1");
        var writer = new KyrolusAuditWriter(store, context);

        var before = new AuditedCustomer
        {
            Id = 99,
            Name = "Before",
            Email = "before@example.com",
            PasswordHash = "old-secret",
            InternalSecret = "ignored"
        };
        var after = new AuditedCustomer
        {
            Id = 99,
            Name = "After",
            Email = "before@example.com",
            PasswordHash = "new-secret",
            InternalSecret = "ignored-2"
        };

        await writer.LogCreateAsync(before, "99");
        await writer.LogUpdateAsync(before, after, "99");
        await writer.LogUpdateAsync(after, after, "99"); // no-op update should be skipped
        await writer.LogDeleteAsync(after, "99");

        var history = await store.GetEntityHistoryAsync(nameof(AuditedCustomer), "99", "t1");
        history.Count.ShouldBe(3);

        var deleteEntry = history.First(h => h.Action == KyrolusAuditAction.Delete);
        deleteEntry.Changes.First(c => c.PropertyName == "PasswordHash").OriginalValue.ShouldBe(KyrolusAuditOptions.DefaultMaskedValue);

        var updateEntry = history.First(h => h.Action == KyrolusAuditAction.Update);
        updateEntry.UserId.ShouldBe("u42");
        updateEntry.Changes.Select(c => c.PropertyName).OrderBy(n => n).ShouldBe(["Name", "PasswordHash"]);
        updateEntry.Changes.First(c => c.PropertyName == "PasswordHash").OriginalValue.ShouldBe(KyrolusAuditOptions.DefaultMaskedValue);
        updateEntry.Changes.First(c => c.PropertyName == "PasswordHash").NewValue.ShouldBe(KyrolusAuditOptions.DefaultMaskedValue);
    }

    [Fact(DisplayName = "KyrolusAuditWriter masks sensitive properties in LogActionAsync and respects Enabled=false")]
    public async Task AuditWriter_LogAction_MasksAndRespectsAttributes()
    {
        var store = new KyrolusInMemoryAuditStore();
        var writer = new KyrolusAuditWriter(store);

        await writer.LogCreateAsync(new DisabledAuditEntity { Id = 1, Value = "skip" }, "1");
        (await store.GetEntityHistoryAsync(nameof(DisabledAuditEntity), "1")).ShouldBeEmpty();

        await writer.LogActionAsync(
            "ApiKeyRecord",
            "k1",
            KyrolusAuditAction.Update,
            [
                new KyrolusPropertyChange { PropertyName = "ApiKey", OriginalValue = "old", NewValue = "new" },
                new KyrolusPropertyChange { PropertyName = "Label", OriginalValue = "a", NewValue = "b" }
            ]);

        var history = await store.GetEntityHistoryAsync("ApiKeyRecord", "k1");
        history.Count.ShouldBe(1);
        history[0].Changes.First(c => c.PropertyName == "ApiKey").OriginalValue.ShouldBe(KyrolusAuditOptions.DefaultMaskedValue);
        history[0].Changes.First(c => c.PropertyName == "ApiKey").NewValue.ShouldBe(KyrolusAuditOptions.DefaultMaskedValue);
        history[0].Changes.First(c => c.PropertyName == "Label").NewValue.ShouldBe("b");
    }

    [Fact(DisplayName = "Audit interceptor skips no-op updates where value did not change")]
    public async Task AuditInterceptor_SkipsNoOpUpdates()
    {
        var store = new KyrolusInMemoryAuditStore();
        var interceptor = new KyrolusAuditDbContextInterceptor(store);
        var options = new DbContextOptionsBuilder<TestAuditDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        using (var db = new TestAuditDbContext(options, interceptor))
        {
            db.Customers.Add(new AuditedCustomer { Name = "Same", Email = "same@example.com" });
            await db.SaveChangesAsync();
        }

        using (var db = new TestAuditDbContext(options, interceptor))
        {
            var customer = await EntityFrameworkQueryableExtensions.FirstAsync(db.Customers);
            db.Entry(customer).Property(c => c.Name).IsModified = true;
            await db.SaveChangesAsync();
        }

        var history = await store.GetEntityHistoryAsync(nameof(AuditedCustomer), "1");
        history.Count.ShouldBe(1);
        history[0].Action.ShouldBe(KyrolusAuditAction.Create);
    }

    [Fact(DisplayName = "AddKyrolusAudit supports scoped IKyrolusAuditContextProvider without captive dependency")]
    public async Task AddKyrolusAudit_WithScopedContextProvider_ValidatesScopesCleanly()
    {
        var services = new ServiceCollection();
        services.AddScoped<IKyrolusAuditContextProvider>(_ => new StaticAuditContextProvider(userId: "scoped-user", tenantId: "t-scoped"));
        services.AddKyrolusAudit();

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        using var scope = provider.CreateScope();

        var writer = scope.ServiceProvider.GetRequiredService<IKyrolusAuditWriter>();
        var store = scope.ServiceProvider.GetRequiredService<IKyrolusAuditStore>();

        await writer.LogActionAsync("Order", "o-1", KyrolusAuditAction.Create);
        var history = await store.GetEntityHistoryAsync("Order", "o-1", "t-scoped");
        history.Count.ShouldBe(1);
        history[0].UserId.ShouldBe("scoped-user");
    }

    [Fact(DisplayName = "KyrolusEfAuditStore persists and queries entries with tenant isolation")]
    public async Task EfAuditStore_PersistsAndQueriesWithTenantFilter()
    {
        var dbOptions = new DbContextOptionsBuilder<KyrolusAuditDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        await using var db = new KyrolusAuditDbContext(dbOptions);
        var store = new KyrolusEfAuditStore<KyrolusAuditDbContext>(db, Options.Create(new KyrolusAuditOptions { MaxPageSize = 2 }));

        await store.SaveAuditEntriesAsync([
            new KyrolusAuditEntry
            {
                EntityName = "Invoice",
                EntityId = "inv-1",
                Action = KyrolusAuditAction.Create,
                UserId = "u1",
                TenantId = "t1",
                TimestampUtc = DateTimeOffset.UtcNow.AddMinutes(-2),
                Changes = [new KyrolusPropertyChange { PropertyName = "Total", OriginalValue = null, NewValue = "100" }]
            },
            new KyrolusAuditEntry
            {
                EntityName = "Invoice",
                EntityId = "inv-1",
                Action = KyrolusAuditAction.Update,
                UserId = "u1",
                TenantId = "t2",
                TimestampUtc = DateTimeOffset.UtcNow.AddMinutes(-1),
                Changes = [new KyrolusPropertyChange { PropertyName = "Total", OriginalValue = "100", NewValue = "200" }]
            }
        ]);

        var t1History = await store.GetEntityHistoryAsync("Invoice", "inv-1", "t1");
        t1History.Count.ShouldBe(1);
        t1History[0].Changes.Count.ShouldBe(1);
        t1History[0].Changes[0].PropertyName.ShouldBe("Total");

        var t2Activity = await store.GetUserActivityAsync("u1", "t2", limit: 10);
        t2Activity.Count.ShouldBe(1);
        t2Activity[0].TenantId.ShouldBe("t2");
    }

    [Fact(DisplayName = "KyrolusLoggerAuditStore emits structured logs and returns empty history")]
    public async Task LoggerAuditStore_LogsEntries()
    {
        var logger = Substitute.For<ILogger<KyrolusLoggerAuditStore>>();
        logger.IsEnabled(LogLevel.Information).Returns(true);

        var store = new KyrolusLoggerAuditStore(logger);
        await store.SaveAuditEntriesAsync([
            new KyrolusAuditEntry
            {
                EntityName = "Order",
                EntityId = "o-9",
                Action = KyrolusAuditAction.Delete,
                UserId = "admin"
            }
        ]);

        logger.Received(1).Log(
            LogLevel.Information,
            Arg.Any<EventId>(),
            Arg.Any<object>(),
            Arg.Any<Exception?>(),
            Arg.Any<Func<object, Exception?, string>>());

        (await store.GetEntityHistoryAsync("Order", "o-9")).ShouldBeEmpty();
        (await store.GetUserActivityAsync("admin")).ShouldBeEmpty();
    }

    [Fact(DisplayName = "KyrolusMartenAuditStore stores documents via lightweight session")]
    public async Task MartenAuditStore_StoresDocuments()
    {
        var docStore = Substitute.For<IDocumentStore>();
        var session = Substitute.For<IDocumentSession>();
        docStore.LightweightSession(Arg.Any<System.Data.IsolationLevel>()).Returns(session);

        var store = new KyrolusMartenAuditStore(docStore);
        await store.SaveAuditEntriesAsync([
            new KyrolusAuditEntry
            {
                EntityName = "Product",
                EntityId = "p-1",
                Action = KyrolusAuditAction.Create,
                UserId = "u7",
                TenantId = "t1",
                Changes = [new KyrolusPropertyChange { PropertyName = "Name", OriginalValue = null, NewValue = "Phone" }]
            }
        ]);

        session.Received(1).StoreObjects(Arg.Is<IEnumerable<object>>(objs => objs.OfType<KyrolusMartenAuditDocument>().Any(d => d.EntityId == "p-1")));
        await session.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
        (await store.GetUserActivityAsync("u7", "t1", limit: 0)).ShouldBeEmpty();
    }

    [Fact(DisplayName = "KyrolusHttpAuditContextProvider reads claims, IP, UserAgent, and CorrelationId")]
    public void HttpAuditContextProvider_ReadsHttpContext()
    {
        var httpContext = new DefaultHttpContext();
        httpContext.User = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, "u-123"),
            new Claim(ClaimTypes.Name, "Kyrolus"),
            new Claim("tenant_id", "tenant-x")
        ], "test"));
        httpContext.Request.Headers.UserAgent = "UnitTestAgent/1.0";
        httpContext.Request.Headers["X-Correlation-ID"] = "corr-999";

        var accessor = Substitute.For<IHttpContextAccessor>();
        accessor.HttpContext.Returns(httpContext);

        var provider = new KyrolusHttpAuditContextProvider(accessor);
        provider.GetCurrentUserId().ShouldBe("u-123");
        provider.GetCurrentUserName().ShouldBe("Kyrolus");
        provider.GetCurrentTenantId().ShouldBe("tenant-x");
        provider.GetCurrentUserAgent().ShouldBe("UnitTestAgent/1.0");
        provider.GetCurrentCorrelationId().ShouldBe("corr-999");
    }

    [Fact(DisplayName = "KyrolusAuditHashChain stamps entries and detects tampering")]
    public async Task HashChain_StampsAndVerifiesIntegrity()
    {
        var store = new KyrolusInMemoryAuditStore();
        var writer = new KyrolusAuditWriter(
            store,
            options: Options.Create(new KyrolusAuditOptions { EnableHashChain = true }));

        await writer.LogActionAsync("Account", "a1", KyrolusAuditAction.Create, changes: null, reason: "opened", metadata: new Dictionary<string, string?> { ["ticket"] = "T-1" });
        await writer.LogActionAsync("Account", "a1", KyrolusAuditAction.Update, changes: null, reason: "limit changed");

        var entries = (await store.GetEntityHistoryAsync("Account", "a1"))
            .OrderBy(e => e.TimestampUtc)
            .ToList();

        entries.Count.ShouldBe(2);
        entries[0].PreviousHash.ShouldBeNull();
        entries[0].EntryHash.ShouldNotBeNullOrWhiteSpace();
        entries[1].PreviousHash.ShouldBe(entries[0].EntryHash);
        entries[0].Reason.ShouldBe("opened");
        entries[0].Metadata!["ticket"].ShouldBe("T-1");

        KyrolusAuditHashChain.VerifyChain(entries).ShouldBeTrue();

        var tampered = new List<KyrolusAuditEntry> { entries[0] with { Reason = "hacked" }, entries[1] };
        KyrolusAuditHashChain.VerifyChain(tampered).ShouldBeFalse();
    }

    [Fact(DisplayName = "InMemory and EF audit stores support QueryAsync pagination and PurgeOlderThanAsync")]
    public async Task Stores_SupportQueryAndPurge()
    {
        var now = DateTimeOffset.UtcNow;
        var entries = new[]
        {
            new KyrolusAuditEntry { EntityName = "Order", EntityId = "1", Action = KyrolusAuditAction.Create, UserId = "u1", TenantId = "t1", CorrelationId = "c1", TimestampUtc = now.AddDays(-10) },
            new KyrolusAuditEntry { EntityName = "Order", EntityId = "2", Action = KyrolusAuditAction.Update, UserId = "u1", TenantId = "t1", CorrelationId = "c2", TimestampUtc = now.AddDays(-1) },
            new KyrolusAuditEntry { EntityName = "Order", EntityId = "3", Action = KyrolusAuditAction.Delete, UserId = "u2", TenantId = "t1", CorrelationId = "c3", TimestampUtc = now }
        };

        var memStore = new KyrolusInMemoryAuditStore();
        await memStore.SaveAuditEntriesAsync(entries);

        var memQuery = await memStore.QueryAsync(new KyrolusAuditQuery
        {
            EntityName = "Order",
            FromUtc = now.AddDays(-2),
            Page = 1,
            PageSize = 1
        });
        memQuery.TotalCount.ShouldBe(2);
        memQuery.Items.Count.ShouldBe(1);
        memQuery.Items[0].EntityId.ShouldBe("3");

        (await memStore.PurgeOlderThanAsync(now.AddDays(-5))).ShouldBe(1);

        var dbOptions = new DbContextOptionsBuilder<KyrolusAuditDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        await using var db = new KyrolusAuditDbContext(dbOptions);
        var efStore = new KyrolusEfAuditStore<KyrolusAuditDbContext>(db);
        await efStore.SaveAuditEntriesAsync(entries);

        var efQuery = await efStore.QueryAsync(new KyrolusAuditQuery { Action = KyrolusAuditAction.Update, CorrelationId = "c2" });
        efQuery.TotalCount.ShouldBe(1);
        efQuery.Items[0].EntityId.ShouldBe("2");

        (await efStore.PurgeOlderThanAsync(now.AddDays(-5))).ShouldBe(1);
    }

    [Fact(DisplayName = "KyrolusCompositeAuditStore fans out writes and purges to all sinks")]
    public async Task CompositeAuditStore_FansOutWritesAndPurges()
    {
        var s1 = new KyrolusInMemoryAuditStore();
        var s2 = new KyrolusInMemoryAuditStore();
        var composite = new KyrolusCompositeAuditStore([s1, s2]);

        await composite.SaveAuditEntriesAsync([
            new KyrolusAuditEntry { EntityName = "Doc", EntityId = "1", Action = KyrolusAuditAction.Create, TimestampUtc = DateTimeOffset.UtcNow.AddDays(-30) }
        ]);

        (await s1.GetEntityHistoryAsync("Doc", "1")).Count.ShouldBe(1);
        (await s2.GetEntityHistoryAsync("Doc", "1")).Count.ShouldBe(1);

        (await composite.PurgeOlderThanAsync(DateTimeOffset.UtcNow.AddDays(-1))).ShouldBe(1);
        (await s1.GetEntityHistoryAsync("Doc", "1")).ShouldBeEmpty();
        (await s2.GetEntityHistoryAsync("Doc", "1")).ShouldBeEmpty();
    }

    [Fact(DisplayName = "KyrolusBackgroundAuditStore queues writes and flushes asynchronously")]
    public async Task BackgroundAuditStore_FlushesEntries()
    {
        var inner = new KyrolusInMemoryAuditStore();
        await using var bg = new KyrolusBackgroundAuditStore(inner);

        await bg.SaveAuditEntriesAsync([
            new KyrolusAuditEntry { EntityName = "Job", EntityId = "j1", Action = KyrolusAuditAction.Create }
        ]);
        await bg.FlushAsync();

        (await inner.GetEntityHistoryAsync("Job", "j1")).Count.ShouldBe(1);
    }

    [Fact(DisplayName = "KyrolusAuditAccessMiddleware logs Read with route ID and upgrades 403 to AccessDenied")]
    public async Task AuditAccessMiddleware_LogsReadAndAccessDenied()
    {
        var store = new KyrolusInMemoryAuditStore();
        var contextProvider = new StaticAuditContextProvider(userId: "doc-1", tenantId: "hospital-a");
        var writer = new KyrolusAuditWriter(store, contextProvider);

        var readMiddleware = new KyrolusAuditAccessMiddleware(ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status200OK;
            return Task.CompletedTask;
        });

        var readCtx = new DefaultHttpContext();
        readCtx.Request.Method = "GET";
        readCtx.Request.Path = "/patients/42";
        readCtx.Request.RouteValues["id"] = "42";
        readCtx.SetEndpoint(new Endpoint(
            _ => Task.CompletedTask,
            new EndpointMetadataCollection(new KyrolusAuditAccessAttribute("PatientRecord", KyrolusAuditAction.Read) { Reason = "Chart review" }),
            "get-patient"));

        await readMiddleware.InvokeAsync(readCtx, writer);

        var readHistory = await store.GetEntityHistoryAsync("PatientRecord", "42", "hospital-a");
        readHistory.Count.ShouldBe(1);
        readHistory[0].Action.ShouldBe(KyrolusAuditAction.Read);
        readHistory[0].UserId.ShouldBe("doc-1");
        readHistory[0].Reason.ShouldBe("Chart review");
        readHistory[0].Metadata!["Method"].ShouldBe("GET");
        readHistory[0].Metadata!["StatusCode"].ShouldBe("200");

        var deniedMiddleware = new KyrolusAuditAccessMiddleware(ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        });

        var deniedCtx = new DefaultHttpContext();
        deniedCtx.Request.Method = "GET";
        deniedCtx.Request.Path = "/patients/99";
        deniedCtx.Request.RouteValues["id"] = "99";
        deniedCtx.SetEndpoint(new Endpoint(
            _ => Task.CompletedTask,
            new EndpointMetadataCollection(new KyrolusAuditAccessAttribute("PatientRecord", KyrolusAuditAction.Read)),
            "get-patient-denied"));

        await deniedMiddleware.InvokeAsync(deniedCtx, writer);

        var deniedHistory = await store.GetEntityHistoryAsync("PatientRecord", "99", "hospital-a");
        deniedHistory.Count.ShouldBe(1);
        deniedHistory[0].Action.ShouldBe(KyrolusAuditAction.AccessDenied);
        deniedHistory[0].Metadata!["StatusCode"].ShouldBe("403");
    }

    [Fact(DisplayName = "KyrolusAuditAccessEndpointFilter logs Export action for Minimal API endpoints")]
    public async Task AuditAccessEndpointFilter_LogsExport()
    {
        var store = new KyrolusInMemoryAuditStore();
        var writer = new KyrolusAuditWriter(store, new StaticAuditContextProvider(userId: "analyst-1"));

        var services = new ServiceCollection();
        services.AddSingleton<IKyrolusAuditWriter>(writer);
        using var sp = services.BuildServiceProvider();

        var httpContext = new DefaultHttpContext { RequestServices = sp };
        httpContext.Request.Method = "GET";
        httpContext.Request.Path = "/reports/export";
        httpContext.Response.StatusCode = StatusCodes.Status200OK;

        var filter = new KyrolusAuditAccessEndpointFilter("MonthlyReport", KyrolusAuditAction.Export, idRouteKey: null, reason: "Excel download");
        var invCtx = Substitute.For<EndpointFilterInvocationContext>();
        invCtx.HttpContext.Returns(httpContext);

        await filter.InvokeAsync(invCtx, _ => ValueTask.FromResult<object?>("ok"));

        var history = await store.GetEntityHistoryAsync("MonthlyReport", "*");
        history.Count.ShouldBe(1);
        history[0].Action.ShouldBe(KyrolusAuditAction.Export);
        history[0].UserId.ShouldBe("analyst-1");
        history[0].Reason.ShouldBe("Excel download");
    }
}
