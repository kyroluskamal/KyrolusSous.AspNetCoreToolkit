global using System.Net;
global using KyrolusSous.ExceptionHandling.Abstractions.Helpers;
global using KyrolusSous.ExceptionHandling.Abstractions.Interfaces;
global using KyrolusSous.ExceptionHandling.Abstractions.Models;
global using Microsoft.Extensions.Options;
global using StackExchange.Redis;

namespace KyrolusSous.ExceptionHandling.Redis;

public sealed class KyrolusRedisExceptionMapper(IOptions<KyrolusExceptionHandlingOptions>? options = null) : IKyrolusExceptionMapper
{
    private const string GenericRedisTimeoutDetail = "A Redis timeout occurred.";
    private const string GenericRedisServerErrorDetail = "A Redis error occurred.";

    private readonly bool includeRawDatabaseErrorDetails = options?.Value.IncludeRawDatabaseErrorDetails ?? false;

    public int Order => -60;

    public bool TryMap(Exception exception, KyrolusErrorContext context, out KyrolusExceptionMapping mapping)
    {
        if (exception is RedisConnectionException or RedisTimeoutException)
        {
            mapping = KyrolusExceptionMapping.Create(
                code: KyrolusErrorCodes.Timeout,
                title: "Redis timeout",
                statusCode: HttpStatusCode.GatewayTimeout,
                detail: includeRawDatabaseErrorDetails ? exception.Message : GenericRedisTimeoutDetail,
                traceId: context.TraceId,
                errors: (exception as IKyrolusExceptionWithErrors)?.GetErrors(),
                metadata: KyrolusMetadataExtractor.Extract(exception))
                .AsTransient();

            return true;
        }

        if (exception is RedisServerException or RedisException)
        {
            mapping = KyrolusExceptionMapping.Create(
                code: KyrolusErrorCodes.ExternalService,
                title: "Redis server error",
                statusCode: HttpStatusCode.BadGateway,
                detail: includeRawDatabaseErrorDetails ? exception.Message : GenericRedisServerErrorDetail,
                traceId: context.TraceId,
                errors: (exception as IKyrolusExceptionWithErrors)?.GetErrors(),
                metadata: KyrolusMetadataExtractor.Extract(exception))
                .AsTransient();

            return true;
        }

        mapping = null!;
        return false;
    }
}
