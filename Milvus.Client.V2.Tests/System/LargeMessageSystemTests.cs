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
public class LargeMessageSystemTests : SystemTestBase
{
    public LargeMessageSystemTests(MilvusV2Fixture fixture)
        : base(fixture)
    {
    }

    /// <summary>
    /// Proves the default channel supports single API calls that exceed 4 MB in both directions (the
    /// Grpc.Net.Client default receive cap, which our <c>CreateDefaultChannelOptions</c> raises to ~2 GB).
    /// The system-test client connects through the real default channel (no injected ChannelOptions), so this
    /// exercises the exact production configuration, end to end against a real Milvus.
    /// </summary>
    [Fact]
    public async Task A_single_call_transfers_more_than_4MB_in_both_directions()
    {
        const string collectionName = nameof(A_single_call_transfers_more_than_4MB_in_both_directions);
        const int dimension = 128;

        // Send path: one insert request of 20,000 x 128 float vectors = ~10 MB (well over 4 MB).
        const int rowCount = 20_000;

        await ResetCollectionAsync(collectionName);

        await Client.CreateCollectionAsync(new CreateCollectionReq
        {
            CollectionName = collectionName,
            Schema = new CollectionSchema
            {
                Fields =
                {
                    new FieldSchema("id", DataType.Int64, isPrimaryKey: true),
                    FieldSchema.CreateFloatVector("embedding", dimension)
                }
            }
        }, TestContext.Current.CancellationToken);

        await Client.CreateIndexAsync(new CreateIndexReq
        {
            CollectionName = collectionName,
            Indexes = [ new IndexParam("embedding", null, IndexType.Flat, MetricType.L2) ]
        }, TestContext.Current.CancellationToken);

        MutationResp mutation = await Client.InsertAsync(new InsertReq
        {
            CollectionName = collectionName,
            ColumnsData =
            [
                FieldData.Create("id", Enumerable.Range(0, rowCount).Select(i => (long)i).ToArray()),
                FieldData.CreateFloatVector("embedding", BuildVectors(rowCount, dimension))
            ]
        }, TestContext.Current.CancellationToken);

        Assert.Equal(rowCount, mutation.InsertCount);

        await Client.LoadCollectionAsync(new LoadCollectionReq { CollectionName = collectionName },
            TestContext.Current.CancellationToken);
        await WaitForLoadAsync(collectionName);

        // Receive path: one query response of 16,384 (the server-side row limit) x 128 float vectors = ~8 MB.
        const int queryLimit = 16384;
        QueryResp query = await Client.QueryAsync(new QueryReq
        {
            CollectionName = collectionName,
            Expression = "id >= 0",
            Parameters = new QueryParameters { Limit = queryLimit, OutputFields = { "embedding" } }
        }, TestContext.Current.CancellationToken);

        var embeddingField = Assert.IsType<FloatVectorFieldData>(
            query.FieldsData.Single(f => f.FieldName == "embedding"));
        Assert.Equal(queryLimit, embeddingField.Data.Count);

        long responseBytes = embeddingField.Data.Sum(vector => vector.Length * sizeof(float));
        Assert.True(responseBytes > 4L * 1024 * 1024,
            $"Expected the query response to exceed 4 MB, but it was only {responseBytes} bytes.");

        await ResetCollectionAsync(collectionName);
    }

    private static IReadOnlyList<ReadOnlyMemory<float>> BuildVectors(int count, int dimension)
    {
        var vectors = new List<ReadOnlyMemory<float>>(count);
        for (int i = 0; i < count; i++)
        {
            var vector = new float[dimension];
            for (int d = 0; d < dimension; d++)
            {
                vector[d] = ((i * 31 + d) % 1000) / 1000f;
            }

            vectors.Add(vector);
        }

        return vectors;
    }
}
