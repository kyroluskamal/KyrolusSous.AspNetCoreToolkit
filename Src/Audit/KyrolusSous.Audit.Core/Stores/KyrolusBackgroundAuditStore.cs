using System.Threading.Channels;
using KyrolusSous.Audit.Abstractions;
using Microsoft.Extensions.Logging;

namespace KyrolusSous.Audit.Core;

/// <summary>
/// Wraps an <see cref="IKyrolusAuditStore"/> with a bounded background queue so writes do not block the calling request thread.
/// </summary>
public sealed class KyrolusBackgroundAuditStore : IKyrolusAuditStore, IAsyncDisposable
{
    private readonly IKyrolusAuditStore _innerStore;
    private readonly ILogger<KyrolusBackgroundAuditStore>? _logger;
    private readonly Channel<KyrolusAuditEntry> _channel;
    private readonly Task _consumerTask;
    private readonly CancellationTokenSource _cts = new();

    /// <summary>
    /// Initializes a new instance of <see cref="KyrolusBackgroundAuditStore"/> wrapping <paramref name="innerStore"/>.
    /// </summary>
    /// <param name="innerStore">The backing audit store receiving flushed batches.</param>
    /// <param name="capacity">The bounded queue capacity before writers wait.</param>
    /// <param name="logger">Optional logger for reporting background persistence errors.</param>
    public KyrolusBackgroundAuditStore(
        IKyrolusAuditStore innerStore,
        int capacity = KyrolusAuditOptions.DefaultBackgroundQueueCapacity,
        ILogger<KyrolusBackgroundAuditStore>? logger = null)
    {
        _innerStore = innerStore ?? throw new ArgumentNullException(nameof(innerStore));
        _logger = logger;
        var bounded = capacity > 0 ? capacity : KyrolusAuditOptions.DefaultBackgroundQueueCapacity;
        _channel = Channel.CreateBounded<KyrolusAuditEntry>(new BoundedChannelOptions(bounded)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false
        });
        _consumerTask = Task.Run(ConsumeAsync);
    }

    /// <inheritdoc />
    public async Task SaveAuditEntriesAsync(IEnumerable<KyrolusAuditEntry> entries, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);
        foreach (var entry in entries)
        {
            if (entry is null)
            {
                continue;
            }

            await _channel.Writer.WriteAsync(entry, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<KyrolusAuditEntry>> GetEntityHistoryAsync(string entityName, string entityId, CancellationToken cancellationToken = default)
        => _innerStore.GetEntityHistoryAsync(entityName, entityId, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<KyrolusAuditEntry>> GetEntityHistoryAsync(string entityName, string entityId, string? tenantId, CancellationToken cancellationToken = default)
        => _innerStore.GetEntityHistoryAsync(entityName, entityId, tenantId, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<KyrolusAuditEntry>> GetUserActivityAsync(string userId, int limit = 50, CancellationToken cancellationToken = default)
        => _innerStore.GetUserActivityAsync(userId, limit, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<KyrolusAuditEntry>> GetUserActivityAsync(string userId, string? tenantId, int limit = 50, CancellationToken cancellationToken = default)
        => _innerStore.GetUserActivityAsync(userId, tenantId, limit, cancellationToken);

    /// <inheritdoc />
    public Task<KyrolusAuditQueryResult> QueryAsync(KyrolusAuditQuery query, CancellationToken cancellationToken = default)
        => _innerStore.QueryAsync(query, cancellationToken);

    /// <inheritdoc />
    public Task<int> PurgeOlderThanAsync(DateTimeOffset cutoffUtc, CancellationToken cancellationToken = default)
        => _innerStore.PurgeOlderThanAsync(cutoffUtc, cancellationToken);

    /// <summary>
    /// Completes the queue and waits until all pending entries have been flushed to the inner store.
    /// </summary>
    /// <param name="cancellationToken">A token to cancel waiting for the flush to finish.</param>
    public async Task FlushAsync(CancellationToken cancellationToken = default)
    {
        _channel.Writer.TryComplete();
        await _consumerTask.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task ConsumeAsync()
    {
        var batch = new List<KyrolusAuditEntry>(64);
        try
        {
            while (await _channel.Reader.WaitToReadAsync(_cts.Token).ConfigureAwait(false))
            {
                batch.Clear();
                while (_channel.Reader.TryRead(out var entry))
                {
                    batch.Add(entry);
                    if (batch.Count >= 64)
                    {
                        break;
                    }
                }

                if (batch.Count > 0)
                {
                    try
                    {
                        await _innerStore.SaveAuditEntriesAsync(batch, CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        _logger?.LogError(ex, "Background audit store failed to persist {Count} entries.", batch.Count);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown
        }
    }

    /// <summary>
    /// Completes the channel, waits for remaining entries to flush, and releases internal resources.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        _channel.Writer.TryComplete();
        try
        {
            await _consumerTask.ConfigureAwait(false);
        }
        finally
        {
            await _cts.CancelAsync().ConfigureAwait(false);
            _cts.Dispose();
        }
    }
}
