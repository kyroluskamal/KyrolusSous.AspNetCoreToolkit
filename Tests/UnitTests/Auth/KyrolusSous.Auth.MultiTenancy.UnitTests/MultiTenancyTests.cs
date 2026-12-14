using System.Security.Claims;
using KyrolusSous.Auth.MultiTenancy;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace KyrolusSous.Auth.MultiTenancy.UnitTests;

public class MultiTenancyTests
{
    [Fact(DisplayName = "Header Resolver Extracts Tenant Id")]
    public async Task HeaderResolver_ExtractsTenantId()
    {
        var resolver = new KyrolusHeaderTenantResolver();
        var context = new DefaultHttpContext();
        context.Request.Headers["X-Tenant-Id"] = "tenant-apple";

        var tenantId = await resolver.ResolveTenantIdAsync(context);

        tenantId.ShouldBe("tenant-apple");
    }

    [Fact(DisplayName = "Claim Resolver Extracts Tenant Claim")]
    public async Task ClaimResolver_ExtractsTenantClaim()
    {
        var resolver = new KyrolusClaimTenantResolver();
        var context = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([
                new Claim("tenant_id", "tenant-microsoft")
            ], "TestAuth"))
        };

        var tenantId = await resolver.ResolveTenantIdAsync(context);

        tenantId.ShouldBe("tenant-microsoft");
    }

    [Fact(DisplayName = "Claim Resolver Rejects Non Ascii Tenant Claim")]
    public async Task ClaimResolver_RejectsNonAsciiTenantClaim()
    {
        var resolver = new KyrolusClaimTenantResolver();
        var context = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([
                new Claim("tenant_id", "\u0430cme-corp")
            ], "TestAuth"))
        };

        var tenantId = await resolver.ResolveTenantIdAsync(context);
        tenantId.ShouldBeNull();
    }

    [Fact(DisplayName = "Subdomain Resolver Extracts Subdomain")]
    public async Task SubdomainResolver_ExtractsSubdomain()
    {
        var resolver = new KyrolusSubdomainTenantResolver();
        var context = new DefaultHttpContext();
        context.Request.Host = new HostString("acme.api.example.com");

        var tenantId = await resolver.ResolveTenantIdAsync(context);

        tenantId.ShouldBe("acme");
    }

    [Fact(DisplayName = "Composite Resolver Resolves In Order")]
    public async Task CompositeResolver_ResolvesInOrder()
    {
        var composite = new KyrolusCompositeTenantResolver([
            new KyrolusHeaderTenantResolver(),
            new KyrolusSubdomainTenantResolver()
        ]);

        var context = new DefaultHttpContext();
        context.Request.Host = new HostString("subdomain-tenant.api.com");
        context.Request.Headers["X-Tenant-Id"] = "header-tenant";

        // Header has priority because it is first
        var tenantId = await composite.ResolveTenantIdAsync(context);
        tenantId.ShouldBe("header-tenant");
    }

    [Fact(DisplayName = "Di Registration Add Kyrolus Multi Tenancy Registers Services")]
    public void DiRegistration_AddKyrolusMultiTenancy_RegistersServices()
    {
        var services = new ServiceCollection();
        services.AddKyrolusMultiTenancy();

        var provider = services.BuildServiceProvider();

        provider.GetService<IKyrolusTenantContext>().ShouldNotBeNull();
        provider.GetService<IKyrolusTenantResolver>().ShouldNotBeNull();
    }

    [Fact(DisplayName = "Subdomain Resolver Ignores Port And Ip Addresses")]
    public async Task SubdomainResolver_IgnoresPortAndIpAddresses()
    {
        var resolver = new KyrolusSubdomainTenantResolver();

        // 1. IP address should return null
        var ipContext = new DefaultHttpContext();
        ipContext.Request.Host = new HostString("192.168.1.1:5000");
        var ipTenant = await resolver.ResolveTenantIdAsync(ipContext);
        ipTenant.ShouldBeNull();

        // 2. Subdomain with port should strip port and return tenant
        var portContext = new DefaultHttpContext();
        portContext.Request.Host = new HostString("tenant-corp.api.example.com:8443");
        var portTenant = await resolver.ResolveTenantIdAsync(portContext);
        portTenant.ShouldBe("tenant-corp");
    }

    [Fact(DisplayName = "Header Resolver Rejects Invalid Tenant Characters")]
    public async Task HeaderResolver_RejectsInvalidTenantCharacters()
    {
        var resolver = new KyrolusHeaderTenantResolver();

        // Path traversal / CRLF attack in header
        var context = new DefaultHttpContext();
        context.Request.Headers["X-Tenant-Id"] = "../../../etc/passwd\r\n";

        var tenantId = await resolver.ResolveTenantIdAsync(context);
        tenantId.ShouldBeNull();
    }

    [Fact(DisplayName = "Tenant Endpoint Filter Forbids User Without Tenant Claim")]
    public async Task TenantEndpointFilter_ForbidsUserWithoutTenantClaim()
    {
        var filter = new KyrolusTenantEndpointFilter();

        var services = new ServiceCollection();
        var tenantContext = new KyrolusTenantContext { TenantId = "tenant-xyz" };
        services.AddSingleton<IKyrolusTenantContext>(tenantContext);
        var provider = services.BuildServiceProvider();

        var httpContext = new DefaultHttpContext
        {
            RequestServices = provider,
            // Authenticated user with NO tenant claim
            User = new ClaimsPrincipal(new ClaimsIdentity([
                new Claim(ClaimTypes.NameIdentifier, "user-no-tenant")
            ], "TestScheme"))
        };

        var filterContext = new TestEndpointFilterInvocationContext(httpContext);

        var result = await filter.InvokeAsync(filterContext, _ => ValueTask.FromResult<object?>("OK"));

        // Should return Forbid!
        result.ShouldBeOfType<Microsoft.AspNetCore.Http.HttpResults.ForbidHttpResult>();
    }

    [Fact(DisplayName = "Composite Resolver Propagates Exceptions Fail Closed")]
    public async Task CompositeResolver_PropagatesExceptions_FailClosed()
    {
        var throwingResolver = new ThrowingTenantResolver();
        var fallbackResolver = new KyrolusHeaderTenantResolver();

        var composite = new KyrolusCompositeTenantResolver([throwingResolver, fallbackResolver]);

        var context = new DefaultHttpContext();
        context.Request.Headers["X-Tenant-Id"] = "tenant-fallback";

        await Should.ThrowAsync<InvalidOperationException>(async () =>
            await composite.ResolveTenantIdAsync(context));
    }

    [Theory(DisplayName = "Header Resolver Rejects Non Ascii And Homoglyph Tenant Ids")]
    [InlineData("\u0430cme")]
    [InlineData("t\u00e9nant")]
    [InlineData("tenant id")]
    [InlineData("tenant$id")]
    public async Task HeaderResolver_RejectsNonAsciiAndHomoglyphTenantIds(string invalidTenantId)
    {
        var resolver = new KyrolusHeaderTenantResolver();
        var context = new DefaultHttpContext();
        context.Request.Headers["X-Tenant-Id"] = invalidTenantId;

        var result = await resolver.ResolveTenantIdAsync(context);
        result.ShouldBeNull();
    }

    [Fact(DisplayName = "Header Resolver Falls Back To Default Header When Null Or Whitespace")]
    public async Task HeaderResolver_FallsBackToDefaultHeader_WhenNullOrWhitespace()
    {
        var resolver = new KyrolusHeaderTenantResolver("   ");
        var context = new DefaultHttpContext();
        context.Request.Headers["X-Tenant-Id"] = "tenant-safe";

        var result = await resolver.ResolveTenantIdAsync(context);
        result.ShouldBe("tenant-safe");
    }

    [Fact(DisplayName = "Subdomain Resolver Rejects Non Ascii Subdomain")]
    public async Task SubdomainResolver_RejectsNonAsciiSubdomain()
    {
        var resolver = new KyrolusSubdomainTenantResolver();
        var context = new DefaultHttpContext();
        context.Request.Host = new HostString("\u0430cme.api.example.com");

        var result = await resolver.ResolveTenantIdAsync(context);
        result.ShouldBeNull();
    }

    [Fact(DisplayName = "DI Registration With Default Options Prioritizes Claim Over Subdomain And Blocks Header Spoofing")]
    public async Task DiRegistration_WithDefaultOptions_PrioritizesClaim_AndBlocksHeaderSpoofing()
    {
        var services = new ServiceCollection();
        services.AddKyrolusMultiTenancy(); // Default options: AllowHeaderResolution = false
        var sp = services.BuildServiceProvider();

        var resolver = sp.GetRequiredService<IKyrolusTenantResolver>();

        // Context has: Authenticated Claim + Subdomain + Forged Header
        var context = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([
                new Claim("tenant_id", "claim-authoritative-tenant")
            ], "Bearer"))
        };
        context.Request.Host = new HostString("subdomain-tenant.example.com");
        context.Request.Headers["X-Tenant-Id"] = "forged-header-tenant";

        var resolvedTenant = await resolver.ResolveTenantIdAsync(context);

        // Claim MUST win, forged header must be ignored!
        resolvedTenant.ShouldBe("claim-authoritative-tenant");
    }

    [Fact(DisplayName = "DI Registration With AllowHeaderResolution Enables Header Resolver When No Claim Or Subdomain")]
    public async Task DiRegistration_WithAllowHeaderResolution_EnablesHeaderResolver()
    {
        var services = new ServiceCollection();
        services.AddKyrolusMultiTenancy(options =>
        {
            options.AllowHeaderResolution = true;
            options.HeaderName = "X-Custom-Tenant";
        });
        var sp = services.BuildServiceProvider();

        var resolver = sp.GetRequiredService<IKyrolusTenantResolver>();

        var context = new DefaultHttpContext();
        context.Request.Host = new HostString("localhost");
        context.Request.Headers["X-Custom-Tenant"] = "trusted-s2s-tenant";

        var resolvedTenant = await resolver.ResolveTenantIdAsync(context);
        resolvedTenant.ShouldBe("trusted-s2s-tenant");
    }

    [Theory(DisplayName = "Subdomain Resolver Safely Filters Reserved Subdomains")]
    [InlineData("api.example.com", null)]
    [InlineData("admin.example.com", null)]
    [InlineData("staging.example.com", null)]
    [InlineData("tenant-beta.example.com", "tenant-beta")]
    public async Task SubdomainResolver_SafelyFilters_ReservedSubdomains(string host, string? expected)
    {
        var resolver = new KyrolusSubdomainTenantResolver();
        var context = new DefaultHttpContext();
        context.Request.Host = new HostString(host);

        var result = await resolver.ResolveTenantIdAsync(context);
        result.ShouldBe(expected);
    }

    [Theory(DisplayName = "Tenant Resolvers Reject Dot Path Traversal Segments")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("a..b")]
    [InlineData(".hidden")]
    [InlineData("trailing.")]
    public async Task TenantResolvers_RejectDotPathTraversalSegments(string badTenant)
    {
        var headerResolver = new KyrolusHeaderTenantResolver();
        var context = new DefaultHttpContext();
        context.Request.Headers["X-Tenant-Id"] = badTenant;

        (await headerResolver.ResolveTenantIdAsync(context)).ShouldBeNull();

        var claimResolver = new KyrolusClaimTenantResolver();
        context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tenant_id", badTenant)], "Bearer"));
        (await claimResolver.ResolveTenantIdAsync(context)).ShouldBeNull();
    }

    [Fact(DisplayName = "DI Registration Disables Subdomain Resolution By Default")]
    public async Task DiRegistration_DisablesSubdomainResolutionByDefault()
    {
        var services = new ServiceCollection();
        services.AddKyrolusMultiTenancy();
        var sp = services.BuildServiceProvider();
        var resolver = sp.GetRequiredService<IKyrolusTenantResolver>();

        var context = new DefaultHttpContext();
        context.Request.Host = new HostString("spoofed.example.com");

        (await resolver.ResolveTenantIdAsync(context)).ShouldBeNull();
    }

    [Fact(DisplayName = "Tenant Endpoint Filter Returns Unauthorized For Anonymous Caller")]
    public async Task TenantEndpointFilter_ReturnsUnauthorized_ForAnonymousCaller()
    {
        var filter = new KyrolusTenantEndpointFilter();
        var services = new ServiceCollection();
        services.AddSingleton<IKyrolusTenantContext>(new KyrolusTenantContext { TenantId = "tenant-a" });
        var provider = services.BuildServiceProvider();

        var httpContext = new DefaultHttpContext { RequestServices = provider };
        var filterContext = new TestEndpointFilterInvocationContext(httpContext);

        var result = await filter.InvokeAsync(filterContext, _ => ValueTask.FromResult<object?>("OK"));
        result.ShouldBeOfType<Microsoft.AspNetCore.Http.HttpResults.UnauthorizedHttpResult>();
    }

    private sealed class ThrowingTenantResolver : IKyrolusTenantResolver
    {
        public ValueTask<string?> ResolveTenantIdAsync(HttpContext httpContext)
        {
            throw new InvalidOperationException("External tenant resolution service failed.");
        }
    }

    private sealed class TestEndpointFilterInvocationContext : EndpointFilterInvocationContext
    {
        public TestEndpointFilterInvocationContext(HttpContext httpContext)
        {
            HttpContext = httpContext;
        }

        public override HttpContext HttpContext { get; }
        public override IList<object?> Arguments => [];
        public override T GetArgument<T>(int index) => default!;
    }
}
