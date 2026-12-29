namespace KyrolusSous.CQRS.Marten.Query;

public class CountQuery<TResponse>(bool cacheable = false) : CacheableRequest(cacheable), IKyrolusQuery<long>, IKyrolusTenantScopedRequest
    where TResponse : class
{
    public Expression<Func<TResponse, bool>>? Filter { get; set; }
    public bool IncludeDeleted { get; set; }
    public string? TenantId { get; set; }
}
