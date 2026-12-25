using System.Diagnostics.CodeAnalysis;
using KyrolusSous.Logging.Abstractions.Attributes;
using KyrolusSous.Logging.Core.Masking;
using KyrolusSous.Logging.Core.Redaction;
using Serilog.Core;
using Serilog.Events;

namespace KyrolusSous.Logging.Serilog.Destructuring;

/// <summary>
/// Serilog destructuring policy that automatically masks sensitive properties and PII during structured object serialization.
/// </summary>
public sealed class KyrolusSerilogDestructuringPolicy(
    IKyrolusDataMasker? masker = null,
    IKyrolusStringRedactor? stringRedactor = null) : IDestructuringPolicy
{
    private const int MaxDepth = 8;
    private readonly IKyrolusDataMasker _masker = masker ?? new KyrolusSensitiveDataMasker();
    private readonly IKyrolusStringRedactor _stringRedactor = stringRedactor ?? new KyrolusStringRedactor();

    /// <inheritdoc/>
    public bool TryDestructure(object value, ILogEventPropertyValueFactory propertyValueFactory, [NotNullWhen(true)] out LogEventPropertyValue? result)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(propertyValueFactory);

        if (value is System.Collections.IDictionary dict)
        {
            result = DestructureDictionary(dict, propertyValueFactory, depth: 0);
            return true;
        }

        var type = value.GetType();

        // Skip primitive types, common scalar types, strings, and standard collection structures
        if (type.IsPrimitive || type.IsEnum || value is string || value is decimal || value is Guid ||
            value is DateTime || value is DateTimeOffset || value is TimeSpan ||
            value is DateOnly || value is TimeOnly || value is Uri || value is System.Collections.IEnumerable)
        {
            result = null;
            return false;
        }

        var properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanRead && p.GetIndexParameters().Length == 0);

        var logProperties = new List<LogEventProperty>();

        foreach (var prop in properties)
        {
            object? rawValue;
            try
            {
                rawValue = prop.GetValue(value);
            }
            catch (Exception ex)
            {
                rawValue = $"<error reading property: {ex.GetType().Name}>";
            }

            var maskedAttr = prop.GetCustomAttribute<KyrolusMaskedAttribute>();

            LogEventPropertyValue propVal;

            if (maskedAttr is not null || _masker.IsSensitivePropertyName(prop.Name))
            {
                var maskedText = _masker.MaskString(rawValue?.ToString(), maskedAttr);
                propVal = new ScalarValue(maskedText);
            }
            else if (rawValue is string strVal)
            {
                propVal = new ScalarValue(_stringRedactor.Redact(strVal));
            }
            else if (rawValue is System.Collections.IDictionary nestedDict)
            {
                propVal = DestructureDictionary(nestedDict, propertyValueFactory, depth: 1);
            }
            else
            {
                propVal = propertyValueFactory.CreatePropertyValue(rawValue, destructureObjects: true);
            }

            logProperties.Add(new LogEventProperty(prop.Name, propVal));
        }

        result = new StructureValue(logProperties, type.Name);
        return true;
    }

    private DictionaryValue DestructureDictionary(
        System.Collections.IDictionary dict,
        ILogEventPropertyValueFactory propertyValueFactory,
        int depth)
    {
        var entries = new List<KeyValuePair<ScalarValue, LogEventPropertyValue>>(dict.Count);
        foreach (System.Collections.DictionaryEntry entry in dict)
        {
            var keyText = entry.Key?.ToString() ?? string.Empty;
            LogEventPropertyValue valNode;

            if (_masker.IsSensitivePropertyName(keyText))
            {
                valNode = new ScalarValue(_masker.MaskString(entry.Value?.ToString()));
            }
            else if (entry.Value is string strVal)
            {
                valNode = new ScalarValue(_stringRedactor.Redact(strVal));
            }
            else if (depth < MaxDepth && entry.Value is System.Collections.IDictionary nestedDict)
            {
                valNode = DestructureDictionary(nestedDict, propertyValueFactory, depth + 1);
            }
            else
            {
                valNode = propertyValueFactory.CreatePropertyValue(entry.Value, destructureObjects: true);
            }

            entries.Add(new KeyValuePair<ScalarValue, LogEventPropertyValue>(new ScalarValue(keyText), valNode));
        }

        return new DictionaryValue(entries);
    }
}
