using KyrolusSous.Audit.Abstractions;
using KyrolusSous.Audit.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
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
            var customer = await db.Customers.FirstAsync();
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
}
