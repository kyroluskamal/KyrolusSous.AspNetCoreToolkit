namespace KyrolusSous.CQRS.Abstractions.LivePush;

/// <summary>
/// Default live push publisher that logs real-time broadcast events.
/// </summary>
public sealed class KyrolusLoggerLivePushPublisher(ILogger<KyrolusLoggerLivePushPublisher> logger) : IKyrolusLivePushPublisher
{
    private readonly ILogger _logger = logger;

    public Task PublishLiveAsync(string channel, object? data, CancellationToken cancellationToken = default)
    {
        var safeChannel = SanitizeChannel(channel);
        var safeData = KyrolusSous.CQRS.Abstractions.Behaviors.KyrolusSensitiveDataRedactor.Sanitize(data);
        _logger.LogInformation("[Kyrolus CQRS LivePush] Broadcast to channel '{Channel}': {@Data}", safeChannel, safeData);
        return Task.CompletedTask;
    }

    private static string SanitizeChannel(string? channel)
    {
        if (string.IsNullOrEmpty(channel)) return string.Empty;
        var sb = new StringBuilder(Math.Min(channel.Length, 128));
        for (var i = 0; i < channel.Length && sb.Length < 128; i++)
            sb.Append(char.IsControl(channel[i]) ? ' ' : channel[i]);
        return sb.ToString();
    }
}

/// <summary>
/// In-memory live push publisher for testing and verification.
/// </summary>
public sealed class InMemoryLivePushPublisher : IKyrolusLivePushPublisher
{
    private readonly ConcurrentBag<(string Channel, object? Data)> _messages = [];

    public IReadOnlyCollection<(string Channel, object? Data)> Messages => _messages.ToArray();

    public Task PublishLiveAsync(string channel, object? data, CancellationToken cancellationToken = default)
    {
        _messages.Add((channel, data));
        return Task.CompletedTask;
    }

    public void Clear() => _messages.Clear();
}
