namespace KyrolusSous.Gateway.Yarp.Configuration;

/// <summary>
/// Fluent builder for configuring individual route matching, security policies, timeouts, and URL transforms.
/// </summary>
public sealed class KyrolusRouteBuilder
{
    private const string TrueLiteral = "true";
    private const string FalseLiteral = "false";
    private const string AppendAction = "Append";
    private const string SetAction = "Set";

    private readonly string _routeId;
    private readonly string _clusterId;
    private readonly string _path;
    private readonly List<KyrolusHttpMethod> _methods = [];
    private readonly List<string> _hosts = [];
    private readonly Dictionary<string, string> _metadata = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<KyrolusGatewayTransform> _transforms = [];
    private KyrolusAuthorizationPolicy? _authorizationPolicy;
    private KyrolusCorsPolicy? _corsPolicy;
    private KyrolusRateLimiterPolicy? _rateLimiterPolicy;
    private KyrolusOutputCachePolicy? _outputCachePolicy;
    private TimeSpan? _timeout;
    private long? _maxRequestBodySize;
    private int? _order;
    private bool _autoAllowPreflight = true;
    private readonly List<KyrolusRouteHeader> _headers = [];
    private readonly List<KyrolusRouteQueryParameter> _queryParameters = [];
    private bool _requireTenant;
    private List<string>? _allowedContentTypes;
    private KyrolusIpFilterOptions? _ipFilter;

    /// <summary>
    /// Initializes a new instance of the <see cref="KyrolusRouteBuilder"/> class.
    /// </summary>
    public KyrolusRouteBuilder(string routeId, string clusterId, string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(routeId);
        ArgumentException.ThrowIfNullOrWhiteSpace(clusterId);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        _routeId = routeId;
        _clusterId = clusterId;
        _path = path;
    }

    /// <summary>
    /// Restricts this route to the specified strongly-typed HTTP methods.
    /// </summary>
    /// <param name="methods">Allowed HTTP methods (use <see cref="KyrolusHttpMethod"/> properties like <see cref="KyrolusHttpMethod.Get"/>).</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithMethods(params KyrolusHttpMethod[] methods)
    {
        if (methods is { Length: > 0 })
        {
            _methods.AddRange(methods);
        }
        return this;
    }

    /// <summary>
    /// Restricts this route to the specified HTTP methods.
    /// Methods are automatically normalized to uppercase to conform with RFC 9110.
    /// Use constants from <see cref="KyrolusGatewayHttpMethods"/> or custom verb strings.
    /// </summary>
    public KyrolusRouteBuilder WithMethods(params string[] methods)
    {
        if (methods is { Length: > 0 })
        {
            _methods.AddRange(methods
                .Where(m => !string.IsNullOrWhiteSpace(m))
                .Select(m => KyrolusHttpMethod.From(m)!.Value));
        }
        return this;
    }

    /// <summary>
    /// Restricts this route to the specified strongly-typed HTTP method.
    /// </summary>
    public KyrolusRouteBuilder WithMethod(KyrolusHttpMethod method)
    {
        _methods.Add(method);
        return this;
    }

    /// <summary>
    /// Restricts this route to the specified single HTTP method.
    /// </summary>
    public KyrolusRouteBuilder WithMethod(string method)
    {
        if (!string.IsNullOrWhiteSpace(method))
        {
            _methods.Add(KyrolusHttpMethod.From(method)!.Value);
        }
        return this;
    }

    /// <summary>Restricts this route to HTTP GET requests.</summary>
    public KyrolusRouteBuilder WithGet() => WithMethod(KyrolusHttpMethod.Get);

    /// <summary>Restricts this route to HTTP POST requests.</summary>
    public KyrolusRouteBuilder WithPost() => WithMethod(KyrolusHttpMethod.Post);

    /// <summary>Restricts this route to HTTP PUT requests.</summary>
    public KyrolusRouteBuilder WithPut() => WithMethod(KyrolusHttpMethod.Put);

    /// <summary>Restricts this route to HTTP DELETE requests.</summary>
    public KyrolusRouteBuilder WithDelete() => WithMethod(KyrolusHttpMethod.Delete);

    /// <summary>Restricts this route to HTTP PATCH requests.</summary>
    public KyrolusRouteBuilder WithPatch() => WithMethod(KyrolusHttpMethod.Patch);

    /// <summary>Restricts this route to HTTP HEAD requests.</summary>
    public KyrolusRouteBuilder WithHead() => WithMethod(KyrolusHttpMethod.Head);

    /// <summary>Restricts this route to HTTP OPTIONS requests.</summary>
    public KyrolusRouteBuilder WithOptions() => WithMethod(KyrolusHttpMethod.Options);

    /// <summary>
    /// Restricts this route to the specified incoming client request hostnames / domains (e.g., <c>"api.example.com"</c>, <c>"*.example.com"</c>).
    /// Hostnames are validated using RFC 1123, IPv4/IPv6, and YARP routing rules (rejects URI schemes, slashes, and query strings).
    /// </summary>
    public KyrolusRouteBuilder WithHosts(params string[] hosts)
    {
        if (hosts is { Length: > 0 })
        {
            foreach (var host in hosts)
            {
                if (!string.IsNullOrWhiteSpace(host))
                {
                    _hosts.Add(KyrolusHostValidator.Validate(host, nameof(hosts)));
                }
            }
        }
        return this;
    }

    /// <summary>
    /// Restricts this route to the specified strongly-typed incoming client request hostnames / domains.
    /// </summary>
    public KyrolusRouteBuilder WithHosts(params KyrolusRouteHost[] hosts)
    {
        if (hosts is { Length: > 0 })
        {
            _hosts.AddRange(hosts.Select(h => h.Value));
        }
        return this;
    }

    /// <summary>
    /// Restricts this route to the specified single incoming client request hostname / domain (e.g., <c>"api.example.com"</c>).
    /// Hostnames are validated using RFC 1123, IPv4/IPv6, and YARP routing rules (rejects URI schemes, slashes, and query strings).
    /// </summary>
    public KyrolusRouteBuilder WithHost(string host)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        _hosts.Add(KyrolusHostValidator.Validate(host, nameof(host)));
        return this;
    }

    /// <summary>
    /// Restricts this route to the specified strongly-typed single incoming client request hostname / domain.
    /// </summary>
    public KyrolusRouteBuilder WithHost(KyrolusRouteHost host)
    {
        _hosts.Add(host.Value);
        return this;
    }

    /// <summary>
    /// Restricts this route to requests containing the specified HTTP header matching any of the given values.
    /// Used for canary releases, API versioning, and client targeting.
    /// </summary>
    /// <param name="headerName">The header name (e.g. <c>"X-API-Version"</c>).</param>
    /// <param name="values">Acceptable header values (e.g. <c>"2"</c>, <c>"v2"</c>).</param>
    /// <param name="mode">The match mode (e.g. <c>"ExactHeader"</c>, <c>"HeaderPrefix"</c>, <c>"Exists"</c>, <c>"NotExists"</c>). Defaults to <c>"ExactHeader"</c>.</param>
    /// <param name="isCaseSensitive">Whether value matching is case-sensitive. Defaults to <c>false</c>.</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithHeaderMatch(
        string headerName,
        IReadOnlyList<string>? values = null,
        string mode = "ExactHeader",
        bool isCaseSensitive = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(headerName);
        _headers.Add(new KyrolusRouteHeader
        {
            Name = headerName,
            Values = values,
            Mode = mode,
            IsCaseSensitive = isCaseSensitive
        });
        return this;
    }

    /// <summary>
    /// Restricts this route to requests containing the specified HTTP header matching any of the given values.
    /// </summary>
    /// <param name="headerName">The header name (e.g. <c>"X-API-Version"</c>).</param>
    /// <param name="values">Acceptable header values (e.g. <c>"2"</c>, <c>"v2"</c>).</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithHeaderMatch(string headerName, params string[] values)
        => WithHeaderMatch(headerName, values is { Length: > 0 } ? values.ToList().AsReadOnly() : null, "ExactHeader", false);

    /// <summary>
    /// Restricts this route to requests where the specified HTTP header exists (with any non-empty value).
    /// </summary>
    /// <param name="headerName">The header name.</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithHeaderExists(string headerName)
        => WithHeaderMatch(headerName, values: null, mode: "Exists", isCaseSensitive: false);

    /// <summary>
    /// Restricts this route to requests containing the specified query parameter matching any of the given values.
    /// </summary>
    /// <param name="parameterName">The query string parameter key.</param>
    /// <param name="values">Acceptable query parameter values.</param>
    /// <param name="mode">The match mode (e.g. <c>"Exact"</c>, <c>"Prefix"</c>, <c>"Contains"</c>, <c>"NotContains"</c>, <c>"Exists"</c>). Defaults to <c>"Exact"</c>.</param>
    /// <param name="isCaseSensitive">Whether value matching is case-sensitive. Defaults to <c>false</c>.</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithQueryMatch(
        string parameterName,
        IReadOnlyList<string>? values = null,
        string mode = "Exact",
        bool isCaseSensitive = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(parameterName);
        _queryParameters.Add(new KyrolusRouteQueryParameter
        {
            Name = parameterName,
            Values = values,
            Mode = mode,
            IsCaseSensitive = isCaseSensitive
        });
        return this;
    }

    /// <summary>
    /// Restricts this route to requests containing the specified query parameter matching any of the given values.
    /// </summary>
    /// <param name="parameterName">The query string parameter key.</param>
    /// <param name="values">Acceptable query parameter values.</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithQueryMatch(string parameterName, params string[] values)
        => WithQueryMatch(parameterName, values is { Length: > 0 } ? values.ToList().AsReadOnly() : null, "Exact", false);

    /// <summary>
    /// Restricts this route to requests where the specified query string parameter exists.
    /// </summary>
    /// <param name="parameterName">The query string parameter key.</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithQueryExists(string parameterName)
        => WithQueryMatch(parameterName, values: null, mode: "Exists", isCaseSensitive: false);

    /// <summary>
    /// Strictly requires a valid authenticated multi-tenant context to access this route.
    /// Requests without a verified tenant are rejected at the edge with HTTP 401 Unauthorized.
    /// </summary>
    /// <param name="require">Whether a tenant is required. Defaults to <c>true</c>.</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithRequireTenant(bool require = true)
    {
        _requireTenant = require;
        _metadata[KyrolusGatewayMetadataKeys.Tenant.Required] = require ? TrueLiteral : FalseLiteral;
        return this;
    }

    /// <summary>
    /// Restricts incoming request bodies to the specified Content-Type MIME types (e.g. <c>"application/json"</c>).
    /// Defends against XXE and unexpected deserialization payload attacks by rejecting unsupported types with HTTP 415.
    /// </summary>
    /// <param name="allowedContentTypes">Allowed MIME types (e.g., <c>"application/json"</c>, <c>"text/plain"</c>).</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithAllowedContentTypes(params string[] allowedContentTypes)
    {
        if (allowedContentTypes is { Length: > 0 })
        {
            _allowedContentTypes = [.. allowedContentTypes];
            _metadata[KyrolusGatewayMetadataKeys.ContentType.Allowed] = string.Join(",", allowedContentTypes);
        }
        return this;
    }

    /// <summary>
    /// Configures X-Forwarded-* proxy header transform actions to sanitize client-supplied headers and defend against IP spoofing.
    /// </summary>
    /// <param name="forAction">Action for X-Forwarded-For (<c>"Set"</c>, <c>"Append"</c>, <c>"Off"</c>). Defaults to <c>"Set"</c>.</param>
    /// <param name="protoAction">Action for X-Forwarded-Proto (<c>"Set"</c>, <c>"Append"</c>, <c>"Off"</c>). Defaults to <c>"Set"</c>.</param>
    /// <param name="hostAction">Action for X-Forwarded-Host (<c>"Set"</c>, <c>"Append"</c>, <c>"Off"</c>). Defaults to <c>"Set"</c>.</param>
    /// <param name="prefixAction">Action for X-Forwarded-Prefix (<c>"Set"</c>, <c>"Append"</c>, <c>"Off"</c>). Defaults to <c>"Set"</c>.</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithTransformForwarded(
        string forAction = SetAction,
        string protoAction = SetAction,
        string hostAction = SetAction,
        string prefixAction = SetAction)
    {
        _transforms.Add(new Dictionary<string, string>
        {
            ["X-Forwarded"] = $"{forAction},{protoAction},{hostAction},{prefixAction}"
        });
        return this;
    }

    /// <summary>
    /// Adds a forwarded transform configuring proxy forwarding headers (X-Forwarded-* or RFC 7239 Forwarded).
    /// </summary>
    /// <param name="useXForwarded">Whether to use legacy <c>X-Forwarded-*</c> headers instead of RFC 7239 <c>Forwarded</c>. Defaults to <c>true</c>.</param>
    /// <param name="forFormat">Format for the For header (e.g. <c>"Random"</c>, <c>"Ip"</c>, <c>"IpAndPort"</c>). If null, preserves existing.</param>
    /// <param name="byFormat">Format for the By header (e.g. <c>"Random"</c>, <c>"Ip"</c>). If null, preserves existing.</param>
    /// <param name="host">Whether to enable Host forwarding transform action.</param>
    /// <param name="proto">Whether to enable Proto / Scheme forwarding transform action.</param>
    /// <param name="prefix">Custom header prefix (e.g. <c>"X-Forwarded"</c> or <c>"Forwarded"</c>).</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithTransformForwarded(
        bool useXForwarded = true,
        string? forFormat = null,
        string? byFormat = null,
        bool host = true,
        bool proto = true,
        string? prefix = null)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var key = prefix ?? (useXForwarded ? "X-Forwarded" : "Forwarded");
        var parts = new List<string>();
        if (proto) parts.Add("proto");
        if (host) parts.Add("host");
        if (forFormat != null) parts.Add("for");
        if (byFormat != null) parts.Add("by");

        dict[key] = string.Join(",", parts);
        if (forFormat != null)
        {
            dict["ForFormat"] = forFormat;
        }
        if (byFormat != null)
        {
            dict["ByFormat"] = byFormat;
        }
        if (prefix != null)
        {
            dict["Prefix"] = prefix;
        }

        _transforms.Add(dict);
        return this;
    }

    /// <summary>
    /// Enforces an ASP.NET Core authorization policy on this route at the gateway edge.
    /// </summary>
    public KyrolusRouteBuilder WithAuthorization(KyrolusAuthorizationPolicy policy)
    {
        _authorizationPolicy = policy;
        return this;
    }

    /// <summary>
    /// Explicitly allows anonymous access to this route, bypassing default authorization.
    /// </summary>
    public KyrolusRouteBuilder WithAnonymousAuthorization()
        => WithAuthorization(KyrolusAuthorizationPolicy.Anonymous);

    /// <summary>
    /// Enforces the default authorization policy requiring authenticated callers.
    /// </summary>
    public KyrolusRouteBuilder WithDefaultAuthorization()
        => WithAuthorization(KyrolusAuthorizationPolicy.Default);

    /// <summary>
    /// Enforces an ASP.NET Core CORS policy on this route.
    /// When <paramref name="autoAllowPreflight"/> is <c>true</c> (default) and route HTTP methods are restricted,
    /// <c>"OPTIONS"</c> is automatically added to the allowed methods so CORS preflight requests are not rejected with HTTP 405.
    /// </summary>
    /// <param name="policy">The CORS policy.</param>
    /// <param name="autoAllowPreflight">Whether to automatically permit OPTIONS preflight requests when methods are restricted. Defaults to <c>true</c>.</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithCors(KyrolusCorsPolicy policy, bool autoAllowPreflight = true)
    {
        _corsPolicy = policy;
        _autoAllowPreflight = autoAllowPreflight;
        return this;
    }

    /// <summary>
    /// Explicitly disables CORS processing on this route.
    /// </summary>
    public KyrolusRouteBuilder WithDisabledCors()
        => WithCors(KyrolusCorsPolicy.Disable, autoAllowPreflight: false);

    /// <summary>
    /// Enforces an ASP.NET Core rate limiter policy on this route at the gateway perimeter.
    /// </summary>
    public KyrolusRouteBuilder WithRateLimiter(KyrolusRateLimiterPolicy policy)
    {
        _rateLimiterPolicy = policy;
        return this;
    }

    /// <summary>
    /// Explicitly disables rate limiting on this route.
    /// </summary>
    public KyrolusRouteBuilder WithDisabledRateLimiter()
        => WithRateLimiter(KyrolusRateLimiterPolicy.Disable);

    /// <summary>
    /// Sets a processing timeout for requests matching this route.
    /// </summary>
    public KyrolusRouteBuilder WithTimeout(TimeSpan timeout)
    {
        _timeout = timeout;
        return this;
    }

    /// <summary>
    /// Configures this route for real-time streaming, Server-Sent Events (SSE), or WebSockets.
    /// Extends the route timeout to prevent premature connection drop and marks the route for unbuffered response delivery.
    /// </summary>
    /// <param name="timeout">Optional custom streaming activity timeout. Defaults to 1 hour.</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithStreaming(TimeSpan? timeout = null)
    {
        _timeout = timeout ?? TimeSpan.FromHours(1);
        _metadata[KyrolusGatewayMetadataKeys.Streaming.Enabled] = TrueLiteral;
        return this;
    }

    /// <summary>
    /// Configures whether dangerous HTTP verbs (<c>TRACE</c>, <c>TRACK</c>, <c>CONNECT</c>) should be blocked on this route.
    /// Defends against Cross-Site Tracing (XST - CWE-693) and unauthorized proxy tunneling.
    /// </summary>
    /// <param name="block">Whether to block dangerous verbs. Defaults to <c>true</c>.</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithBlockDangerousVerbs(bool block = true)
    {
        _metadata[KyrolusGatewayMetadataKeys.Verbs.BlockDangerous] = block ? TrueLiteral : FalseLiteral;
        return this;
    }

    /// <summary>
    /// Adds a strongly-typed transform to this route.
    /// </summary>
    /// <param name="transform">The gateway transform to apply.</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithTransform(KyrolusGatewayTransform transform)
    {
        if (transform.Count == 0)
        {
            throw new ArgumentException("Transform dictionary cannot be empty.", nameof(transform));
        }

        _transforms.Add(transform);
        return this;
    }

    /// <summary>
    /// Adds multiple strongly-typed transforms to this route.
    /// </summary>
    /// <param name="transforms">The gateway transforms to apply.</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithTransforms(params KyrolusGatewayTransform[] transforms)
    {
        if (transforms is { Length: > 0 })
        {
            _transforms.AddRange(transforms);
        }
        return this;
    }

    /// <summary>
    /// Adds multiple strongly-typed transforms to this route.
    /// </summary>
    /// <param name="transforms">The collection of gateway transforms to apply.</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithTransforms(IEnumerable<KyrolusGatewayTransform> transforms)
    {
        if (transforms is not null)
        {
            _transforms.AddRange(transforms);
        }
        return this;
    }

    /// <summary>
    /// Adds a path transform that strips the specified prefix from the request URL before forwarding to the backend.
    /// E.g. <c>""/api/orders/123""</c> with prefix <c>""/api""</c> becomes <c>""/orders/123""</c>.
    /// </summary>
    public KyrolusRouteBuilder WithTransformPathRemovePrefix(string prefix)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        _transforms.Add(new Dictionary<string, string> { ["PathRemovePrefix"] = prefix });
        return this;
    }

    /// <summary>
    /// Adds a path transform that prepends the specified prefix to the request URL before forwarding to the backend.
    /// </summary>
    public KyrolusRouteBuilder WithTransformPathPrefix(string prefix)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        _transforms.Add(new Dictionary<string, string> { ["PathPrefix"] = prefix });
        return this;
    }

    /// <summary>
    /// Adds or replaces an HTTP request header forwarded to the upstream backend.
    /// </summary>
    /// <param name="headerName">The name of the header.</param>
    /// <param name="value">The header value to inject.</param>
    /// <param name="action">The transform action: <c>"Set"</c> (default) or <c>"Append"</c>.</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithRequestHeader(string headerName, string value, string action = SetAction)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(headerName);
        ArgumentNullException.ThrowIfNull(value);
        _transforms.Add(new Dictionary<string, string>
        {
            ["RequestHeader"] = headerName,
            [action] = value
        });
        return this;
    }

    /// <summary>
    /// Strips the specified HTTP request header before forwarding the request to the upstream backend.
    /// </summary>
    /// <param name="headerName">The name of the header to remove.</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithRemoveRequestHeader(string headerName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(headerName);
        _transforms.Add(new Dictionary<string, string>
        {
            ["RequestHeaderRemove"] = headerName
        });
        return this;
    }

    /// <summary>
    /// Adds or replaces an HTTP response header returned to the downstream client.
    /// </summary>
    /// <param name="headerName">The name of the header.</param>
    /// <param name="value">The header value to inject.</param>
    /// <param name="action">The transform action: <c>"Set"</c> (default) or <c>"Append"</c>.</param>
    /// <param name="when">When to apply the transform: <c>"Always"</c> (default) or <c>"Success"</c>.</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithResponseHeader(string headerName, string value, string action = SetAction, string when = "Always")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(headerName);
        ArgumentNullException.ThrowIfNull(value);
        _transforms.Add(new Dictionary<string, string>
        {
            ["ResponseHeaderValue"] = headerName,
            [action] = value,
            ["When"] = when
        });
        return this;
    }

    /// <summary>
    /// Strips the specified HTTP response header before returning the response to the downstream client.
    /// </summary>
    /// <param name="headerName">The name of the header to remove.</param>
    /// <param name="when">When to apply the removal: <c>"Always"</c> (default) or <c>"Success"</c>.</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithRemoveResponseHeader(string headerName, string when = "Always")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(headerName);
        _transforms.Add(new Dictionary<string, string>
        {
            ["ResponseHeaderRemove"] = headerName,
            ["When"] = when
        });
        return this;
    }

    /// <summary>
    /// Configures whether the original client <c>Host</c> header is preserved when proxying to the upstream backend.
    /// </summary>
    /// <param name="useOriginal">Whether to forward the original Host header. Defaults to <c>true</c>.</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithOriginalHostHeader(bool useOriginal = true)
    {
        _transforms.Add(new Dictionary<string, string>
        {
            ["RequestHeaderOriginalHost"] = useOriginal ? TrueLiteral : FalseLiteral
        });
        return this;
    }

    /// <summary>
    /// Enforces an ASP.NET Core output caching policy on this route at the gateway edge.
    /// Responses matching this route will be cached at the reverse proxy perimeter according to the policy rules.
    /// </summary>
    /// <param name="policy">The named output cache policy.</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithOutputCache(KyrolusOutputCachePolicy policy)
    {
        _outputCachePolicy = policy;
        return this;
    }

    /// <summary>
    /// Suppresses the injection of the <c>X-Kyrolus-Gateway: Active</c> telemetry response header on this route.
    /// Defends against Information Disclosure (CWE-200) by hiding gateway implementation details from external clients.
    /// </summary>
    /// <param name="suppress">Whether to suppress the telemetry header. Defaults to <c>true</c>.</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithSuppressTelemetryHeader(bool suppress = true)
    {
        _metadata[KyrolusGatewayMetadataKeys.Telemetry.SuppressHeader] = suppress ? TrueLiteral : FalseLiteral;
        return this;
    }

    /// <summary>
    /// Configures whether HTTP method override headers (<c>X-HTTP-Method-Override</c>, <c>X-HTTP-Method</c>) are permitted on this route.
    /// Defends against HTTP Verb Tampering (CWE-287 / CWE-654) by strictly validating the overridden method against declared route methods.
    /// </summary>
    /// <param name="allow">Whether method override is allowed. Defaults to <c>true</c>.</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithAllowMethodOverride(bool allow = true)
    {
        _metadata[KyrolusGatewayMetadataKeys.MethodOverride.Allowed] = allow ? TrueLiteral : FalseLiteral;
        return this;
    }

    /// <summary>
    /// Configures whether verified mTLS client certificate details (Thumbprint, Subject, Issuer) should be forwarded to the backend.
    /// Defends against Client Certificate Spoofing (CWE-295) by stripping untrusted client-supplied headers.
    /// </summary>
    /// <param name="enable">Whether to forward client certificate details. Defaults to <c>true</c>.</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithClientCertForwarding(bool enable = true)
    {
        _metadata[KyrolusGatewayMetadataKeys.ClientCert.Forward] = enable ? TrueLiteral : FalseLiteral;
        return this;
    }

    /// <summary>
    /// Injects a custom <c>Content-Security-Policy</c> (CSP) header on responses matching this route.
    /// Defends against Cross-Site Scripting (XSS) and data injection attacks (CWE-79).
    /// </summary>
    /// <param name="csp">The Content-Security-Policy directive string.</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithContentSecurityPolicy(string csp)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(csp);
        _metadata[KyrolusGatewayMetadataKeys.SecurityHeaders.Csp] = csp;
        return this;
    }

    /// <summary>
    /// Overrides the default <c>X-Frame-Options: DENY</c> header on responses matching this route (e.g. <c>"SAMEORIGIN"</c> for embedded widgets).
    /// </summary>
    /// <param name="frameOptions">The frame options directive (e.g. <c>"SAMEORIGIN"</c> or <c>"DENY"</c>).</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithFrameOptions(string frameOptions)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(frameOptions);
        _metadata[KyrolusGatewayMetadataKeys.SecurityHeaders.FrameOptions] = frameOptions;
        return this;
    }

    /// <summary>
    /// Overrides the default <c>Referrer-Policy</c> header on responses matching this route.
    /// </summary>
    /// <param name="policy">The referrer policy directive (e.g. <c>"no-referrer"</c>, <c>"strict-origin-when-cross-origin"</c>).</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithReferrerPolicy(string policy)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(policy);
        _metadata[KyrolusGatewayMetadataKeys.SecurityHeaders.ReferrerPolicy] = policy;
        return this;
    }

    /// <summary>
    /// Adds a request transform that rewrites the <c>Host</c> header sent to the backend destination to match internal hostnames or SNI requirements.
    /// </summary>
    /// <param name="host">The target internal backend host name (e.g. <c>"order-service.internal:5000"</c>).</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithTransformHost(string host)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        _transforms.Add(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["RequestHeader"] = "Host",
            [SetAction] = host
        });
        return this;
    }

    /// <summary>
    /// Adds a request header transform that sets or appends a header on proxied requests sent to the backend.
    /// </summary>
    /// <param name="headerName">The header name to set or append.</param>
    /// <param name="value">The value of the header.</param>
    /// <param name="append"><c>true</c> to append to existing values; <c>false</c> to overwrite/set.</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithTransformRequestHeader(string headerName, string value, bool append = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(headerName);
        _transforms.Add(new Dictionary<string, string>
        {
            ["RequestHeader"] = headerName,
            [append ? AppendAction : SetAction] = value ?? string.Empty
        });
        return this;
    }

    /// <summary>
    /// Adds a request header transform that removes the specified header from proxied requests before forwarding to the backend.
    /// </summary>
    /// <param name="headerName">The header name to strip.</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithTransformRequestHeaderRemove(string headerName)
        => WithRemoveRequestHeader(headerName);

    /// <summary>
    /// Adds a response header transform that sets or appends a header on responses returned to the client.
    /// </summary>
    /// <param name="headerName">The response header name.</param>
    /// <param name="value">The value to set or append.</param>
    /// <param name="append"><c>true</c> to append to existing values; <c>false</c> to overwrite/set.</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithTransformResponseHeader(string headerName, string value, bool append = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(headerName);
        _transforms.Add(new Dictionary<string, string>
        {
            ["ResponseHeader"] = headerName,
            [append ? AppendAction : SetAction] = value ?? string.Empty
        });
        return this;
    }

    /// <summary>
    /// Adds a response header transform that removes the specified header from responses before delivery to the client.
    /// </summary>
    /// <param name="headerName">The response header name to strip.</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithTransformResponseHeaderRemove(string headerName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(headerName);
        _transforms.Add(new Dictionary<string, string> { ["ResponseHeaderRemove"] = headerName });
        return this;
    }

    /// <summary>
    /// Adds transforms that strip the specified header from both inbound proxied requests and outbound client responses.
    /// Defends against information leakage and header tampering.
    /// </summary>
    /// <param name="headerName">The HTTP header name to strip.</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithStripHeader(string headerName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(headerName);
        WithTransformRequestHeaderRemove(headerName);
        WithTransformResponseHeaderRemove(headerName);
        return this;
    }

    /// <summary>
    /// Adds a query parameter transform that sets or appends a static query parameter on proxied requests.
    /// </summary>
    /// <param name="queryKey">The query string parameter key.</param>
    /// <param name="value">The query string value.</param>
    /// <param name="append"><c>true</c> to append; <c>false</c> to overwrite.</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithTransformQueryValueParameter(string queryKey, string value, bool append = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queryKey);
        _transforms.Add(new Dictionary<string, string>
        {
            ["QueryValueParameter"] = queryKey,
            [append ? AppendAction : SetAction] = value ?? string.Empty
        });
        return this;
    }

    /// <summary>
    /// Adds a query parameter transform that sets or appends a query parameter using a value matched from the route template.
    /// </summary>
    /// <param name="queryKey">The query string parameter key.</param>
    /// <param name="routeKey">The route template parameter name.</param>
    /// <param name="append"><c>true</c> to append; <c>false</c> to overwrite.</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithTransformQueryRouteParameter(string queryKey, string routeKey, bool append = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queryKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(routeKey);
        _transforms.Add(new Dictionary<string, string>
        {
            ["QueryRouteParameter"] = queryKey,
            [append ? AppendAction : SetAction] = routeKey
        });
        return this;
    }

    /// <summary>
    /// Adds a path transform that replaces the request URL with the specified fixed path.
    /// </summary>
    public KyrolusRouteBuilder WithTransformPathSet(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _transforms.Add(new Dictionary<string, string> { ["PathSet"] = path });
        return this;
    }

    /// <summary>
    /// Sets the maximum allowed request body size in bytes for this route.
    /// Defends against denial-of-service (DoS) and memory exhaustion attacks via oversized payloads.
    /// </summary>
    /// <param name="bytes">The maximum payload size in bytes.</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithMaxRequestBodySize(long bytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(bytes);
        _maxRequestBodySize = bytes;
        return this;
    }

    /// <summary>
    /// Attaches custom metadata to the route.
    /// </summary>
    public KyrolusRouteBuilder WithMetadata(string key, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        _metadata[key] = value ?? string.Empty;
        return this;
    }

    /// <summary>
    /// Sets the evaluation order priority for this route. Lower numerical values have higher matching precedence.
    /// Resolves ambiguity when multiple overlapping route templates match the incoming request.
    /// </summary>
    /// <param name="order">The evaluation order number (e.g., 1 for high priority, 100 for fallback catch-all).</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithOrder(int order)
    {
        _order = order;
        return this;
    }

    /// <summary>
    /// Restricts access to this route to the specified client IP addresses or CIDR blocks.
    /// Callers connecting from any other IP will be rejected with HTTP 403 Forbidden.
    /// </summary>
    /// <param name="allowedIpsOrCidrs">Allowed IPv4/IPv6 addresses or CIDR blocks (e.g. <c>"10.0.0.0/8"</c>, <c>"192.168.1.100"</c>).</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithIpAllowlist(params string[] allowedIpsOrCidrs)
    {
        if (allowedIpsOrCidrs is { Length: > 0 })
        {
            var existingBlocked = _ipFilter?.BlockedIpsOrCidrs;
            _ipFilter = new KyrolusIpFilterOptions
            {
                AllowedIpsOrCidrs = allowedIpsOrCidrs.ToList().AsReadOnly(),
                BlockedIpsOrCidrs = existingBlocked
            };
            _metadata[KyrolusGatewayMetadataKeys.IpFilter.Allowed] = string.Join(",", allowedIpsOrCidrs);
        }
        return this;
    }

    /// <summary>
    /// Denies access to this route for the specified client IP addresses or CIDR blocks.
    /// Callers connecting from any blocked IP will be rejected with HTTP 403 Forbidden.
    /// </summary>
    /// <param name="blockedIpsOrCidrs">Blocked IPv4/IPv6 addresses or CIDR blocks (e.g. <c>"203.0.113.50"</c>, <c>"198.51.100.0/24"</c>).</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithIpBlocklist(params string[] blockedIpsOrCidrs)
    {
        if (blockedIpsOrCidrs is { Length: > 0 })
        {
            var existingAllowed = _ipFilter?.AllowedIpsOrCidrs;
            _ipFilter = new KyrolusIpFilterOptions
            {
                AllowedIpsOrCidrs = existingAllowed,
                BlockedIpsOrCidrs = blockedIpsOrCidrs.ToList().AsReadOnly()
            };
            _metadata[KyrolusGatewayMetadataKeys.IpFilter.Blocked] = string.Join(",", blockedIpsOrCidrs);
        }
        return this;
    }

    /// <summary>
    /// Enforces maximum request header count and total header size limits on this route to defend against Slowloris and header DoS attacks (CWE-400).
    /// Requests exceeding either threshold will be rejected with HTTP 431 Request Header Fields Too Large.
    /// </summary>
    /// <param name="maxCount">The maximum number of HTTP headers permitted (e.g. <c>100</c>).</param>
    /// <param name="maxTotalLengthBytes">The maximum combined byte length of header names and values (e.g. <c>32768</c> for 32 KB).</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithMaxHeaderLimits(int maxCount, int maxTotalLengthBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCount);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxTotalLengthBytes);

        _metadata[KyrolusGatewayMetadataKeys.Headers.MaxCount] = maxCount.ToString(CultureInfo.InvariantCulture);
        _metadata[KyrolusGatewayMetadataKeys.Headers.MaxTotalLength] = maxTotalLengthBytes.ToString(CultureInfo.InvariantCulture);
        return this;
    }

    /// <summary>
    /// Configures custom HTTP Strict Transport Security (HSTS) header value for HTTPS responses on this route.
    /// </summary>
    /// <param name="hstsValue">The raw HSTS header value (e.g., <c>"max-age=63072000; includeSubDomains; preload"</c>).</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithHsts(string hstsValue)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hstsValue);
        _metadata[KyrolusGatewayMetadataKeys.SecurityHeaders.Hsts] = hstsValue;
        return this;
    }

    /// <summary>
    /// Configures custom HTTP Strict Transport Security (HSTS) parameters for HTTPS responses on this route.
    /// </summary>
    /// <param name="maxAge">The duration that browsers should remember that this host is only to be accessed using HTTPS.</param>
    /// <param name="includeSubDomains">Whether the rule applies to all of the site's subdomains as well.</param>
    /// <param name="preload">Whether to allow inclusion in the browser HSTS preload list.</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithHsts(TimeSpan maxAge, bool includeSubDomains = true, bool preload = false)
    {
        var seconds = (long)maxAge.TotalSeconds;
        var value = $"max-age={seconds}";
        if (includeSubDomains)
        {
            value += "; includeSubDomains";
        }
        if (preload)
        {
            value += "; preload";
        }
        return WithHsts(value);
    }

    /// <summary>
    /// Configures maintenance mode short-circuiting on this route.
    /// Inbound requests are immediately terminated at the edge with HTTP 503 (or custom code) and standard ProblemDetails without proxying to upstream services.
    /// </summary>
    /// <param name="statusCode">The HTTP status code to return. Defaults to 503 Service Unavailable.</param>
    /// <param name="message">Optional custom maintenance announcement message.</param>
    /// <param name="retryAfterSeconds">Optional estimated maintenance duration in seconds to populate the standard <c>Retry-After</c> header.</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithMaintenanceMode(int statusCode = 503, string? message = null, int? retryAfterSeconds = null)
    {
        _metadata[KyrolusGatewayMetadataKeys.Maintenance.Enabled] = TrueLiteral;
        _metadata[KyrolusGatewayMetadataKeys.Maintenance.StatusCode] = statusCode.ToString(CultureInfo.InvariantCulture);

        if (!string.IsNullOrWhiteSpace(message))
        {
            _metadata[KyrolusGatewayMetadataKeys.Maintenance.Message] = message;
        }

        if (retryAfterSeconds.HasValue && retryAfterSeconds.Value >= 0)
        {
            _metadata[KyrolusGatewayMetadataKeys.Maintenance.RetryAfterSeconds] = retryAfterSeconds.Value.ToString(CultureInfo.InvariantCulture);
        }

        return this;
    }

    /// <summary>
    /// Configures mock response short-circuiting on this route.
    /// Returns simulated static JSON/text responses directly from the gateway edge for frontend integration and offline testing.
    /// </summary>
    /// <param name="responseBody">The static payload body string to return (e.g. JSON document).</param>
    /// <param name="statusCode">The HTTP status code. Defaults to 200 OK.</param>
    /// <param name="contentType">The MIME content type. Defaults to <c>"application/json"</c>.</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithMockResponse(string responseBody, int statusCode = 200, string contentType = "application/json")
    {
        ArgumentNullException.ThrowIfNull(responseBody);
        _metadata[KyrolusGatewayMetadataKeys.Mock.Enabled] = TrueLiteral;
        _metadata[KyrolusGatewayMetadataKeys.Mock.StatusCode] = statusCode.ToString(CultureInfo.InvariantCulture);
        _metadata[KyrolusGatewayMetadataKeys.Mock.ResponseBody] = responseBody;
        _metadata[KyrolusGatewayMetadataKeys.Mock.ContentType] = string.IsNullOrWhiteSpace(contentType) ? "application/json" : contentType;
        return this;
    }

    /// <summary>
    /// Enforces Edge API Key authentication on this route.
    /// Requests lacking a valid API key in the specified header or query parameter are rejected with HTTP 401 Unauthorized before reaching backend services.
    /// </summary>
    /// <param name="headerName">The HTTP header name containing the API key. Defaults to <c>"X-Api-Key"</c>.</param>
    /// <param name="allowedKeys">Optional static allowlist of valid API keys for edge verification.</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithApiKeyRequired(string headerName = "X-Api-Key", params string[] allowedKeys)
    {
        _metadata[KyrolusGatewayMetadataKeys.ApiKey.Required] = TrueLiteral;
        _metadata[KyrolusGatewayMetadataKeys.ApiKey.HeaderName] = string.IsNullOrWhiteSpace(headerName) ? "X-Api-Key" : headerName;

        if (allowedKeys is { Length: > 0 })
        {
            _metadata[KyrolusGatewayMetadataKeys.ApiKey.AllowedKeys] = string.Join(",", allowedKeys.Where(k => !string.IsNullOrWhiteSpace(k)));
        }

        return this;
    }

    /// <summary>
    /// Enforces Edge API Key authentication on this route with explicit control over query string parameter fallback.
    /// </summary>
    /// <param name="headerName">The HTTP header name containing the API key.</param>
    /// <param name="allowQueryParameter">Whether to permit passing the API key via URL query string. Set to <c>false</c> in strict enterprise environments.</param>
    /// <param name="allowedKeys">Optional static allowlist of valid API keys for edge verification.</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithApiKeyRequired(string headerName, bool allowQueryParameter, params string[] allowedKeys)
    {
        WithApiKeyRequired(headerName, allowedKeys);
        _metadata[KyrolusGatewayMetadataKeys.ApiKey.AllowQueryParameter] = allowQueryParameter ? TrueLiteral : FalseLiteral;
        return this;
    }

    /// <summary>
    /// Configures edge response caching for idempotent requests (GET, HEAD) on this route.
    /// Caches successful upstream responses in memory to dramatically decrease latency and downstream load.
    /// </summary>
    /// <param name="durationSeconds">The cache Time-To-Live (TTL) duration in seconds. Defaults to 60.</param>
    /// <param name="varyByHeaders">Optional non-sensitive HTTP request headers to vary the cache entry by (e.g., <c>"Accept-Language"</c>, <c>"Accept-Encoding"</c>). Do not use client-spoofable identity or tenant headers.</param>
    /// <param name="varyByQueryKeys">Optional query string parameter keys to vary the cache entry by.</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithEdgeCache(int durationSeconds = 60, string[]? varyByHeaders = null, string[]? varyByQueryKeys = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(durationSeconds);
        _metadata[KyrolusGatewayMetadataKeys.Cache.Enabled] = TrueLiteral;
        _metadata[KyrolusGatewayMetadataKeys.Cache.DurationSeconds] = durationSeconds.ToString(CultureInfo.InvariantCulture);

        if (varyByHeaders is { Length: > 0 })
        {
            _metadata[KyrolusGatewayMetadataKeys.Cache.VaryByHeaders] = string.Join(",", varyByHeaders.Where(h => !string.IsNullOrWhiteSpace(h)));
        }

        if (varyByQueryKeys is { Length: > 0 })
        {
            _metadata[KyrolusGatewayMetadataKeys.Cache.VaryByQueryKeys] = string.Join(",", varyByQueryKeys.Where(q => !string.IsNullOrWhiteSpace(q)));
        }

        return this;
    }

    /// <summary>
    /// Configures smart request retry and destination failover parameters for this route.
    /// Automatically retries failed requests on alternative destinations when transient network failures or 502/503/504 errors occur.
    /// </summary>
    /// <param name="maxRetries">Maximum retry attempts. Defaults to 2.</param>
    /// <param name="backoffMs">Delay in milliseconds between attempts. Defaults to 100.</param>
    /// <param name="retryableStatusCodes">Optional HTTP status codes eligible for retry. Defaults to 502, 503, 504.</param>
    /// <param name="idempotentOnly">Whether to restrict retries to idempotent verbs (GET, HEAD, PUT, DELETE). Defaults to <c>true</c>.</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithRetryPolicy(
        int maxRetries = 2,
        int backoffMs = 100,
        int[]? retryableStatusCodes = null,
        bool idempotentOnly = true)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxRetries);
        ArgumentOutOfRangeException.ThrowIfNegative(backoffMs);

        _metadata[KyrolusGatewayMetadataKeys.Retry.MaxRetries] = maxRetries.ToString(CultureInfo.InvariantCulture);
        _metadata[KyrolusGatewayMetadataKeys.Retry.BackoffMs] = backoffMs.ToString(CultureInfo.InvariantCulture);
        _metadata[KyrolusGatewayMetadataKeys.Retry.IdempotentOnly] = idempotentOnly ? TrueLiteral : FalseLiteral;

        if (retryableStatusCodes is { Length: > 0 })
        {
            _metadata[KyrolusGatewayMetadataKeys.Retry.RetryableStatusCodes] = string.Join(",", retryableStatusCodes);
        }

        return this;
    }

    /// <summary>
    /// Enables canary header routing on this route, allowing clients to explicitly target specific destinations using the specified header.
    /// </summary>
    /// <param name="headerName">The request header containing the target destination identifier. Defaults to <c>"X-Canary-Destination"</c>.</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public KyrolusRouteBuilder WithCanaryHeader(string headerName = "X-Canary-Destination")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(headerName);
        _metadata[KyrolusGatewayMetadataKeys.Weighted.Weight] = "1";
        _metadata[KyrolusGatewayMetadataKeys.Weighted.CanaryHeader] = headerName.Trim();
        return this;
    }

    /// <summary>
    /// Builds and returns the configured <see cref="KyrolusGatewayRoute"/> instance.
    /// </summary>
    public KyrolusGatewayRoute Build()
    {
        if (_corsPolicy is not null &&
            _corsPolicy != KyrolusCorsPolicy.Disable &&
            _autoAllowPreflight &&
            _methods.Count > 0 &&
            !_methods.Contains(KyrolusHttpMethod.Options))
        {
            _methods.Add(KyrolusHttpMethod.Options);
        }

        return new KyrolusGatewayRoute
        {
            RouteId = _routeId,
            ClusterId = _clusterId,
            Match = new KyrolusGatewayRouteMatch
            {
                Path = _path,
                Methods = _methods.Count > 0 ? _methods.AsReadOnly() : null,
                Hosts = _hosts.Count > 0 ? _hosts.AsReadOnly() : null,
                Headers = _headers.Count > 0 ? _headers.AsReadOnly() : null,
                QueryParameters = _queryParameters.Count > 0 ? _queryParameters.AsReadOnly() : null
            },
            AuthorizationPolicy = _authorizationPolicy,
            CorsPolicy = _corsPolicy,
            RateLimiterPolicy = _rateLimiterPolicy,
            OutputCachePolicy = _outputCachePolicy,
            Timeout = _timeout,
            MaxRequestBodySize = _maxRequestBodySize,
            Order = _order,
            IpFilter = _ipFilter,
            RequireTenant = _requireTenant,
            AllowedContentTypes = _allowedContentTypes is { Count: > 0 } ? _allowedContentTypes.AsReadOnly() : null,
            Transforms = _transforms.Count > 0 ? _transforms.AsReadOnly() : null,
            Metadata = _metadata.Count > 0 ? _metadata : null
        };
    }
}
