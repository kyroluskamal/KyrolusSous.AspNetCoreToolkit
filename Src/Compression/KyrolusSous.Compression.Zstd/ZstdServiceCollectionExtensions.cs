namespace KyrolusSous.Compression;

public static class ZstdServiceCollectionExtensions
{
    /// <summary>
    /// Registers Meta's Zstandard (Zstd) compressor, provider, and response compression options in a single call.
    /// </summary>
    public static IServiceCollection AddKyrolusZstdCompression(
        this IServiceCollection services,
        Action<KyrolusResponseCompressionOptions>? configure = null)
    {
        return services.AddKyrolusZstdCompression(ZstdCompressor.Instance, configure);
    }

    /// <summary>
    /// Registers a dictionary-backed Zstandard (Zstd) compressor using .NET 11's native <see cref="ZstandardDictionary"/>.
    /// </summary>
    public static IServiceCollection AddKyrolusZstdCompression(
        this IServiceCollection services,
        ZstandardDictionary dictionary,
        Action<KyrolusResponseCompressionOptions>? configure = null,
        int defaultQuality = 3,
        bool appendChecksum = false)
    {
        ArgumentNullException.ThrowIfNull(dictionary);
        var compressor = new ZstdCompressor(dictionary, defaultQuality, appendChecksum);
        return services.AddKyrolusZstdCompression(compressor, configure);
    }

    private static IServiceCollection AddKyrolusZstdCompression(
        this IServiceCollection services,
        ZstdCompressor compressor,
        Action<KyrolusResponseCompressionOptions>? configure)
    {
        KyrolusCompressionProvider.Instance.Register(compressor);
        services.TryAddSingleton<IKyrolusCompressionProvider>(KyrolusCompressionProvider.Instance);
        services.TryAddSingleton<IKyrolusCompressor>(compressor);

        services.Configure<KyrolusResponseCompressionOptions>(options =>
        {
            options.PreferredAlgorithm = KyrolusCompressionAlgorithm.Zstd;
            configure?.Invoke(options);
        });

        return services;
    }
}
