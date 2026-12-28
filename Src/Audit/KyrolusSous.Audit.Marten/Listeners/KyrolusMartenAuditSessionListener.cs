using System.Reflection;
using KyrolusSous.Audit.Abstractions;
using Marten;
using Marten.Services;

namespace KyrolusSous.Audit.Marten;

/// <summary>
/// Marten <see cref="DocumentSessionListenerBase"/> that automatically records inserted, updated, and deleted documents after commit.
/// </summary>
/// <param name="auditWriter">The audit writer used to record captured document changes.</param>
public sealed class KyrolusMartenAuditSessionListener(IKyrolusAuditWriter auditWriter) : DocumentSessionListenerBase
{
    private readonly IKyrolusAuditWriter _auditWriter = auditWriter ?? throw new ArgumentNullException(nameof(auditWriter));

    /// <inheritdoc />
    public override async Task AfterCommitAsync(IDocumentSession session, IChangeSet commit, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(commit);

        foreach (var inserted in commit.Inserted)
        {
            if (inserted is KyrolusMartenAuditDocument)
            {
                continue;
            }

            await _auditWriter.LogCreateAsync(inserted, ResolveEntityId(inserted), CancellationToken.None).ConfigureAwait(false);
        }

        foreach (var updated in commit.Updated)
        {
            if (updated is KyrolusMartenAuditDocument || !ShouldAuditDocument(updated.GetType()))
            {
                continue;
            }

            await _auditWriter.LogActionAsync(updated.GetType().Name, ResolveEntityId(updated), KyrolusAuditAction.Update, changes: null, CancellationToken.None).ConfigureAwait(false);
        }

        foreach (var deleted in commit.Deleted)
        {
            if (deleted.Document is null || deleted.Document is KyrolusMartenAuditDocument)
            {
                continue;
            }

            var id = deleted.Id?.ToString() ?? ResolveEntityId(deleted.Document);
            await _auditWriter.LogDeleteAsync(deleted.Document, id, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static bool ShouldAuditDocument(Type documentType)
    {
        var classAttr = documentType.GetCustomAttribute<KyrolusAuditableAttribute>(inherit: true);
        if (classAttr is { Enabled: false })
        {
            return false;
        }

        if (classAttr is { Enabled: true })
        {
            return true;
        }

        return documentType.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Any(p => p.GetCustomAttribute<KyrolusAuditableAttribute>(inherit: true) is { Enabled: true });
    }

    private static string ResolveEntityId(object document)
    {
        var prop = document.GetType().GetProperty("Id");
        return prop?.GetValue(document)?.ToString() ?? string.Empty;
    }
}
