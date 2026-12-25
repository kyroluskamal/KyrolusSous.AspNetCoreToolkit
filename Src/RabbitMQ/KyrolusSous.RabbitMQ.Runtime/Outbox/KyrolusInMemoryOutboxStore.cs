using System.Collections.Concurrent;
using KyrolusSous.RabbitMQ.Abstractions.Outbox;

namespace KyrolusSous.RabbitMQ.Runtime.Outbox;

/// <summary>
/// Thread-safe in-memory store for transactional outbox messages with retention management.
/// </summary>
public class KyrolusKyrolusInMemoryOutboxStore : IKyrolusOutboxStore
{
    private const int MaxMessages = 50000;
    private readonly ConcurrentDictionary<string, IKyrolusOutboxMessage> _messages = new();
    private readonly object _mutationLock = new();

    public Task AddAsync(IKyrolusOutboxMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (_messages.Count >= MaxMessages && !_messages.ContainsKey(message.Id))
        {
            throw new InvalidOperationException($"In-memory outbox capacity ({MaxMessages}) exceeded.");
        }

        _messages[message.Id] = message;
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<IKyrolusOutboxMessage>> GetPendingMessagesAsync(int batchSize = 100, CancellationToken cancellationToken = default)
    {
        var pending = _messages.Values
            .Where(m => m.ProcessedAt == null && m.RetryCount < 5)
            .OrderBy(m => m.CreatedAt)
            .Take(batchSize)
            .ToList();

        return Task.FromResult<IReadOnlyList<IKyrolusOutboxMessage>>(pending);
    }

    public Task MarkAsProcessedAsync(string messageId, CancellationToken cancellationToken = default)
    {
        if (_messages.TryGetValue(messageId, out var msg))
        {
            lock (_mutationLock)
            {
                msg.ProcessedAt = DateTimeOffset.UtcNow;
                msg.Error = null;
            }
        }

        return Task.CompletedTask;
    }

    public Task MarkAsFailedAsync(string messageId, string error, CancellationToken cancellationToken = default)
    {
        if (_messages.TryGetValue(messageId, out var msg))
        {
            lock (_mutationLock)
            {
                msg.RetryCount++;
                msg.Error = error;
            }
        }

        return Task.CompletedTask;
    }

    public Task PurgeProcessedMessagesAsync(TimeSpan olderThan, CancellationToken cancellationToken = default)
    {
        var threshold = DateTimeOffset.UtcNow.Subtract(olderThan);
        foreach (var (id, msg) in _messages)
        {
            var isExpiredProcessed = msg.ProcessedAt.HasValue && msg.ProcessedAt.Value < threshold;
            var isExpiredFailed = !msg.ProcessedAt.HasValue && msg.RetryCount >= 5 && msg.CreatedAt < threshold;
            if (isExpiredProcessed || isExpiredFailed)
            {
                _messages.TryRemove(id, out _);
            }
        }

        return Task.CompletedTask;
    }
}
