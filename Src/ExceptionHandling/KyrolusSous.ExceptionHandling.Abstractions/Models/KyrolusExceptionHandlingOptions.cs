namespace KyrolusSous.ExceptionHandling.Abstractions.Models;

/// <summary>
/// Configuration options for the exception handling pipeline, shared by the runtime middleware and every
/// exception mapper package (EF Core, Marten, Redis, FluentValidation, ...).
/// </summary>
public sealed class KyrolusExceptionHandlingOptions
{
    /// <summary>Gets or sets whether to include detailed exception stack traces in HTTP responses.</summary>
    public bool IncludeExceptionDetailsInResponse { get; set; }

    /// <summary>Gets or sets whether to automatically include exception details when running in the Development environment. Defaults to <c>true</c>.</summary>
    public bool IncludeExceptionDetailsInDevelopment { get; set; } = true;

    /// <summary>Gets or sets whether to include the activity TraceId in error response envelopes. Defaults to <c>true</c>.</summary>
    public bool IncludeTraceId { get; set; } = true;

    /// <summary>Gets or sets whether to extract and return correlation IDs in error responses. Defaults to <c>true</c>.</summary>
    public bool IncludeCorrelationId { get; set; } = true;

    /// <summary>Gets or sets whether to capture ambient request context metadata (path, method, user, tenant). Defaults to <c>true</c>.</summary>
    public bool IncludeContextMetadata { get; set; } = true;

    /// <summary>Gets or sets the HTTP request header name used to look up correlation IDs. Defaults to <c>"X-Correlation-ID"</c>.</summary>
    public string CorrelationIdHeaderName { get; set; } = "X-Correlation-ID";

    /// <summary>Gets or sets the claim type used to identify the current user ID. Defaults to <see cref="ClaimTypes.NameIdentifier"/>.</summary>
    public string? UserIdClaimType { get; set; } = ClaimTypes.NameIdentifier;

    /// <summary>Gets or sets the claim type used to identify the current tenant ID. Defaults to <c>"tenant_id"</c>.</summary>
    public string? TenantIdClaimType { get; set; } = "tenant_id";

    /// <summary>Gets or sets whether to log exceptions that were successfully mapped and handled. Defaults to <c>false</c>.</summary>
    public bool LogHandledExceptions { get; set; }

    /// <summary>Gets or sets whether to log unhandled 500 crashes. Defaults to <c>true</c>.</summary>
    public bool LogUnhandledExceptions { get; set; } = true;

    /// <summary>
    /// Gets or sets whether to strictly enforce that all domain error codes must be pre-registered in <see cref="KyrolusErrorCodeRegistry"/>.
    /// </summary>
    public bool EnforceErrorCodeRegistry { get; set; }

    /// <summary>Gets or sets the delegate that chooses the log level for a given exception mapping.</summary>
    public Func<KyrolusExceptionMapping, Exception, LogLevel> LogLevelSelector { get; set; } = (mapping, _) =>
        (int)mapping.StatusCode >= 500 ? LogLevel.Error : LogLevel.Warning;

    /// <summary>Gets the set of exception types that should be excluded from server-side logging.</summary>
    public HashSet<Type> IgnoredExceptionLogTypes { get; } = [];

    /// <summary>Gets or sets whether to sanitize sensitive keys from metadata dictionaries. Defaults to <c>true</c>.</summary>
    public bool SanitizeMetadata { get; set; } = true;

    /// <summary>Gets the set of sensitive keys to scrub from response metadata.</summary>
    public HashSet<string> SensitiveMetadataKeys { get; } = new(StringComparer.OrdinalIgnoreCase)
    {
        "password",
        "passwd",
        "passphrase",
        "pwd",
        "secret",
        "token",
        "authorization",
        "cookie",
        "set-cookie",
        "api-key",
        "api_key",
        "apikey",
        "access_token",
        "refresh_token",
        "accesskey",
        "access_key",
        "accountkey",
        "sharedaccesskey",
        "sharedaccesssignature",
        "jwt",
        "connectionstring",
        "connection_string",
        "connection-string",
        "client_secret",
        "clientsecret",
        "private_key",
        "private-key",
        "privatekey",
        "credential",
        "ssn",
        "social_security",
        "creditcard",
        "credit_card",
        "credit-card",
        "cvv"
    };

    /// <summary>Gets or sets an optional allowlist of permitted metadata keys. If set, only keys in this set are preserved.</summary>
    public HashSet<string>? MetadataAllowList { get; set; }

    /// <summary>
    /// Gets or sets whether exception mappers for third-party data stores (EF Core, Marten, Redis, ...) may include
    /// the raw provider error text in the client-facing detail. Defaults to <see langword="false"/>, since provider
    /// messages commonly embed table, column, and constraint names. Enable only in trusted/internal environments.
    /// </summary>
    public bool IncludeRawDatabaseErrorDetails { get; set; }

    /// <summary>
    /// Configures the options to suppress logging for noisy cancellation exceptions
    /// (<see cref="OperationCanceledException"/> and <see cref="TaskCanceledException"/>).
    /// </summary>
    /// <returns>The current options instance for chaining.</returns>
    public KyrolusExceptionHandlingOptions IgnoreCommonNoisyExceptions()
    {
        IgnoredExceptionLogTypes.Add(typeof(OperationCanceledException));
        IgnoredExceptionLogTypes.Add(typeof(TaskCanceledException));
        return this;
    }

    /// <summary>
    /// Suppresses server logging for a specific exception type.
    /// </summary>
    /// <typeparam name="TException">The exception type to ignore.</typeparam>
    /// <returns>The current options instance for chaining.</returns>
    public KyrolusExceptionHandlingOptions IgnoreLoggingFor<TException>() where TException : Exception
    {
        IgnoredExceptionLogTypes.Add(typeof(TException));
        return this;
    }

    /// <summary>
    /// Suppresses server logging for a specific exception type.
    /// </summary>
    /// <param name="exceptionType">The exception type to ignore.</param>
    /// <returns>The current options instance for chaining.</returns>
    public KyrolusExceptionHandlingOptions IgnoreLoggingFor(Type exceptionType)
    {
        ArgumentNullException.ThrowIfNull(exceptionType);
        IgnoredExceptionLogTypes.Add(exceptionType);
        return this;
    }
}
