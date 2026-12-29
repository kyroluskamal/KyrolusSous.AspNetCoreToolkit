using System.Globalization;

namespace KyrolusSous.Repositories.EF.Abstractions.Helpers;

public class KyrolusEFRepositoryBase<TEntity>
{
    public const int MaxIncludePaths = 16;
    public const int MaxIncludePathLength = 256;
    public const int MaxIncludeDepth = 6;

    public static Expression<Func<TEntity, object?>>? BuildIncludeExpression(string propertyPath)
    {
        if (string.IsNullOrWhiteSpace(propertyPath)) return null;
        if (propertyPath.Length > MaxIncludePathLength)
            throw new ArgumentException($"Include path exceeds maximum length of {MaxIncludePathLength}.", nameof(propertyPath));
        var segments = propertyPath.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (segments.Length > MaxIncludeDepth)
            throw new ArgumentException($"Include path exceeds maximum depth of {MaxIncludeDepth}.", nameof(propertyPath));
        var parameter = Expression.Parameter(typeof(TEntity), "e");
        Expression current = parameter;
        foreach (var segment in segments)
            current = Expression.Property(current, segment);

        var body = Expression.Convert(current, typeof(object));
        return Expression.Lambda<Func<TEntity, object?>>(body, parameter);
    }
    public static Expression<Func<TEntity, object?>>[]? ConvertIncludePropertiesToExpressions(List<string>? includeProperties)
    {
        if (includeProperties is null) return [];
        if (includeProperties.Count > MaxIncludePaths)
            throw new ArgumentException($"Include path count exceeds maximum of {MaxIncludePaths}.", nameof(includeProperties));
        return includeProperties.Select(BuildIncludeExpression)
            .Where(e => e != null)
            .Select(e => e!)
            .ToArray();
    }
    public static Expression<Func<TEntity, bool>> GetPrimaryKeyFromKeyValues(object?[] keyValues, string[] KeyPropertyNames)
    {
        if (KeyPropertyNames.Length != keyValues.Length)
            throw new ArgumentException("Number of key values does not match primary key properties.", nameof(keyValues));
        var parameter = Expression.Parameter(typeof(TEntity), "e");
        Expression? body = null;

        for (int i = 0; i < KeyPropertyNames.Length; i++)
        {
            var prop = KeyPropertyNames[i];
            var left = Expression.Property(parameter, prop);
            var value = keyValues[i];
            var convertedValue = value == null
                ? Expression.Constant(null, left.Type)
                : Expression.Constant(ConvertToType(value, left.Type), left.Type);

            var equal = Expression.Equal(left, convertedValue);
            body = body == null ? equal : Expression.AndAlso(body, equal);
        }

        return Expression.Lambda<Func<TEntity, bool>>(body!, parameter);
    }

    public static Expression<Func<TEntity, bool>> BuildKeyPredicateFromEntity(TEntity source, string[] keyProps)
    {
        var parameter = Expression.Parameter(typeof(TEntity), "e");
        Expression? body = null;

        foreach (var prop in keyProps)
        {
            var left = Expression.Property(parameter, prop);
            var sourceValue = typeof(TEntity).GetProperty(prop)!.GetValue(source);
            var right = sourceValue == null
                ? Expression.Constant(null, left.Type)
                : Expression.Constant(ConvertToType(sourceValue, left.Type), left.Type);

            var equal = Expression.Equal(left, right);
            body = body == null ? equal : Expression.AndAlso(body, equal);
        }

        return Expression.Lambda<Func<TEntity, bool>>(body!, parameter);
    }

    private static object? ConvertToType(object? value, Type targetType)
    {
        if (value is null) return null;

        var underlying = Nullable.GetUnderlyingType(targetType) ?? targetType;

        if (underlying.IsInstanceOfType(value))
            return value;

        if (TryConvertKnownTypes(value, underlying, out var converted))
            return converted;

        if (TryConvertEnum(value, underlying, out converted))
            return converted;

        if (TryConvertConvertible(value, underlying, out converted))
            return converted;

        return value;
    }

    private static bool TryConvertKnownTypes(object value, Type underlying, out object? result)
    {
        if (underlying == typeof(string))
        {
            result = value.ToString();
            return true;
        }

        if (underlying == typeof(Guid))
            return TryConvertGuid(value, out result);

        if (underlying == typeof(DateOnly))
            return TryConvertDateOnly(value, out result);

        if (underlying == typeof(TimeOnly))
            return TryConvertTimeOnly(value, out result);

        if (underlying == typeof(DateTimeOffset))
            return TryConvertDateTimeOffset(value, out result);

        if (underlying == typeof(DateTime))
            return TryConvertDateTime(value, out result);

        if (underlying == typeof(TimeSpan))
            return TryConvertTimeSpan(value, out result);

        result = null;
        return false;
    }

    private static bool TryConvertDateOnly(object value, out object? result)
    {
        if (value is string s)
        {
            if (DateOnly.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            {
                result = parsed;
                return true;
            }
            throw new FormatException($"Value '{s}' is not a valid DateOnly.");
        }

        result = null;
        return false;
    }

    private static bool TryConvertTimeOnly(object value, out object? result)
    {
        if (value is string s)
        {
            if (TimeOnly.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            {
                result = parsed;
                return true;
            }
            throw new FormatException($"Value '{s}' is not a valid TimeOnly.");
        }

        result = null;
        return false;
    }

    private static bool TryConvertGuid(object value, out object? result)
    {
        if (value is string s)
        {
            if (Guid.TryParse(s, out var parsed))
            {
                result = parsed;
                return true;
            }
            throw new FormatException($"Value '{s}' is not a valid Guid.");
        }

        result = null;
        return false;
    }

    private static bool TryConvertDateTimeOffset(object value, out object? result)
    {
        if (value is string s)
        {
            if (DateTimeOffset.TryParse(
                    s,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind,
                    out var parsed))
            {
                result = parsed;
                return true;
            }
            throw new FormatException($"Value '{s}' is not a valid DateTimeOffset.");
        }

        result = null;
        return false;
    }

    private static bool TryConvertDateTime(object value, out object? result)
    {
        if (value is string s)
        {
            if (DateTime.TryParse(
                    s,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind,
                    out var parsed))
            {
                result = parsed;
                return true;
            }
            throw new FormatException($"Value '{s}' is not a valid DateTime.");
        }

        result = null;
        return false;
    }

    private static bool TryConvertTimeSpan(object value, out object? result)
    {
        if (value is string s)
        {
            if (TimeSpan.TryParse(s, CultureInfo.InvariantCulture, out var parsed))
            {
                result = parsed;
                return true;
            }
            throw new FormatException($"Value '{s}' is not a valid TimeSpan.");
        }

        result = null;
        return false;
    }

    private static bool TryConvertEnum(object value, Type underlying, out object? result)
    {
        if (!underlying.IsEnum)
        {
            result = null;
            return false;
        }
        if (value is string s)
        {
            result = Enum.Parse(underlying, s, ignoreCase: true);
            return true;
        }

        result = Enum.ToObject(underlying, value);
        return true;
    }

    private static bool TryConvertConvertible(object value, Type underlying, out object? result)
    {
        if (value is not IConvertible)
        {
            result = null;
            return false;
        }

        result = Convert.ChangeType(value, underlying, CultureInfo.InvariantCulture);
        return true;
    }
    public static KyrolusCacheReadOperations MapReadOperation(string operation) => operation switch
    {
        "GetByIdAsync" => KyrolusCacheReadOperations.GetByIdAsync,
        "GetAllAsync" => KyrolusCacheReadOperations.GetAllAsync,
        "GetByIdCompiledAsync" => KyrolusCacheReadOperations.GetByIdCompiledAsync,
        "GetAllCompiledAsync" => KyrolusCacheReadOperations.GetAllCompiledAsync,
        "GetAllIncludingDeletedAsync" => KyrolusCacheReadOperations.GetAllIncludingDeletedAsync,
        "GetDeletedOnlyAsync" => KyrolusCacheReadOperations.GetDeletedOnlyAsync,
        "GetByIdIncludingDeletedAsync" => KyrolusCacheReadOperations.GetByIdIncludingDeletedAsync,
        _ => KyrolusCacheReadOperations.None
    };
}
