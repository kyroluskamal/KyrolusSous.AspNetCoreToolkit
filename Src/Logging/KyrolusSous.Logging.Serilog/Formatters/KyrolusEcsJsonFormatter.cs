using System.Diagnostics;
using System.Text;
using System.Text.Json;
using KyrolusSous.Logging.Core.Exceptions;
using KyrolusSous.Logging.Core.Masking;
using Serilog.Events;
using Serilog.Formatting;

namespace KyrolusSous.Logging.Serilog.Formatters;

/// <summary>
/// Formats log events into Elastic Common Schema (ECS) v1.12+ compliant JSON output.
/// </summary>
public sealed class KyrolusEcsJsonFormatter : ITextFormatter
{
    private static readonly JsonWriterOptions WriterOptions = new() { Indented = false };
    private readonly KyrolusExceptionSanitizer _exceptionSanitizer;
    private readonly IKyrolusDataMasker _dataMasker;

    /// <summary>
    /// Initializes a new instance of the <see cref="KyrolusEcsJsonFormatter"/> class.
    /// </summary>
    /// <param name="exceptionSanitizer">Optional exception sanitizer instance.</param>
    /// <param name="dataMasker">Optional data masker instance for sanitizing log event labels.</param>
    public KyrolusEcsJsonFormatter(KyrolusExceptionSanitizer? exceptionSanitizer = null, IKyrolusDataMasker? dataMasker = null)
    {
        _exceptionSanitizer = exceptionSanitizer ?? new KyrolusExceptionSanitizer();
        _dataMasker = dataMasker ?? new KyrolusSensitiveDataMasker();
    }

    /// <inheritdoc/>
    public void Format(LogEvent logEvent, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(logEvent);
        ArgumentNullException.ThrowIfNull(output);

        using var memoryStream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(memoryStream, WriterOptions))
        {
            writer.WriteStartObject();

            // 1. @timestamp
            writer.WriteString("@timestamp", logEvent.Timestamp.UtcDateTime.ToString("o"));

            // 2. ecs.version
            writer.WriteStartObject("ecs");
            writer.WriteString("version", "1.12.0");
            writer.WriteEndObject();

            // 3. log object
            writer.WriteStartObject("log");
            writer.WriteString("level", FormatLevel(logEvent.Level));
            if (logEvent.Properties.TryGetValue("SourceContext", out var sourceContextVal))
            {
                writer.WriteString("logger", sourceContextVal.ToString().Trim('"'));
            }
            writer.WriteEndObject();

            // 4. message
            using var msgWriter = new StringWriter();
            logEvent.RenderMessage(msgWriter);
            writer.WriteString("message", _exceptionSanitizer.SanitizeMessage(msgWriter.ToString()));

            // 5. Distributed Tracing / W3C Context
            var traceId = Activity.Current?.TraceId.ToString();
            var spanId = Activity.Current?.SpanId.ToString();

            if (!string.IsNullOrEmpty(traceId))
            {
                writer.WriteStartObject("trace");
                writer.WriteString("id", traceId);
                writer.WriteEndObject();
            }

            if (!string.IsNullOrEmpty(spanId))
            {
                writer.WriteStartObject("span");
                writer.WriteString("id", spanId);
                writer.WriteEndObject();
            }

            // 6. Error object (if Exception present)
            if (logEvent.Exception is not null)
            {
                writer.WriteStartObject("error");
                writer.WriteString("type", logEvent.Exception.GetType().FullName);
                writer.WriteString("message", _exceptionSanitizer.SanitizeMessage(logEvent.Exception.Message));
                if (logEvent.Exception.StackTrace is not null)
                {
                    writer.WriteString("stack_trace", _exceptionSanitizer.SanitizeMessage(logEvent.Exception.StackTrace));
                }
                writer.WriteEndObject();
            }

            // 7. Labels / Custom properties
            writer.WriteStartObject("labels");
            foreach (var (key, val) in logEvent.Properties)
            {
                if (key == "SourceContext")
                {
                    continue;
                }

                writer.WritePropertyName(key);
                if (_dataMasker.IsSensitivePropertyName(key))
                {
                    writer.WriteStringValue("***MASKED***");
                }
                else
                {
                    WriteSanitizedPropertyValue(writer, val, depth: 0);
                }
            }
            writer.WriteEndObject();

            writer.WriteEndObject();
        }

        output.WriteLine(Encoding.UTF8.GetString(memoryStream.GetBuffer(), 0, (int)memoryStream.Length));
    }

    private const int MaxPropertyDepth = 8;

    private void WriteSanitizedPropertyValue(Utf8JsonWriter writer, LogEventPropertyValue value, int depth)
    {
        if (depth >= MaxPropertyDepth)
        {
            writer.WriteStringValue(_exceptionSanitizer.SanitizeMessage(value.ToString().Trim('"')));
            return;
        }

        switch (value)
        {
            case ScalarValue scalar:
                writer.WriteStringValue(_exceptionSanitizer.SanitizeMessage(scalar.Value?.ToString()));
                break;

            case StructureValue structure:
                writer.WriteStartObject();
                foreach (var prop in structure.Properties)
                {
                    writer.WritePropertyName(prop.Name);
                    if (_dataMasker.IsSensitivePropertyName(prop.Name))
                    {
                        writer.WriteStringValue("***MASKED***");
                    }
                    else
                    {
                        WriteSanitizedPropertyValue(writer, prop.Value, depth + 1);
                    }
                }
                writer.WriteEndObject();
                break;

            case DictionaryValue dictionary:
                writer.WriteStartObject();
                foreach (var (dictKey, dictVal) in dictionary.Elements)
                {
                    var keyName = dictKey.Value?.ToString() ?? string.Empty;
                    writer.WritePropertyName(keyName);
                    if (_dataMasker.IsSensitivePropertyName(keyName))
                    {
                        writer.WriteStringValue("***MASKED***");
                    }
                    else
                    {
                        WriteSanitizedPropertyValue(writer, dictVal, depth + 1);
                    }
                }
                writer.WriteEndObject();
                break;

            case SequenceValue sequence:
                writer.WriteStartArray();
                foreach (var item in sequence.Elements)
                {
                    WriteSanitizedPropertyValue(writer, item, depth + 1);
                }
                writer.WriteEndArray();
                break;

            default:
                writer.WriteStringValue(_exceptionSanitizer.SanitizeMessage(value.ToString().Trim('"')));
                break;
        }
    }

    private static string FormatLevel(LogEventLevel level) => level switch
    {
        LogEventLevel.Verbose => "trace",
        LogEventLevel.Debug => "debug",
        LogEventLevel.Information => "info",
        LogEventLevel.Warning => "warn",
        LogEventLevel.Error => "error",
        LogEventLevel.Fatal => "fatal",
        _ => "info"
    };
}
