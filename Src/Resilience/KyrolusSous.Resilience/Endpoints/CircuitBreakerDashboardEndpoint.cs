using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace KyrolusSous.Resilience;

public static class CircuitBreakerDashboardEndpointExtensions
{
    /// <summary>
    /// Maps the real-time circuit breaker status and control dashboard endpoints.
    /// Authorization is required by default; set <paramref name="allowAnonymous"/> to <c>true</c> only for non-production or externally protected endpoints.
    /// </summary>
    public static RouteGroupBuilder MapKyrolusCircuitBreakerDashboard(
        this IEndpointRouteBuilder endpoints,
        string basePath = "/resilience/circuits",
        string? authorizationPolicy = null,
        bool allowAnonymous = false)
    {
        var group = endpoints.MapGroup(basePath)
            .WithTags("Resilience Circuit Breakers");

        if (!allowAnonymous)
        {
            if (string.IsNullOrWhiteSpace(authorizationPolicy))
            {
                group.RequireAuthorization();
            }
            else
            {
                group.RequireAuthorization(authorizationPolicy);
            }
        }

        // GET /resilience/circuits
        group.MapGet("/", (IKyrolusCircuitBreakerObserver observer) =>
        {
            var states = observer.GetAllCircuitStates();
            var details = states.Select(kvp => observer.GetCircuitInfo(kvp.Key)).ToList();
            return Results.Ok(details);
        })
        .WithName("GetKyrolusCircuitBreakers")
        .WithSummary("Retrieves real-time diagnostics and states for all registered circuit breakers.");

        // GET /resilience/circuits/{pipelineName}
        group.MapGet("/{pipelineName}", (string pipelineName, IKyrolusCircuitBreakerObserver observer) =>
        {
            if (!TryFindKnownPipeline(observer, pipelineName, out var canonicalName))
            {
                return Results.NotFound();
            }

            var info = observer.GetCircuitInfo(canonicalName);
            return Results.Ok(info);
        })
        .WithName("GetKyrolusCircuitBreakerByName")
        .WithSummary("Retrieves diagnostic info for a specific circuit breaker.");

        // POST /resilience/circuits/{pipelineName}/force-open
        group.MapPost("/{pipelineName}/force-open", (string pipelineName, IKyrolusCircuitBreakerObserver observer) =>
        {
            if (!TryFindKnownPipeline(observer, pipelineName, out var canonicalName))
            {
                return Results.NotFound();
            }

            observer.ForceOpen(canonicalName);
            return Results.Ok(new { Pipeline = ResilienceSecurityHelper.SanitizeForLog(canonicalName), State = KyrolusCircuitState.Open.ToString(), Message = "Circuit breaker manually forced OPEN." });
        })
        .WithName("ForceOpenKyrolusCircuitBreaker")
        .WithSummary("Manually trips and forces a circuit breaker OPEN.");

        // POST /resilience/circuits/{pipelineName}/force-close
        group.MapPost("/{pipelineName}/force-close", (string pipelineName, IKyrolusCircuitBreakerObserver observer) =>
        {
            if (!TryFindKnownPipeline(observer, pipelineName, out var canonicalName))
            {
                return Results.NotFound();
            }

            observer.ForceClose(canonicalName);
            return Results.Ok(new { Pipeline = ResilienceSecurityHelper.SanitizeForLog(canonicalName), State = KyrolusCircuitState.Closed.ToString(), Message = "Circuit breaker manually forced CLOSED." });
        })
        .WithName("ForceCloseKyrolusCircuitBreaker")
        .WithSummary("Manually resets and forces a circuit breaker CLOSED.");

        // POST /resilience/circuits/{pipelineName}/reset
        group.MapPost("/{pipelineName}/reset", (string pipelineName, IKyrolusCircuitBreakerObserver observer) =>
        {
            if (!TryFindKnownPipeline(observer, pipelineName, out var canonicalName))
            {
                return Results.NotFound();
            }

            observer.Reset(canonicalName);
            return Results.Ok(new { Pipeline = ResilienceSecurityHelper.SanitizeForLog(canonicalName), State = KyrolusCircuitState.Closed.ToString(), Message = "Circuit breaker statistics and state successfully RESET." });
        })
        .WithName("ResetKyrolusCircuitBreaker")
        .WithSummary("Resets circuit breaker state and clears all error counters.");

        return group;
    }

    private static bool TryFindKnownPipeline(
        IKyrolusCircuitBreakerObserver observer,
        string? pipelineName,
        out string canonicalName)
    {
        canonicalName = string.Empty;
        if (string.IsNullOrWhiteSpace(pipelineName) || pipelineName.Length > ResilienceSecurityHelper.DefaultMaxKeyLength)
        {
            return false;
        }

        var states = observer.GetAllCircuitStates();
        if (states.ContainsKey(pipelineName))
        {
            canonicalName = pipelineName;
            return true;
        }

        return false;
    }
}
