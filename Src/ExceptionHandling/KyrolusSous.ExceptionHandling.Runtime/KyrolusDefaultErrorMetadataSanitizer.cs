namespace KyrolusSous.ExceptionHandling.Runtime;

public sealed class KyrolusDefaultErrorMetadataSanitizer(IOptions<KyrolusExceptionHandlingOptions> options)
    : IKyrolusErrorMetadataSanitizer
{
    private readonly KyrolusExceptionHandlingOptions options = options?.Value ?? new KyrolusExceptionHandlingOptions();

    public IReadOnlyDictionary<string, object?> Sanitize(IReadOnlyDictionary<string, object?>? metadata, KyrolusErrorContext context)
    {
        if (metadata is null) return new Dictionary<string, object?>();
        if (metadata.Count == 0 || !options.SanitizeMetadata) return metadata;

        var allowList = options.MetadataAllowList;
        if (allowList is { Count: > 0 })
        {
            var filtered = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, value) in metadata)
                if (allowList.Contains(key)) filtered[key] = SanitizeValue(value);

            return filtered;
        }

        var sanitized = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in metadata)
            if (!IsSensitiveKey(key))
                sanitized[key] = SanitizeValue(value);

        return sanitized;
    }

    private const int MaxSanitizeDepth = 16;

    /// <summary>
    /// Recurses into nested dictionary and collection values (e.g. a complex object stashed in <see cref="Exception.Data"/>)
    /// and scrubs sensitive keys there too. Arbitrary POCOs are not reflected for AOT/trimming compatibility.
    /// </summary>
    private object? SanitizeValue(object? value, int depth = 0)
    {
        if (value is null || value is string || depth >= MaxSanitizeDepth)
            return value;

        if (value is IEnumerable<KeyValuePair<string, object?>> nested)
        {
            var result = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, nestedValue) in nested)
                if (!IsSensitiveKey(key))
                    result[key] = SanitizeValue(nestedValue, depth + 1);

            return result;
        }

        if (value is IEnumerable<KeyValuePair<string, string>> stringNested)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, nestedValue) in stringNested)
                if (!IsSensitiveKey(key))
                    result[key] = nestedValue;

            return result;
        }

        if (value is System.Collections.IDictionary dict)
        {
            var result = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (System.Collections.DictionaryEntry entry in dict)
            {
                var key = entry.Key?.ToString();
                if (key is null || IsSensitiveKey(key))
                    continue;
                result[key] = SanitizeValue(entry.Value, depth + 1);
            }

            return result;
        }

        if (value is System.Collections.IEnumerable enumerable)
        {
            var list = new List<object?>();
            foreach (var item in enumerable)
                list.Add(SanitizeValue(item, depth + 1));

            return list;
        }

        return value;
    }

    private bool IsSensitiveKey(string key)
    {
        if (options.SensitiveMetadataKeys.Contains(key)) return true;

        foreach (var sensitiveKey in options.SensitiveMetadataKeys)
            if (key.Contains(sensitiveKey, StringComparison.OrdinalIgnoreCase)) return true;

        return false;
    }
}
