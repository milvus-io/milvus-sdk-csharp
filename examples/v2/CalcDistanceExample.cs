using System.Globalization;
using System.Text.Json;

using Milvus.Client.V2;
using Milvus.Client.V2.Requests.Collection;
using Milvus.Client.V2.Requests.Dml;
using Milvus.Client.V2.Requests.Dql;
using Milvus.Client.V2.Responses.Dql;
using Milvus.Client.V2.Types;

namespace Milvus.Examples;

/// <summary>
/// Demonstrates the <c>calc_distance</c> query param (milvus-io/milvus#54878), which returns a per-row
/// distance/similarity column from <c>query()</c>. A single collection carries six vector fields and the
/// example runs <c>calc_distance</c> on each via <see cref="QueryParameters.ExtraParameters" />:
/// <list type="bullet">
/// <item><c>FloatVector</c> — L2 / COSINE, reference is a float32 array;</item>
/// <item><c>Int8Vector</c> — L2, reference is an integer array;</item>
/// <item><c>Float16Vector</c> / <c>BFloat16Vector</c> — L2, reference is a float32 array (rounded server-side);</item>
/// <item><c>BinaryVector</c> — HAMMING, reference is a byte array (dim/8, 0-255);</item>
/// <item><c>SparseFloatVector</c> — IP, reference is a <c>{index: value}</c> object.</item>
/// </list>
/// Also demonstrates the expression-form reference (<c>"vector": "id == 2"</c>, resolved server-side) and a
/// <see cref="QueryIteratorReq" /> carrying the same param (every page includes the synthetic column).
/// Mirrors cpp examples/src/v2/calc_distance.cpp.
/// </summary>
/// <remarks>
/// <para><b>Purpose:</b> show how to request a per-row distance/similarity column from a query without
/// fetching the vectors, using the server-side <c>calc_distance</c> query param.</para>
/// <para><b>APIs used:</b> <c>CreateCollectionAsync</c> (with six vector fields and their indexes),
/// <c>LoadCollectionAsync</c>, <c>InsertAsync</c>, <c>QueryAsync</c>, <c>QueryIteratorAsync</c>,
/// <c>DropCollectionAsync</c>.</para>
/// <para><b>Expected output:</b> a distance column printed per row for each vector type, then the iterator
/// pages, then "Done.".</para>
/// <para><b>Prerequisite:</b> a server fully upgraded with the calc_distance feature
/// (milvus-io/milvus#54878). On servers without it (e.g. 2.6, which also caps vector fields at 4) the
/// example fails cleanly at collection creation, and if a server returns query rows without the
/// <c>distance</c> column the example prints a hint and exits with a non-zero code instead of crashing.</para>
/// </remarks>
public static class CalcDistanceExample
{
    private const string CollectionName = "calc_distance_example";
    private const string IdField = "id";
    private const string FloatField = "vec_float";
    private const string Int8Field = "vec_int8";
    private const string Fp16Field = "vec_fp16";
    private const string Bf16Field = "vec_bf16";
    private const string BinaryField = "vec_binary";
    private const string SparseField = "vec_sparse";
    private const string DistanceField = "distance";

    private const int DenseDim = 4;
    private const int BinaryDim = 64; // 8 packed bytes
    private const int EntityCount = 50;

    public static async Task Run(string uri)
    {
        using MilvusClientV2 client = ExampleHelpers.CreateClient(uri);
        Console.WriteLine("Connecting...");
        await client.ConnectAsync();

        await ExampleHelpers.ResetCollectionAsync(client, CollectionName);

        Console.WriteLine("Creating collection...");
        var binaryIndex = new IndexParam(BinaryField, "binary_idx", IndexType.BinIvfFlat, MetricType.Hamming);
        binaryIndex.ExtraParams["nlist"] = "5";

        await client.CreateCollectionAsync(new CreateCollectionReq
        {
            CollectionName = CollectionName,
            ConsistencyLevel = ConsistencyLevel.Bounded,
            Schema = new CollectionSchema
            {
                Fields =
                {
                    new FieldSchema(IdField, DataType.Int64, isPrimaryKey: true),
                    new FieldSchema(FloatField, DataType.FloatVector) { Dimension = DenseDim },
                    new FieldSchema(Int8Field, DataType.Int8Vector) { Dimension = DenseDim },
                    new FieldSchema(Fp16Field, DataType.Float16Vector) { Dimension = DenseDim },
                    new FieldSchema(Bf16Field, DataType.BFloat16Vector) { Dimension = DenseDim },
                    new FieldSchema(BinaryField, DataType.BinaryVector) { Dimension = BinaryDim },
                    new FieldSchema(SparseField, DataType.SparseFloatVector)
                }
            },
            // The SDK maps an unset IndexName to the shared "_default_idx" (CreateIndexReq.cs), so a single
            // collection carrying several indexes needs a distinct name per field.
            Indexes =
            [
                new IndexParam(FloatField, "float_idx", IndexType.Flat, MetricType.L2),
                new IndexParam(Int8Field, "int8_idx", IndexType.Hnsw, MetricType.L2),
                new IndexParam(Fp16Field, "fp16_idx", IndexType.AutoIndex, MetricType.L2),
                new IndexParam(Bf16Field, "bf16_idx", IndexType.AutoIndex, MetricType.L2),
                binaryIndex,
                new IndexParam(SparseField, "sparse_idx", IndexType.SparseInvertedIndex, MetricType.Ip)
            ]
        });

        // CreateCollectionAsync with indexes triggers an asynchronous load; wait for it to complete so the
        // queries below run against a loaded collection (mirrors the cpp example's sync load).
        await client.LoadCollectionAsync(new LoadCollectionReq { CollectionName = CollectionName });
        Console.WriteLine("Collection created");

        await InsertRows(client);
        await CalcDistanceExamples(client);
        await IterateCalcDistance(client);

        Console.WriteLine("Dropping collection...");
        await client.DropCollectionAsync(new DropCollectionReq { CollectionName = CollectionName });
        Console.WriteLine("Done.");
    }

    private static async Task InsertRows(MilvusClientV2 client)
    {
        Console.WriteLine($"Inserting {EntityCount} rows...");
        long[] ids = Enumerable.Range(0, EntityCount).Select(i => (long)i).ToArray();

        await client.InsertAsync(new InsertReq
        {
            CollectionName = CollectionName,
            ColumnsData =
            [
                FieldData.Create(IdField, ids),
                new FloatVectorFieldData(FloatField, ids.Select(id => (ReadOnlyMemory<float>)FloatVector(id)).ToArray()),
                new Int8VectorFieldData(Int8Field, ids.Select(id => (ReadOnlyMemory<sbyte>)Int8Vector(id)).ToArray()),
                new Float16VectorFieldData(Fp16Field, ids.Select(id => ToFp16(FloatVector(id))).ToArray()),
                new BFloat16VectorFieldData(Bf16Field, ids.Select(id => ToBf16(FloatVector(id))).ToArray()),
                new BinaryVectorFieldData(BinaryField, ids.Select(id => (ReadOnlyMemory<byte>)BinaryVector(id)).ToArray()),
                new SparseFloatVectorFieldData(SparseField, ids.Select(SparseVector).ToArray())
            ]
        });
    }

    private static async Task CalcDistanceExamples(MilvusClientV2 client)
    {
        // FloatVector with L2 and the vector field also requested, so it stays in the output.
        float[] referenceFloat = FloatVector(2);
        QueryResp l2Response = await client.QueryAsync(new QueryReq
        {
            CollectionName = CollectionName,
            Expression = "id >= 0",
            Parameters = new QueryParameters
            {
                OutputFields = { IdField, FloatField },
                ConsistencyLevel = ConsistencyLevel.Strong,
                ExtraParameters = { ["calc_distance"] = CalcDistanceParam("L2", FloatField, referenceFloat) }
            }
        });
        PrintCalcDistanceResults(l2Response, "FloatVector calc_distance L2 (reference is the vector of row 2)");

        // The COSINE metric reports cosine similarity in [-1, 1], 1 means identical.
        await RunCalcDistance(client, "COSINE", FloatField, referenceFloat,
            "FloatVector calc_distance COSINE (reference is the vector of row 2)");

        // Int8Vector, the reference vector is an integer array.
        await RunCalcDistance(client, "L2", Int8Field, Int8Json(Int8Vector(2)),
            "Int8Vector calc_distance L2 (reference is the vector of row 2)");

        // Float16Vector/BFloat16Vector, the reference is always a float32 array, rounding happens server-side.
        await RunCalcDistance(client, "L2", Fp16Field, referenceFloat,
            "Float16Vector calc_distance L2 (reference is the vector of row 2)");
        await RunCalcDistance(client, "L2", Bf16Field, referenceFloat,
            "BFloat16Vector calc_distance L2 (reference is the vector of row 2)");

        // BinaryVector, the reference is an array of byte values 0-255 (length dim/8).
        await RunCalcDistance(client, "HAMMING", BinaryField, ByteJson(BinaryVector(2)),
            "BinaryVector calc_distance HAMMING (reference is the vector of row 2)");

        // SparseFloatVector, the reference is a {index: value} object.
        await RunCalcDistance(client, "IP", SparseField, SparseJson(SparseVector(2)),
            "SparseFloatVector calc_distance IP (reference is the vector of row 2)");

        // Expression form: vector is a string selecting exactly one row, resolved server-side.
        await RunCalcDistance(client, "L2", FloatField, "id == 2",
            "Expression form (vector: \"id == 2\") on FloatVector L2");
    }

    private static async Task IterateCalcDistance(MilvusClientV2 client)
    {
        Console.WriteLine("============================================================");
        Console.WriteLine("QueryIterator with calc_distance L2 (reference is the vector of row 2)");
        var request = new QueryIteratorReq
        {
            CollectionName = CollectionName,
            BatchSize = 10,
            Expression = "id >= 0",
            Parameters = new QueryParameters
            {
                OutputFields = { IdField },
                ExtraParameters = { ["calc_distance"] = CalcDistanceParam("L2", FloatField, FloatVector(2)) }
            }
        };

        int pages = 0;
        long totalCount = 0;
        await foreach (IReadOnlyList<FieldData> page in client.QueryIteratorAsync(request))
        {
            int pageCount = page.FirstOrDefault()?.RowCount ?? 0;
            if (pageCount == 0)
            {
                Console.WriteLine("query iteration finished");
                break;
            }

            pages++;
            totalCount += pageCount;

            var idField = page.First(f => f.FieldName == IdField) as FieldData<long>;
            FieldData? distanceField = page.FirstOrDefault(f => f.FieldName == DistanceField);
            if (distanceField is null)
            {
                Console.WriteLine("The connected Milvus server does not support calc_distance. "
                    + "Please use a server with the calc_distance feature.");
                Environment.Exit(1);
            }

            for (int i = 0; i < pageCount; i++)
            {
                Console.WriteLine($"  {{id: {idField!.Data[i]}, distance: {DistanceValue(distanceField, i):F4}}}");
            }
        }

        Console.WriteLine($"Total fetched rows: {totalCount} in {pages} pages");
        Console.WriteLine("============================================================");
    }

    private static async Task RunCalcDistance(
        MilvusClientV2 client, string metricType, string field, object vector, string title)
    {
        QueryResp response = await client.QueryAsync(new QueryReq
        {
            CollectionName = CollectionName,
            Expression = "id >= 0",
            Parameters = new QueryParameters
            {
                OutputFields = { IdField },
                ConsistencyLevel = ConsistencyLevel.Strong,
                ExtraParameters = { ["calc_distance"] = CalcDistanceParam(metricType, field, vector) }
            }
        });
        PrintCalcDistanceResults(response, title);
    }

    private static void PrintCalcDistanceResults(QueryResp response, string title)
    {
        Console.WriteLine("============================================================");
        Console.WriteLine(title);
        Console.WriteLine("============================================================");
        if (response.RowCount > 0 && !response.GetRow(0).ContainsKey(DistanceField))
        {
            Console.WriteLine("The connected Milvus server does not support calc_distance. "
                + "Please use a server with the calc_distance feature.");
            Environment.Exit(1);
        }

        for (int i = 0; i < response.RowCount; i++)
        {
            IReadOnlyDictionary<string, object?> row = response.GetRow(i);
            Console.WriteLine($"  {{id: {row[IdField]}, distance: {Convert.ToSingle(row[DistanceField], CultureInfo.InvariantCulture):F4}}}");
        }
    }

    private static string CalcDistanceParam(string metricType, string field, object vector)
        => JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["metric_type"] = metricType,
            ["field"] = field,
            ["vector"] = vector,
            ["output_name"] = DistanceField
        });

    private static float[] FloatVector(long pk)
    {
        var vector = new float[DenseDim];
        for (int j = 0; j < DenseDim; j++)
        {
            vector[j] = 0.1f * (pk + j + 1);
        }

        return vector;
    }

    private static sbyte[] Int8Vector(long pk)
    {
        var vector = new sbyte[DenseDim];
        for (int j = 0; j < DenseDim; j++)
        {
            vector[j] = (sbyte)((pk + j + 1) % 20);
        }

        return vector;
    }

    private static byte[] BinaryVector(long pk)
    {
        const int byteCount = BinaryDim / 8;
        var vector = new byte[byteCount];
        for (int j = 0; j < byteCount; j++)
        {
            vector[j] = (byte)((pk * 13 + j * 7) % 256);
        }

        return vector;
    }

    private static SparseVector<float> SparseVector(long pk)
        => new(
            new[] { (int)(pk % 8 + 1), (int)(pk % 3 + 9) },
            new[] { 0.2f * (pk % 8 + 1), 0.3f * (pk % 3 + 1) });

    private static ReadOnlyMemory<ushort> ToFp16(float[] values)
        => new(values.Select(Float16Utils.FloatToFp16).ToArray());

    private static ReadOnlyMemory<ushort> ToBf16(float[] values)
        => new(values.Select(Float16Utils.FloatToBf16).ToArray());

    private static int[] Int8Json(sbyte[] values)
        => values.Select(v => (int)v).ToArray();

    private static int[] ByteJson(byte[] values)
        => values.Select(v => (int)v).ToArray();

    private static Dictionary<string, float> SparseJson(SparseVector<float> vector)
    {
        var json = new Dictionary<string, float>();
        for (int i = 0; i < vector.Indices.Length; i++)
        {
            json[vector.Indices.Span[i].ToString(CultureInfo.InvariantCulture)] = vector.Values.Span[i];
        }

        return json;
    }

    private static float DistanceValue(FieldData field, int index)
        => field switch
        {
            FieldData<float> floats => floats.Data[index],
            FieldData<double> doubles => (float)doubles.Data[index],
            _ => throw new InvalidOperationException($"Unexpected distance column type {field.GetType().Name}.")
        };
}
