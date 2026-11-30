using System.IO.Compression;
using Grpc.Net.Compression;
using ZstdSharp;

namespace Milvus.Client.V2.Utils;

/// <summary>
/// A gRPC message-compression provider backed by zstd, mirroring the Java SDK's <c>ZstdCodec</c>.
/// Registered on the channel's compression-provider list when
/// <see cref="Types.ConnectConfig.EnableZstdCompression" /> is enabled; it is used both to compress outgoing
/// messages (selected per call through the request-encoding header) and to decompress zstd responses.
/// </summary>
internal sealed class ZstdCompressionProvider : ICompressionProvider
{
    /// <summary>The gRPC message encoding name for zstd.</summary>
    internal const string Encoding = "zstd";

    /// <summary>
    /// gRPC request compression is selected per call through this metadata header
    /// (Grpc.Net.Client's internal <c>CompressionRequestAlgorithmHeader</c>), which the client converts into the
    /// <c>grpc-encoding</c> request header for every RPC.
    /// </summary>
    /// <remarks>
    /// This wire string is internal to Grpc.Net.Client (not public API). It is validated against Grpc.Net.Client
    /// 2.83.0 (pinned in Directory.Packages.props); the wire-level integration tests assert <c>grpc-encoding: zstd</c>
    /// on the server, so a rename after an upgrade surfaces as a test failure at the version bump rather than
    /// silently disabling request compression.
    /// </remarks>
    internal const string RequestCompressionHeader = "grpc-internal-encoding-request";

    // Matches the 8 MiB maximum decode window used by the Milvus proxy (the Java SDK's ZstdCodec setLongMax(23)).
    private const int MaxWindowLog = 23;

    // Matches the Java SDK's ZstdOutputStream level 1.
    private const int ZstdLevel = 1;

    /// <inheritdoc />
    public string EncodingName => Encoding;

    /// <inheritdoc />
    public Stream CreateCompressionStream(Stream stream, CompressionLevel? compressionLevel)
        => new CompressionStream(stream, ZstdLevel);

    /// <inheritdoc />
    public Stream CreateDecompressionStream(Stream stream)
    {
        var decompressionStream = new DecompressionStream(stream);
        decompressionStream.SetParameter(ZstdSharp.Unsafe.ZSTD_dParameter.ZSTD_d_windowLogMax, MaxWindowLog);
        return decompressionStream;
    }

    /// <summary>
    /// Builds the channel's compression-provider list with the zstd provider added, preserving any providers the
    /// caller already configured. When none are configured, the gRPC defaults (gzip/deflate) are used as the
    /// starting list so replacing it does not silently drop support for encodings the peer may still use.
    /// </summary>
    internal static IList<ICompressionProvider> AddZstd(IList<ICompressionProvider>? existing)
    {
        var providers = existing is null
            ? DefaultProviders()
            : new List<ICompressionProvider>(existing);

        if (providers.All(p => !string.Equals(p.EncodingName, Encoding, StringComparison.Ordinal)))
        {
            providers.Add(new ZstdCompressionProvider());
        }

        return providers;
    }

    // gzip/deflate mirror the channel's built-in default provider list (deflate ships only on net8.0+).
    private static List<ICompressionProvider> DefaultProviders()
    {
        var providers = new List<ICompressionProvider>
        {
            new GzipCompressionProvider(CompressionLevel.Fastest),
        };
#if NET8_0_OR_GREATER
        providers.Add(new DeflateCompressionProvider(CompressionLevel.Fastest));
#endif
        return providers;
    }
}
