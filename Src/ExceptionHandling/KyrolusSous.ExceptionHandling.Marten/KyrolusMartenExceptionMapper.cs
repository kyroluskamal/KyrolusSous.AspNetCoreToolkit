using System.Net;
using JasperFx;
using JasperFx.Events;
using KyrolusSous.ExceptionHandling.Abstractions.Helpers;
using KyrolusSous.ExceptionHandling.Abstractions.Interfaces;
using KyrolusSous.ExceptionHandling.Abstractions.Models;
using Marten.Exceptions;
using Microsoft.Extensions.Options;
using Npgsql;

namespace KyrolusSous.ExceptionHandling.Marten;

/// <summary>
/// Maps Marten document database and Event Sourcing exceptions into standardized RFC 7807 problem mappings.
/// </summary>
/// <remarks>
/// <para><b>Use Case 1 (Event Sourcing Stream Concurrency):</b></para>
/// Maps <see cref="ConcurrentUpdateException"/> to HTTP 409 Conflict with transient retry flag.
/// <para><b>Use Case 2 (Stream Collision / Existing ID):</b></para>
/// Maps <see cref="ExistingStreamIdCollisionException"/> to HTTP 409 Conflict.
/// <para><b>Use Case 3 (Missing Event Stream):</b></para>
/// Maps <see cref="NonExistentStreamException"/> to HTTP 404 Not Found.
/// <para><b>Use Case 4 (PostgreSQL Unique Constraints):</b></para>
/// Translates <see cref="MartenCommandException"/> containing PostgreSQL unique violations (<c>23505</c>) to HTTP 409 Conflict.
/// </remarks>
/// <example>
/// <code>
/// // Registration in Program.cs:
/// builder.Services.AddKyrolusMartenExceptionHandling();
/// </code>
/// </example>
/// <param name="options">
/// Options controlling whether the client-facing detail includes the raw provider error text. See
/// <see cref="KyrolusExceptionHandlingOptions.IncludeRawDatabaseErrorDetails"/>.
/// </param>
public sealed class KyrolusMartenExceptionMapper(IOptions<KyrolusExceptionHandlingOptions>? options = null) : IKyrolusExceptionMapper
{
    private const string GenericDatabaseErrorDetail = "A database error occurred.";

    private readonly bool includeRawDatabaseErrorDetails = options?.Value.IncludeRawDatabaseErrorDetails ?? false;

    /// <summary>
    /// Gets the mapper order (-50 to execute before general fallback mappers).
    /// </summary>
    public int Order => -50;

    /// <summary>
    /// Attempts to map Marten document DB and Event Sourcing exceptions into <see cref="KyrolusExceptionMapping"/>.
    /// </summary>
    /// <param name="exception">The caught exception.</param>
    /// <param name="context">Ambient request context.</param>
    /// <param name="mapping">The mapped error result.</param>
    /// <returns><c>true</c> if mapped; otherwise, <c>false</c>.</returns>
    public bool TryMap(Exception exception, KyrolusErrorContext context, out KyrolusExceptionMapping mapping)
    {
        var fullName = exception.GetType().FullName ?? string.Empty;
        var isMartenOrJasperFx = fullName.StartsWith("Marten.", StringComparison.Ordinal)
            || fullName.StartsWith("JasperFx.", StringComparison.Ordinal);

        if (exception is ConcurrentUpdateException ||
            (isMartenOrJasperFx && (fullName.Contains("ConcurrencyException", StringComparison.Ordinal) ||
                fullName.Contains("ConcurrentUpdateException", StringComparison.Ordinal))))
        {
            mapping = KyrolusExceptionMapping.Create(
                code: KyrolusErrorCodes.ConcurrencyConflict,
                title: "Concurrency conflict",
                statusCode: HttpStatusCode.Conflict,
                detail: includeRawDatabaseErrorDetails ? exception.Message : "A concurrency conflict occurred.",
                traceId: context?.TraceId,
                errors: (exception as IKyrolusExceptionWithErrors)?.GetErrors(),
                metadata: KyrolusMetadataExtractor.Extract(exception))
                .AsTransient();

            return true;
        }

        if (exception is ExistingStreamIdCollisionException ||
            (isMartenOrJasperFx && (fullName.Contains("CollisionException", StringComparison.Ordinal) ||
                fullName.Contains("DocumentAlreadyExists", StringComparison.Ordinal))))
        {
            mapping = KyrolusExceptionMapping.Create(
                code: KyrolusErrorCodes.Conflict,
                title: "Resource conflict",
                statusCode: HttpStatusCode.Conflict,
                detail: includeRawDatabaseErrorDetails ? exception.Message : "A resource conflict occurred.",
                traceId: context?.TraceId,
                errors: (exception as IKyrolusExceptionWithErrors)?.GetErrors(),
                metadata: KyrolusMetadataExtractor.Extract(exception));

            return true;
        }

        if (exception is NonExistentStreamException)
        {
            mapping = KyrolusExceptionMapping.Create(
                code: KyrolusErrorCodes.NotFound,
                title: "Stream not found",
                statusCode: HttpStatusCode.NotFound,
                detail: includeRawDatabaseErrorDetails ? exception.Message : "The requested stream was not found.",
                traceId: context?.TraceId,
                errors: (exception as IKyrolusExceptionWithErrors)?.GetErrors(),
                metadata: KyrolusMetadataExtractor.Extract(exception));

            return true;
        }

        if (exception is BadLinqExpressionException)
        {
            mapping = KyrolusExceptionMapping.Create(
                code: KyrolusErrorCodes.BadRequest,
                title: "Invalid query expression",
                statusCode: HttpStatusCode.BadRequest,
                detail: includeRawDatabaseErrorDetails ? exception.Message : "The query expression is invalid.",
                traceId: context?.TraceId,
                metadata: KyrolusMetadataExtractor.Extract(exception));

            return true;
        }

        if (exception is MartenCommandException commandException)
        {
            if (commandException.InnerException is PostgresException pgEx && pgEx.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                mapping = KyrolusExceptionMapping.Create(
                    code: KyrolusErrorCodes.Conflict,
                    title: "Unique constraint violation",
                    statusCode: HttpStatusCode.Conflict,
                    detail: includeRawDatabaseErrorDetails ? pgEx.MessageText : "A record with conflicting unique data already exists.",
                    traceId: context?.TraceId,
                    metadata: KyrolusMetadataExtractor.Extract(commandException));

                return true;
            }

            var isTransient = commandException.InnerException is TimeoutException
                or TaskCanceledException
                or OperationCanceledException
                or NpgsqlException { IsTransient: true };

            mapping = KyrolusExceptionMapping.Create(
                code: KyrolusErrorCodes.DatabaseError,
                title: "Marten database error",
                statusCode: HttpStatusCode.InternalServerError,
                detail: includeRawDatabaseErrorDetails ? commandException.Message : GenericDatabaseErrorDetail,
                traceId: context?.TraceId,
                errors: (exception as IKyrolusExceptionWithErrors)?.GetErrors(),
                metadata: KyrolusMetadataExtractor.Extract(commandException))
                .AsTransient(isTransient);

            return true;
        }

        mapping = null!;
        return false;
    }
}
