using Milvus.Client.V2;
using Milvus.Client.V2.Requests.Collection;
using Milvus.Client.V2.Requests.Dml;
using Milvus.Client.V2.Requests.Dql;
using Milvus.Client.V2.Requests.Index;
using Milvus.Client.V2.Requests.Utility;
using Milvus.Client.V2.Responses.Dql;
using Milvus.Client.V2.Types;

namespace Milvus.Examples;

/// <summary>
/// Demonstrates <see cref="MilvusClientV2.ExecuteDqlAsync" />: reusing a <see cref="SearchReq" /> across a
/// single search and an ordered ExecuteDQL batch with a shared server-side execution budget, plus per-item
/// failure handling. Mirrors pymilvus's examples/execute_dql.py.
/// </summary>
/// <remarks>
/// <para><b>Purpose:</b> show how to execute an ordered batch of independent search requests in a single RPC
/// and keep the successful results when another item (e.g. a missing collection) fails.</para>
/// <para><b>APIs used:</b> <c>CreateCollectionAsync</c>, <c>CreateIndexAsync</c>, <c>InsertAsync</c>,
/// <c>FlushAsync</c>, <c>LoadCollectionAsync</c>, <c>SearchAsync</c>, <c>ExecuteDqlAsync</c>,
/// <c>DropCollectionAsync</c>.</para>
/// <para><b>Expected output:</b> hits under "Single search", batch-item statuses, per-item statuses for a
/// batch that includes a missing collection, then "Done.".</para>
/// </remarks>
public static class ExecuteDqlExample
{
    public static async Task Run(string uri)
    {
        using MilvusClientV2 client = ExampleHelpers.CreateClient(uri, "root:Milvus");
        Console.WriteLine("Connecting...");
        await client.ConnectAsync();

        const string collectionName = "csharp_v2_execute_dql";
        const string fieldId = "id";
        const string fieldVector = "vector";
        const int dimension = 2;

        await ExampleHelpers.ResetCollectionAsync(client, collectionName);

        Console.WriteLine("Creating collection...");
        await client.CreateCollectionAsync(new CreateCollectionReq
        {
            CollectionName = collectionName,
            Schema = new CollectionSchema
            {
                Fields =
                {
                    new FieldSchema(fieldId, DataType.Int64, isPrimaryKey: true),
                    FieldSchema.CreateFloatVector(fieldVector, dimension: dimension),
                    new FieldSchema("title", DataType.VarChar) { MaxLength = 128 },
                    new FieldSchema("year", DataType.Int64)
                }
            }
        });

        Console.WriteLine("Creating index...");
        await client.CreateIndexAsync(new CreateIndexReq
        {
            CollectionName = collectionName,
            Indexes = [new IndexParam(fieldVector, null, IndexType.Flat, MetricType.Ip)]
        });

        Console.WriteLine("Inserting rows...");
        await client.InsertAsync(new InsertReq
        {
            CollectionName = collectionName,
            RowsData =
            [
                new Dictionary<string, object?>
                {
                    [fieldId] = 1L, [fieldVector] = new[] { 0.9f, 0.1f }, ["title"] = "Indexing", ["year"] = 2022L
                },
                new Dictionary<string, object?>
                {
                    [fieldId] = 2L, [fieldVector] = new[] { 0.7f, 0.3f }, ["title"] = "Filtering", ["year"] = 2025L
                }
            ]
        });

        await client.FlushAsync(new FlushReq { CollectionNames = new[] { collectionName } });
        Console.WriteLine("Loading collection...");
        await client.LoadCollectionAsync(new LoadCollectionReq { CollectionName = collectionName });

        var query = new ReadOnlyMemory<float>(new[] { 0.9f, 0.1f });

        // A reusable search request: the same request can be executed standalone or inside an ExecuteDQL batch.
        var papers = new SearchReq
        {
            CollectionName = collectionName,
            VectorFieldName = fieldVector,
            Vectors = new[] { query },
            MetricType = MetricType.Ip,
            Limit = 2,
            Parameters = new SearchParameters { OutputFields = { fieldId, "title" } }
        };
        var guides = new SearchReq
        {
            CollectionName = collectionName,
            VectorFieldName = fieldVector,
            Vectors = new[] { query },
            MetricType = MetricType.Ip,
            Limit = 2,
            Parameters = new SearchParameters { OutputFields = { fieldId, "title" } }
        };

        Console.WriteLine("Single search...");
        SearchResp single = await client.SearchAsync(papers);
        ExampleHelpers.PrintSearchHits(single);

        // ExecuteDQL runs the ordered batch in one RPC with a shared server-side execution budget.
        Console.WriteLine("Executing a 2-request batch with max_concurrency=2...");
        ExecuteDqlResp batch = await client.ExecuteDqlAsync(new ExecuteDqlReq
        {
            Requests = [papers, guides],
            MaxConcurrency = 2,
            TimeoutMs = 5000
        });
        for (int i = 0; i < batch.Results.Count; i++)
        {
            DqlResult item = batch.Results[i];
            Console.WriteLine(item.Ok
                ? $"  item {i} returned {item.Result!.Ids.LongIds!.Count} hits"
                : $"  item {i} failed with {item.Error}");
        }

        // Per-item failures are reported individually; the other items still deliver their results.
        Console.WriteLine("Executing a batch with a missing collection...");
        var missing = new SearchReq
        {
            CollectionName = "missing_collection",
            VectorFieldName = fieldVector,
            Vectors = new[] { query },
            MetricType = MetricType.Ip,
            Limit = 2
        };
        ExecuteDqlResp partial = await client.ExecuteDqlAsync(new ExecuteDqlReq
        {
            Requests = [papers, missing],
            TimeoutMs = 5000
        });
        for (int i = 0; i < partial.Results.Count; i++)
        {
            DqlResult item = partial.Results[i];
            Console.WriteLine(item.Ok
                ? $"  item {i} returned {item.Result!.Ids.LongIds!.Count} hits"
                : $"  item {i} failed with {item.Error}");
        }

        await client.DropCollectionAsync(new DropCollectionReq { CollectionName = collectionName });
        Console.WriteLine("Done.");
    }
}
