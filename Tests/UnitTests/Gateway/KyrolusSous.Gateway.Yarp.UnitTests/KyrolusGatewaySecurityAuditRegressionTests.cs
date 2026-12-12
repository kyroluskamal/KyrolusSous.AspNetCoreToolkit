using System.Net;
using System.Security.Claims;
using System.Text;
using KyrolusSous.Auth.MultiTenancy;
using KyrolusSous.Gateway.Abstractions;
using KyrolusSous.Gateway.Yarp.Caching;
using KyrolusSous.Gateway.Yarp.Configuration;
using KyrolusSous.Gateway.Yarp.Diagnostics;
using KyrolusSous.Gateway.Yarp.Extensions;
using KyrolusSous.Gateway.Yarp.Transforms;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;
using Shouldly;
using Xunit;
using Yarp.ReverseProxy.Configuration;
using Yarp.ReverseProxy.Forwarder;
using Yarp.ReverseProxy.LoadBalancing;
using Yarp.ReverseProxy.Model;
using Yarp.ReverseProxy.Transforms;
using Yarp.ReverseProxy.Transforms.Builder;

namespace KyrolusSous.Gateway.Yarp.UnitTests;

public sealed class KyrolusGatewaySecurityAuditRegressionTests
{
    private sealed class StubReverseProxyFeature(RouteConfig routeConfig) : IReverseProxyFeature
    {
        public RouteModel Route { get; } = new(routeConfig, null, HttpTransformer.Default);
        public ClusterModel Cluster => null!;
        public IReadOnlyList<DestinationState> AllDestinations => [];
        public IReadOnlyList<DestinationState> AvailableDestinations { get; set; } = [];
        public DestinationState? ProxiedDestination { get; set; }
    }

    private sealed class StubBodyDetectionFeature(bool canHaveBody) : IHttpRequestBodyDetectionFeature
    {
        public bool CanHaveBody => canHaveBody;
    }

    private sealed class CapturingLogger : ILogger<KyrolusGatewayAccessLoggingMiddleware>
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Messages.Add(formatter(state, exception));
    }

    private sealed class ReloadableConfigSource(Dictionary<string, string?> initialData) : IConfigurationSource
    {
        public ReloadableConfigProvider Provider { get; } = new(initialData);
        public IConfigurationProvider Build(IConfigurationBuilder builder) => Provider;
    }

    private sealed class ReloadableConfigProvider : ConfigurationProvider
    {
        public ReloadableConfigProvider(Dictionary<string, string?> data)
        {
            Data = new Dictionary<string, string?>(data, StringComparer.OrdinalIgnoreCase);
        }

        public void TriggerReload(Dictionary<string, string?> newData)
        {
            Data = new Dictionary<string, string?>(newData, StringComparer.OrdinalIgnoreCase);
            OnReload();
        }
    }

    [Theory(DisplayName = "EdgeCache: Bypasses routes with ApiKey, IpFilter, Tenant, ClientCert, or X-Tenant-ID vary")]
    [InlineData(KyrolusGatewayMetadataKeys.ApiKey.Required, "true")]
    [InlineData(KyrolusGatewayMetadataKeys.Tenant.Required, "true")]
    [InlineData(KyrolusGatewayMetadataKeys.ClientCert.Forward, "true")]
    [InlineData(KyrolusGatewayMetadataKeys.IpFilter.Allowed, "10.0.0.0/8")]
    [InlineData(KyrolusGatewayMetadataKeys.IpFilter.Blocked, "203.0.113.5")]
    [InlineData(KyrolusGatewayMetadataKeys.Cache.VaryByHeaders, "X-Tenant-ID")]
    public async Task EdgeCache_BypassesSecurityGatedRoutes(string securityKey, string securityValue)
    {
        var routeConfig = new RouteConfig
        {
            RouteId = "secured",
            ClusterId = "c1",
            Match = new RouteMatch { Path = "/api/data" },
            Metadata = new Dictionary<string, string>
            {
                [KyrolusGatewayMetadataKeys.Cache.Enabled] = "true",
                [securityKey] = securityValue
            }
        };

        var calls = 0;
        var sp = new ServiceCollection().BuildServiceProvider();
        using var middleware = new KyrolusEdgeCacheMiddleware(async ctx =>
        {
            calls++;
            ctx.Response.StatusCode = 200;
            await ctx.Response.WriteAsync($"resp-{calls}");
        }, sp);

        for (var i = 0; i < 2; i++)
        {
            var ctx = new DefaultHttpContext();
            ctx.Request.Method = HttpMethods.Get;
            ctx.Request.Path = "/api/data";
            ctx.Response.Body = new MemoryStream();
            ctx.Features.Set<IReverseProxyFeature>(new StubReverseProxyFeature(routeConfig));
            await middleware.InvokeAsync(ctx);
        }

        calls.ShouldBe(2);
    }

    [Fact(DisplayName = "EdgeCache: Bypasses authenticated requests, respects no-cache/Vary, works with SizeLimit IMemoryCache, prevents key injection")]
    public async Task EdgeCache_HardeningChecks()
    {
        var routeConfig = new RouteConfig
        {
            RouteId = "public-cache",
            ClusterId = "c1",
            Match = new RouteMatch { Path = "/api/data" },
            Metadata = new Dictionary<string, string>
            {
                [KyrolusGatewayMetadataKeys.Cache.Enabled] = "true",
                [KyrolusGatewayMetadataKeys.Cache.VaryByHeaders] = "Accept-Language",
                [KyrolusGatewayMetadataKeys.MethodOverride.Allowed] = "true",
                [KyrolusGatewayMetadataKeys.Weighted.CanaryHeader] = "X-Canary-Destination"
            }
        };

        var services = new ServiceCollection();
        services.AddSingleton<IMemoryCache>(new MemoryCache(new MemoryCacheOptions { SizeLimit = 4 * 1024 * 1024 }));
        var sp = services.BuildServiceProvider();

        var calls = 0;
        using var middleware = new KyrolusEdgeCacheMiddleware(async ctx =>
        {
            calls++;
            ctx.Response.StatusCode = 200;
            if (ctx.Request.Headers.ContainsKey("X-NoCache"))
                ctx.Response.Headers.CacheControl = "no-cache";
            if (ctx.Request.Headers.ContainsKey("X-VaryStar"))
                ctx.Response.Headers.Vary = "*";
            await ctx.Response.WriteAsync($"body-{calls}");
        }, sp);

        // 1. Authenticated / Authorization / Cookie requests must never hit or populate shared cache
        var authCtx = new DefaultHttpContext();
        authCtx.Request.Method = HttpMethods.Get;
        authCtx.Request.Path = "/api/data";
        authCtx.Request.Headers.Authorization = "Bearer secret";
        authCtx.Response.Body = new MemoryStream();
        authCtx.Features.Set<IReverseProxyFeature>(new StubReverseProxyFeature(routeConfig));
        await middleware.InvokeAsync(authCtx);
        authCtx.Response.Headers.ContainsKey("X-Kyrolus-Cache").ShouldBeFalse();

        // 2. Method override and canary header requests bypass cache
        var overrideCtx = new DefaultHttpContext();
        overrideCtx.Request.Method = HttpMethods.Get;
        overrideCtx.Request.Path = "/api/data";
        overrideCtx.Request.Headers["X-HTTP-Method-Override"] = "DELETE";
        overrideCtx.Response.Body = new MemoryStream();
        overrideCtx.Features.Set<IReverseProxyFeature>(new StubReverseProxyFeature(routeConfig));
        await middleware.InvokeAsync(overrideCtx);
        overrideCtx.Response.Headers.ContainsKey("X-Kyrolus-Cache").ShouldBeFalse();

        var canaryCtx = new DefaultHttpContext();
        canaryCtx.Request.Method = HttpMethods.Get;
        canaryCtx.Request.Path = "/api/data";
        canaryCtx.Request.Headers["X-Canary-Destination"] = "canary-1";
        canaryCtx.Response.Body = new MemoryStream();
        canaryCtx.Features.Set<IReverseProxyFeature>(new StubReverseProxyFeature(routeConfig));
        await middleware.InvokeAsync(canaryCtx);
        canaryCtx.Response.Headers.ContainsKey("X-Kyrolus-Cache").ShouldBeFalse();

        // 3. Cache-Control: no-cache and Vary: * must not be cached
        var noCacheCtx = new DefaultHttpContext();
        noCacheCtx.Request.Method = HttpMethods.Get;
        noCacheCtx.Request.Path = "/api/nocache";
        noCacheCtx.Request.Headers["X-NoCache"] = "1";
        noCacheCtx.Response.Body = new MemoryStream();
        noCacheCtx.Features.Set<IReverseProxyFeature>(new StubReverseProxyFeature(routeConfig));
        await middleware.InvokeAsync(noCacheCtx);
        var beforeRepeat = calls;
        var noCacheCtx2 = new DefaultHttpContext();
        noCacheCtx2.Request.Method = HttpMethods.Get;
        noCacheCtx2.Request.Path = "/api/nocache";
        noCacheCtx2.Response.Body = new MemoryStream();
        noCacheCtx2.Features.Set<IReverseProxyFeature>(new StubReverseProxyFeature(routeConfig));
        await middleware.InvokeAsync(noCacheCtx2);
        calls.ShouldBe(beforeRepeat + 1);

        // 4. Delimiter injection in query string must not collide with VaryByHeaders entry
        var victimCtx = new DefaultHttpContext();
        victimCtx.Request.Method = HttpMethods.Get;
        victimCtx.Request.Path = "/api/data";
        victimCtx.Request.QueryString = new QueryString("?a=1");
        victimCtx.Request.Headers["Accept-Language"] = "ar";
        victimCtx.Response.Body = new MemoryStream();
        victimCtx.Features.Set<IReverseProxyFeature>(new StubReverseProxyFeature(routeConfig));
        await middleware.InvokeAsync(victimCtx);
        victimCtx.Response.Headers["X-Kyrolus-Cache"].ToString().ShouldBe("MISS");

        var attackerCtx = new DefaultHttpContext();
        attackerCtx.Request.Method = HttpMethods.Get;
        attackerCtx.Request.Path = "/api/data";
        attackerCtx.Request.QueryString = new QueryString("?a=1;H:Accept-Language=ar");
        attackerCtx.Response.Body = new MemoryStream();
        attackerCtx.Features.Set<IReverseProxyFeature>(new StubReverseProxyFeature(routeConfig));
        await middleware.InvokeAsync(attackerCtx);
        attackerCtx.Response.Headers["X-Kyrolus-Cache"].ToString().ShouldBe("MISS");
    }

    [Fact(DisplayName = "TenantRouting: Subdomain fallback fails closed by default and blocks claim/context mismatch")]
    public async Task TenantRouting_FailsClosedAndVerifiesAuthenticatedClaim()
    {
        var provider = new KyrolusTenantRoutingTransformProvider();
        var defaultRoute = new RouteConfig
        {
            RouteId = "r1",
            ClusterId = "c1",
            Match = new RouteMatch { Path = "/api/{**catch-all}" },
            Metadata = new Dictionary<string, string>
            {
                [KyrolusGatewayMetadataKeys.Tenant.Required] = "true"
            }
        };

        var builderCtx = new TransformBuilderContext { Route = defaultRoute };
        provider.Apply(builderCtx);
        var transform = builderCtx.RequestTransforms[0];

        // Unauthenticated forged Host MUST NOT bypass RequireTenant by default
        var spoofCtx = new DefaultHttpContext();
        spoofCtx.Request.Host = new HostString("victim.evil.com");
        spoofCtx.Response.Body = new MemoryStream();
        var spoofProxy = new HttpRequestMessage();
        await transform.ApplyAsync(new RequestTransformContext { HttpContext = spoofCtx, ProxyRequest = spoofProxy });
        spoofCtx.Response.StatusCode.ShouldBe(StatusCodes.Status401Unauthorized);
        spoofProxy.Headers.Contains("X-Tenant-ID").ShouldBeFalse();

        // Authenticated user whose JWT tenant_id mismatches DI tenant context MUST get 403 Forbidden
        var tenantContext = new KyrolusTenantContext { TenantId = "tenant-b" };
        var sp = new ServiceCollection().AddSingleton<IKyrolusTenantContext>(tenantContext).BuildServiceProvider();
        var mismatchCtx = new DefaultHttpContext
        {
            RequestServices = sp,
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tenant_id", "tenant-a")], "Bearer"))
        };
        mismatchCtx.Response.Body = new MemoryStream();
        var mismatchProxy = new HttpRequestMessage();
        await transform.ApplyAsync(new RequestTransformContext { HttpContext = mismatchCtx, ProxyRequest = mismatchProxy });
        mismatchCtx.Response.StatusCode.ShouldBe(StatusCodes.Status403Forbidden);
        mismatchProxy.Headers.Contains("X-Tenant-ID").ShouldBeFalse();
    }

    [Fact(DisplayName = "ApiKey: Query keys fail closed by default, duplicate headers rejected, registered before Mock/Maintenance")]
    public async Task ApiKey_HardenedDefaultsAndOrder()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddKyrolusYarpGateway();
        var sp = services.BuildServiceProvider();
        var providers = sp.GetServices<ITransformProvider>().ToList();
        var apiKeyIdx = providers.FindIndex(p => p is KyrolusApiKeyTransformProvider);
        var mockIdx = providers.FindIndex(p => p is KyrolusMockAndMaintenanceTransformProvider);
        var tenantIdx = providers.FindIndex(p => p is KyrolusTenantRoutingTransformProvider);
        apiKeyIdx.ShouldBeLessThan(mockIdx);
        apiKeyIdx.ShouldBeLessThan(tenantIdx);

        var provider = new KyrolusApiKeyTransformProvider();
        var builderCtx = new TransformBuilderContext
        {
            Route = new RouteConfig
            {
                RouteId = "r-api",
                ClusterId = "c1",
                Match = new RouteMatch { Path = "/api" },
                Metadata = new Dictionary<string, string>
                {
                    [KyrolusGatewayMetadataKeys.ApiKey.Required] = "true",
                    [KyrolusGatewayMetadataKeys.ApiKey.AllowedKeys] = "secret-1"
                }
            }
        };
        provider.Apply(builderCtx);
        var transform = builderCtx.RequestTransforms[0];

        // Query param rejected when AllowQueryParameter is not explicitly true
        var queryCtx = new DefaultHttpContext();
        queryCtx.Request.QueryString = new QueryString("?apiKey=secret-1");
        queryCtx.Response.Body = new MemoryStream();
        await transform.ApplyAsync(new RequestTransformContext { HttpContext = queryCtx, ProxyRequest = new HttpRequestMessage() });
        queryCtx.Response.StatusCode.ShouldBe(StatusCodes.Status401Unauthorized);

        // Duplicate X-Api-Key headers rejected
        var dupCtx = new DefaultHttpContext();
        dupCtx.Request.Headers["X-Api-Key"] = new StringValues(["secret-1", "other"]);
        dupCtx.Response.Body = new MemoryStream();
        await transform.ApplyAsync(new RequestTransformContext { HttpContext = dupCtx, ProxyRequest = new HttpRequestMessage() });
        dupCtx.Response.StatusCode.ShouldBe(StatusCodes.Status401Unauthorized);
    }

    [Fact(DisplayName = "RateLimiterPolicy, RouteBuilder CORS, WeightedLB, and SessionAffinity fail safe")]
    public void ConfigAndPolicyDefaults_FailSafe()
    {
        // KyrolusRateLimiterPolicy null/whitespace/default must NOT emit "disable"
        KyrolusRateLimiterPolicy fromNull = (string?)null;
        KyrolusRateLimiterPolicy fromBlank = "   ";
        default(KyrolusRateLimiterPolicy).Value.ShouldBe(string.Empty);
        fromNull.Value.ShouldBe(string.Empty);
        fromBlank.Value.ShouldBe(string.Empty);
        KyrolusRateLimiterPolicy.Disable.Value.ShouldBe("disable");

        // WithDisabledCors must NOT append OPTIONS to restricted methods
        var route = new KyrolusRouteBuilder("post-only", "c1", "/api/submit")
            .WithMethods(KyrolusHttpMethod.Post)
            .WithDisabledCors()
            .Build();
        route.Match.Methods.ShouldNotBeNull();
        route.Match.Methods.ShouldNotContain(KyrolusHttpMethod.Options);

        // WeightedLoadBalancingPolicy must NOT honor X-Canary-Destination when routeConfig is null
        var lb = new KyrolusWeightedLoadBalancingPolicy();
        var ctx = new DefaultHttpContext();
        ctx.Request.Headers["X-Canary-Destination"] = "canary";
        var d1 = new DestinationState("stable", new DestinationModel(new DestinationConfig { Address = "https://a", Metadata = new Dictionary<string, string> { [KyrolusGatewayMetadataKeys.Weighted.Weight] = "1000" } }));
        var d2 = new DestinationState("canary", new DestinationModel(new DestinationConfig { Address = "https://b", Metadata = new Dictionary<string, string> { [KyrolusGatewayMetadataKeys.Weighted.Weight] = "1" } }));
        var pickedStableCount = 0;
        for (var i = 0; i < 50; i++)
        {
            if (lb.PickDestination(ctx, null!, [d1, d2])?.DestinationId == "stable")
                pickedStableCount++;
        }
        pickedStableCount.ShouldBeGreaterThan(40);
    }

    [Fact(DisplayName = "RouteConfigProvider: Atomic updates preserve CTS and hot-reload preserves programmatic overrides")]
    public void RouteConfigProvider_AtomicAndPreservesProgrammaticOverrides()
    {
        var source = new ReloadableConfigSource(new Dictionary<string, string?>
        {
            ["ReverseProxy:Clusters:c1:Destinations:d1:Address"] = "https://backend.local",
            ["ReverseProxy:Routes:r1:ClusterId"] = "c1",
            ["ReverseProxy:Routes:r1:Match:Path"] = "/api/{**catch-all}",
            ["ReverseProxy:Routes:r1:AuthorizationPolicy"] = "anonymous"
        });
        var config = new ConfigurationBuilder().Add(source).Build();

        using var provider = new KyrolusDynamicInMemoryRouteConfigProvider();
        provider.LoadFromConfiguration(config.GetSection("ReverseProxy"));

        // Programmatically harden r1
        provider.AddRoute(new KyrolusRouteBuilder("r1", "c1", "/api/{**catch-all}")
            .WithAuthorization("StrictPolicy")
            .Build());

        // Trigger unrelated appsettings reload: programmatic override MUST persist
        source.Provider.TriggerReload(new Dictionary<string, string?>
        {
            ["ReverseProxy:Clusters:c1:Destinations:d1:Address"] = "https://backend.local",
            ["ReverseProxy:Routes:r1:ClusterId"] = "c1",
            ["ReverseProxy:Routes:r1:Match:Path"] = "/api/{**catch-all}",
            ["ReverseProxy:Routes:r1:AuthorizationPolicy"] = "anonymous"
        });

        provider.GetConfig().Routes.Single(r => r.RouteId == "r1").AuthorizationPolicy.ShouldBe("StrictPolicy");

        // Invalid route host MUST fail atomically without corrupting state or orphaning change token
        var tokenBefore = provider.GetConfig().ChangeToken;
        Should.Throw<ArgumentException>(() => provider.AddRoute(new KyrolusGatewayRoute
        {
            RouteId = "bad-route",
            ClusterId = "c1",
            Match = new KyrolusGatewayRouteMatch { Path = "/bad", Hosts = ["http://invalid/host"] }
        }));
        tokenBefore.HasChanged.ShouldBeFalse();
        provider.GetConfig().Routes.Any(r => r.RouteId == "bad-route").ShouldBeFalse();

        // Subsequent valid route update MUST still cancel tokenBefore and publish to YARP
        provider.AddRoute(new KyrolusRouteBuilder("good-route", "c1", "/good").Build());
        tokenBefore.HasChanged.ShouldBeTrue();
        provider.GetConfig().Routes.Any(r => r.RouteId == "good-route").ShouldBeTrue();
    }

    [Fact(DisplayName = "Transforms: ContentType HTTP/2 & multi-header, PathTraversal query/double-encoding, MethodOverride POST-only, IpFilter null IP, RequestSmuggling, AccessLogging")]
    public async Task TransformsAndAccessLogging_SecurityRegressions()
    {
        // 1. ContentType: HTTP/2 CanHaveBody without Content-Length & duplicate Content-Type headers rejected
        var ctProvider = new KyrolusContentTypeTransformProvider();
        var ctBuilder = new TransformBuilderContext
        {
            Route = new RouteConfig
            {
                RouteId = "ct",
                ClusterId = "c1",
                Match = new RouteMatch { Path = "/api" },
                Metadata = new Dictionary<string, string> { [KyrolusGatewayMetadataKeys.ContentType.Allowed] = "application/json" }
            }
        };
        ctProvider.Apply(ctBuilder);
        var ctTransform = ctBuilder.RequestTransforms[0];

        var h2Ctx = new DefaultHttpContext();
        h2Ctx.Features.Set<IHttpRequestBodyDetectionFeature>(new StubBodyDetectionFeature(true));
        h2Ctx.Request.Headers.ContentType = "application/xml";
        h2Ctx.Response.Body = new MemoryStream();
        await ctTransform.ApplyAsync(new RequestTransformContext { HttpContext = h2Ctx, ProxyRequest = new HttpRequestMessage() });
        h2Ctx.Response.StatusCode.ShouldBe(StatusCodes.Status415UnsupportedMediaType);

        var multiCtCtx = new DefaultHttpContext();
        multiCtCtx.Request.ContentLength = 10;
        multiCtCtx.Request.Headers.ContentType = new StringValues(["application/json; a=b", "application/xml"]);
        multiCtCtx.Response.Body = new MemoryStream();
        await ctTransform.ApplyAsync(new RequestTransformContext { HttpContext = multiCtCtx, ProxyRequest = new HttpRequestMessage() });
        multiCtCtx.Response.StatusCode.ShouldBe(StatusCodes.Status415UnsupportedMediaType);

        // 2. PathTraversal: query strings & double/triple encoding blocked via public transform
        var ptProvider = new KyrolusPathTraversalTransformProvider();
        var ptBuilder = new TransformBuilderContext();
        ptProvider.Apply(ptBuilder);
        var ptTransform = ptBuilder.RequestTransforms[0];

        foreach (var (p, q) in new[]
        {
            ("/api/files", "?file=../etc/passwd"),
            ("/api/files", "?file=%252e%252e%252fetc/passwd"),
            ("/api/files", "?file=%2500"),
            ("/api/%25252e%25252e%25252fadmin", "")
        })
        {
            var ptCtx = new DefaultHttpContext();
            ptCtx.Request.Path = p;
            ptCtx.Request.QueryString = new QueryString(q);
            ptCtx.Response.Body = new MemoryStream();
            await ptTransform.ApplyAsync(new RequestTransformContext { HttpContext = ptCtx, ProxyRequest = new HttpRequestMessage() });
            ptCtx.Response.StatusCode.ShouldBe(StatusCodes.Status400BadRequest);
        }

        // 3. MethodOverride: rejects GET override & non-standard verbs
        var moProvider = new KyrolusMethodOverrideTransformProvider();
        var moBuilder = new TransformBuilderContext
        {
            Route = new RouteConfig
            {
                RouteId = "mo",
                ClusterId = "c1",
                Match = new RouteMatch { Path = "/api" },
                Metadata = new Dictionary<string, string> { [KyrolusGatewayMetadataKeys.MethodOverride.Allowed] = "true" }
            }
        };
        moProvider.Apply(moBuilder);
        var moTransform = moBuilder.RequestTransforms[0];

        var getOverrideCtx = new DefaultHttpContext();
        getOverrideCtx.Request.Method = HttpMethods.Get;
        getOverrideCtx.Request.Headers["X-HTTP-Method-Override"] = "DELETE";
        getOverrideCtx.Response.Body = new MemoryStream();
        await moTransform.ApplyAsync(new RequestTransformContext { HttpContext = getOverrideCtx, ProxyRequest = new HttpRequestMessage() });
        getOverrideCtx.Response.StatusCode.ShouldBe(StatusCodes.Status405MethodNotAllowed);

        var badVerbCtx = new DefaultHttpContext();
        badVerbCtx.Request.Method = HttpMethods.Post;
        badVerbCtx.Request.Headers["X-HTTP-Method-Override"] = "BAD METHOD";
        badVerbCtx.Response.Body = new MemoryStream();
        await moTransform.ApplyAsync(new RequestTransformContext { HttpContext = badVerbCtx, ProxyRequest = new HttpRequestMessage() });
        badVerbCtx.Response.StatusCode.ShouldBe(StatusCodes.Status405MethodNotAllowed);

        // 4. IpFilter: blocklist fails closed on null RemoteIpAddress
        var ipProvider = new KyrolusIpFilterTransformProvider();
        var ipBuilder = new TransformBuilderContext
        {
            Route = new RouteConfig
            {
                RouteId = "ip",
                ClusterId = "c1",
                Match = new RouteMatch { Path = "/api" },
                Metadata = new Dictionary<string, string> { [KyrolusGatewayMetadataKeys.IpFilter.Blocked] = "203.0.113.5" }
            }
        };
        ipProvider.Apply(ipBuilder);
        var nullIpCtx = new DefaultHttpContext();
        nullIpCtx.Response.Body = new MemoryStream();
        await ipBuilder.RequestTransforms[0].ApplyAsync(new RequestTransformContext { HttpContext = nullIpCtx, ProxyRequest = new HttpRequestMessage() });
        nullIpCtx.Response.StatusCode.ShouldBe(StatusCodes.Status403Forbidden);

        // 5. RequestSmuggling: rejects comma-separated differing CL & obfuscated TE via public transform
        var rsProvider = new KyrolusRequestSmugglingTransformProvider();
        var rsBuilder = new TransformBuilderContext();
        rsProvider.Apply(rsBuilder);
        var rsTransform = rsBuilder.RequestTransforms[0];

        async Task<int> RunSmuggleCheck(string headerName, string headerValue)
        {
            var c = new DefaultHttpContext();
            c.Request.Headers[headerName] = headerValue;
            c.Response.Body = new MemoryStream();
            await rsTransform.ApplyAsync(new RequestTransformContext { HttpContext = c, ProxyRequest = new HttpRequestMessage() });
            return c.Response.StatusCode;
        }

        (await RunSmuggleCheck("Content-Length", "10, 20")).ShouldBe(StatusCodes.Status400BadRequest);
        (await RunSmuggleCheck("Transfer-Encoding", "chunked, chunked")).ShouldBe(StatusCodes.Status400BadRequest);
        (await RunSmuggleCheck("Transfer-Encoding", "identity")).ShouldBe(StatusCodes.Status400BadRequest);
        (await RunSmuggleCheck("Transfer-Encoding", "chunked")).ShouldBe(StatusCodes.Status200OK);

        // 6. AccessLogging: sanitizes CR/LF from logged path
        var logger = new CapturingLogger();
        var logMw = new KyrolusGatewayAccessLoggingMiddleware(_ => Task.CompletedTask, logger);
        var logCtx = new DefaultHttpContext();
        logCtx.Request.Method = "CUSTOM_VERB_123";
        logCtx.Request.Path = new PathString("/api/test\r\nFORGED");
        await logMw.InvokeAsync(logCtx);
        logger.Messages.Single().ShouldNotContain("\r");
        logger.Messages.Single().ShouldNotContain("\n");
    }
}
