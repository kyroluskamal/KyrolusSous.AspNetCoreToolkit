using Elastic.Clients.Elasticsearch;
using Elastic.Clients.Elasticsearch.Snapshot;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KyrolusSous.Elasticsearch;

/// <summary>
/// Snapshot status information.
/// </summary>
public sealed record KyrolusSnapshotInfo(
    string Snapshot,
    string? State,
    IReadOnlyList<string> Indices,
    DateTimeOffset? StartTime,
    DateTimeOffset? EndTime,
    long DurationInMilliseconds,
    IReadOnlyList<string>? Failures);

/// <summary>
/// Manager for Elasticsearch snapshots, backups, and index restoration.
/// </summary>
public interface IKyrolusElasticSnapshotManager
{
    /// <summary>
    /// Creates a snapshot of specified indices or all indices.
    /// </summary>
    Task<bool> CreateSnapshotAsync(string repositoryName, string snapshotName, IEnumerable<string>? indices = null, bool includeGlobalState = false, CancellationToken cancellationToken = default);

    /// <summary>
    /// Restores a snapshot with optional index filtering and renaming patterns.
    /// </summary>
    Task<bool> RestoreSnapshotAsync(string repositoryName, string snapshotName, IEnumerable<string>? indices = null, string? renamePattern = null, string? renameReplacement = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes a snapshot from a repository.
    /// </summary>
    Task<bool> DeleteSnapshotAsync(string repositoryName, string snapshotName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets detailed information and state for a snapshot.
    /// </summary>
    Task<KyrolusSnapshotInfo?> GetSnapshotStatusAsync(string repositoryName, string snapshotName, CancellationToken cancellationToken = default);
}

/// <summary>
/// Default implementation of <see cref="IKyrolusElasticSnapshotManager"/>.
/// </summary>
public class KyrolusElasticSnapshotManager(
    ElasticsearchClient client,
    IOptions<KyrolusElasticsearchOptions>? options = null,
    IKyrolusTenantProvider? tenantProvider = null,
    ILogger<KyrolusElasticSnapshotManager>? logger = null) : IKyrolusElasticSnapshotManager
{
    private readonly ElasticsearchClient _client = client ?? throw new ArgumentNullException(nameof(client));
    private readonly KyrolusElasticsearchOptions _options = options?.Value ?? new KyrolusElasticsearchOptions();
    private readonly IKyrolusTenantProvider? _tenantProvider = tenantProvider;
    private readonly ILogger<KyrolusElasticSnapshotManager>? _logger = logger;

    public async Task<bool> CreateSnapshotAsync(
        string repositoryName,
        string snapshotName,
        IEnumerable<string>? indices = null,
        bool includeGlobalState = false,
        CancellationToken cancellationToken = default)
    {
        var validRepo = KyrolusElasticsearchSecurityHelper.ValidateSingleIndexName(repositoryName, nameof(repositoryName));
        var scopedSnapshot = FormatSnapshotName(snapshotName);
        var scopedIndices = ResolveSnapshotIndices(indices);

        var response = await _client.Snapshot.CreateAsync(validRepo, scopedSnapshot, descriptor =>
        {
            descriptor.IncludeGlobalState(_options.EnableMultiTenancy ? false : includeGlobalState);
            if (scopedIndices.Count > 0)
            {
                descriptor.Indices(string.Join(",", scopedIndices));
            }
        }, cancellationToken);

        var safeSnapshot = KyrolusElasticsearchSecurityHelper.StripControlCharacters(scopedSnapshot);
        var safeRepo = KyrolusElasticsearchSecurityHelper.StripControlCharacters(validRepo);
        if (response.IsValidResponse)
        {
            _logger?.LogInformation("Successfully initiated snapshot '{SnapshotName}' in repository '{RepositoryName}'.", safeSnapshot, safeRepo);
            return true;
        }

        _logger?.LogError("Failed to create snapshot '{SnapshotName}': {Error}", safeSnapshot, KyrolusElasticsearchSecurityHelper.FormatSafeError(response));
        return false;
    }

    public async Task<bool> RestoreSnapshotAsync(
        string repositoryName,
        string snapshotName,
        IEnumerable<string>? indices = null,
        string? renamePattern = null,
        string? renameReplacement = null,
        CancellationToken cancellationToken = default)
    {
        var validRepo = KyrolusElasticsearchSecurityHelper.ValidateSingleIndexName(repositoryName, nameof(repositoryName));
        var scopedSnapshot = FormatSnapshotName(snapshotName);
        var scopedIndices = ResolveSnapshotIndices(indices);

        if (!string.IsNullOrWhiteSpace(renamePattern) || !string.IsNullOrWhiteSpace(renameReplacement))
        {
            if (_options.EnableMultiTenancy)
            {
                throw new InvalidOperationException("Custom snapshot rename patterns are disallowed when multi-tenancy is enabled.");
            }
            if (string.IsNullOrWhiteSpace(renamePattern) || string.IsNullOrWhiteSpace(renameReplacement))
            {
                throw new ArgumentException("Both renamePattern and renameReplacement must be provided together.");
            }
        }

        var response = await _client.Snapshot.RestoreAsync(validRepo, scopedSnapshot, descriptor =>
        {
            if (scopedIndices.Count > 0)
            {
                descriptor.Indices(string.Join(",", scopedIndices));
            }

            if (!string.IsNullOrWhiteSpace(renamePattern) && !string.IsNullOrWhiteSpace(renameReplacement))
            {
                descriptor.RenamePattern(renamePattern);
                descriptor.RenameReplacement(renameReplacement);
            }
        }, cancellationToken);

        var safeSnapshot = KyrolusElasticsearchSecurityHelper.StripControlCharacters(scopedSnapshot);
        var safeRepo = KyrolusElasticsearchSecurityHelper.StripControlCharacters(validRepo);
        if (response.IsValidResponse)
        {
            _logger?.LogInformation("Successfully restored snapshot '{SnapshotName}' from repository '{RepositoryName}'.", safeSnapshot, safeRepo);
            return true;
        }

        _logger?.LogError("Failed to restore snapshot '{SnapshotName}': {Error}", safeSnapshot, KyrolusElasticsearchSecurityHelper.FormatSafeError(response));
        return false;
    }

    public async Task<bool> DeleteSnapshotAsync(string repositoryName, string snapshotName, CancellationToken cancellationToken = default)
    {
        var validRepo = KyrolusElasticsearchSecurityHelper.ValidateSingleIndexName(repositoryName, nameof(repositoryName));
        var scopedSnapshot = FormatSnapshotName(snapshotName);

        var response = await _client.Snapshot.DeleteAsync(validRepo, scopedSnapshot, cancellationToken);
        var safeSnapshot = KyrolusElasticsearchSecurityHelper.StripControlCharacters(scopedSnapshot);
        var safeRepo = KyrolusElasticsearchSecurityHelper.StripControlCharacters(validRepo);
        if (response.IsValidResponse)
        {
            _logger?.LogInformation("Successfully deleted snapshot '{SnapshotName}' from repository '{RepositoryName}'.", safeSnapshot, safeRepo);
            return true;
        }

        _logger?.LogError("Failed to delete snapshot '{SnapshotName}': {Error}", safeSnapshot, KyrolusElasticsearchSecurityHelper.FormatSafeError(response));
        return false;
    }

    public async Task<KyrolusSnapshotInfo?> GetSnapshotStatusAsync(string repositoryName, string snapshotName, CancellationToken cancellationToken = default)
    {
        var validRepo = KyrolusElasticsearchSecurityHelper.ValidateSingleIndexName(repositoryName, nameof(repositoryName));
        var scopedSnapshot = FormatSnapshotName(snapshotName);

        var response = await _client.Snapshot.GetAsync(validRepo, scopedSnapshot, cancellationToken);
        if (!response.IsValidResponse || response.Snapshots is null || response.Snapshots.Count == 0)
        {
            return null;
        }

        var snap = response.Snapshots.FirstOrDefault();
        if (snap is null) return null;

        return new KyrolusSnapshotInfo(
            Snapshot: snap.Snapshot.ToString(),
            State: snap.State,
            Indices: snap.Indices?.Select(i => i.ToString()).ToList() ?? [],
            StartTime: snap.StartTime,
            EndTime: snap.EndTime,
            DurationInMilliseconds: snap.DurationInMillis ?? 0,
            Failures: snap.Failures?.Where(f => f is not null).Select(f => f.ToString()!).ToList()
        );
    }

    private List<string> ResolveSnapshotIndices(IEnumerable<string>? indices)
    {
        var indexList = indices?.Select(FormatIndexName).ToList() ?? [];
        if (_options.EnableMultiTenancy && indexList.Count == 0)
        {
            throw new InvalidOperationException(
                "Explicit index names are required for snapshot operations when multi-tenancy is enabled.");
        }

        return indexList;
    }

    private string FormatSnapshotName(string snapshotName)
    {
        var validated = KyrolusElasticsearchSecurityHelper.ValidateSingleIndexName(snapshotName, nameof(snapshotName));
        if (_options.EnableMultiTenancy)
        {
            var tenantPrefix = KyrolusElasticsearchSecurityHelper.ResolveTenantPrefix(_options, _tenantProvider);
            return $"{tenantPrefix}{validated}";
        }

        return validated;
    }

    private string FormatIndexName(string rawName)
    {
        return KyrolusElasticsearchSecurityHelper.ResolveScopedIndexName(rawName, _options, _tenantProvider);
    }
}
