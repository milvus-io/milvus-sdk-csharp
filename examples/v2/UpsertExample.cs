using Milvus.Client.V2;
using Milvus.Client.V2.Requests.Collection;
using Milvus.Client.V2.Requests.Dml;
using Milvus.Client.V2.Responses.Dml;
using Milvus.Client.V2.Requests.Dql;
using Milvus.Client.V2.Responses.Dql;
using Milvus.Client.V2.Types;

namespace Milvus.Examples;

/// <summary>
/// Demonstrates upsert (insert-or-update), partial update, and conditional upsert via a
/// <see cref="WriteCondition" />. Mirrors java UpsertExample.
/// </summary>
/// <remarks>
/// <para><b>Purpose:</b> show how <c>UpsertAsync</c> both updates an existing primary key and inserts
/// a new one in a single call, how <c>PartialUpdate</c> changes only the supplied fields, and how a
/// <c>WriteCondition</c> gates the write on a stored version column so only rows that pass the comparison
/// are written.</para>
/// <para><b>APIs used:</b> <c>CreateCollectionAsync</c>, <c>CreateIndexAsync</c>,
/// <c>InsertAsync</c>, <c>UpsertAsync</c>, <c>QueryAsync</c>, <c>DropCollectionAsync</c>.</para>
/// <para><b>Expected output:</b> "Upsert count: 2", "Rows returned: 3", the partial-update row, the
/// conditional-upsert written-row indexes (only the row whose version passed), then "Done.".</para>
/// </remarks>
public static class UpsertExample
{
    public static async Task Run(string uri)
    {
        using MilvusClientV2 client = ExampleHelpers.CreateClient(uri);
        Console.WriteLine("Connecting...");
        await client.ConnectAsync();

        const string collectionName = "upsert_example";
        await ExampleHelpers.ResetCollectionAsync(client, collectionName);

        Console.WriteLine("Creating collection...");
        await client.CreateCollectionAsync(new CreateCollectionReq
        {
            CollectionName = collectionName,
            Schema = new CollectionSchema
            {
                Fields =
                {
                    new FieldSchema("id", DataType.Int64, isPrimaryKey: true),
                    FieldSchema.CreateVarchar("name", maxLength: 64),
                    // The version column used by the conditional upsert below; nullable so the earlier
                    // plain inserts/upserts may omit it.
                    new FieldSchema("version", DataType.Int64) { Nullable = true },
                    FieldSchema.CreateFloatVector("vector", dimension: 2)
                }
            }
        });

        // Insert 2 rows, then upsert: update row 1 and add row 3.
        
        Console.WriteLine("Upserting...");
        #region Snippet:MilvusUpsert_Upsert
        await client.CreateIndexAsync(new Milvus.Client.V2.Requests.Index.CreateIndexReq
        {
            CollectionName = collectionName,
            Indexes = [ new Milvus.Client.V2.Types.IndexParam("vector", null, IndexType.Flat, MetricType.L2) ]
        });

        await client.InsertAsync(new InsertReq
        {
            CollectionName = collectionName,
            ColumnsData =
            [
                FieldData.Create("id", new long[] { 1, 2 }),
                FieldData.CreateVarChar("name", new[] { "a", "b" }),
                FieldData.CreateFloatVector("vector", new[]
                {
                    new ReadOnlyMemory<float>(new[] { 1f, 0f }),
                    new ReadOnlyMemory<float>(new[] { 0f, 1f })
                })
            ]
        });

        MutationResp upsert = await client.UpsertAsync(new UpsertReq
        {
            CollectionName = collectionName,
            ColumnsData =
            [
                FieldData.Create("id", new long[] { 1, 3 }),
                FieldData.CreateVarChar("name", new[] { "a-updated", "c" }),
                FieldData.CreateFloatVector("vector", new[]
                {
                    new ReadOnlyMemory<float>(new[] { 1f, 1f }),
                    new ReadOnlyMemory<float>(new[] { 0.5f, 0.5f })
                })
            ]
        });
        #endregion
        Console.WriteLine($"Upsert count: {upsert.UpsertCount}");

        Console.WriteLine("Loading collection...");
        await client.LoadCollectionAsync(new LoadCollectionReq { CollectionName = collectionName });

        // count(*) confirms the upsert's net effect (2 inserted rows -> 3 after the upsert).
        Console.WriteLine("Counting rows...");
        QueryResp count = await client.QueryAsync(new QueryReq
        {
            CollectionName = collectionName,
            Parameters = new QueryParameters
            {
                OutputFields = { "count(*)" },
                ConsistencyLevel = ConsistencyLevel.Strong
            }
        });
        ExampleHelpers.PrintQueryRows(count);

        Console.WriteLine("Querying...");
        QueryResp results = await client.QueryAsync(new QueryReq
        {
            CollectionName = collectionName,
            Expression = "id in [1, 2, 3]",
            Parameters = new QueryParameters { OutputFields = { "id", "name" } }
        });
        Console.WriteLine($"Rows returned: {results.FieldsData.FirstOrDefault()?.RowCount ?? 0}");
        ExampleHelpers.PrintQueryRows(results);

        Console.WriteLine("Deleting id 2...");
        await client.DeleteAsync(new DeleteReq
        {
            CollectionName = collectionName,
            Expression = "id == 2"
        });

        Console.WriteLine("Upserting (partial update)...");
        #region Snippet:MilvusUpsert_PartialUpdate
        // Partial update: only "name" is supplied (the vector field is omitted and left unchanged).
        // The id 1 row keeps its vector while its name is replaced.
        await client.UpsertAsync(new UpsertReq
        {
            CollectionName = collectionName,
            RowsData =
            [
                new Dictionary<string, object?> { ["id"] = 1L, ["name"] = "a-partially-updated" }
            ],
            PartialUpdate = true
        });
        #endregion

        Console.WriteLine("Querying...");
        QueryResp partial = await client.QueryAsync(new QueryReq
        {
            CollectionName = collectionName,
            Expression = "id == 1",
            Parameters = new QueryParameters { OutputFields = { "id", "name", "vector" } }
        });
        Console.WriteLine($"Partial update applied; row 1 present: {partial.FieldsData.FirstOrDefault()?.RowCount ?? 0}");
        ExampleHelpers.PrintQueryRows(partial);

        Console.WriteLine("Upserting (conditional upsert)...");
        #region Snippet:MilvusUpsert_ConditionalUpdate
        // A write_condition gates each write on the stored value of a version column and implies a partial
        // update (only the supplied fields change). First stamp versions on the surviving rows (1 and 3)...
        await client.UpsertAsync(new UpsertReq
        {
            CollectionName = collectionName,
            RowsData =
            [
                new Dictionary<string, object?> { ["id"] = 1L, ["version"] = 1L },
                new Dictionary<string, object?> { ["id"] = 3L, ["version"] = 2L }
            ],
            PartialUpdate = true
        });

        // ...then upsert with write_condition GT and on_missing=skip:
        //   id 1 -> version 10 > stored 1, written; id 3 -> version 1 < stored 2, skipped;
        //   id 4 -> missing row, skipped by on_missing=skip.
        MutationResp conditional = await client.UpsertAsync(new UpsertReq
        {
            CollectionName = collectionName,
            ColumnsData =
            [
                FieldData.Create("id", new long[] { 1, 3, 4 }),
                FieldData.Create("version", new long[] { 10, 1, 1 }),
                FieldData.CreateVarChar("name", new[] { "a-cond", "b-cond", "d" })
            ],
            WriteCondition = new WriteCondition
            {
                Field = "version",
                Op = WriteConditionOp.Gt,
                OnMissing = WriteConditionMissingRowPolicy.SkipIfMissing
            }
        });
        #endregion
        Console.WriteLine($"Conditional upsert written rows (succ_index): {string.Join(",", conditional.SuccessIndex ?? Array.Empty<long>())}");

        Console.WriteLine("Querying...");
        QueryResp conditionalRows = await client.QueryAsync(new QueryReq
        {
            CollectionName = collectionName,
            Expression = "id in [1, 3, 4]",
            Parameters = new QueryParameters { OutputFields = { "id", "version", "name" } }
        });
        Console.WriteLine($"Conditional upsert rows returned: {conditionalRows.FieldsData.FirstOrDefault()?.RowCount ?? 0}");
        ExampleHelpers.PrintQueryRows(conditionalRows);

        Console.WriteLine("Deleting...");
        await client.DropCollectionAsync(new DropCollectionReq { CollectionName = collectionName });
        Console.WriteLine("Done.");
    }
}
