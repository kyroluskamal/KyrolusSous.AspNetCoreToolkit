using System.Security.Claims;
using KyrolusSous.EndpointKit.Core.BaseKyrolusModule;
using KyrolusSous.EndpointKit.Core.Filters;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Shouldly;
using Xunit;

namespace KyrolusSous.EndpointKit.UnitTests;

public sealed class KyrolusEndpointSecurityFilterTests
{
    private sealed class DummyEndpointFilterInvocationContext : EndpointFilterInvocationContext
    {
        public DummyEndpointFilterInvocationContext(HttpContext httpContext)
        {
            HttpContext = httpContext;
        }

        public override HttpContext HttpContext { get; }
        public override IList<object?> Arguments => [];
        public override T GetArgument<T>(int index) => throw new NotImplementedException();
    }

    [Fact(DisplayName = "PayloadSizeEndpointFilter: Rejects payload exceeding max size with 413")]
    public async Task PayloadSizeFilter_RejectsOversizedPayload()
    {
        var filter = new KyrolusPayloadSizeEndpointFilter(1024); // 1 KB
        var httpContext = new DefaultHttpContext();
        httpContext.Request.ContentLength = 2048; // 2 KB

        var context = new DummyEndpointFilterInvocationContext(httpContext);
        var invoked = false;
        EndpointFilterDelegate next = _ =>
        {
            invoked = true;
            return ValueTask.FromResult<object?>("OK");
        };

        var result = await filter.InvokeAsync(context, next);

        invoked.ShouldBeFalse();
        result.ShouldBeOfType<ProblemHttpResult>();
        var problem = (ProblemHttpResult)result;
        problem.StatusCode.ShouldBe(StatusCodes.Status413PayloadTooLarge);
    }

    [Fact(DisplayName = "PayloadSizeEndpointFilter: Allows payload within max size")]
    public async Task PayloadSizeFilter_AllowsValidPayload()
    {
        var filter = new KyrolusPayloadSizeEndpointFilter(1024);
        var httpContext = new DefaultHttpContext();
        httpContext.Request.ContentLength = 512;

        var context = new DummyEndpointFilterInvocationContext(httpContext);
        var invoked = false;
        EndpointFilterDelegate next = _ =>
        {
            invoked = true;
            return ValueTask.FromResult<object?>("OK");
        };

        var result = await filter.InvokeAsync(context, next);

        invoked.ShouldBeTrue();
        result.ShouldBe("OK");
    }

    [Fact(DisplayName = "HeaderLimitsEndpointFilter: Rejects when header count exceeded with 431")]
    public async Task HeaderLimitsFilter_RejectsExcessiveHeaderCount()
    {
        var filter = new KyrolusHeaderLimitsEndpointFilter(maxHeaderCount: 3, maxTotalHeaderSizeBytes: 1024);
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers["H1"] = "v1";
        httpContext.Request.Headers["H2"] = "v2";
        httpContext.Request.Headers["H3"] = "v3";
        httpContext.Request.Headers["H4"] = "v4";

        var context = new DummyEndpointFilterInvocationContext(httpContext);
        var invoked = false;
        EndpointFilterDelegate next = _ =>
        {
            invoked = true;
            return ValueTask.FromResult<object?>("OK");
        };

        var result = await filter.InvokeAsync(context, next);

        invoked.ShouldBeFalse();
        result.ShouldBeOfType<ProblemHttpResult>();
        var problem = (ProblemHttpResult)result;
        problem.StatusCode.ShouldBe(StatusCodes.Status431RequestHeaderFieldsTooLarge);
    }

    [Fact(DisplayName = "HeaderLimitsEndpointFilter: Rejects when total header size exceeded with 431")]
    public async Task HeaderLimitsFilter_RejectsExcessiveHeaderSize()
    {
        var filter = new KyrolusHeaderLimitsEndpointFilter(maxHeaderCount: 10, maxTotalHeaderSizeBytes: 50);
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers["X-Large"] = new string('A', 100);

        var context = new DummyEndpointFilterInvocationContext(httpContext);
        var invoked = false;
        EndpointFilterDelegate next = _ =>
        {
            invoked = true;
            return ValueTask.FromResult<object?>("OK");
        };

        var result = await filter.InvokeAsync(context, next);

        invoked.ShouldBeFalse();
        result.ShouldBeOfType<ProblemHttpResult>();
        var problem = (ProblemHttpResult)result;
        problem.StatusCode.ShouldBe(StatusCodes.Status431RequestHeaderFieldsTooLarge);
    }

    [Fact(DisplayName = "HeaderLimitsEndpointFilter: Allows request within limits")]
    public async Task HeaderLimitsFilter_AllowsValidRequest()
    {
        var filter = new KyrolusHeaderLimitsEndpointFilter(maxHeaderCount: 10, maxTotalHeaderSizeBytes: 1024);
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers["X-Test"] = "NormalValue";

        var context = new DummyEndpointFilterInvocationContext(httpContext);
        var invoked = false;
        EndpointFilterDelegate next = _ =>
        {
            invoked = true;
            return ValueTask.FromResult<object?>("OK");
        };

        var result = await filter.InvokeAsync(context, next);

        invoked.ShouldBeTrue();
        result.ShouldBe("OK");
    }

    private sealed class InMemoryIdempotencyStore : IKyrolusIdempotencyStore
    {
        private readonly Dictionary<string, KyrolusIdempotencyEntry> entries = new(StringComparer.Ordinal);
        public Task<KyrolusIdempotencyEntry?> GetAsync(string key, CancellationToken cancellationToken = default)
            => Task.FromResult(entries.TryGetValue(key, out var entry) ? entry : null);
        public Task SetAsync(string key, KyrolusIdempotencyEntry entry, TimeSpan ttl, CancellationToken cancellationToken = default)
        {
            entries[key] = entry;
            return Task.CompletedTask;
        }
    }

    [Fact(DisplayName = "IdempotencyEndpointFilter: Isolates cached responses across tenants and users")]
    public async Task IdempotencyFilter_IsolatesCacheAcrossTenantsAndUsers()
    {
        var store = new InMemoryIdempotencyStore();
        var options = new KyrolusIdempotencyOptions(true, false, "Idempotency-Key", TimeSpan.FromMinutes(5));
        var filter = new KyrolusIdempotencyEndpointFilter(store, options);

        static DefaultHttpContext CreateContext(string tenantId, string userId)
        {
            var ctx = new DefaultHttpContext();
            ctx.Request.Method = HttpMethods.Post;
            ctx.Request.Path = "/api/orders";
            ctx.Request.Headers["Idempotency-Key"] = "shared-key-123";
            ctx.User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, userId), new Claim("tenant_id", tenantId)],
                "TestAuth"));
            return ctx;
        }

        // User A in Tenant 1 executes and populates cache
        var nextCalls = 0;
        var resA1 = await filter.InvokeAsync(new DummyEndpointFilterInvocationContext(CreateContext("tenant-1", "user-a")), _ =>
        {
            nextCalls++;
            return ValueTask.FromResult<object?>(Results.Ok("secret-for-user-a"));
        });
        nextCalls.ShouldBe(1);
        resA1.ShouldNotBeNull();

        // Same user & tenant replays from cache without re-invoking handler
        var resA2 = await filter.InvokeAsync(new DummyEndpointFilterInvocationContext(CreateContext("tenant-1", "user-a")), _ =>
        {
            nextCalls++;
            return ValueTask.FromResult<object?>(Results.Ok("should-not-run"));
        });
        nextCalls.ShouldBe(1);
        var jsonA2 = resA2.ShouldBeOfType<JsonHttpResult<object?>>();
        jsonA2.Value.ShouldBe("secret-for-user-a");

        // Different user in same tenant with same Idempotency-Key MUST NOT receive User A's response
        var resB = await filter.InvokeAsync(new DummyEndpointFilterInvocationContext(CreateContext("tenant-1", "user-b")), _ =>
        {
            nextCalls++;
            return ValueTask.FromResult<object?>(Results.Ok("response-for-user-b"));
        });
        nextCalls.ShouldBe(2);
        (resB as IValueHttpResult)?.Value.ShouldBe("response-for-user-b");

        // Same user ID in different tenant with same Idempotency-Key MUST NOT collide
        var resOtherTenant = await filter.InvokeAsync(new DummyEndpointFilterInvocationContext(CreateContext("tenant-2", "user-a")), _ =>
        {
            nextCalls++;
            return ValueTask.FromResult<object?>(Results.Ok("response-for-tenant-2"));
        });
        nextCalls.ShouldBe(3);
        (resOtherTenant as IValueHttpResult)?.Value.ShouldBe("response-for-tenant-2");
    }
}
