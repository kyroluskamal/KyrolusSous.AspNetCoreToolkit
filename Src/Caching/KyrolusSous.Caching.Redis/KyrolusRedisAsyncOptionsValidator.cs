namespace KyrolusSous.Caching.Redis;

/// <summary>
/// .NET 11 async options validator implementing <see cref="IAsyncValidateOptions{TOptions}"/> and
/// <see cref="IAsyncStartupValidator"/> for <see cref="KyrolusRedisCacheOptions"/>, combining configuration
/// validation with an optional asynchronous Redis connectivity probe (<c>PING</c>).
/// </summary>
public sealed class KyrolusRedisAsyncOptionsValidator(
    IOptions<KyrolusRedisCacheOptions> optionsAccessor,
    IConnectionMultiplexer? multiplexer = null,
    bool verifyConnectivity = false,
    TimeSpan? connectivityTimeout = null)
    : IAsyncValidateOptions<KyrolusRedisCacheOptions>, IAsyncStartupValidator
{
    private readonly IOptions<KyrolusRedisCacheOptions> _optionsAccessor = optionsAccessor ?? throw new ArgumentNullException(nameof(optionsAccessor));
    private readonly IConnectionMultiplexer? _multiplexer = multiplexer;
    private readonly bool _verifyConnectivity = verifyConnectivity;
    private readonly TimeSpan _connectivityTimeout = connectivityTimeout ?? TimeSpan.FromSeconds(5);

    /// <inheritdoc />
    public ValidateOptionsResult Validate(string? name, KyrolusRedisCacheOptions options)
    {
        try
        {
            KyrolusRedisCacheOptionsValidator.Validate(options);
            return ValidateOptionsResult.Success;
        }
        catch (Exception ex)
        {
            return ValidateOptionsResult.Fail(ex.Message);
        }
    }

    /// <inheritdoc />
    public async Task<ValidateOptionsResult> ValidateAsync(
        string? name,
        KyrolusRedisCacheOptions options,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            KyrolusRedisCacheOptionsValidator.Validate(options);
        }
        catch (Exception ex)
        {
            return ValidateOptionsResult.Fail(ex.Message);
        }

        if (_verifyConnectivity)
        {
            if (_multiplexer is null)
            {
                return ValidateOptionsResult.Fail("Redis connectivity verification is enabled but IConnectionMultiplexer is not registered.");
            }

            try
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(_connectivityTimeout);

                var pingTask = _multiplexer.GetDatabase().PingAsync();
                await pingTask.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return ValidateOptionsResult.Fail($"Redis PING timed out after {_connectivityTimeout.TotalMilliseconds:F0} ms.");
            }
            catch (Exception ex)
            {
                return ValidateOptionsResult.Fail($"Redis connectivity validation failed: {ex.Message}");
            }
        }

        return ValidateOptionsResult.Success;
    }

    /// <inheritdoc />
    public async Task ValidateAsync(CancellationToken cancellationToken)
    {
        var result = await ValidateAsync(Options.DefaultName, _optionsAccessor.Value, cancellationToken).ConfigureAwait(false);
        if (result.Failed)
        {
            throw new OptionsValidationException(Options.DefaultName, typeof(KyrolusRedisCacheOptions), result.Failures);
        }
    }
}
