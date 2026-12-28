namespace KyrolusSous.ExceptionHandling.Runtime.Mapping;

public sealed class KyrolusFrameworkExceptionMapper(IOptions<KyrolusExceptionHandlingOptions>? options = null) : IKyrolusExceptionMapper
{
    private readonly bool includeExceptionDetails = options?.Value.IncludeExceptionDetailsInResponse ?? false;

    public int Order => 0;

    public bool TryMap(Exception exception, KyrolusErrorContext context, out KyrolusExceptionMapping mapping)
    {
        (HttpStatusCode StatusCode, string Code, string Title, string SafeDetail, bool IsTransient, bool ShouldLog)? candidate = exception switch
        {
            UnauthorizedAccessException => (HttpStatusCode.Unauthorized, KyrolusErrorCodes.Unauthorized, "Unauthorized access", "Access to the requested resource is unauthorized.", false, false),
            AuthenticationException => (HttpStatusCode.BadGateway, KyrolusErrorCodes.ExternalService, "SSL authentication failed", "An upstream authentication error occurred.", true, true),
            KeyNotFoundException => (HttpStatusCode.NotFound, KyrolusErrorCodes.NotFound, "Resource key not found", "The requested resource was not found.", false, false),
            TimeoutException => (HttpStatusCode.GatewayTimeout, KyrolusErrorCodes.Timeout, "Operation timeout", "The operation timed out.", true, true),
            TaskCanceledException => (HttpStatusCode.RequestTimeout, KyrolusErrorCodes.Cancelled, "Request cancelled", "The request was cancelled.", true, false),
            OperationCanceledException => (HttpStatusCode.RequestTimeout, KyrolusErrorCodes.Cancelled, "Operation cancelled", "The operation was cancelled.", true, false),
            HttpRequestException httpEx when httpEx.StatusCode.HasValue => (httpEx.StatusCode.Value, KyrolusErrorCodes.ExternalService, "External HTTP request failed", "An external service request failed.", true, true),
            HttpRequestException => (HttpStatusCode.BadGateway, KyrolusErrorCodes.ExternalService, "Upstream HTTP service error", "An upstream HTTP service error occurred.", true, true),
            SocketException => (HttpStatusCode.BadGateway, KyrolusErrorCodes.ExternalService, "Network connection failed", "A network connection error occurred.", true, true),
            JsonException => (HttpStatusCode.BadRequest, KyrolusErrorCodes.InvalidJson, "Invalid JSON payload", "The JSON payload is invalid.", false, false),
            CultureNotFoundException => (HttpStatusCode.BadRequest, KyrolusErrorCodes.BadRequest, "Invalid culture", "The requested culture is invalid.", false, false),
            ArgumentException => (HttpStatusCode.BadRequest, KyrolusErrorCodes.BadRequest, "Invalid argument", "One or more arguments are invalid.", false, false),
            FormatException => (HttpStatusCode.BadRequest, KyrolusErrorCodes.BadRequest, "Invalid format", "The input format is invalid.", false, false),
            NotImplementedException => (HttpStatusCode.NotImplemented, KyrolusErrorCodes.InternalError, "Feature not implemented", "The requested feature is not implemented.", false, true),
            NotSupportedException => (HttpStatusCode.BadRequest, KyrolusErrorCodes.BadRequest, "Operation not supported", "The requested operation is not supported.", false, false),
            _ => null
        };

        if (candidate is null)
        {
            mapping = null!;
            return false;
        }

        var (statusCode, code, title, safeDetail, isTransient, shouldLog) = candidate.Value;

        mapping = KyrolusExceptionMapping.Create(
            code: code,
            title: title,
            statusCode: statusCode,
            errors: (exception as IKyrolusExceptionWithErrors)?.GetErrors(),
            detail: includeExceptionDetails ? exception.Message : safeDetail,
            traceId: context?.TraceId,
            metadata: KyrolusMetadataExtractor.Extract(exception))
            .AsTransient(isTransient)
            .WithLogging(shouldLog);

        return true;
    }
}
