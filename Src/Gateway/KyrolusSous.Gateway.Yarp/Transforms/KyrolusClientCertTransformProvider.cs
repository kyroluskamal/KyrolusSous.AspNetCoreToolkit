using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace KyrolusSous.Gateway.Yarp.Transforms;

/// <summary>
/// YARP transform provider that defends against Client Certificate Spoofing (CWE-295) in zero-trust architectures
/// by stripping untrusted client-supplied certificate headers and securely forwarding authentic mTLS connection details.
/// </summary>
public sealed class KyrolusClientCertTransformProvider : ITransformProvider
{
    private const string ClientAuthEkuOid = "1.3.6.1.5.5.7.3.2";

    private static readonly string[] UntrustedCertHeaders =
    [
        "X-Client-Cert",
        "X-Client-Cert-Thumbprint",
        "X-Client-Cert-Subject",
        "X-Client-Cert-Issuer",
        "X-SSL-Client-Verify",
        "X-SSL-Client-S-DN",
        "X-ARR-ClientCert",
        "X-Forwarded-Client-Cert"
    ];

    /// <inheritdoc />
    public void ValidateRoute(TransformRouteValidationContext context)
    {
        if (context.Route.Metadata?.TryGetValue(KyrolusGatewayMetadataKeys.ClientCert.Forward, out var val) == true &&
            !string.IsNullOrWhiteSpace(val) &&
            !bool.TryParse(val, out _))
        {
            context.Errors.Add(new ArgumentException($"Route '{context.Route.RouteId}' has invalid metadata '{KyrolusGatewayMetadataKeys.ClientCert.Forward}' value '{val}'. Expected 'true' or 'false'."));
        }
    }

    /// <inheritdoc />
    public void ValidateCluster(TransformClusterValidationContext context) { }

    /// <summary>
    /// Attaches the client certificate security transform to the YARP transform pipeline.
    /// </summary>
    /// <param name="context">The transform builder context.</param>
    public void Apply(TransformBuilderContext context)
    {
        var metadata = context.Route?.Metadata;
        var forwardClientCert = metadata != null &&
                                metadata.TryGetValue(KyrolusGatewayMetadataKeys.ClientCert.Forward, out var val) &&
                                bool.TryParse(val, out var isForward) && isForward;

        context.AddRequestTransform(transformContext =>
        {
            if (KyrolusCorrelationTransformProvider.IsShortCircuited(transformContext.HttpContext))
            {
                return ValueTask.CompletedTask;
            }

            StripUntrustedHeaders(transformContext.ProxyRequest);

            if (forwardClientCert)
            {
                InjectClientCertificateHeaders(
                    transformContext.ProxyRequest,
                    transformContext.HttpContext,
                    transformContext.HttpContext.Connection.ClientCertificate);
            }

            return ValueTask.CompletedTask;
        });
    }

    private static void StripUntrustedHeaders(HttpRequestMessage proxyRequest)
    {
        for (var i = 0; i < UntrustedCertHeaders.Length; i++)
        {
            proxyRequest.Headers.Remove(UntrustedCertHeaders[i]);
        }
    }

    private static void InjectClientCertificateHeaders(
        HttpRequestMessage proxyRequest,
        HttpContext httpContext,
        X509Certificate2? clientCert)
    {
        if (!IsVerifiedClientCertificate(httpContext, clientCert))
        {
            return;
        }

        AddHeaderIfNotEmpty(proxyRequest, "X-Client-Cert-Thumbprint", clientCert!.Thumbprint);
        AddHeaderIfNotEmpty(proxyRequest, "X-Client-Cert-Subject", clientCert.Subject);
        AddHeaderIfNotEmpty(proxyRequest, "X-Client-Cert-Issuer", clientCert.Issuer);
    }

    private static bool IsVerifiedClientCertificate(HttpContext httpContext, X509Certificate2? clientCert)
    {
        if (clientCert is null)
        {
            return false;
        }

        var now = DateTime.UtcNow;
        if (now < clientCert.NotBefore.ToUniversalTime() || now > clientCert.NotAfter.ToUniversalTime())
        {
            return false;
        }

        // If ASP.NET Core Certificate Authentication already authenticated the principal on this request, honor that verified identity
        if (httpContext.User?.Identity is { IsAuthenticated: true } identity &&
            string.Equals(identity.AuthenticationType, "Certificate", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Otherwise enforce full X.509 chain, Client Authentication EKU, and revocation verification
        using var chain = new X509Chain();
        chain.ChainPolicy.RevocationMode = X509RevocationMode.Online;
        chain.ChainPolicy.RevocationFlag = X509RevocationFlag.ExcludeRoot;
        chain.ChainPolicy.VerificationFlags = X509VerificationFlags.NoFlag;
        chain.ChainPolicy.VerificationTime = now;
        chain.ChainPolicy.ApplicationPolicy.Add(new Oid(ClientAuthEkuOid));

        return chain.Build(clientCert);
    }

    private static void AddHeaderIfNotEmpty(HttpRequestMessage request, string name, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            request.Headers.TryAddWithoutValidation(name, value);
        }
    }
}
