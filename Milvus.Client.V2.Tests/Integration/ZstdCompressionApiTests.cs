using Grpc.Core;
using Grpc.Net.Client;
using Xunit;

using Milvus.Client.V2;
using Milvus.Client.V2.Requests.Collection;
using Milvus.Client.V2.Requests.Rbac;
using Milvus.Client.V2.Requests.Utility;
using Milvus.Client.V2.Responses.Collection;
using Milvus.Client.V2.Types;

namespace Milvus.Client.V2.Tests.Integration;

[Trait("Category", "Integration")]
public class ZstdCompressionApiTests
{
    [Fact]
    public async Task ListCollections_roundtrips_zstd_compressed_messages()
    {
        using var server = new MockMilvusServer(enableZstd: true);
        server.Service.CollectionNames.Add("a");
        using MilvusClientV2 client = new(new ConnectConfig
        {
            Uri = server.Uri,
            ChannelOptions = server.ChannelOptions,
            EnableZstdCompression = true
        });

        ListCollectionsResp response = await client.ListCollectionsAsync(
            new ListCollectionsReq(), TestContext.Current.CancellationToken);

        Assert.Equal(new[] { "a" }, response.CollectionNames);

        // The request was compressed with zstd (the server would have failed to decompress it otherwise), and the
        // zstd-compressed response was transparently decompressed by the client.
        Assert.Equal("zstd", server.Service.LastRequestEncoding);
    }

    [Fact]
    public async Task ListCollections_with_zstd_disabled_sends_uncompressed_request()
    {
        using var server = new MockMilvusServer(enableZstd: true);
        using MilvusClientV2 client = server.CreateClient();

        await client.ListCollectionsAsync(new ListCollectionsReq(), TestContext.Current.CancellationToken);

        Assert.Null(server.Service.LastRequestEncoding);
    }

    [Fact]
    public async Task UseDatabaseAsync_preserves_zstd_compression()
    {
        using var server = new MockMilvusServer(enableZstd: true);
        using MilvusClientV2 client = new(new ConnectConfig
        {
            Uri = server.Uri,
            ChannelOptions = server.ChannelOptions,
            EnableZstdCompression = true
        });

        await client.UseDatabaseAsync(new UseDatabaseReq { DatabaseName = "db1" }, TestContext.Current.CancellationToken);

        await client.ListCollectionsAsync(new ListCollectionsReq(), TestContext.Current.CancellationToken);

        // A database switch rebuilds the shared call-options metadata; the zstd request-encoding header must survive.
        Assert.Equal("zstd", server.Service.LastRequestEncoding);
    }

    [Fact]
    public async Task EnableZstdCompression_does_not_mutate_caller_supplied_channel_options()
    {
        using var server = new MockMilvusServer(enableZstd: true);
        GrpcChannelOptions channelOptions = server.ChannelOptions;
        using MilvusClientV2 client = new(new ConnectConfig
        {
            Uri = server.Uri,
            ChannelOptions = channelOptions,
            EnableZstdCompression = true
        });

        await client.ListCollectionsAsync(new ListCollectionsReq(), TestContext.Current.CancellationToken);

        // zstd is wired into a clone of the caller's options, so the original object is left "as-is".
        Assert.Equal("zstd", server.Service.LastRequestEncoding);
        Assert.Null(channelOptions.CompressionProviders);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UpdatePasswordAsync_preserves_zstd_compression(bool resetConnection)
    {
        using var server = new MockMilvusServer(enableZstd: true);
        using MilvusClientV2 client = new(new ConnectConfig
        {
            Uri = server.Uri,
            ChannelOptions = server.ChannelOptions,
            Username = "user1",
            Password = "old",
            EnableZstdCompression = true
        });

        await client.ListCollectionsAsync(new ListCollectionsReq(), TestContext.Current.CancellationToken);
        Assert.Equal("zstd", server.Service.LastRequestEncoding);

        await client.UpdatePasswordAsync(
            new UpdatePasswordReq
            {
                UserName = "user1",
                OldPassword = "old",
                NewPassword = "new",
                ResetConnection = resetConnection
            },
            TestContext.Current.CancellationToken);

        // Both password-change paths rebuild the shared call-options metadata; the zstd request-encoding header
        // must survive so subsequent RPCs stay compressed.
        await client.ListCollectionsAsync(new ListCollectionsReq(), TestContext.Current.CancellationToken);
        Assert.Equal("zstd", server.Service.LastRequestEncoding);
    }

    [Fact]
    public async Task ListCollections_against_server_without_zstd_returns_Unimplemented()
    {
        // Opting in to zstd against a peer that does not support the encoding must surface an Unimplemented error
        // (the client advertises zstd but the peer cannot decode it), never silently fall back to identity.
        using var server = new MockMilvusServer(enableZstd: false);
        using MilvusClientV2 client = new(new ConnectConfig
        {
            Uri = server.Uri,
            ChannelOptions = server.ChannelOptions,
            EnableZstdCompression = true
        });

        MilvusException exception = await Assert.ThrowsAsync<MilvusException>(() =>
            client.ListCollectionsAsync(new ListCollectionsReq(), TestContext.Current.CancellationToken));

        Assert.Equal(StatusCode.Unimplemented, exception.GrpcStatusCode);
    }
}
