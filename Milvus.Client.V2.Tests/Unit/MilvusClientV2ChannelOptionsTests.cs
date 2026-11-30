using System.Net.Http;
using Grpc.Core;
using Grpc.Net.Client;
using Grpc.Net.Client.Configuration;
using Grpc.Net.Compression;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

using Milvus.Client.V2.Types;
using Milvus.Client.V2.Utils;

namespace Milvus.Client.V2.Tests.Unit;

[Trait("Category", "Unit")]
public class MilvusClientV2ChannelOptionsTests
{
    [Fact]
    public void CreateDefaultChannelOptions_sets_2GB_message_size_caps()
    {
        GrpcChannelOptions options = MilvusClientV2.CreateDefaultChannelOptions(new ConnectConfig());

        Assert.Equal(int.MaxValue, options.MaxReceiveMessageSize);
        Assert.Equal(int.MaxValue, options.MaxSendMessageSize);
    }

    [Fact]
    public void CreateDefaultChannelOptions_zstd_disabled_by_default_leaves_providers_null()
    {
        GrpcChannelOptions options = MilvusClientV2.CreateDefaultChannelOptions(new ConnectConfig());

        Assert.Null(options.CompressionProviders);
    }

    [Fact]
    public void CreateDefaultChannelOptions_zstd_enabled_registers_zstd_provider()
    {
        GrpcChannelOptions options = MilvusClientV2.CreateDefaultChannelOptions(
            new ConnectConfig { EnableZstdCompression = true });

        Assert.NotNull(options.CompressionProviders);
        Assert.Contains(options.CompressionProviders!, p => p.EncodingName == "zstd");
    }

    [Fact]
    public void CloneChannelOptions_preserves_every_property()
    {
        // Property-drift guard for CloneChannelOptions: a Grpc.Net.Client upgrade that adds a new option must not
        // silently drop it on the zstd-with-custom-ChannelOptions path. Seed every current property and assert the
        // clone carries the same values.
        var handler = new NoopHttpMessageHandler();
        var source = new GrpcChannelOptions
        {
            Credentials = ChannelCredentials.Insecure,
            MaxSendMessageSize = 1,
            MaxReceiveMessageSize = 2,
            MaxRetryAttempts = 3,
            MaxRetryBufferSize = 4,
            MaxRetryBufferPerCallSize = 5,
            CompressionProviders = new[] { new GzipCompressionProvider(System.IO.Compression.CompressionLevel.Fastest) },
            LoggerFactory = NullLoggerFactory.Instance,
            HttpClient = new HttpClient(handler),
            HttpHandler = handler,
            DisposeHttpClient = true,
            ThrowOperationCanceledOnCancellation = true,
            UnsafeUseInsecureChannelCallCredentials = true,
            ServiceConfig = new ServiceConfig(),
            DisableResolverServiceConfig = true,
            MaxReconnectBackoff = TimeSpan.FromSeconds(1),
            InitialReconnectBackoff = TimeSpan.FromSeconds(2),
            ServiceProvider = new ServiceCollection().BuildServiceProvider(),
            HttpVersion = new Version(2, 0),
            HttpVersionPolicy = HttpVersionPolicy.RequestVersionExact
        };

        GrpcChannelOptions clone = MilvusClientV2.CloneChannelOptions(source);

        Assert.Equal(source.Credentials, clone.Credentials);
        Assert.Equal(source.MaxSendMessageSize, clone.MaxSendMessageSize);
        Assert.Equal(source.MaxReceiveMessageSize, clone.MaxReceiveMessageSize);
        Assert.Equal(source.MaxRetryAttempts, clone.MaxRetryAttempts);
        Assert.Equal(source.MaxRetryBufferSize, clone.MaxRetryBufferSize);
        Assert.Equal(source.MaxRetryBufferPerCallSize, clone.MaxRetryBufferPerCallSize);
        Assert.Same(source.CompressionProviders, clone.CompressionProviders);
        Assert.Same(source.LoggerFactory, clone.LoggerFactory);
        Assert.Same(source.HttpClient, clone.HttpClient);
        Assert.Same(source.HttpHandler, clone.HttpHandler);
        Assert.Equal(source.DisposeHttpClient, clone.DisposeHttpClient);
        Assert.Equal(source.ThrowOperationCanceledOnCancellation, clone.ThrowOperationCanceledOnCancellation);
        Assert.Equal(source.UnsafeUseInsecureChannelCallCredentials, clone.UnsafeUseInsecureChannelCallCredentials);
        Assert.Same(source.ServiceConfig, clone.ServiceConfig);
        Assert.Equal(source.DisableResolverServiceConfig, clone.DisableResolverServiceConfig);
        Assert.Equal(source.MaxReconnectBackoff, clone.MaxReconnectBackoff);
        Assert.Equal(source.InitialReconnectBackoff, clone.InitialReconnectBackoff);
        Assert.Same(source.ServiceProvider, clone.ServiceProvider);
        Assert.Equal(source.HttpVersion, clone.HttpVersion);
        Assert.Equal(source.HttpVersionPolicy, clone.HttpVersionPolicy);
    }

    // A minimal HttpMessageHandler so GrpcChannelOptions can be seeded with a non-null handler.
    private sealed class NoopHttpMessageHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK));
    }
}
