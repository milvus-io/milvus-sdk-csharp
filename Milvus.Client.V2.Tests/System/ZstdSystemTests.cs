using Grpc.Core;
using Xunit;

using Milvus.Client.V2.Requests.Collection;
using Milvus.Client.V2.Requests.Dml;
using Milvus.Client.V2.Requests.Dql;
using Milvus.Client.V2.Requests.Index;
using Milvus.Client.V2.Responses.Dml;
using Milvus.Client.V2.Responses.Dql;
using Milvus.Client.V2.Types;

namespace Milvus.Client.V2.Tests;

[Trait("Category", "System")]
[Collection(MilvusV2Collection.Name)]
public class ZstdSystemTests : SystemTestBase
{
    public ZstdSystemTests(MilvusV2Fixture fixture)
        : base(fixture)
    {
    }

    [Fact]
    public async Task EndToEnd_operations_roundtrip_with_zstd_compression()
    {
        const string collectionName = nameof(EndToEnd_operations_roundtrip_with_zstd_compression);

        using MilvusClientV2 client = CreateZstdClient();
        try
        {
            // The first zstd RPC (connect) is the probe: a server without the zstd gRPC encoding rejects it with
            // Unimplemented rather than silently falling back to identity.
            await client.ConnectAsync(TestContext.Current.CancellationToken);
        }
        catch (MilvusException ex) when (ex.GrpcStatusCode == StatusCode.Unimplemented)
        {
            // Older Milvus versions without zstd support are still exercised through the in-process mock, so
            // skip rather than fail.
            Assert.Skip("The Milvus server does not support zstd gRPC message compression.");
        }

        await ResetCollectionAsync(collectionName);

        await client.CreateCollectionAsync(new CreateCollectionReq
        {
            CollectionName = collectionName,
            Schema = new CollectionSchema
            {
                Fields =
                {
                    new FieldSchema("id", DataType.Int64, isPrimaryKey: true),
                    FieldSchema.CreateVarchar("title", maxLength: 200),
                    FieldSchema.CreateFloatVector("embedding", dimension: 4)
                }
            }
        }, TestContext.Current.CancellationToken);

        await client.CreateIndexAsync(new CreateIndexReq
        {
            CollectionName = collectionName,
            Indexes = [ new IndexParam("embedding", null, IndexType.Flat, MetricType.L2) ]
        }, TestContext.Current.CancellationToken);

        MutationResp mutation = await client.InsertAsync(new InsertReq
        {
            CollectionName = collectionName,
            ColumnsData =
            [
                FieldData.Create("id", new long[] { 1, 2, 3 }),
                FieldData.CreateVarChar("title", new[] { "first", "second", "third" }),
                FieldData.CreateFloatVector("embedding", new[]
                {
                    new ReadOnlyMemory<float>(new[] { 0.1f, 0.2f, 0.3f, 0.4f }),
                    new ReadOnlyMemory<float>(new[] { 0.5f, 0.1f, 0.2f, 0.3f }),
                    new ReadOnlyMemory<float>(new[] { 0.9f, 0.8f, 0.7f, 0.6f })
                })
            ]
        }, TestContext.Current.CancellationToken);

        Assert.Equal(3, mutation.InsertCount);

        await client.LoadCollectionAsync(new LoadCollectionReq { CollectionName = collectionName },
            TestContext.Current.CancellationToken);
        await WaitForLoadAsync(collectionName);

        // After LoadState=Loaded a search can briefly not yet see just-inserted rows, so poll briefly for the
        // expected hit instead of asserting on the first (possibly empty) search.
        SearchResp search = null!;
        for (int attempt = 0; attempt < 10; attempt++)
        {
            search = await client.SearchAsync(new SearchReq
            {
                CollectionName = collectionName,
                VectorFieldName = "embedding",
                Vectors = new[] { new ReadOnlyMemory<float>(new[] { 0.1f, 0.2f, 0.3f, 0.4f }) },
                MetricType = MetricType.L2,
                Limit = 2,
                Parameters = new SearchParameters { OutputFields = { "title" } }
            }, TestContext.Current.CancellationToken);

            if (search.Ids.LongIds is { Count: > 0 })
            {
                break;
            }

            await Task.Delay(500, TestContext.Current.CancellationToken);
        }

        Assert.NotNull(search.Ids.LongIds);
        Assert.Equal(1L, search.Ids.LongIds![0]);

        QueryResp query = await client.QueryAsync(new QueryReq
        {
            CollectionName = collectionName,
            Expression = "id in [1, 2]",
            Parameters = new QueryParameters { OutputFields = { "id", "title" } }
        }, TestContext.Current.CancellationToken);

        FieldData title = query.FieldsData.First(f => f.FieldName == "title");
        Assert.Equal(2, title.RowCount);

        await client.DropCollectionAsync(new DropCollectionReq { CollectionName = collectionName },
            TestContext.Current.CancellationToken);
    }
}
