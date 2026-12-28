using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KyrolusSous.Audit.Abstractions;

namespace KyrolusSous.Audit.Core;

/// <summary>
/// Provides SHA-256 hash chaining helpers to detect tampering in ordered audit entry sequences.
/// </summary>
public static class KyrolusAuditHashChain
{
    /// <summary>
    /// Computes the SHA-256 integrity hash for an audit entry linked to a previous hash.
    /// </summary>
    /// <param name="entry">The audit entry to hash.</param>
    /// <param name="previousHash">The hash of the preceding entry, or <see langword="null"/> for the genesis entry.</param>
    /// <returns>A lowercase hexadecimal SHA-256 hash string.</returns>
    public static string ComputeHash(KyrolusAuditEntry entry, string? previousHash)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var sortedMetadata = entry.Metadata is { Count: > 0 }
            ? entry.Metadata
                .OrderBy(kvp => kvp.Key, StringComparer.Ordinal)
                .Select(kvp => new[] { kvp.Key, kvp.Value })
                .ToArray()
            : [];

        var payload = JsonSerializer.Serialize(new object?[]
        {
            previousHash ?? string.Empty,
            entry.Id,
            entry.EntityName,
            entry.EntityId,
            entry.Action.ToString(),
            entry.UserId ?? string.Empty,
            entry.UserName ?? string.Empty,
            entry.TenantId ?? string.Empty,
            entry.IpAddress ?? string.Empty,
            entry.UserAgent ?? string.Empty,
            entry.CorrelationId ?? string.Empty,
            entry.TraceId ?? string.Empty,
            entry.TimestampUtc.ToUniversalTime().ToString("O"),
            entry.Reason ?? string.Empty,
            sortedMetadata,
            entry.Changes
        });

        var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexStringLower(hashBytes);
    }

    /// <summary>
    /// Returns a copy of the audit entry stamped with <see cref="KyrolusAuditEntry.PreviousHash"/> and <see cref="KyrolusAuditEntry.EntryHash"/>.
    /// </summary>
    /// <param name="entry">The audit entry to stamp.</param>
    /// <param name="previousHash">The hash of the preceding entry, or <see langword="null"/> for the first entry.</param>
    /// <returns>A stamped copy of <paramref name="entry"/>.</returns>
    public static KyrolusAuditEntry StampEntry(KyrolusAuditEntry entry, string? previousHash)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var hash = ComputeHash(entry, previousHash);
        return entry with { PreviousHash = previousHash, EntryHash = hash };
    }

    /// <summary>
    /// Verifies that an ordered sequence of audit entries forms an unbroken, untampered hash chain.
    /// </summary>
    /// <param name="orderedEntries">The audit entries ordered chronologically from oldest to newest.</param>
    /// <returns><see langword="true"/> if every entry link and hash matches; otherwise <see langword="false"/>.</returns>
    public static bool VerifyChain(IReadOnlyList<KyrolusAuditEntry> orderedEntries)
    {
        ArgumentNullException.ThrowIfNull(orderedEntries);
        string? expectedPrev = null;

        foreach (var entry in orderedEntries)
        {
            if (entry.PreviousHash != expectedPrev)
            {
                return false;
            }

            var computed = ComputeHash(entry, expectedPrev);
            if (!string.Equals(entry.EntryHash, computed, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            expectedPrev = entry.EntryHash;
        }

        return true;
    }
}
