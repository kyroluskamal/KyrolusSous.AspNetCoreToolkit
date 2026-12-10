using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Http;

namespace KyrolusSous.EndpointKit.Core.Streaming;

/// <summary>
/// Newline-Delimited JSON (NDJSON) <see cref="IResult"/> backed by .NET 11's native
/// <see cref="JsonSerializer.SerializeAsyncEnumerable{TValue}(System.IO.Pipelines.PipeWriter, IAsyncEnumerable{TValue}, bool, JsonSerializerOptions?, CancellationToken)"/>
/// with <c>topLevelValues: true</c> for high-throughput, low-allocation streaming.
/// </summary>
public sealed class KyrolusNdjsonResult<T> : IResult
{
    private readonly IAsyncEnumerable<T> _stream;
    private readonly JsonSerializerOptions? _jsonOptions;
    private readonly JsonTypeInfo<T>? _jsonTypeInfo;

    /// <summary>
    /// Creates an NDJSON streaming result using optional <see cref="JsonSerializerOptions"/>
    /// (supports .NET 11 <see cref="JsonNamingPolicy.PascalCase"/> and C# 15 union serialization).
    /// </summary>
    public KyrolusNdjsonResult(
        IAsyncEnumerable<T> stream,
        JsonSerializerOptions? jsonOptions = null)
    {
        _stream = stream ?? throw new ArgumentNullException(nameof(stream));
        _jsonOptions = jsonOptions;
    }

    /// <summary>
    /// Creates a Native AOT-friendly NDJSON streaming result using source-generated <see cref="JsonTypeInfo{T}"/>.
    /// </summary>
    public KyrolusNdjsonResult(
        IAsyncEnumerable<T> stream,
        JsonTypeInfo<T> jsonTypeInfo)
    {
        _stream = stream ?? throw new ArgumentNullException(nameof(stream));
        _jsonTypeInfo = jsonTypeInfo ?? throw new ArgumentNullException(nameof(jsonTypeInfo));
    }

    public async Task ExecuteAsync(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        httpContext.Response.ContentType = "application/x-ndjson; charset=utf-8";
        httpContext.Response.Headers.CacheControl = "no-cache";

        var cancellationToken = httpContext.RequestAborted;

        try
        {
            if (_jsonTypeInfo is not null)
            {
                await JsonSerializer.SerializeAsyncEnumerable(
                    httpContext.Response.BodyWriter,
                    _stream,
                    _jsonTypeInfo,
                    topLevelValues: true,
                    cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await JsonSerializer.SerializeAsyncEnumerable(
                    httpContext.Response.BodyWriter,
                    _stream,
                    topLevelValues: true,
                    _jsonOptions ?? JsonSerializerOptions.Web,
                    cancellationToken).ConfigureAwait(false);
            }

            await httpContext.Response.BodyWriter.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Client gracefully disconnected
        }
    }
}
