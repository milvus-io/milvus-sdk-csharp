using System.Diagnostics;
using Milvus.Client.V2;
using Milvus.Client.V2.Requests.Collection;
using Milvus.Client.V2.Requests.Dml;
using Milvus.Client.V2.Requests.Dql;
using Milvus.Client.V2.Requests.Index;
using Milvus.Client.V2.Types;

namespace Milvus.Examples;

/// <summary>
/// Demonstrates the SDK's consumer-facing OpenTelemetry signals: every gRPC call is recorded as an
/// <c>Activity</c> (distributed tracing) and as a call counter / duration histogram, and the W3C trace context
/// is propagated to the server over gRPC metadata.
/// </summary>
/// <remarks>
/// <para><b>Purpose:</b> show that no SDK configuration is needed — registering any <c>ActivityListener</c> /
/// <c>MeterListener</c> (here a console-printing listener, standing in for an OpenTelemetry collector
/// configured with <c>AddSource(MilvusClientV2.ActivitySourceName)</c> / <c>AddMeter(MilvusClientV2.ActivitySourceName)</c>)
/// makes the SDK emit spans and metrics for each call.</para>
/// <para><b>APIs used:</b> <c>ActivitySource.AddActivityListener</c>, <c>CreateCollectionAsync</c>,
/// <c>InsertAsync</c>, <c>SearchAsync</c>, <c>DropCollectionAsync</c>.</para>
/// <para><b>Expected output:</b> one console line per completed gRPC call carrying the span id, operation and
/// duration, then "Done.".</para>
/// </remarks>
public static class OtelExample
{
    public static async Task Run(string uri)
    {
        // Any registered ActivityListener consumes the SDK's spans; here a listener filtered to the SDK's source
        // prints each span to the console. An OpenTelemetry collector configured with
        // AddSource(MilvusClientV2.ActivitySourceName) / AddMeter(...) picks them up identically.
        using ActivityListener listener = new()
        {
            ShouldListenTo = source => source.Name == MilvusClientV2.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
                Console.WriteLine(
                    $"[span] {activity.OperationName} span={activity.SpanId} status={activity.Status} " +
                    $"duration_ms={activity.Duration.TotalMilliseconds:F3}")
        };
        ActivitySource.AddActivityListener(listener);

        using MilvusClientV2 client = ExampleHelpers.CreateClient(uri, "root:Milvus");
        Console.WriteLine("Connecting...");
        await client.ConnectAsync();

        const string collectionName = "observability_example";
        const int dimension = 4;
        await ExampleHelpers.ResetCollectionAsync(client, collectionName);

        await client.CreateCollectionAsync(new CreateCollectionReq
        {
            CollectionName = collectionName,
            Schema = new CollectionSchema
            {
                Fields =
                {
                    new FieldSchema("id", DataType.Int64, isPrimaryKey: true),
                    FieldSchema.CreateFloatVector("vector", dimension: dimension)
                }
            }
        });

        await client.CreateIndexAsync(new CreateIndexReq
        {
            CollectionName = collectionName,
            Indexes = [new IndexParam("vector", null, IndexType.Flat, MetricType.L2)]
        });

        await client.InsertAsync(new InsertReq
        {
            CollectionName = collectionName,
            RowsData = new List<IDictionary<string, object?>>
            {
                new Dictionary<string, object?>
                {
                    ["id"] = 1L,
                    ["vector"] = new[] { 0.1f, 0.2f, 0.3f, 0.4f }
                }
            }
        });

        await client.LoadCollectionAsync(new LoadCollectionReq { CollectionName = collectionName });

        await client.SearchAsync(new SearchReq
        {
            CollectionName = collectionName,
            VectorFieldName = "vector",
            Vectors = new[] { new ReadOnlyMemory<float>(new[] { 0.1f, 0.2f, 0.3f, 0.4f }) },
            MetricType = MetricType.L2,
            Limit = 1
        });

        await client.DropCollectionAsync(new DropCollectionReq { CollectionName = collectionName });
        Console.WriteLine("Done.");
    }
}
