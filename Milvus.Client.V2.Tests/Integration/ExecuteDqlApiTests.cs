using Xunit;

using Milvus.Client.V2;
using Milvus.Client.V2.Requests.Dql;
using Milvus.Client.V2.Responses.Dql;
using Milvus.Client.V2.Types;

namespace Milvus.Client.V2.Tests.Integration;

[Trait("Category", "Integration")]
public class ExecuteDqlApiTests
{
    [Fact]
    public async Task ExecuteDql_forwards_batch_and_maps_results()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        ExecuteDqlResp response = await client.ExecuteDqlAsync(
            new ExecuteDqlReq
            {
                Requests =
                [
                    new SearchReq
                    {
                        CollectionName = "a",
                        VectorFieldName = "embedding",
                        Vectors = new[] { new ReadOnlyMemory<float>(new[] { 1f, 2f, 3f, 4f }) },
                        MetricType = MetricType.L2,
                        Limit = 3
                    },
                    new SearchReq
                    {
                        CollectionName = "b",
                        VectorFieldName = "embedding",
                        Vectors = new[] { new ReadOnlyMemory<float>(new[] { 1f, 2f, 3f, 4f }) },
                        MetricType = MetricType.L2,
                        Limit = 2
                    }
                ],
                MaxConcurrency = 2,
                TimeoutMs = 5000
            },
            TestContext.Current.CancellationToken);

        var grpcRequest = Assert.IsType<Milvus.Client.Grpc.ExecuteDQLRequest>(server.Service.Requests["ExecuteDQL"]);
        Assert.Equal(2U, grpcRequest.MaxConcurrency);
        Assert.Equal(5000L, grpcRequest.TimeoutMs);
        Assert.Equal(2, grpcRequest.Requests.Count);
        Assert.Equal("a", grpcRequest.Requests[0].Search.CollectionName);
        Assert.Equal("b", grpcRequest.Requests[1].Search.CollectionName);
        Assert.Equal("3", grpcRequest.Requests[0].Search.SearchParams.Single(p => p.Key == "topk").Value);
        Assert.Equal("2", grpcRequest.Requests[1].Search.SearchParams.Single(p => p.Key == "topk").Value);

        Assert.Equal(2, response.Results.Count);
        Assert.True(response.Results[0].Ok);
        Assert.Equal(3, response.Results[0].Result!.Ids.LongIds!.Count);
        Assert.True(response.Results[1].Ok);
        Assert.Equal(2, response.Results[1].Result!.Ids.LongIds!.Count);
    }

    [Fact]
    public async Task ExecuteDql_omits_timeout_when_unset()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        await client.ExecuteDqlAsync(
            new ExecuteDqlReq
            {
                Requests =
                [
                    new SearchReq
                    {
                        CollectionName = "a",
                        VectorFieldName = "embedding",
                        Vectors = new[] { new ReadOnlyMemory<float>(new[] { 1f, 2f, 3f, 4f }) },
                        MetricType = MetricType.L2,
                        Limit = 1
                    }
                ]
            },
            TestContext.Current.CancellationToken);

        var grpcRequest = Assert.IsType<Milvus.Client.Grpc.ExecuteDQLRequest>(server.Service.Requests["ExecuteDQL"]);
        Assert.Equal(0U, grpcRequest.MaxConcurrency);
        Assert.False(grpcRequest.HasTimeoutMs);
    }

    [Fact]
    public async Task ExecuteDql_maps_per_item_errors()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        server.Service.ExecuteDqlItemStatus = index => index == 1
            ? new Milvus.Client.Grpc.Status { Code = (int)MilvusErrorCode.CollectionNotFound, Reason = "coll not found" }
            : null;

        ExecuteDqlResp response = await client.ExecuteDqlAsync(
            new ExecuteDqlReq
            {
                Requests =
                [
                    new SearchReq
                    {
                        CollectionName = "a",
                        VectorFieldName = "embedding",
                        Vectors = new[] { new ReadOnlyMemory<float>(new[] { 1f, 2f, 3f, 4f }) },
                        MetricType = MetricType.L2,
                        Limit = 1
                    },
                    new SearchReq
                    {
                        CollectionName = "b",
                        VectorFieldName = "embedding",
                        Vectors = new[] { new ReadOnlyMemory<float>(new[] { 1f, 2f, 3f, 4f }) },
                        MetricType = MetricType.L2,
                        Limit = 1
                    }
                ]
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(2, response.Results.Count);
        Assert.True(response.Results[0].Ok);
        Assert.NotNull(response.Results[0].Result);

        Assert.False(response.Results[1].Ok);
        Assert.Null(response.Results[1].Result);
        Assert.NotNull(response.Results[1].Error);
        Assert.Equal(MilvusErrorCode.CollectionNotFound, response.Results[1].Error!.ErrorCode);

        MilvusException unwrap = await Assert.ThrowsAsync<MilvusException>(() =>
            Task.FromResult(response.Results[1].Unwrap()));
        Assert.Equal(MilvusErrorCode.CollectionNotFound, unwrap.ErrorCode);
    }

    [Fact]
    public async Task ExecuteDql_rejects_empty_requests()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        await Assert.ThrowsAsync<ArgumentException>(() => client.ExecuteDqlAsync(
            new ExecuteDqlReq { Requests = [] },
            TestContext.Current.CancellationToken));

        Assert.False(server.Service.Requests.ContainsKey("ExecuteDQL"));
    }

    [Fact]
    public async Task ExecuteDql_rejects_negative_timeout()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.ExecuteDqlAsync(
            new ExecuteDqlReq
            {
                Requests =
                [
                    new SearchReq
                    {
                        CollectionName = "a",
                        VectorFieldName = "embedding",
                        Vectors = new[] { new ReadOnlyMemory<float>(new[] { 1f, 2f, 3f, 4f }) },
                        MetricType = MetricType.L2,
                        Limit = 1
                    }
                ],
                TimeoutMs = -1
            },
            TestContext.Current.CancellationToken));

        Assert.False(server.Service.Requests.ContainsKey("ExecuteDQL"));
    }

    [Fact]
    public async Task ExecuteDql_rejects_null_entries()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        await Assert.ThrowsAsync<ArgumentException>(() => client.ExecuteDqlAsync(
            new ExecuteDqlReq
            {
                Requests = [null!]
            },
            TestContext.Current.CancellationToken));

        Assert.False(server.Service.Requests.ContainsKey("ExecuteDQL"));
    }
}
