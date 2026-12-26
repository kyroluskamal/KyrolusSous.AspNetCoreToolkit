using KyrolusSous.FeatureManagement.Abstractions;
using KyrolusSous.FeatureManagement.Core;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Shouldly;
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
}
