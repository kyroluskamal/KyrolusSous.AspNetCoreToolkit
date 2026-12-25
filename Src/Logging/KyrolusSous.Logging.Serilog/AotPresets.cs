using KyrolusSous.Logging.Core.Masking;
using KyrolusSous.Logging.Serilog.Formatters;
using KyrolusSous.Logging.Serilog.Theming;
using Serilog.Configuration;
using Serilog.Formatting;

namespace KyrolusSous.Logging.Serilog;

/// <summary>
/// Provides helper methods to configure AOT-friendly logging without reflection.
/// </summary>
public static class AotPresets
{
    private static readonly Action<LoggerEnrichmentConfiguration> DefaultAotFromLogContext = enrich => enrich.FromLogContext();

    /// <summary>
    /// Disables reflection discovery and registers console and file sinks using the current options/formatter settings.
    /// </summary>
    public static void UseAotDefaults(this LoggingOptions options, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(environment);

        if (options.AotDefaultsApplied)
        {
            return;
        }

        options.UseReflectionDiscovery = false;

        if (!options.AotEnricherRegistrations.Contains(DefaultAotFromLogContext))
        {
            options.AotEnricherRegistrations.Insert(0, DefaultAotFromLogContext);
        }

        var masker = new KyrolusSensitiveDataMasker(options.CustomSensitiveKeywords);

        options.AotSinkRegistrations.Insert(0, cfg =>
        {
            ITextFormatter formatter = options.EnableEcsFormatting
                ? new KyrolusEcsJsonFormatter(dataMasker: masker)
                : new CustomTextFormatter(
                    options.FormatterOptionsBySink.GetValueOrDefault("Console", options.DefaultFormatterOptions),
                    dataMasker: masker);

            cfg.WriteTo.Console(formatter: formatter);
        });

        options.AotSinkRegistrations.Add(cfg =>
        {
            var filePath = Path.Combine(environment.ContentRootPath, "Logs", "log-.txt");
            if (options.EnableEcsFormatting)
            {
                cfg.WriteTo.File(
                    formatter: new KyrolusEcsJsonFormatter(dataMasker: masker),
                    path: filePath,
                    rollingInterval: RollingInterval.Day);
            }
            else
            {
                cfg.WriteTo.File(
                    path: filePath,
                    rollingInterval: RollingInterval.Day,
                    outputTemplate: options.DefaultOutputTemplate);
            }
        });

        options.AotDefaultsApplied = true;
    }
}
