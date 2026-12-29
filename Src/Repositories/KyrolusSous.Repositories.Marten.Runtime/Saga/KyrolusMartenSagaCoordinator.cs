using System.Text.Json;

namespace KyrolusSous.Repositories.Marten.Runtime.Saga;

public sealed class KyrolusMartenSagaCoordinator : IKyrolusMartenSagaCoordinator
{
    private readonly IDocumentSession session;
    private readonly IReadOnlyDictionary<string, Type>? allowedTypes;

    public KyrolusMartenSagaCoordinator(IDocumentSession session, IEnumerable<Type>? allowedSagaStateTypes = null)
    {
        this.session = session ?? throw new ArgumentNullException(nameof(session));
        if (allowedSagaStateTypes is not null)
        {
            var dict = new Dictionary<string, Type>(StringComparer.Ordinal);
            foreach (var t in allowedSagaStateTypes)
            {
                if (t?.AssemblyQualifiedName is not null)
                    dict[t.AssemblyQualifiedName] = t;
            }
            allowedTypes = dict;
        }
    }

    public async Task<Guid> StartAsync(object sagaState, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sagaState);
        EnsureTypeAllowed(sagaState.GetType());
        var envelope = new KyrolusMartenSagaEnvelope
        {
            Id = Guid.NewGuid(),
            Type = sagaState.GetType().AssemblyQualifiedName,
            Payload = JsonSerializer.Serialize(sagaState),
            Completed = false,
            UpdatedAt = DateTime.UtcNow
        };
        session.Store(envelope);
        await session.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return envelope.Id;
    }

    public async Task<bool> ContinueAsync(Guid sagaId, object message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        EnsureTypeAllowed(message.GetType());
        var envelope = await session.LoadAsync<KyrolusMartenSagaEnvelope>(sagaId, cancellationToken).ConfigureAwait(false);
        if (envelope is null || envelope.Completed) return false;
        envelope.Type = message.GetType().AssemblyQualifiedName;
        envelope.Payload = JsonSerializer.Serialize(message);
        envelope.UpdatedAt = DateTime.UtcNow;
        session.Store(envelope);
        await session.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task<object?> GetStateAsync(Guid sagaId, CancellationToken cancellationToken = default)
    {
        var envelope = await session.LoadAsync<KyrolusMartenSagaEnvelope>(sagaId, cancellationToken).ConfigureAwait(false);
        if (envelope?.Payload is null || string.IsNullOrEmpty(envelope.Type)) return null;
        if (allowedTypes is null)
        {
            throw new InvalidOperationException(
                "Saga state deserialization requires an explicit allowlist of allowedSagaStateTypes.");
        }
        if (!allowedTypes.TryGetValue(envelope.Type, out var type))
        {
            throw new InvalidOperationException(
                $"Saga state type '{envelope.Type}' is not in the configured allowlist.");
        }
        return JsonSerializer.Deserialize(envelope.Payload, type);
    }

    private void EnsureTypeAllowed(Type type)
    {
        if (allowedTypes is not null &&
            (type.AssemblyQualifiedName is null || !allowedTypes.ContainsKey(type.AssemblyQualifiedName)))
        {
            throw new InvalidOperationException(
                $"Saga state type '{type.FullName}' is not in the configured allowlist.");
        }
    }

    public async Task<bool> CompleteAsync(Guid sagaId, CancellationToken cancellationToken = default)
    {
        var envelope = await session.LoadAsync<KyrolusMartenSagaEnvelope>(sagaId, cancellationToken).ConfigureAwait(false);
        if (envelope is null) return false;
        envelope.Completed = true;
        envelope.UpdatedAt = DateTime.UtcNow;
        session.Store(envelope);
        await session.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }
}
