using System.Collections;
using System.Reflection;

namespace KyrolusSous.CQRS.Abstractions.Behaviors;

/// <summary>
/// Recursively redacts sensitive-looking property and dictionary-key names out of an object graph
/// before it is handed to a destination outside the current call.
/// </summary>
/// <remarks>
/// Shared by every pipeline behavior in this namespace that exposes a request/response payload beyond
/// the call that produced it - <see cref="KyrolusAuditBehavior{TRequest,TResponse}"/> (an audit sink)
/// and <see cref="KyrolusLivePushBehavior{TRequest,TResponse}"/> (real-time subscribers). It used to
/// live only inside <c>KyrolusAuditBehavior</c>: <c>KyrolusLivePushBehavior</c> broadcast
/// <c>PushData</c>/response/request objects to real-time subscribers completely unredacted - a more
/// exposed destination than an audit sink (arbitrary connected clients vs. a comparatively trusted log
/// or database), with no equivalent protection. Extracting the keyword list and the recursive walk here
/// closes that gap and keeps both behaviors' redaction rules from drifting apart independently.
/// </remarks>
internal static class KyrolusSensitiveDataRedactor
{
    private const int MaxSanitizeDepth = 6;
    private const int MaxCollectionItems = 100;
    private const int MaxTotalNodes = 500;

    internal const string RedactedPlaceholder = "***REDACTED***";
    internal const string UnavailablePlaceholder = "***UNAVAILABLE***";
    internal const string MaxDepthPlaceholder = "***MAX_DEPTH***";
    internal const string TruncatedPlaceholder = "***TRUNCATED***";
    internal const string CyclePlaceholder = "***CYCLE***";

    /// <summary>
    /// Format used in place of a <c>byte[]</c>/<c>Memory&lt;byte&gt;</c>/<c>ReadOnlyMemory&lt;byte&gt;</c>
    /// property's actual bytes - see the <see cref="IsSimpleType"/> remarks for why raw binary content
    /// is never emitted here.
    /// </summary>
    private const string BinaryPlaceholderFormat = "<binary data, {0} bytes>";

    private static readonly string[] BuiltInSensitiveKeywords =
    [
        "password", "passwd", "pwd", "passphrase", "secret", "token", "authorization",
        "cookie", "pin", "cvv", "cvc", "cardnumber", "creditcard", "apikey", "accesskey",
        "accountkey", "sharedaccesskey", "sharedaccesssignature", "connectionstring",
        "privatekey", "clientsecret", "ssn", "socialsecurity", "credential"
    ];

    /// <summary>
    /// Returns a redacted copy of <paramref name="payload"/>. A property or dictionary key whose name
    /// contains a built-in or <paramref name="extraSensitiveKeywords"/> keyword (case-insensitive) is
    /// replaced with a redaction placeholder; everything else is walked recursively - into nested
    /// objects, dictionaries and enumerables - and returned as-is.
    /// </summary>
    public static object? Sanitize(object? payload, IReadOnlyList<string>? extraSensitiveKeywords = null)
    {
        var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var nodeCount = 0;
        return Sanitize(payload, extraSensitiveKeywords ?? [], depth: 0, visited, ref nodeCount);
    }

    private static object? Sanitize(
        object? payload,
        IReadOnlyList<string> extraKeywords,
        int depth,
        HashSet<object> visited,
        ref int nodeCount)
    {
        if (payload is null) return null;

        if (IsSimpleType(payload.GetType()))
        {
            return payload switch
            {
                byte[] bytes => string.Format(BinaryPlaceholderFormat, bytes.Length),
                ReadOnlyMemory<byte> readOnlyMemory => string.Format(BinaryPlaceholderFormat, readOnlyMemory.Length),
                Memory<byte> memory => string.Format(BinaryPlaceholderFormat, memory.Length),
                _ => payload
            };
        }

        if (depth >= MaxSanitizeDepth)
            return MaxDepthPlaceholder;

        if (++nodeCount > MaxTotalNodes)
            return TruncatedPlaceholder;

        if (!payload.GetType().IsValueType && !visited.Add(payload))
            return CyclePlaceholder;

        try
        {
            if (payload is System.Text.Json.JsonElement jsonElement)
                return SanitizeJsonElement(jsonElement, extraKeywords, depth, visited, ref nodeCount);

            if (payload is System.Text.Json.Nodes.JsonObject jsonObject)
                return SanitizeJsonObject(jsonObject, extraKeywords, depth, visited, ref nodeCount);

            if (payload is IDictionary dictionary)
                return SanitizeDictionary(dictionary, extraKeywords, depth, visited, ref nodeCount);

            if (payload is IEnumerable<KeyValuePair<string, object?>> stringObjDict)
                return SanitizeStringKeyPairs(stringObjDict, extraKeywords, depth, visited, ref nodeCount);

            if (payload is IEnumerable<KeyValuePair<string, string?>> stringDict)
                return SanitizeStringKeyPairs(stringDict, extraKeywords, depth, visited, ref nodeCount);

            if (payload is IEnumerable enumerable and not string)
                return SanitizeEnumerable(enumerable, extraKeywords, depth, visited, ref nodeCount);

            return SanitizeObject(payload, extraKeywords, depth, visited, ref nodeCount);
        }
        finally
        {
            if (!payload.GetType().IsValueType)
                visited.Remove(payload);
        }
    }

    private static object SanitizeJsonElement(
        System.Text.Json.JsonElement element,
        IReadOnlyList<string> extraKeywords,
        int depth,
        HashSet<object> visited,
        ref int nodeCount)
    {
        switch (element.ValueKind)
        {
            case System.Text.Json.JsonValueKind.Object:
                var obj = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                var count = 0;
                foreach (var prop in element.EnumerateObject())
                {
                    if (++count > MaxCollectionItems)
                    {
                        obj["__truncated"] = TruncatedPlaceholder;
                        break;
                    }
                    obj[prop.Name] = IsSensitive(prop.Name, extraKeywords)
                        ? RedactedPlaceholder
                        : SanitizeJsonElement(prop.Value, extraKeywords, depth + 1, visited, ref nodeCount);
                }
                return obj;
            case System.Text.Json.JsonValueKind.Array:
                var list = new List<object?>();
                foreach (var item in element.EnumerateArray())
                {
                    if (list.Count >= MaxCollectionItems)
                    {
                        list.Add(TruncatedPlaceholder);
                        break;
                    }
                    list.Add(SanitizeJsonElement(item, extraKeywords, depth + 1, visited, ref nodeCount));
                }
                return list;
            case System.Text.Json.JsonValueKind.String:
                return element.GetString() ?? string.Empty;
            case System.Text.Json.JsonValueKind.Number:
                return element.ToString();
            case System.Text.Json.JsonValueKind.True:
                return true;
            case System.Text.Json.JsonValueKind.False:
                return false;
            default:
                return element.ToString();
        }
    }

    private static object SanitizeJsonObject(
        System.Text.Json.Nodes.JsonObject jsonObject,
        IReadOnlyList<string> extraKeywords,
        int depth,
        HashSet<object> visited,
        ref int nodeCount)
    {
        var result = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        var count = 0;
        foreach (var (key, value) in jsonObject)
        {
            if (++count > MaxCollectionItems)
            {
                result["__truncated"] = TruncatedPlaceholder;
                break;
            }
            result[key] = IsSensitive(key, extraKeywords)
                ? RedactedPlaceholder
                : Sanitize(value, extraKeywords, depth + 1, visited, ref nodeCount);
        }
        return result;
    }

    private static object SanitizeStringKeyPairs<TValue>(
        IEnumerable<KeyValuePair<string, TValue>> pairs,
        IReadOnlyList<string> extraKeywords,
        int depth,
        HashSet<object> visited,
        ref int nodeCount)
    {
        var result = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        var count = 0;
        foreach (var (key, value) in pairs)
        {
            if (++count > MaxCollectionItems)
            {
                result["__truncated"] = TruncatedPlaceholder;
                break;
            }
            result[key] = IsSensitive(key, extraKeywords)
                ? RedactedPlaceholder
                : Sanitize(value, extraKeywords, depth + 1, visited, ref nodeCount);
        }
        return result;
    }

    private static List<object?> SanitizeEnumerable(
        IEnumerable enumerable,
        IReadOnlyList<string> extraKeywords,
        int depth,
        HashSet<object> visited,
        ref int nodeCount)
    {
        var items = new List<object?>();
        foreach (var item in enumerable)
        {
            if (items.Count >= MaxCollectionItems)
            {
                items.Add(TruncatedPlaceholder);
                break;
            }
            try
            {
                items.Add(Sanitize(item, extraKeywords, depth + 1, visited, ref nodeCount));
            }
            catch
            {
                items.Add(UnavailablePlaceholder);
            }
        }
        return items;
    }

    private static object SanitizeDictionary(
        IDictionary dictionary,
        IReadOnlyList<string> extraKeywords,
        int depth,
        HashSet<object> visited,
        ref int nodeCount)
    {
        var result = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        var count = 0;
        foreach (DictionaryEntry entry in dictionary)
        {
            if (++count > MaxCollectionItems)
            {
                result["__truncated"] = TruncatedPlaceholder;
                break;
            }
            var key = entry.Key?.ToString() ?? "null";
            try
            {
                result[key] = IsSensitive(key, extraKeywords)
                    ? RedactedPlaceholder
                    : Sanitize(entry.Value, extraKeywords, depth + 1, visited, ref nodeCount);
            }
            catch
            {
                result[key] = UnavailablePlaceholder;
            }
        }
        return result;
    }

    private static object SanitizeObject(
        object payload,
        IReadOnlyList<string> extraKeywords,
        int depth,
        HashSet<object> visited,
        ref int nodeCount)
    {
        var props = payload.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance);
        var fields = payload.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance);
        if (props.Length == 0 && fields.Length == 0) return payload;

        var dict = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var prop in props)
        {
            if (prop.GetIndexParameters().Length > 0) continue; // skip indexers

            var name = prop.Name;
            if (IsSensitive(name, extraKeywords))
            {
                dict[name] = RedactedPlaceholder;
                continue;
            }

            try
            {
                dict[name] = Sanitize(prop.GetValue(payload), extraKeywords, depth + 1, visited, ref nodeCount);
            }
            catch
            {
                dict[name] = UnavailablePlaceholder;
            }
        }

        foreach (var field in fields)
        {
            var name = field.Name;
            if (IsSensitive(name, extraKeywords))
            {
                dict[name] = RedactedPlaceholder;
                continue;
            }

            try
            {
                dict[name] = Sanitize(field.GetValue(payload), extraKeywords, depth + 1, visited, ref nodeCount);
            }
            catch
            {
                dict[name] = UnavailablePlaceholder;
            }
        }

        return dict;
    }

    /// <remarks>
    /// <c>byte[]</c> (and the <c>Memory&lt;byte&gt;</c>/<c>ReadOnlyMemory&lt;byte&gt;</c> shapes commonly
    /// used alongside it) is classified as simple/opaque rather than left to fall through to the
    /// general <see cref="IEnumerable"/> branch in <see cref="Sanitize(object?, IReadOnlyList{string}?)"/>.
    /// Without this, a binary property (a file upload, a thumbnail, an encrypted blob) would be routed
    /// into <see cref="SanitizeEnumerable"/>, which iterates ONE BYTE AT A TIME and boxes each into an
    /// <see cref="object"/> - for a multi-megabyte field that is millions of boxing allocations on
    /// every single execution of an auditable/live-pushed command, since <c>IncludePayload</c>/
    /// <c>PushData</c> default to including the full request. Treating it as simple short-circuits
    /// straight past both the dictionary and enumerable branches.
    /// </remarks>
    private static bool IsSimpleType(Type type)
        => type.IsPrimitive
        || type.IsEnum
        || type == typeof(string)
        || type == typeof(decimal)
        || type == typeof(DateTime)
        || type == typeof(DateTimeOffset)
        || type == typeof(TimeSpan)
        || type == typeof(Guid)
        || type == typeof(Uri)
        || type == typeof(byte[])
        || type == typeof(ReadOnlyMemory<byte>)
        || type == typeof(Memory<byte>)
        || (Nullable.GetUnderlyingType(type) is { } underlying && IsSimpleType(underlying));

    private static bool IsSensitive(string name, IReadOnlyList<string> extraKeywords)
    {
        var normalized = name.Replace("_", string.Empty, StringComparison.Ordinal)
                             .Replace("-", string.Empty, StringComparison.Ordinal);

        foreach (var keyword in BuiltInSensitiveKeywords)
        {
            if (normalized.Contains(keyword, StringComparison.OrdinalIgnoreCase)) return true;
        }

        foreach (var keyword in extraKeywords)
        {
            if (!string.IsNullOrWhiteSpace(keyword) && name.Contains(keyword, StringComparison.OrdinalIgnoreCase)) return true;
        }

        return false;
    }
}
