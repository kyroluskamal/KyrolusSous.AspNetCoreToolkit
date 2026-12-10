namespace KyrolusSous.Gateway.Yarp.Configuration;

using System.Globalization;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Http;
using KyrolusSous.Gateway.Abstractions;

/// <summary>
/// Custom YARP load balancing policy that distributes traffic across destination replicas proportionally to their configured weights.
/// Enables canary releases, progressive rollouts, and weighted traffic splitting across heterogeneous instances.
/// </summary>
public sealed class KyrolusWeightedLoadBalancingPolicy : ILoadBalancingPolicy
{
    /// <inheritdoc />
    public string Name => KyrolusLoadBalancingPolicies.Weighted;

    /// <inheritdoc />
    public DestinationState? PickDestination(
        HttpContext context,
        ClusterState cluster,
        IReadOnlyList<DestinationState> availableDestinations)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(availableDestinations);

        if (availableDestinations.Count == 0)
        {
            return null;
        }

        if (availableDestinations.Count == 1)
        {
            return availableDestinations[0];
        }

        // 1. Check for Canary Header Routing override if enabled on the route (or in standalone unit tests without a YARP Route feature)
        var proxyFeature = context.Features.Get<IReverseProxyFeature>();
        var routeConfig = proxyFeature?.Route?.Config;
        string? canaryHeaderName = null;

        if (routeConfig is null)
        {
            canaryHeaderName = "X-Canary-Destination";
        }
        else if (routeConfig.Metadata != null &&
                 routeConfig.Metadata.TryGetValue(KyrolusGatewayMetadataKeys.Weighted.CanaryHeader, out var configuredHeader) &&
                 !string.IsNullOrWhiteSpace(configuredHeader))
        {
            canaryHeaderName = configuredHeader;
        }

        if (!string.IsNullOrWhiteSpace(canaryHeaderName) &&
            context.Request.Headers.TryGetValue(canaryHeaderName, out var canaryTarget) &&
            !string.IsNullOrWhiteSpace(canaryTarget))
        {
            var matchedCanary = availableDestinations.FirstOrDefault(
                d => string.Equals(d.DestinationId, canaryTarget, StringComparison.OrdinalIgnoreCase));
            if (matchedCanary != null)
            {
                return matchedCanary;
            }
        }

        // 2. Compute cumulative weights for random weighted selection
        var weights = new int[availableDestinations.Count];
        long totalWeight = 0;

        for (var i = 0; i < availableDestinations.Count; i++)
        {
            var dest = availableDestinations[i];
            var weight = 1;

            if (dest.Model.Config.Metadata != null &&
                dest.Model.Config.Metadata.TryGetValue(KyrolusGatewayMetadataKeys.Weighted.Weight, out var rawWeight) &&
                int.TryParse(rawWeight, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedWeight) &&
                parsedWeight > 0)
            {
                weight = parsedWeight;
            }

            weights[i] = weight;
            totalWeight += weight;
        }

        if (totalWeight <= 0)
        {
            return availableDestinations[0];
        }

        // 3. Cryptographically uniform weighted random selection without lock contention or int32 overflow
        long randomValue;
        if (totalWeight <= int.MaxValue)
        {
            randomValue = RandomNumberGenerator.GetInt32(0, (int)totalWeight);
        }
        else
        {
            Span<byte> randomBytes = stackalloc byte[8];
            RandomNumberGenerator.Fill(randomBytes);
            randomValue = (long)(BitConverter.ToUInt64(randomBytes) % (ulong)totalWeight);
        }

        long cumulative = 0;

        for (var i = 0; i < availableDestinations.Count; i++)
        {
            cumulative += weights[i];
            if (randomValue < cumulative)
            {
                return availableDestinations[i];
            }
        }

        return availableDestinations[^1];
    }
}
