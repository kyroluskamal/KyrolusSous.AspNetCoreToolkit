using System.Net;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using KyrolusSous.Notifications.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace KyrolusSous.Notifications.Core;

/// <summary>
/// High-performance template rendering engine supporting placeholder substitution {{PropertyName}} and basic conditional blocks {{#if Property}}...{{/if}}.
/// </summary>
public sealed class KyrolusTemplateRenderer : IKyrolusTemplateRenderer
{
    private const int MaxTemplateLength = 256 * 1024;
    private static readonly Regex VariableRegex = new(@"\{\{\s*([a-zA-Z0-9_]+)\s*\}\}", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
    private static readonly Regex ConditionRegex = new(@"\{\{#if\s+([a-zA-Z0-9_]+)\}\}(.*?)\{\{/if\}\}", RegexOptions.Compiled | RegexOptions.Singleline, TimeSpan.FromMilliseconds(500));

    public Task<string> RenderAsync(string templateContent, object model, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(templateContent) || model is null)
        {
            return Task.FromResult(templateContent ?? string.Empty);
        }

        if (templateContent.Length > MaxTemplateLength)
        {
            throw new ArgumentException($"Template content exceeds the maximum allowed length of {MaxTemplateLength} characters.", nameof(templateContent));
        }

        var properties = model.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanRead && p.GetIndexParameters().Length == 0)
            .ToDictionary(p => p.Name, p => p.GetValue(model), StringComparer.OrdinalIgnoreCase);

        // Process conditional blocks
        var processed = ConditionRegex.Replace(templateContent, match =>
        {
            var propName = match.Groups[1].Value;
            var innerContent = match.Groups[2].Value;

            if (properties.TryGetValue(propName, out var val))
            {
                if (val is bool b && b) return innerContent;
                if (val is not null and not false and not 0 and not "") return innerContent;
            }

            return string.Empty;
        });

        // Process variable substitutions with HTML encoding by default to prevent HTML/XSS injection
        processed = VariableRegex.Replace(processed, match =>
        {
            var propName = match.Groups[1].Value;
            if (properties.TryGetValue(propName, out var val) && val is not null)
            {
                return WebUtility.HtmlEncode(val.ToString() ?? string.Empty);
            }

            return match.Value; // Keep unmatched tokens intact
        });

        return Task.FromResult(processed);
    }
}

/// <summary>
/// Resilient dispatcher executing email/sms/push delivery with automatic fallback provider failover and error logging.
/// </summary>
public sealed class KyrolusResilientNotificationDispatcher(
    IEnumerable<IKyrolusEmailSender> emailSenders,
    IEnumerable<IKyrolusSmsSender> smsSenders,
    IEnumerable<IKyrolusPushSender> pushSenders,
    ILogger<KyrolusResilientNotificationDispatcher>? logger = null) : IKyrolusNotificationDispatcher
{
    private readonly IReadOnlyList<IKyrolusEmailSender> _emailSenders = emailSenders.ToList();
    private readonly IReadOnlyList<IKyrolusSmsSender> _smsSenders = smsSenders.ToList();
    private readonly IReadOnlyList<IKyrolusPushSender> _pushSenders = pushSenders.ToList();
    private readonly ILogger<KyrolusResilientNotificationDispatcher>? _logger = logger;

    public async Task<KyrolusNotificationResult> DispatchEmailAsync(KyrolusEmailMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        if (_emailSenders.Count == 0)
        {
            return KyrolusNotificationResult.Failure("No email senders are registered in the DI container.");
        }

        var failureCount = 0;
        foreach (var sender in _emailSenders)
        {
            try
            {
                var result = await sender.SendEmailAsync(message, cancellationToken).ConfigureAwait(false);
                if (result.Succeeded)
                {
                    return result;
                }

                failureCount++;
                _logger?.LogWarning("Email delivery failed on provider {Sender}: {Error}. Attempting next fallback.", sender.GetType().Name, result.ErrorMessage);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                failureCount++;
                _logger?.LogError(ex, "Exception sending email on provider {Sender}.", sender.GetType().Name);
            }
        }

        return KyrolusNotificationResult.Failure($"All {failureCount} email provider(s) failed to deliver the notification.");
    }

    public async Task<KyrolusNotificationResult> DispatchSmsAsync(KyrolusSmsMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        if (_smsSenders.Count == 0)
        {
            return KyrolusNotificationResult.Failure("No SMS senders are registered in the DI container.");
        }

        var failureCount = 0;
        foreach (var sender in _smsSenders)
        {
            try
            {
                var result = await sender.SendSmsAsync(message, cancellationToken).ConfigureAwait(false);
                if (result.Succeeded)
                {
                    return result;
                }

                failureCount++;
                _logger?.LogWarning("SMS delivery failed on provider {Sender}: {Error}. Attempting next fallback.", sender.GetType().Name, result.ErrorMessage);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                failureCount++;
                _logger?.LogError(ex, "Exception sending SMS on provider {Sender}.", sender.GetType().Name);
            }
        }

        return KyrolusNotificationResult.Failure($"All {failureCount} SMS provider(s) failed to deliver the notification.");
    }

    public async Task<KyrolusNotificationResult> DispatchPushAsync(KyrolusPushMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        if (_pushSenders.Count == 0)
        {
            return KyrolusNotificationResult.Failure("No Push notification senders are registered in the DI container.");
        }

        var failureCount = 0;
        foreach (var sender in _pushSenders)
        {
            try
            {
                var result = await sender.SendPushAsync(message, cancellationToken).ConfigureAwait(false);
                if (result.Succeeded)
                {
                    return result;
                }

                failureCount++;
                _logger?.LogWarning("Push delivery failed on provider {Sender}: {Error}. Attempting next fallback.", sender.GetType().Name, result.ErrorMessage);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                failureCount++;
                _logger?.LogError(ex, "Exception sending Push on provider {Sender}.", sender.GetType().Name);
            }
        }

        return KyrolusNotificationResult.Failure($"All {failureCount} Push provider(s) failed to deliver the notification.");
    }
}

/// <summary>
/// Bounded, tenant-isolated in-memory storage for user in-app notifications.
/// </summary>
public sealed class KyrolusInMemoryInAppNotificationStore : IKyrolusInAppNotificationStore
{
    private const int MaxUsers = 10000;
    private const int MaxNotificationsPerUser = 500;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, List<KyrolusInAppNotification>> _userNotifications = new(StringComparer.OrdinalIgnoreCase);

    private static string BuildKey(string? tenantId, string userId) =>
        string.IsNullOrWhiteSpace(tenantId) ? userId : $"{tenantId}\0{userId}";

    public Task<KyrolusInAppNotification> SaveNotificationAsync(KyrolusInAppNotification notification, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(notification);
        ArgumentException.ThrowIfNullOrWhiteSpace(notification.UserId);

        var key = BuildKey(notification.TenantId, notification.UserId);
        if (_userNotifications.Count >= MaxUsers && !_userNotifications.ContainsKey(key))
        {
            throw new InvalidOperationException($"In-memory notification store user capacity ({MaxUsers}) exceeded.");
        }

        var list = _userNotifications.GetOrAdd(key, _ => []);
        lock (list)
        {
            if (list.Count >= MaxNotificationsPerUser)
            {
                list.RemoveAt(0);
            }

            list.Add(notification);
        }

        return Task.FromResult(notification);
    }

    public Task<IReadOnlyList<KyrolusInAppNotification>> GetNotificationsAsync(string userId, bool unreadOnly = false, CancellationToken cancellationToken = default)
    {
        if (!_userNotifications.TryGetValue(userId, out var list))
        {
            return Task.FromResult<IReadOnlyList<KyrolusInAppNotification>>([]);
        }

        lock (list)
        {
            var query = unreadOnly ? list.Where(n => !n.IsRead) : list;
            return Task.FromResult<IReadOnlyList<KyrolusInAppNotification>>(query.OrderByDescending(n => n.CreatedAt).ToList());
        }
    }

    public Task<bool> MarkAsReadAsync(string notificationId, string userId, CancellationToken cancellationToken = default)
    {
        if (!_userNotifications.TryGetValue(userId, out var list))
        {
            return Task.FromResult(false);
        }

        lock (list)
        {
            var item = list.FirstOrDefault(n => n.Id == notificationId);
            if (item != null)
            {
                var idx = list.IndexOf(item);
                list[idx] = item with { IsRead = true };
                return Task.FromResult(true);
            }
        }

        return Task.FromResult(false);
    }

    public Task<int> MarkAllAsReadAsync(string userId, CancellationToken cancellationToken = default)
    {
        if (!_userNotifications.TryGetValue(userId, out var list))
        {
            return Task.FromResult(0);
        }

        lock (list)
        {
            var count = 0;
            for (var i = 0; i < list.Count; i++)
            {
                if (!list[i].IsRead)
                {
                    list[i] = list[i] with { IsRead = true };
                    count++;
                }
            }
            return Task.FromResult(count);
        }
    }
}

/// <summary>
/// Bounded in-memory notification queue processed sequentially with backpressure and error observation.
/// </summary>
public sealed class KyrolusInMemoryNotificationQueue : IKyrolusNotificationQueue, IDisposable
{
    private const int DefaultCapacity = 1024;
    private readonly IKyrolusNotificationDispatcher _dispatcher;
    private readonly ILogger<KyrolusInMemoryNotificationQueue>? _logger;
    private readonly Channel<Func<CancellationToken, Task>> _channel;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _worker;

    public KyrolusInMemoryNotificationQueue(
        IKyrolusNotificationDispatcher dispatcher,
        ILogger<KyrolusInMemoryNotificationQueue>? logger = null,
        int capacity = DefaultCapacity)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _logger = logger;
        _channel = Channel.CreateBounded<Func<CancellationToken, Task>>(new BoundedChannelOptions(Math.Max(1, capacity))
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false
        });
        _worker = Task.Run(ProcessQueueAsync);
    }

    public async Task EnqueueEmailAsync(KyrolusEmailMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        await _channel.Writer.WriteAsync(ct => _dispatcher.DispatchEmailAsync(message, ct), cancellationToken).ConfigureAwait(false);
    }

    public async Task EnqueueSmsAsync(KyrolusSmsMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        await _channel.Writer.WriteAsync(ct => _dispatcher.DispatchSmsAsync(message, ct), cancellationToken).ConfigureAwait(false);
    }

    public async Task EnqueuePushAsync(KyrolusPushMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        await _channel.Writer.WriteAsync(ct => _dispatcher.DispatchPushAsync(message, ct), cancellationToken).ConfigureAwait(false);
    }

    private async Task ProcessQueueAsync()
    {
        try
        {
            await foreach (var workItem in _channel.Reader.ReadAllAsync(_cts.Token).ConfigureAwait(false))
            {
                try
                {
                    await workItem(_cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (_cts.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger?.LogError(ex, "Unhandled error processing queued notification.");
                }
            }
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested)
        {
        }
    }

    public void Dispose()
    {
        _channel.Writer.TryComplete();
        _cts.Cancel();
        _cts.Dispose();
    }
}

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddKyrolusNotifications(this IServiceCollection services)
    {
        services.AddSingleton<IKyrolusTemplateRenderer, KyrolusTemplateRenderer>();
        services.AddSingleton<IKyrolusNotificationDispatcher, KyrolusResilientNotificationDispatcher>();
        services.AddSingleton<IKyrolusInAppNotificationStore, KyrolusInMemoryInAppNotificationStore>();
        services.AddSingleton<IKyrolusNotificationQueue, KyrolusInMemoryNotificationQueue>();
        return services;
    }
}
