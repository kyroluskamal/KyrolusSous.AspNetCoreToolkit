namespace KyrolusSous.DataProtection.Redis;

public sealed class KyrolusRedisKeyRingRefreshOptions
{
    public string Channel { get; set; } = "kyrolus:dataprotection:keyring";
    public bool IncludeApplicationNameInChannel { get; set; } = true;

    /// <summary>
    /// Shared secret used to authenticate Redis pub/sub key ring refresh signals via HMAC-SHA256.
    /// Required when <see cref="RequireSignedSignals"/> is <see langword="true"/>.
    /// </summary>
    public string? SigningKey { get; set; }

    /// <summary>
    /// When <see langword="true"/> (default), signals must be authenticated with HMAC-SHA256
    /// using <see cref="SigningKey"/>; unsigned or tampered signals are rejected.
    /// </summary>
    public bool RequireSignedSignals { get; set; } = true;
}
