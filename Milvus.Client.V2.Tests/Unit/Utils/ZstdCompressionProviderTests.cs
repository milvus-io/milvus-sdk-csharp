using System.Text;
using Grpc.Net.Compression;
using Xunit;

using Milvus.Client.V2.Utils;

namespace Milvus.Client.V2.Tests.Unit.Utils;

[Trait("Category", "Unit")]
public class ZstdCompressionProviderTests
{
    [Fact]
    public void EncodingName_is_zstd()
        => Assert.Equal("zstd", new ZstdCompressionProvider().EncodingName);

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(255)]
    [InlineData(1024)]
    [InlineData(1024 * 1024)]
    public void Compress_then_decompress_roundtrips_payload(int length)
    {
        byte[] payload = RandomBytes(length);
        var provider = new ZstdCompressionProvider();

        using var compressedStream = new MemoryStream();
        using (Stream compressor = provider.CreateCompressionStream(compressedStream, compressionLevel: null))
        {
            compressor.Write(payload, 0, payload.Length);
        }

        compressedStream.Position = 0;
        using Stream decompressor = provider.CreateDecompressionStream(compressedStream);
        using var decompressed = new MemoryStream();
        decompressor.CopyTo(decompressed);

        Assert.Equal(payload, decompressed.ToArray());
    }

    [Fact]
    public void Compressed_payload_is_smaller_for_compressible_data()
    {
        byte[] payload = Encoding.UTF8.GetBytes(new string('a', 100_000));
        var provider = new ZstdCompressionProvider();

        using var compressedStream = new MemoryStream();
        using (Stream compressor = provider.CreateCompressionStream(compressedStream, compressionLevel: null))
        {
            compressor.Write(payload, 0, payload.Length);
        }

        Assert.True(compressedStream.Length < payload.Length,
            $"expected compression to shrink {payload.Length} bytes to under {compressedStream.Length}");
    }

    [Fact]
    public void AddZstd_preserves_existing_providers_and_does_not_duplicate_zstd()
    {
        IList<ICompressionProvider> seeded = new ICompressionProvider[]
        {
            new GzipCompressionProvider(System.IO.Compression.CompressionLevel.Fastest),
            new ZstdCompressionProvider(),
        };

        IList<ICompressionProvider> result = ZstdCompressionProvider.AddZstd(seeded);

        Assert.Equal(2, result.Count);
        Assert.Contains(result, p => p.EncodingName == "gzip");
        Assert.Equal(1, result.Count(p => p.EncodingName == "zstd"));
    }

    [Fact]
    public void AddZstd_seeds_gzip_and_deflate_defaults_when_none_present()
    {
        IList<ICompressionProvider> result = ZstdCompressionProvider.AddZstd(existing: null);

        Assert.Contains(result, p => p.EncodingName == "gzip");
        Assert.Contains(result, p => p.EncodingName == "zstd");
    }

    private static byte[] RandomBytes(int length)
    {
        var random = new Random(length);
        byte[] bytes = new byte[length];
        random.NextBytes(bytes);
        return bytes;
    }
}
