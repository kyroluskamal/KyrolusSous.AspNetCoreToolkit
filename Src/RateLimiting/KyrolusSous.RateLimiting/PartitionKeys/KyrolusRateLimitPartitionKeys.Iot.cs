using Microsoft.AspNetCore.Http;

namespace KyrolusSous.RateLimiting;

/// <summary>
/// Internet of Things (IoT), Connected Vehicle Telematics, Hardware Fleets, Firmware OTA Rollout, and Sensor Telemetry partitioning strategies.
/// </summary>
public static partial class KyrolusRateLimitPartitionKeys
{
    private static readonly string[] DefaultFirmwareHeaders =
    [
        "X-Firmware-Version",
        "X-Device-Firmware",
        "X-OTA-Version"
    ];

    /// <summary>
    /// Resolves a partition key based on the client device firmware or Over-The-Air (OTA) build version (<c>"fw_v2.4.1"</c>, <c>"fw_unspecified"</c>).
    /// Mitigates Thundering Herd synchronization spikes when millions of distributed IoT edge devices wake up simultaneously to report state following a firmware rollout.
    /// </summary>
    /// <param name="context">The active HTTP context.</param>
    /// <param name="firmwareHeaderCandidates">Optional prioritized list of header names.</param>
    /// <param name="isTrustedProxy">Optional predicate validating whether the immediate connecting remote IP is an authorized reverse proxy.</param>
    /// <returns>The firmware rollout partition key formatted as <c>"fw_{version}"</c>, or <c>"fw_unspecified"</c>.</returns>
    public static string GetFirmwareRolloutGroupKey(
        HttpContext context,
        string[]? firmwareHeaderCandidates = null,
        Func<IPAddress, bool>? isTrustedProxy = null)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!IsTrustedProxy(context, isTrustedProxy))
            return "fw_unspecified";

        var candidates = firmwareHeaderCandidates is { Length: > 0 } ? firmwareHeaderCandidates : DefaultFirmwareHeaders;
        foreach (var header in candidates)
        {
            if (context.Request.Headers.TryGetValue(header, out var val) && !string.IsNullOrWhiteSpace(val))
            {
                var sanitized = SanitizeSegment(val.ToString(), 32);
                if (!string.IsNullOrWhiteSpace(sanitized))
                    return $"fw_{sanitized}";
            }
        }

        return "fw_unspecified";
    }

    /// <summary>
    /// Resolves a compound partition key combining the firmware rollout version with a client partition key.
    /// </summary>
    public static string GetFirmwareRolloutGroupAndClientKey(
        HttpContext context,
        Func<HttpContext, string>? clientKeyResolver = null,
        string[]? firmwareHeaderCandidates = null,
        Func<IPAddress, bool>? isTrustedProxy = null)
    {
        ArgumentNullException.ThrowIfNull(context);

        var fwKey = GetFirmwareRolloutGroupKey(context, firmwareHeaderCandidates, isTrustedProxy);
        var clientKey = clientKeyResolver?.Invoke(context) ?? GetClientIpKey(context);
        return $"{fwKey}:{clientKey}";
    }

    private static readonly string[] DefaultHardwareFleetHeaders =
    [
        "X-Hardware-Model",
        "X-Device-Type",
        "X-Fleet-Type"
    ];

    /// <summary>
    /// Resolves a partition key based on the connected hardware device model or fleet category (<c>"fleet_smart_meter"</c>, <c>"fleet_vehicle_telematics"</c>, <c>"fleet_pos_terminal"</c>).
    /// Segregates mission-critical industrial telemetry from consumer smart home devices.
    /// </summary>
    /// <param name="context">The active HTTP context.</param>
    /// <param name="fleetHeaderCandidates">Optional prioritized list of header names.</param>
    /// <param name="isTrustedProxy">Optional predicate validating whether the immediate connecting remote IP is an authorized reverse proxy.</param>
    /// <returns>The hardware fleet category partition key formatted as <c>"fleet_{model}"</c>, or <c>"fleet_unknown"</c>.</returns>
    public static string GetHardwareFleetCategoryKey(
        HttpContext context,
        string[]? fleetHeaderCandidates = null,
        Func<IPAddress, bool>? isTrustedProxy = null)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!IsTrustedProxy(context, isTrustedProxy))
            return "fleet_unknown";

        var candidates = fleetHeaderCandidates is { Length: > 0 } ? fleetHeaderCandidates : DefaultHardwareFleetHeaders;
        foreach (var header in candidates)
        {
            if (context.Request.Headers.TryGetValue(header, out var val) && !string.IsNullOrWhiteSpace(val))
            {
                var sanitized = SanitizeSegment(val.ToString(), 32);
                if (!string.IsNullOrWhiteSpace(sanitized))
                    return $"fleet_{sanitized}";
            }
        }

        return "fleet_unknown";
    }

    /// <summary>
    /// Resolves a compound partition key combining the hardware fleet category with a client partition key.
    /// </summary>
    public static string GetHardwareFleetCategoryAndClientKey(
        HttpContext context,
        Func<HttpContext, string>? clientKeyResolver = null,
        string[]? fleetHeaderCandidates = null,
        Func<IPAddress, bool>? isTrustedProxy = null)
    {
        ArgumentNullException.ThrowIfNull(context);

        var fleetKey = GetHardwareFleetCategoryKey(context, fleetHeaderCandidates, isTrustedProxy);
        var clientKey = clientKeyResolver?.Invoke(context) ?? GetClientIpKey(context);
        return $"{fleetKey}:{clientKey}";
    }

    /// <summary>
    /// Resolves a partition key based on the sensor telemetry reporting frequency mode (<c>"telemetry_realtime"</c>, <c>"telemetry_power_save"</c>, <c>"telemetry_standard"</c>).
    /// </summary>
    public static string GetTelemetryFrequencyModeKey(HttpContext context, Func<IPAddress, bool>? isTrustedProxy = null)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!IsTrustedProxy(context, isTrustedProxy))
            return "telemetry_standard";

        if (context.Request.Headers.TryGetValue("X-Telemetry-Mode", out var val) ||
            context.Request.Headers.TryGetValue("X-Reporting-Interval", out val))
        {
            var raw = val.ToString().Trim().ToLowerInvariant();
            if (raw is "realtime" or "instant" or "emergency" or "high")
                return "telemetry_realtime";
            if (raw is "powersave" or "power_save" or "battery" or "low")
                return "telemetry_power_save";
        }

        return "telemetry_standard";
    }

    /// <summary>
    /// Resolves a compound partition key combining the telemetry frequency mode with a client partition key.
    /// </summary>
    public static string GetTelemetryFrequencyModeAndClientKey(
        HttpContext context,
        Func<HttpContext, string>? clientKeyResolver = null,
        Func<IPAddress, bool>? isTrustedProxy = null)
    {
        ArgumentNullException.ThrowIfNull(context);

        var modeKey = GetTelemetryFrequencyModeKey(context, isTrustedProxy);
        var clientKey = clientKeyResolver?.Invoke(context) ?? GetClientIpKey(context);
        return $"{modeKey}:{clientKey}";
    }
}
