using System.Collections.Concurrent;
using KyrolusSous.Caching.Abstractions;

namespace KyrolusSous.Auth.Sessions;

/// <summary>
/// Distributed implementation of <see cref="IKyrolusSessionStore"/> backed by <see cref="IKyrolusCacheProvider"/> (e.g. Redis, HybridCache).
/// Supports multi-device tracking, remote logout, revocation tombstones, and per-user revocation watermarks.
/// </summary>
public sealed class KyrolusCacheSessionStore(IKyrolusCacheProvider cacheProvider, string? tenantScope = null) : IKyrolusSessionStore
{
    private const string SessionPrefix = "auth:session:id:";
    private const string RevokedSessionPrefix = "auth:session:revoked:";
    private const string UserSessionsPrefix = "auth:session:user:";
    private const string UserRevocationWatermarkPrefix = "auth:session:user:revoked:";

    private readonly IKyrolusCacheProvider _cache = cacheProvider ?? throw new ArgumentNullException(nameof(cacheProvider));
    private readonly string _scopePrefix = string.IsNullOrWhiteSpace(tenantScope) ? string.Empty : $"tenant:{Uri.EscapeDataString(tenantScope.Trim())}:";
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _userLocks = new(StringComparer.Ordinal);

    private sealed record UserRevocationWatermark(long RevokedBeforeTicks, string? ExceptSessionId);

    public async Task CreateSessionAsync(KyrolusUserSession session, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);

        var ttl = session.ExpiresAt - DateTimeOffset.UtcNow;
        if (ttl <= TimeSpan.Zero)
        {
            ttl = TimeSpan.FromHours(24);
        }

        var sessionKey = $"{_scopePrefix}{SessionPrefix}{session.SessionId}";
        await _cache.SetAsync(sessionKey, session, ttl, cancellationToken).ConfigureAwait(false);

        var userIndexTtl = ttl > TimeSpan.FromDays(30) ? ttl : TimeSpan.FromDays(30);
        var userLock = _userLocks.GetOrAdd(session.UserId, static _ => new SemaphoreSlim(1, 1));
        await userLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var userKey = $"{_scopePrefix}{UserSessionsPrefix}{session.UserId}";
            var existingList = await _cache.GetAsync<List<string>>(userKey, cancellationToken).ConfigureAwait(false) ?? [];
            if (!existingList.Contains(session.SessionId))
            {
                existingList.Add(session.SessionId);
                await _cache.SetAsync(userKey, existingList, userIndexTtl, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            userLock.Release();
        }
    }

    public async Task<KyrolusUserSession?> GetSessionAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return null;
        }

        var sessionKey = $"{_scopePrefix}{SessionPrefix}{sessionId}";
        var session = await _cache.GetAsync<KyrolusUserSession>(sessionKey, cancellationToken).ConfigureAwait(false);
        if (session is null)
        {
            return null;
        }

        if (!session.IsRevoked)
        {
            var revokedTombstone = await _cache.GetAsync<bool?>($"{_scopePrefix}{RevokedSessionPrefix}{sessionId}", cancellationToken).ConfigureAwait(false);
            if (revokedTombstone == true)
            {
                session.IsRevoked = true;
                return session;
            }

            if (!string.IsNullOrWhiteSpace(session.UserId))
            {
                var watermark = await _cache.GetAsync<UserRevocationWatermark>($"{_scopePrefix}{UserRevocationWatermarkPrefix}{session.UserId}", cancellationToken).ConfigureAwait(false);
                if (watermark is not null &&
                    session.CreatedAt.UtcTicks <= watermark.RevokedBeforeTicks &&
                    !string.Equals(session.SessionId, watermark.ExceptSessionId, StringComparison.Ordinal))
                {
                    session.IsRevoked = true;
                }
            }
        }

        return session;
    }

    public async Task<IReadOnlyList<KyrolusUserSession>> GetActiveUserSessionsAsync(string userId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return [];
        }

        var userKey = $"{_scopePrefix}{UserSessionsPrefix}{userId}";
        var sessionIds = await _cache.GetAsync<List<string>>(userKey, cancellationToken).ConfigureAwait(false);
        if (sessionIds is null || sessionIds.Count == 0)
        {
            return [];
        }

        var now = DateTimeOffset.UtcNow;
        var activeSessions = new List<KyrolusUserSession>();
        var validIds = new HashSet<string>(StringComparer.Ordinal);
        var maxRemainingTtl = TimeSpan.FromDays(30);

        foreach (var sid in sessionIds)
        {
            var session = await GetSessionAsync(sid, cancellationToken).ConfigureAwait(false);
            if (session is not null && session.IsActive(now))
            {
                activeSessions.Add(session);
                validIds.Add(sid);
                var remaining = session.ExpiresAt - now;
                if (remaining > maxRemainingTtl)
                {
                    maxRemainingTtl = remaining;
                }
            }
        }

        if (validIds.Count != sessionIds.Count)
        {
            var userLock = _userLocks.GetOrAdd(userId, static _ => new SemaphoreSlim(1, 1));
            await userLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                // Merge with any session IDs concurrently appended since our initial read.
                var latestIds = await _cache.GetAsync<List<string>>(userKey, cancellationToken).ConfigureAwait(false) ?? [];
                var originalSet = new HashSet<string>(sessionIds, StringComparer.Ordinal);
                foreach (var latestId in latestIds)
                {
                    if (!originalSet.Contains(latestId))
                    {
                        validIds.Add(latestId);
                    }
                }

                await _cache.SetAsync(userKey, validIds.ToList(), maxRemainingTtl, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                userLock.Release();
            }
        }

        return activeSessions.OrderByDescending(s => s.LastActiveAt).ToList();
    }

    public async Task UpdateActivityAsync(string sessionId, DateTimeOffset lastActiveAt, string? ipAddress = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId)) return;

        var session = await GetSessionAsync(sessionId, cancellationToken).ConfigureAwait(false);
        if (session is null || session.IsRevoked)
        {
            return;
        }

        session.LastActiveAt = lastActiveAt;
        if (!string.IsNullOrEmpty(ipAddress))
        {
            session.IpAddress = ipAddress;
        }

        var ttl = session.ExpiresAt - DateTimeOffset.UtcNow;
        if (ttl > TimeSpan.Zero)
        {
            // Re-check revocation tombstone right before write to prevent resurrecting a concurrently revoked session.
            var revokedTombstone = await _cache.GetAsync<bool?>($"{_scopePrefix}{RevokedSessionPrefix}{sessionId}", cancellationToken).ConfigureAwait(false);
            if (revokedTombstone == true)
            {
                return;
            }

            var sessionKey = $"{_scopePrefix}{SessionPrefix}{sessionId}";
            await _cache.SetAsync(sessionKey, session, ttl, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task RevokeSessionAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId)) return;

        var session = await GetSessionAsync(sessionId, cancellationToken).ConfigureAwait(false);
        var tombstoneTtl = TimeSpan.FromDays(7);
        if (session is not null)
        {
            var remaining = session.ExpiresAt - DateTimeOffset.UtcNow;
            if (remaining > tombstoneTtl)
            {
                tombstoneTtl = remaining;
            }
        }

        // Write immutable tombstone first so concurrent UpdateActivityAsync cannot resurrect the session.
        await _cache.SetAsync($"{_scopePrefix}{RevokedSessionPrefix}{sessionId}", true, tombstoneTtl, cancellationToken).ConfigureAwait(false);

        if (session is not null)
        {
            session.IsRevoked = true;
            var sessionKey = $"{_scopePrefix}{SessionPrefix}{sessionId}";
            await _cache.SetAsync(sessionKey, session, tombstoneTtl, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task RevokeAllUserSessionsAsync(string userId, string? exceptSessionId = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId)) return;

        // Record a per-user revocation watermark monotonically so even orphaned or concurrently-created
        // sessions missing from the per-user list cannot survive RevokeAllUserSessionsAsync.
        var nowTicks = DateTimeOffset.UtcNow.UtcTicks;
        var watermarkKey = $"{_scopePrefix}{UserRevocationWatermarkPrefix}{userId}";
        var userLock = _userLocks.GetOrAdd(userId, static _ => new SemaphoreSlim(1, 1));
        await userLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var existing = await _cache.GetAsync<UserRevocationWatermark>(watermarkKey, cancellationToken).ConfigureAwait(false);
            if (existing is null || nowTicks >= existing.RevokedBeforeTicks)
            {
                var watermark = new UserRevocationWatermark(nowTicks, exceptSessionId);
                await _cache.SetAsync(watermarkKey, watermark, TimeSpan.FromDays(365), cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            userLock.Release();
        }

        var userKey = $"{_scopePrefix}{UserSessionsPrefix}{userId}";
        var sessionIds = await _cache.GetAsync<List<string>>(userKey, cancellationToken).ConfigureAwait(false);
        if (sessionIds is null) return;

        foreach (var sid in sessionIds)
        {
            if (exceptSessionId is not null && string.Equals(sid, exceptSessionId, StringComparison.Ordinal))
            {
                continue;
            }

            await RevokeSessionAsync(sid, cancellationToken).ConfigureAwait(false);
        }
    }

    public Task<int> PurgeInactiveSessionsAsync(DateTimeOffset? olderThanUtc = null, CancellationToken cancellationToken = default)
    {
        // Cache provider TTL natively purges expired entries
        return Task.FromResult(0);
    }
}
