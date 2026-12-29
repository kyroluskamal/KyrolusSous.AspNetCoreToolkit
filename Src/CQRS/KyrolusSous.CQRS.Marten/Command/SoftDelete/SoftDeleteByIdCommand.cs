namespace KyrolusSous.CQRS.Marten.Command.SoftDelete;

public sealed class SoftDeleteByIdCommand<TResponse, TKey>(object?[]? keyValues, bool cacheable = false, string? tenantId = null)
    : CacheableRequest(cacheable), IKyrolusCommand<bool>, IKyrolusTenantScopedRequest
    where TResponse : class
    where TKey : IEquatable<TKey>
{
    public object?[]? KeyValues { get; set; } = keyValues;
    public string? TenantId { get; set; } = tenantId;
}