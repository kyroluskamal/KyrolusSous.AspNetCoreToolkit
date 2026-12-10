namespace KyrolusSous.Compression.UnitTests.Algorithms;

public class ZstdCompressorTests : CompressorTestBase
{
    protected override IKyrolusCompressor Compressor => ZstdCompressor.Instance;
    protected override KyrolusCompressionAlgorithm ExpectedAlgorithm => KyrolusCompressionAlgorithm.Zstd;

    [Fact(DisplayName = "ZstdCompressor Instance singleton should not be null and have Zstd algorithm")]
    public void Instance_ShouldNotBeNull()
    {
        ZstdCompressor.Instance.ShouldNotBeNull();
        ZstdCompressor.Instance.Algorithm.ShouldBe(KyrolusCompressionAlgorithm.Zstd);
    }

    [Theory(DisplayName = "ZstdCompressor with different compression levels should compress and decompress correctly")]
    [InlineData(CompressionLevel.Optimal)]
    [InlineData(CompressionLevel.SmallestSize)]
    [InlineData(CompressionLevel.NoCompression)]
    [InlineData((CompressionLevel)99)]
    public async Task Zstd_DifferentCompressionLevels_ShouldRoundtrip(CompressionLevel level)
    {
        var data = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };
        using var src = new MemoryStream(data);
        using var dst = new MemoryStream();

        await ZstdCompressor.Instance.CompressAsync(src, dst, level);
        dst.Position = 0;

        using var decomp = new MemoryStream();
        await ZstdCompressor.Instance.DecompressAsync(dst, decomp);

        decomp.ToArray().ShouldBe(data);
    }

    [Fact(DisplayName = "ZstdCompressor with trained ZstandardDictionary should improve small payload compression and roundtrip")]
    public async Task Zstd_WithTrainedDictionary_ShouldCompressAndRoundtrip()
    {
        var samples = Enumerable.Range(0, 64)
            .Select(i => Encoding.UTF8.GetBytes(
                $"{{\"tenantId\":\"tenant-prod-01\",\"eventType\":\"OrderCreated\",\"orderId\":{10000 + i},\"currency\":\"EGP\",\"status\":\"Confirmed\"}}"))
            .ToArray();

        var dictBytes = ZstdCompressor.TrainDictionary(samples, maxDictionarySize: 16 * 1024);
        dictBytes.ShouldNotBeEmpty();

        var dictCompressor = ZstdCompressor.CreateWithDictionary(dictBytes, appendChecksum: true);
        dictCompressor.Dictionary.ShouldNotBeNull();

        var samplePayload = samples[0];
        var plainCompressed = ZstdCompressor.Instance.Compress(samplePayload);
        var dictCompressed = dictCompressor.Compress(samplePayload);

        dictCompressed.Length.ShouldBeLessThan(plainCompressed.Length);
        dictCompressor.Decompress(dictCompressed).ShouldBe(samplePayload);

        // Async stream roundtrip with dictionary
        using var src = new MemoryStream(samplePayload);
        using var dst = new MemoryStream();
        await dictCompressor.CompressAsync(src, dst, CompressionLevel.Optimal);
        dst.Position = 0;

        using var restored = new MemoryStream();
        await dictCompressor.DecompressAsync(dst, restored);
        restored.ToArray().ShouldBe(samplePayload);
    }
}
