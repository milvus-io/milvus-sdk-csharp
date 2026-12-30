using Milvus.Client.V2;
using Milvus.Client.V2.Requests.Collection;
using Milvus.Client.V2.Requests.Dml;
using Milvus.Client.V2.Responses.Dql;
using Milvus.Client.V2.Types;

namespace Milvus.Examples;

/// <summary>
/// Matches a VarChar/Text field with an rg-style grep query via a QueryScan function chain.
/// Mirrors pymilvus's <c>examples/query_scan_chain.py</c>; the Rust and Java SDKs mirror this example in their
/// in-flight grep PRs (the C# SDK models the text column as a VarChar).
/// </summary>
/// <remarks>
/// <para><b>Purpose:</b> show the <see cref="MilvusClientV2.GrepAsync" /> convenience API for a plain grep and
/// a document-filtered grep, exporting the matching-line details under the default <c>matches</c> column.</para>
/// <para><b>APIs used:</b> <c>CreateCollectionAsync</c>, <c>LoadCollectionAsync</c>, <c>InsertAsync</c>,
/// <c>GrepAsync</c>, <c>DropCollectionAsync</c>.</para>
/// <para><b>Expected output:</b> matched row counts (3 for <c>milvus</c>, 1 for the filtered <c>sdk</c>) with
/// the matching rows and their <c>matches</c> details, then "Done.".</para>
/// </remarks>
public static class GrepExample
{
    public static async Task Run(string uri)
    {
        using MilvusClientV2 client = ExampleHelpers.CreateClient(uri, "root:Milvus");
        Console.WriteLine("Connecting...");
        await client.ConnectAsync();

        const string collectionName = "csharp_v2_grep";
        const string fieldId = "id";
        const string fieldBody = "body";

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
                    FieldSchema.CreateVarchar(fieldBody, maxLength: 1024)
                }
            }
        });

        await client.LoadCollectionAsync(new LoadCollectionReq { CollectionName = collectionName });

        Console.WriteLine("Inserting rows...");
        await client.InsertAsync(new InsertReq
        {
            CollectionName = collectionName,
            RowsData =
            [
                new Dictionary<string, object?>
                {
                    [fieldId] = 1L,
                    [fieldBody] = "Milvus is a vector database built for similarity search."
                },
                new Dictionary<string, object?>
                {
                    [fieldId] = 2L,
                    [fieldBody] = "Milvus stores, indexes and manages billions of vector embeddings."
                },
                new Dictionary<string, object?>
                {
                    [fieldId] = 3L,
                    [fieldBody] = "The Milvus Rust SDK talks to the Milvus server over gRPC."
                },
                new Dictionary<string, object?>
                {
                    [fieldId] = 4L,
                    [fieldBody] = "Scalar filtering narrows the candidate set before vector search."
                }
            ]
        });

        // Case-insensitive match for the word "milvus", exported under `matches`.
        Console.WriteLine("Grepping body for 'milvus'...");
        QueryResp hits = await client.GrepAsync(
            collectionName: collectionName,
            textField: fieldBody,
            args: "-i -e 'milvus'",
            outputFields: new[] { fieldId, fieldBody },
            limit: 10);
        Console.WriteLine($"grep matched {hits.RowCount} rows");
        ExampleHelpers.PrintQueryRows(hits);

        // A document-level filter restricts which candidates are scanned.
        Console.WriteLine("Grepping body for 'sdk' with a document filter...");
        QueryResp filtered = await client.GrepAsync(
            collectionName: collectionName,
            textField: fieldBody,
            args: "-i -e 'sdk'",
            expression: $"{fieldId} >= 3",
            limit: 10);
        Console.WriteLine($"filtered grep matched {filtered.RowCount} rows");

        await client.DropCollectionAsync(new DropCollectionReq { CollectionName = collectionName });
        Console.WriteLine("Done.");
    }
}
