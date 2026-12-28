using KyrolusSous.FeatureManagement.Abstractions;
using KyrolusSous.FeatureManagement.Core;
using KyrolusSous.FeatureManagement.Redis;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NSubstitute;
using Shouldly;
using StackExchange.Redis;
using Xunit;

namespace KyrolusSous.FeatureManagement.UnitTests;

public sealed class FeatureManagementTests
{
    [Fact(DisplayName = "Feature Manager Evaluates Static Flags Correctly")]
    public async Task FeatureManager_EvaluatesStaticFlags_Correctly()
    {
        var options = new KyrolusFeatureOptions
        {
            Features =
            {
                ["NewBillingUI"] = new KyrolusFeatureDefinition { Enabled = true },
                ["LegacyExport"] = new KyrolusFeatureDefinition { Enabled = false }
            }
        };

        var manager = new KyrolusFeatureManager(
            Options.Create(options),
            new IKyrolusFeatureFilter[] { new KyrolusPercentageFeatureFilter(), new KyrolusTenantFeatureFilter() });

        (await manager.IsEnabledAsync("NewBillingUI")).ShouldBeTrue();
        (await manager.IsEnabledAsync("LegacyExport")).ShouldBeFalse();
        (await manager.IsEnabledAsync("NonExistent")).ShouldBeFalse();
    }

    [Fact(DisplayName = "Tenant Feature Filter Isolates Allowed Tenants")]
    public async Task TenantFilter_IsolatesAllowedTenants()
    {
        var options = new KyrolusFeatureOptions
        {
            Features =
            {
                ["EnterpriseAnalytics"] = new KyrolusFeatureDefinition
                {
                    Enabled = true,
                    FilterName = "Tenant",
                    Parameters = { ["AllowedTenants"] = "tenant-alpha, tenant-beta" }
                }
            }
        };

        var manager = new KyrolusFeatureManager(
            Options.Create(options),
            new IKyrolusFeatureFilter[] { new KyrolusTenantFeatureFilter() });

        var contextAllowed = new KyrolusFeatureContext { TenantId = "tenant-alpha" };
        (await manager.IsEnabledAsync("EnterpriseAnalytics", contextAllowed)).ShouldBeTrue();

        var contextDenied = new KyrolusFeatureContext { TenantId = "tenant-gamma" };
        (await manager.IsEnabledAsync("EnterpriseAnalytics", contextDenied)).ShouldBeFalse();
    }

    [Fact(DisplayName = "Time Window Feature Filter Respects UTC Dates")]
    public async Task TimeWindowFilter_RespectsUtcDates()
    {
        var options = new KyrolusFeatureOptions
        {
            Features =
            {
                ["BlackFridaySale"] = new KyrolusFeatureDefinition
                {
                    Enabled = true,
                    FilterName = "TimeWindow",
                    Parameters =
                    {
                        ["Start"] = DateTimeOffset.UtcNow.AddHours(-1).ToString("O"),
                        ["End"] = DateTimeOffset.UtcNow.AddHours(1).ToString("O")
                    }
                },
                ["ExpiredSale"] = new KyrolusFeatureDefinition
                {
                    Enabled = true,
                    FilterName = "TimeWindow",
                    Parameters =
                    {
                        ["Start"] = DateTimeOffset.UtcNow.AddDays(-2).ToString("O"),
                        ["End"] = DateTimeOffset.UtcNow.AddDays(-1).ToString("O")
                    }
                }
            }
        };

        var manager = new KyrolusFeatureManager(
            Options.Create(options),
            new IKyrolusFeatureFilter[] { new KyrolusTimeWindowFeatureFilter() });

        (await manager.IsEnabledAsync("BlackFridaySale")).ShouldBeTrue();
        (await manager.IsEnabledAsync("ExpiredSale")).ShouldBeFalse();
    }

    [Fact(DisplayName = "Role Feature Filter Allows Authorized Roles Only")]
    public async Task RoleFilter_AllowsAuthorizedRolesOnly()
    {
        var options = new KyrolusFeatureOptions
        {
            Features =
            {
                ["AdminDashboard"] = new KyrolusFeatureDefinition
                {
                    Enabled = true,
                    FilterName = "Role",
                    Parameters = { ["AllowedRoles"] = "Administrator, SuperUser" }
                }
            }
        };

        var manager = new KyrolusFeatureManager(
            Options.Create(options),
            new IKyrolusFeatureFilter[] { new KyrolusRoleFeatureFilter() });

        var adminContext = new KyrolusFeatureContext { Roles = ["Administrator"] };
        (await manager.IsEnabledAsync("AdminDashboard", adminContext)).ShouldBeTrue();

        var userContext = new KyrolusFeatureContext { Roles = ["Customer"] };
        (await manager.IsEnabledAsync("AdminDashboard", userContext)).ShouldBeFalse();
    }

    [Fact(DisplayName = "Dynamic Feature Store Overrides Static Options")]
    public async Task FeatureStore_OverridesStaticOptions()
    {
        var options = new KyrolusFeatureOptions
        {
            Features =
            {
                ["BetaFeature"] = new KyrolusFeatureDefinition { Enabled = false }
            }
        };

        var store = new KyrolusInMemoryFeatureStore();
        var manager = new KyrolusFeatureManager(
            Options.Create(options),
            new IKyrolusFeatureFilter[] { },
            store);

        (await manager.IsEnabledAsync("BetaFeature")).ShouldBeFalse();

        // Enable dynamically at runtime via store
        await store.SetFeatureStateAsync("BetaFeature", true);
        (await manager.IsEnabledAsync("BetaFeature")).ShouldBeTrue();
    }

    [Fact(DisplayName = "IP Address Feature Filter Allows Whitelisted IPs Only")]
    public async Task IpAddressFilter_AllowsAuthorizedIpsOnly()
    {
        var options = new KyrolusFeatureOptions
        {
            Features =
            {
                ["InternalDebugEndpoint"] = new KyrolusFeatureDefinition
                {
                    Enabled = true,
                    FilterName = "IpAddress",
                    Parameters = { ["AllowedIps"] = "127.0.0.1, 192.168.1.100" }
                }
            }
        };

        var manager = new KyrolusFeatureManager(
            Options.Create(options),
            new IKyrolusFeatureFilter[] { new KyrolusIpAddressFeatureFilter() });

        var allowedContext = new KyrolusFeatureContext { IpAddress = "127.0.0.1" };
        (await manager.IsEnabledAsync("InternalDebugEndpoint", allowedContext)).ShouldBeTrue();

        var blockedContext = new KyrolusFeatureContext { IpAddress = "10.0.0.99" };
        (await manager.IsEnabledAsync("InternalDebugEndpoint", blockedContext)).ShouldBeFalse();
    }

    [Fact(DisplayName = "Time Window filter fails closed on invalid Start or End")]
    public async Task TimeWindowFilter_FailsClosedOnInvalidDates()
    {
        var filter = new KyrolusTimeWindowFeatureFilter();
        (await filter.EvaluateAsync("Sale", null, new Dictionary<string, string> { ["Start"] = "not-a-date" })).ShouldBeFalse();
        (await filter.EvaluateAsync("Sale", null, new Dictionary<string, string> { ["End"] = "invalid-end" })).ShouldBeFalse();
    }

    [Fact(DisplayName = "AppVersion filter fails closed on invalid MinVersion or MaxVersion")]
    public async Task AppVersionFilter_FailsClosedOnInvalidVersions()
    {
        var filter = new KyrolusAppVersionFeatureFilter();
        var ctx = new KyrolusFeatureContext { Properties = { ["AppVersion"] = "1.2.3" } };
        (await filter.EvaluateAsync("AppFeat", ctx, new Dictionary<string, string> { ["MinVersion"] = "1.0.0-beta" })).ShouldBeFalse();
        (await filter.EvaluateAsync("AppFeat", ctx, new Dictionary<string, string> { ["MaxVersion"] = "not-a-version" })).ShouldBeFalse();
    }

    [Fact(DisplayName = "InMemoryFeatureStore GetAllStatesAsync preserves case-insensitive comparer")]
    public async Task InMemoryStore_GetAllStatesAsync_IsCaseInsensitive()
    {
        var store = new KyrolusInMemoryFeatureStore();
        await store.SetFeatureStateAsync("MyFeature", false);
        var all = await store.GetAllStatesAsync();
        all.TryGetValue("myfeature", out var state).ShouldBeTrue();
        state.ShouldBeFalse();
    }

    [Fact(DisplayName = "FeatureGateMiddleware enforces KyrolusFeatureGateAttribute")]
    public async Task FeatureGateMiddleware_EnforcesAttribute()
    {
        var options = new KyrolusFeatureOptions
        {
            Features =
            {
                ["GatedFeature"] = new KyrolusFeatureDefinition { Enabled = false }
            }
        };
        var manager = new KyrolusFeatureManager(Options.Create(options), []);

        var called = false;
        var middleware = new KyrolusFeatureGateMiddleware(_ =>
        {
            called = true;
            return Task.CompletedTask;
        });

        var httpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        httpContext.SetEndpoint(new Microsoft.AspNetCore.Http.Endpoint(
            _ => Task.CompletedTask,
            new Microsoft.AspNetCore.Http.EndpointMetadataCollection(new KyrolusFeatureGateAttribute("GatedFeature", 403)),
            "gated"));

        await middleware.InvokeAsync(httpContext, manager);
        called.ShouldBeFalse();
        httpContext.Response.StatusCode.ShouldBe(403);
    }

    [Fact(DisplayName = "FeatureGateMiddleware extracts X-App-Version header for AppVersion filter")]
    public async Task FeatureGateMiddleware_ExtractsAppVersionHeader()
    {
        var options = new KyrolusFeatureOptions
        {
            Features =
            {
                ["MobileV2"] = new KyrolusFeatureDefinition
                {
                    Enabled = true,
                    FilterName = "AppVersion",
                    Parameters = { ["MinVersion"] = "2.0.0" }
                }
            }
        };
        var manager = new KyrolusFeatureManager(Options.Create(options), [new KyrolusAppVersionFeatureFilter()]);

        var called = false;
        var middleware = new KyrolusFeatureGateMiddleware(_ =>
        {
            called = true;
            return Task.CompletedTask;
        });

        var services = new ServiceCollection();
        services.AddKyrolusFeatureManagement(o =>
        {
            o.AllowClientAppVersionHeader = true;
            o.Features["MobileV2"] = options.Features["MobileV2"];
        });
        using var sp = services.BuildServiceProvider();

        var httpContext = new DefaultHttpContext { RequestServices = sp };
        httpContext.Request.Headers["X-App-Version"] = "2.1.0";
        httpContext.SetEndpoint(new Endpoint(
            _ => Task.CompletedTask,
            new EndpointMetadataCollection(new KyrolusFeatureGateAttribute("MobileV2", 404)),
            "mobile-v2"));

        await middleware.InvokeAsync(httpContext, manager);
        called.ShouldBeTrue();

        // When AllowClientAppVersionHeader is false (default), X-App-Version is ignored and gate fails closed.
        called = false;
        var defaultHttpContext = new DefaultHttpContext();
        defaultHttpContext.Request.Headers["X-App-Version"] = "2.1.0";
        defaultHttpContext.SetEndpoint(new Endpoint(
            _ => Task.CompletedTask,
            new EndpointMetadataCollection(new KyrolusFeatureGateAttribute("MobileV2", 404)),
            "mobile-v2"));
        await middleware.InvokeAsync(defaultHttpContext, manager);
        called.ShouldBeFalse();
        defaultHttpContext.Response.StatusCode.ShouldBe(404);
    }

    [Fact(DisplayName = "AddKyrolusFeatureManagement is idempotent when registered twice")]
    public async Task AddKyrolusFeatureManagement_DoubleRegistration_DoesNotThrow()
    {
        var services = new ServiceCollection();
        services.AddKyrolusFeatureManagement(o => o.Features["F1"] = new KyrolusFeatureDefinition { Enabled = true });
        services.AddKyrolusFeatureManagement();

        using var provider = services.BuildServiceProvider();
        var filters = provider.GetServices<IKyrolusFeatureFilter>().ToList();
        filters.Count.ShouldBe(6);

        var manager = provider.GetRequiredService<IKyrolusFeatureManager>();
        (await manager.IsEnabledAsync("F1")).ShouldBeTrue();
    }

    [Fact(DisplayName = "FeatureManager evaluates multiple filters with All and Any requirements")]
    public async Task FeatureManager_MultipleFilters_AllAndAny()
    {
        var options = new KyrolusFeatureOptions
        {
            Features =
            {
                ["AllMatch"] = new KyrolusFeatureDefinition
                {
                    Enabled = true,
                    RequirementType = KyrolusFeatureRequirementType.All,
                    Filters =
                    [
                        new() { Name = "Tenant", Parameters = { ["AllowedTenants"] = "t1" } },
                        new() { Name = "Role", Parameters = { ["AllowedRoles"] = "Admin" } }
                    ]
                },
                ["AnyMatch"] = new KyrolusFeatureDefinition
                {
                    Enabled = true,
                    RequirementType = KyrolusFeatureRequirementType.Any,
                    Filters =
                    [
                        new() { Name = "Tenant", Parameters = { ["AllowedTenants"] = "t1" } },
                        new() { Name = "Role", Parameters = { ["AllowedRoles"] = "Admin" } }
                    ]
                }
            }
        };

        var manager = new KyrolusFeatureManager(
            Options.Create(options),
            [new KyrolusTenantFeatureFilter(), new KyrolusRoleFeatureFilter()]);

        var onlyTenant = new KyrolusFeatureContext { TenantId = "t1", Roles = ["User"] };
        var both = new KyrolusFeatureContext { TenantId = "t1", Roles = ["Admin"] };

        (await manager.IsEnabledAsync("AllMatch", onlyTenant)).ShouldBeFalse();
        (await manager.IsEnabledAsync("AllMatch", both)).ShouldBeTrue();
        (await manager.IsEnabledAsync("AnyMatch", onlyTenant)).ShouldBeTrue();
    }

    [Fact(DisplayName = "RemoveFeatureStateAsync resets override back to static options")]
    public async Task InMemoryStore_RemoveFeatureStateAsync_FallsBackToOptions()
    {
        var options = new KyrolusFeatureOptions
        {
            Features =
            {
                ["Gradual"] = new KyrolusFeatureDefinition { Enabled = false }
            }
        };
        var store = new KyrolusInMemoryFeatureStore();
        var manager = new KyrolusFeatureManager(Options.Create(options), [], store);

        await store.SetFeatureStateAsync("Gradual", true);
        (await manager.IsEnabledAsync("Gradual")).ShouldBeTrue();

        await store.RemoveFeatureStateAsync("Gradual");
        (await manager.IsEnabledAsync("Gradual")).ShouldBeFalse();
    }

    [Fact(DisplayName = "GetFeatureNamesAsync includes names from both options and store")]
    public async Task GetFeatureNamesAsync_IncludesStoreNames()
    {
        var options = new KyrolusFeatureOptions
        {
            Features =
            {
                ["StaticOne"] = new KyrolusFeatureDefinition { Enabled = true },
                ["Shared"] = new KyrolusFeatureDefinition { Enabled = false }
            }
        };
        var store = new KyrolusInMemoryFeatureStore();
        await store.SetFeatureStateAsync("shared", true);
        await store.SetFeatureStateAsync("DynamicOnly", true);

        var manager = new KyrolusFeatureManager(Options.Create(options), [], store);
        var names = new List<string>();
        await foreach (var name in manager.GetFeatureNamesAsync())
        {
            names.Add(name);
        }

        names.Count.ShouldBe(3);
        names.ShouldContain("StaticOne");
        names.ShouldContain("Shared");
        names.ShouldContain("DynamicOnly");
    }

    [Fact(DisplayName = "FeatureManager reads updated options from IOptionsMonitor")]
    public async Task FeatureManager_UsesOptionsMonitor_ForHotReload()
    {
        var current = new KyrolusFeatureOptions
        {
            Features = { ["Reloadable"] = new KyrolusFeatureDefinition { Enabled = false } }
        };
        var monitor = Substitute.For<IOptionsMonitor<KyrolusFeatureOptions>>();
        monitor.CurrentValue.Returns(_ => current);

        var manager = new KyrolusFeatureManager(monitor, []);
        (await manager.IsEnabledAsync("Reloadable")).ShouldBeFalse();

        current = new KyrolusFeatureOptions
        {
            Features = { ["Reloadable"] = new KyrolusFeatureDefinition { Enabled = true } }
        };
        (await manager.IsEnabledAsync("Reloadable")).ShouldBeTrue();
    }

    [Fact(DisplayName = "RedisFeatureStore caches reads and removes cache entry on delete")]
    public async Task RedisFeatureStore_CachesAndInvalidates()
    {
        var db = Substitute.For<IDatabase>();
        var mux = Substitute.For<IConnectionMultiplexer>();
        mux.GetDatabase(Arg.Any<int>(), Arg.Any<object>()).Returns(db);
        db.HashGetAsync(Arg.Any<RedisKey>(), Arg.Any<RedisValue>(), Arg.Any<CommandFlags>())
            .Returns((RedisValue)"True");

        var store = new KyrolusRedisFeatureStore(mux, new KyrolusRedisFeatureStoreOptions
        {
            CacheDuration = TimeSpan.FromMinutes(1)
        });

        (await store.GetFeatureStateAsync("FlagA")).ShouldBe(true);
        (await store.GetFeatureStateAsync("FlagA")).ShouldBe(true);
        await db.Received(1).HashGetAsync(Arg.Any<RedisKey>(), "flaga", Arg.Any<CommandFlags>());

        await store.RemoveFeatureStateAsync("FlagA");
        await db.Received(1).HashDeleteAsync(Arg.Any<RedisKey>(), "flaga", Arg.Any<CommandFlags>());

        db.HashGetAsync(Arg.Any<RedisKey>(), Arg.Any<RedisValue>(), Arg.Any<CommandFlags>())
            .Returns((RedisValue)RedisValue.Null);
        (await store.GetFeatureStateAsync("FlagA")).ShouldBeNull();
        await db.Received(2).HashGetAsync(Arg.Any<RedisKey>(), "flaga", Arg.Any<CommandFlags>());
    }
}
