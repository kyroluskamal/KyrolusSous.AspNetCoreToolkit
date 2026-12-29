namespace KyrolusSous.CQRS.Abstractions.Behaviors;

/// <summary>
/// Pipeline behavior rejecting a request that names a tenant other than the current user's.
/// </summary>
/// <remarks>
/// Opt-in via <see cref="IKyrolusTenantScopedRequest"/>: a request that does not implement it is untouched by
/// this behavior. This is deliberately a guard, not a filter - it does not scope queries or stamp a
/// tenant onto anything by itself, because doing that generically at the pipeline level would mean
/// reaching into EF/Marten query construction from a package that knows nothing about either. What it
/// does is close the specific, common hole where a tenant id travels as plain request data: without
/// this check, nothing stops an authenticated user of tenant A from sending a request whose
/// <see cref="IKyrolusTenantScopedRequest.TenantId"/> names tenant B and having the handler act on it,
/// because most handlers trust the request's own field rather than re-deriving the tenant from the
/// caller's identity on every call.
/// </remarks>
[PipelineOrder(-1040)]
public sealed class KyrolusTenantScopingBehavior<TRequest, TResponse>(
    IKyrolusCurrentUserContext? userContext = null,
    ILogger<KyrolusTenantScopingBehavior<TRequest, TResponse>>? logger = null)
    : IKyrolusPipelineBehavior<TRequest, TResponse>
{
    private readonly IKyrolusCurrentUserContext? _userContext = userContext;
    private readonly ILogger? _logger = logger;

    public Task<TResponse> Handle(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(next);

        if (request is IKyrolusTenantScopedRequest { TenantId: { } rawRequestedTenant } && !string.IsNullOrWhiteSpace(rawRequestedTenant))
        {
            var requestedTenant = rawRequestedTenant.Trim();
            var currentTenant = _userContext?.TenantId?.Trim();
            var isAuthenticated = _userContext?.IsAuthenticated ?? false;

            if (!isAuthenticated || string.IsNullOrWhiteSpace(currentTenant) || !string.Equals(requestedTenant, currentTenant, StringComparison.Ordinal))
            {
                _logger?.LogWarning(
                    "[Kyrolus CQRS Security] User '{UserId}' of tenant '{CurrentTenant}' attempted to access tenant '{RequestedTenant}' via {RequestType}",
                    SanitizeForLog(_userContext?.UserId),
                    SanitizeForLog(currentTenant) ?? "(none)",
                    SanitizeForLog(requestedTenant),
                    typeof(TRequest).Name);

                throw new KyrolusSecurityException(
                    $"Request for tenant '{SanitizeForLog(requestedTenant)}' is not permitted for the current tenant '{SanitizeForLog(currentTenant) ?? "(none)"}'.");
            }
        }

        return next(cancellationToken);
    }

    private static string? SanitizeForLog(string? value)
    {
        if (string.IsNullOrEmpty(value)) return value;
        var sb = new StringBuilder(Math.Min(value.Length, 128));
        for (var i = 0; i < value.Length && sb.Length < 128; i++)
            sb.Append(char.IsControl(value[i]) ? ' ' : value[i]);
        return sb.ToString();
    }
}
