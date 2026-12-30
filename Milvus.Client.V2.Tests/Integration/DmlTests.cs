using Xunit;

using Grpc.Core;

using Milvus.Client.V2;
using Milvus.Client.V2.Requests.Collection;
using Milvus.Client.V2.Requests.Dml;
using Milvus.Client.V2.Responses.Collection;
using Milvus.Client.V2.Responses.Dml;
using Milvus.Client.V2.Types;
using Milvus.Client.V2.Utils;

namespace Milvus.Client.V2.Tests.Integration;

[Trait("Category", "Integration")]
public class DmlTests
{
    [Fact]
    public async Task Insert_forwards_data_and_updates_ts_cache()
    {
        using var server = new MockMilvusServer { Service = { NextMutationTimestamp = 100 } };
        using MilvusClientV2 client = server.CreateClient();

        CollectionTsCache.Instance.Clear();
        SchemaCache.Instance.Clear();
        MutationResp response = await client.InsertAsync(
            new InsertReq
            {
                CollectionName = "dml_coll",
                ColumnsData =
            [
                    FieldData.Create("id", new long[] { 1, 2, 3 }),
                    FieldData.CreateVarChar("name", new[] { "a", "b", "c" })
                ]
            },
            TestContext.Current.CancellationToken);

        Assert.Equal("dml_coll", server.Service.LastInsertedCollection);
        Assert.Equal(3, server.Service.LastInsertedRows);
        Assert.Equal(3, response.InsertCount);
        Assert.Equal(100UL, response.Timestamp);

        // The ts cache should be populated for Session consistency.
        Assert.Equal(100L, CollectionTsCache.Instance.Get(server.Uri, "default", "dml_coll"));
    }

    [Fact]
    public async Task Insert_forwards_explicit_auto_id_primary_key_values()
    {
        using var server = new MockMilvusServer { Service = { NextMutationTimestamp = 100 } };
        using MilvusClientV2 client = server.CreateClient();

        server.Service.DescribeSchema = new CollectionSchema
        {
            Name = "dml_coll",
            Fields =
            {
                new FieldSchema("id", DataType.Int64, isPrimaryKey: true, autoId: true),
                FieldSchema.CreateFloatVector("embedding", dimension: 2)
            }
        };
        SchemaCache.Instance.Clear();

        // An insert that explicitly provides auto-id primary-key values is forwarded to the server, which
        // decides whether allow_insert_auto_id permits them (matching the C++/Java SDKs).
        await client.InsertAsync(
            new InsertReq
            {
                CollectionName = "dml_coll",
                ColumnsData =
                [
                    FieldData.Create("id", new long[] { 10, 20 }),
                    FieldData.CreateFloatVector("embedding", new[]
                    {
                        new ReadOnlyMemory<float>(new[] { 1f, 2f }),
                        new ReadOnlyMemory<float>(new[] { 3f, 4f })
                    })
                ]
            },
            TestContext.Current.CancellationToken);

        Grpc.InsertRequest insert = Assert.IsType<Grpc.InsertRequest>(server.Service.Requests["Insert"]);
        Assert.Equal(new long[] { 10, 20 }, insert.FieldsData.Single(f => f.FieldName == "id").Scalars.LongData.Data);
    }

    [Fact]
    public async Task Insert_forwards_request_level_database_name()
    {
        using var server = new MockMilvusServer { Service = { NextMutationTimestamp = 100 } };
        using MilvusClientV2 client = server.CreateClient();

        CollectionTsCache.Instance.Clear();
        await client.InsertAsync(
            new InsertReq
            {
                CollectionName = "dml_coll",
                DatabaseName = "other_db",
                ColumnsData =
                [
                    FieldData.Create("id", new long[] { 1, 2 }),
                    FieldData.CreateVarChar("name", new[] { "a", "b" })
                ]
            },
            TestContext.Current.CancellationToken);

        // The insert RPC carries the request-level database.
        Grpc.InsertRequest insert = Assert.IsType<Grpc.InsertRequest>(server.Service.Requests["Insert"]);
        Assert.Equal("other_db", insert.DbName);

        // The schema describe (cache-miss for this db) also targets that database.
        Grpc.DescribeCollectionRequest describe =
            Assert.IsType<Grpc.DescribeCollectionRequest>(server.Service.Requests["DescribeCollection"]);
        Assert.Equal("other_db", describe.DbName);

        // The ts cache is keyed by the resolved (overridden) database, not the client's default.
        Assert.Equal(100L, CollectionTsCache.Instance.Get(server.Uri, "other_db", "dml_coll"));
    }

    [Fact]
    public async Task Insert_stamps_schema_timestamp_from_describe()
    {
        using var server = new MockMilvusServer { Service = { NextMutationTimestamp = 100, DescribeUpdateTimestamp = 4242 } };
        using MilvusClientV2 client = server.CreateClient();

        CollectionTsCache.Instance.Clear();
        SchemaCache.Instance.Clear();

        await client.InsertAsync(
            new InsertReq
            {
                CollectionName = "dml_coll",
                ColumnsData = [FieldData.Create("id", new long[] { 1, 2 })]
            },
            TestContext.Current.CancellationToken);

        // The schema timestamp stamped from the describe's UpdateTimestamp is carried on the wire, so the
        // server can detect a stale schema (the SchemaMismatch retry path).
        Grpc.InsertRequest insert = Assert.IsType<Grpc.InsertRequest>(server.Service.Requests["Insert"]);
        Assert.Equal(4242UL, insert.SchemaTimestamp);
    }

    [Fact]
    public async Task Insert_rejects_wrong_vector_dimension_against_described_schema()
    {
        using var server = new MockMilvusServer { Service = { NextMutationTimestamp = 100 } };
        using MilvusClientV2 client = server.CreateClient();

        server.Service.DescribeSchema = new CollectionSchema
        {
            Name = "dml_coll",
            Fields =
            {
                new FieldSchema("id", DataType.Int64, isPrimaryKey: true, autoId: true),
                new FieldSchema("embedding", DataType.FloatVector) { Dimension = 2 }
            }
        };
        SchemaCache.Instance.Clear();

        // The SDK validates the wire encoding against the described schema client-side (ValidateDataAgainstSchema):
        // a 4-dim vector for a 2-dim field must fail fast with ArgumentException.
        await Assert.ThrowsAsync<ArgumentException>(() => client.InsertAsync(
            new InsertReq
            {
                CollectionName = "dml_coll",
                ColumnsData =
                [
                    FieldData.Create("id", new long[] { 1 }),
                    FieldData.CreateFloatVector("embedding", new[] { new ReadOnlyMemory<float>(new[] { 1f, 2f, 3f, 4f }) })
                ]
            },
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Insert_forwards_row_data()
    {
        using var server = new MockMilvusServer { Service = { NextMutationTimestamp = 200 } };
        using MilvusClientV2 client = server.CreateClient();

        server.Service.DescribeSchema = new CollectionSchema
        {
            Name = "dml_coll",
            EnableDynamicFields = true,
            Fields =
            {
                new FieldSchema("id", DataType.Int64, isPrimaryKey: true, autoId: true),
                new FieldSchema("name", DataType.VarChar) { MaxLength = 128 },
                new FieldSchema("embedding", DataType.FloatVector) { Dimension = 2 },
                new FieldSchema("score", DataType.Float)
            }
        };

        CollectionTsCache.Instance.Clear();
        SchemaCache.Instance.Clear();
        DescribeCollectionResp desc = await client.DescribeCollectionAsync(
            new DescribeCollectionReq { CollectionName = "dml_coll" }, TestContext.Current.CancellationToken);
        Assert.Equal(4, desc.Schema.Fields.Count);

        MutationResp response = await client.InsertAsync(
            new InsertReq
            {
                CollectionName = "dml_coll",
                RowsData =
                [
                    new Dictionary<string, object?>
                    {
                        ["name"] = "alice",
                        ["embedding"] = new[] { 1f, 2f },
                        ["score"] = 9.5f,
                        ["tag"] = "admin"
                    },
                    new Dictionary<string, object?>
                    {
                        ["name"] = "bob",
                        ["embedding"] = new[] { 3f, 4f },
                        ["score"] = 8.0,
                        ["tag"] = "user"
                    }
                ]
            },
            TestContext.Current.CancellationToken);

        Assert.Equal("dml_coll", server.Service.LastInsertedCollection);
        Assert.Equal(2, server.Service.LastInsertedRows);
        Assert.Equal(200UL, response.Timestamp);
        Assert.Equal(200L, CollectionTsCache.Instance.Get(server.Uri, "default", "dml_coll"));

        // The rows' dynamic "tag" keys are aggregated into the nameless $meta JSON column; assert their
        // contents so a regression in row-based dynamic serialization (an area with prior defects) cannot pass
        // silently while the schema-validation ignores dynamic fields.
        Milvus.Client.Grpc.FieldData meta = Assert.Single(
            server.Service.LastInsertedFieldData!, f => f.FieldName.Length == 0);
        IReadOnlyList<string> metaJson = meta.Scalars.JsonData.Data.Select(b => b.ToStringUtf8()).ToList();
        Assert.Contains(metaJson, row => row.Contains("\"tag\":\"admin\"", StringComparison.Ordinal));
        Assert.Contains(metaJson, row => row.Contains("\"tag\":\"user\"", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Insert_forwards_struct_rows()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        server.Service.DescribeSchema = new CollectionSchema
        {
            Name = "dml_coll",
            Fields =
            {
                new FieldSchema("id", DataType.Int64, isPrimaryKey: true, autoId: true),
                new FieldSchema("name", DataType.VarChar) { MaxLength = 128 }
            },
            StructFields =
            {
                new StructFieldSchema("st")
                {
                    MaxCapacity = 8,
                    Fields =
                    {
                        new FieldSchema("int32", DataType.Int32),
                        new FieldSchema("vector", DataType.FloatVector) { Dimension = 2 }
                    }
                }
            }
        };

        CollectionTsCache.Instance.Clear();
        SchemaCache.Instance.Clear();

        await client.InsertAsync(
            new InsertReq
            {
                CollectionName = "dml_coll",
                RowsData =
                [
                    new Dictionary<string, object?>
                    {
                        ["name"] = "alice",
                        ["st"] = new object[]
                        {
                            new Dictionary<string, object?> { ["int32"] = 1, ["vector"] = new[] { 1f, 2f } },
                            new Dictionary<string, object?> { ["int32"] = 2, ["vector"] = new[] { 3f, 4f } }
                        }
                    }
                ]
            },
            TestContext.Current.CancellationToken);

        Assert.Equal("dml_coll", server.Service.LastInsertedCollection);
        Assert.Equal(1, server.Service.LastInsertedRows);

        // Verify the nested struct was actually encoded on the wire: the struct column is an ArrayOfStruct
        // FieldData whose sub-fields carry the per-row packed values.
        Assert.NotNull(server.Service.LastInsertedFieldData);
        Milvus.Client.Grpc.FieldData structField = server.Service.LastInsertedFieldData.Single(f => f.FieldName == "st");
        Assert.Equal(Milvus.Client.Grpc.DataType.ArrayOfStruct, structField.Type);
        Assert.Equal(2, structField.StructArrays.Fields.Count);

        Milvus.Client.Grpc.FieldData intSub = structField.StructArrays.Fields[0];
        Assert.Equal(Milvus.Client.Grpc.DataType.Array, intSub.Type);
        Assert.Equal(Milvus.Client.Grpc.DataType.Int32, intSub.Scalars.ArrayData.ElementType);
        Assert.Equal(new[] { 1, 2 }, intSub.Scalars.ArrayData.Data[0].IntData.Data.ToArray());

        Milvus.Client.Grpc.FieldData vectorSub = structField.StructArrays.Fields[1];
        Assert.Equal(Milvus.Client.Grpc.DataType.ArrayOfVector, vectorSub.Type);
        Assert.Equal(new[] { 1f, 2f, 3f, 4f }, vectorSub.Vectors.VectorArray.Data[0].FloatVector.Data.ToArray());
    }

    [Fact]
    public async Task Insert_forwards_element_nullable_struct_rows()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        server.Service.DescribeSchema = new CollectionSchema
        {
            Name = "dml_coll",
            Fields = { new FieldSchema("id", DataType.Int64, isPrimaryKey: true, autoId: true) },
            StructFields =
            {
                new StructFieldSchema("st")
                {
                    MaxCapacity = 8,
                    Nullable = true,
                    Fields =
                    {
                        new FieldSchema("score", DataType.Int32) { Nullable = true },
                        new FieldSchema("tags", DataType.Array)
                        {
                            ElementDataType = DataType.VarChar,
                            MaxCapacity = 8,
                            Nullable = true,
                            ElementNullable = true
                        }
                    }
                }
            }
        };

        CollectionTsCache.Instance.Clear();
        SchemaCache.Instance.Clear();

        await client.InsertAsync(
            new InsertReq
            {
                CollectionName = "dml_coll",
                RowsData =
                [
                    new Dictionary<string, object?>
                    {
                        ["st"] = new object[]
                        {
                            new Dictionary<string, object?> { ["score"] = 1, ["tags"] = new object?[] { "a", null } },
                            new Dictionary<string, object?> { ["score"] = null, ["tags"] = null },
                            new Dictionary<string, object?> { ["score"] = 3, ["tags"] = new object?[] { "b" } }
                        }
                    }
                ]
            },
            TestContext.Current.CancellationToken);

        Assert.Equal("dml_coll", server.Service.LastInsertedCollection);

        Milvus.Client.Grpc.FieldData structField = server.Service.LastInsertedFieldData!.Single(f => f.FieldName == "st");
        Assert.Equal(2, structField.StructArrays.Fields.Count);

        // Element-nullable scalar sub-field: one row cell with compacted values and per-element validity.
        Milvus.Client.Grpc.FieldData score = structField.StructArrays.Fields[0];
        Grpc.ScalarField scoreCell = Assert.Single(score.Scalars.ArrayData.Data);
        Assert.Equal(new[] { 1, 3 }, scoreCell.IntData.Data);
        Assert.Equal(new[] { true, false, true }, scoreCell.ValidData);

        // Nested Array sub-field: one row cell that is itself an ArrayArray with leaf validity.
        Milvus.Client.Grpc.FieldData tags = structField.StructArrays.Fields[1];
        Assert.Equal(Grpc.DataType.Array, tags.Scalars.ArrayData.ElementType);
        Grpc.ScalarField tagsCell = Assert.Single(tags.Scalars.ArrayData.Data);
        Assert.Equal(new[] { true, false, true }, tagsCell.ValidData);
        Assert.Equal(2, tagsCell.ArrayData.Data.Count);
        Assert.Equal(new[] { "a" }, tagsCell.ArrayData.Data[0].StringData.Data);
        Assert.Equal(new[] { true, false }, tagsCell.ArrayData.Data[0].ValidData);
    }

    [Fact]
    public async Task Delete_forwards_expression()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        await client.DeleteAsync(
            new DeleteReq { CollectionName = "coll", Expression = "id in [1, 2]" },
            TestContext.Current.CancellationToken);

        Assert.Equal("coll", server.Service.LastDeletedCollection);
        Assert.Equal("id in [1, 2]", server.Service.LastDeleteExpression);
    }

    [Fact]
    public async Task Insert_retries_once_on_schema_mismatch_and_invalidates_schema_cache()
    {
        using var server = new MockMilvusServer { Service = { NextMutationTimestamp = 100 } };
        using MilvusClientV2 client = server.CreateClient();
        CancellationToken ct = TestContext.Current.CancellationToken;

        CollectionTsCache.Instance.Clear();
        SchemaCache.Instance.Clear();
        server.Service.DescribeSchema = BuildSchema();

        // Connect explicitly so the lazy connect does not consume the schema-mismatch flag below.
        await client.ConnectAsync(ct);

        // The first Insert RPC fails with SchemaMismatch; the retry succeeds.
        server.Service.FailNextMutationsWithSchemaMismatch = 1;

        MutationResp response = await client.InsertAsync(
            new InsertReq
            {
                CollectionName = "dml_coll",
                ColumnsData = [FieldData.Create("id", new long[] { 1, 2, 3 })]
            },
            ct);
        // Connect + Describe (cache miss) + Insert fail + Describe (cache re-populated after invalidate) + Insert success.
        Assert.Equal(5, server.Service.TotalCalls);
        Assert.Equal(3, response.InsertCount);
        Assert.Equal(100L, CollectionTsCache.Instance.Get(server.Uri, "default", "dml_coll"));
        // The schema cache was invalidated on the mismatch and re-populated by the retry's describe.
        Assert.Equal(1, SchemaCache.Instance.Count);
    }

    [Fact]
    public async Task Insert_propagates_schema_mismatch_when_retry_also_fails()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        SchemaCache.Instance.Clear();
        CollectionTsCache.Instance.Clear();

        // Connect explicitly so the lazy connect does not consume the schema-mismatch flag below.
        await client.ConnectAsync(TestContext.Current.CancellationToken);

        server.Service.DescribeSchema = BuildSchema();

        // Both the initial call and the single retry fail with SchemaMismatch.
        server.Service.FailNextMutationsWithSchemaMismatch = 2;

        MilvusException exception = await Assert.ThrowsAsync<MilvusException>(() =>
            client.InsertAsync(
                new InsertReq { CollectionName = "dml_coll", ColumnsData = [FieldData.Create("id", new long[] { 1 })] },
                TestContext.Current.CancellationToken));

        Assert.Equal(MilvusErrorCode.SchemaMismatch, exception.ErrorCode);
        // Connect + Describe + Insert + Describe + Insert = exactly one retry, no infinite loop.
        Assert.Equal(5, server.Service.TotalCalls);
    }

    [Fact]
    public async Task Upsert_retries_once_on_schema_mismatch()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        SchemaCache.Instance.Clear();
        CollectionTsCache.Instance.Clear();

        // Connect explicitly so the lazy connect does not consume the schema-mismatch flag below.
        await client.ConnectAsync(TestContext.Current.CancellationToken);

        server.Service.DescribeSchema = BuildSchema();

        server.Service.FailNextMutationsWithSchemaMismatch = 1;

        MutationResp response = await client.UpsertAsync(
            new UpsertReq
            {
                CollectionName = "dml_coll",
                ColumnsData = [FieldData.Create("id", new long[] { 1, 2, 3 })]
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(5, server.Service.TotalCalls);
        Assert.Equal(3, response.UpsertCount);
    }

    [Fact]
    public async Task Upsert_forwards_data_and_updates_ts_cache()
    {
        using var server = new MockMilvusServer { Service = { NextMutationTimestamp = 200 } };
        using MilvusClientV2 client = server.CreateClient();

        CollectionTsCache.Instance.Clear();
        SchemaCache.Instance.Clear();
        MutationResp response = await client.UpsertAsync(
            new UpsertReq
            {
                CollectionName = "dml_coll",
                ColumnsData =
                [
                    FieldData.Create("id", new long[] { 1L, 2L }),
                    FieldData.CreateVarChar("name", new[] { "a", "b" })
                ]
            },
            TestContext.Current.CancellationToken);

        var grpcRequest = Assert.IsType<Milvus.Client.Grpc.UpsertRequest>(server.Service.Requests["Upsert"]);
        Assert.Equal("dml_coll", grpcRequest.CollectionName);
        Assert.Equal(2U, grpcRequest.NumRows);
        Assert.Equal(2, grpcRequest.FieldsData.Count);

        Assert.Equal(2, response.UpsertCount);
        Assert.Equal(200UL, response.Timestamp);
        Assert.Equal(200L, CollectionTsCache.Instance.Get(server.Uri, "default", "dml_coll"));
    }

    [Fact]
    public async Task Upsert_path_replace_forwards_child_and_path()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        server.Service.DescribeSchema = new CollectionSchema
        {
            Name = "dml_coll",
            Fields = { new FieldSchema("id", DataType.Int64, isPrimaryKey: true) },
            StructFields =
            {
                new StructFieldSchema("metadata")
                {
                    MaxCapacity = 8,
                    Fields =
                    {
                        new FieldSchema("score", DataType.Int32),
                        new FieldSchema("tags", DataType.Array)
                        {
                            ElementDataType = DataType.Int64,
                            MaxCapacity = 8,
                            Nullable = true,
                            ElementNullable = true
                        }
                    }
                }
            }
        };

        CollectionTsCache.Instance.Clear();
        SchemaCache.Instance.Clear();

        await client.UpsertAsync(
            new UpsertReq
            {
                CollectionName = "dml_coll",
                RowsData =
                [
                    new Dictionary<string, object?>
                    {
                        ["id"] = 1L,
                        ["metadata"] = new object[]
                        {
                            new Dictionary<string, object?> { ["tags"] = new object?[] { 1L, 2L } }
                        }
                    }
                ],
                FieldOps =
                [
                    new FieldPartialUpdateOp("metadata", FieldPartialUpdateOpType.PathReplace) { Path = "[1][tags]" }
                ]
            },
            TestContext.Current.CancellationToken);

        var grpc = Assert.IsType<Milvus.Client.Grpc.UpsertRequest>(server.Service.Requests["Upsert"]);
        Assert.True(grpc.PartialUpdate);
        Grpc.FieldPartialUpdateOp op = Assert.Single(grpc.FieldOps);
        Assert.Equal("metadata", op.FieldName);
        Assert.Equal(Grpc.FieldPartialUpdateOp.Types.OpType.PathReplace, op.Op);
        Assert.Equal("[1][tags]", op.Path);

        // Only the targeted child sub-field is emitted in the struct array.
        Grpc.FieldData metadata = grpc.FieldsData.Single(f => f.FieldName == "metadata");
        Assert.Single(metadata.StructArrays.Fields);
        Assert.Equal("tags", metadata.StructArrays.Fields[0].FieldName);
    }

    [Fact]
    public async Task Insert_empty_data_short_circuits_without_rpc()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        SchemaCache.Instance.Clear();
        CollectionTsCache.Instance.Clear();

        // Empty column data returns an empty result without issuing the DML RPC (mirroring the Java SDK).
        // The connection check still runs first, so a Connect RPC is issued but no DescribeCollection/Insert.
        MutationResp response = await client.InsertAsync(
            new InsertReq
            {
                CollectionName = "dml_coll",
                ColumnsData = []
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(0, response.InsertCount);
        Assert.Equal(0UL, response.Timestamp);
        Assert.True(server.Service.Requests.ContainsKey("Connect"));
        Assert.False(server.Service.Requests.ContainsKey("DescribeCollection"));
        Assert.False(server.Service.Requests.ContainsKey("Insert"));
    }

    [Fact]
    public async Task Insert_empty_rows_data_short_circuits_without_rpc()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        // Empty row data returns an empty result without issuing the DML RPC (mirroring the Java SDK); the
        // connection check still runs first, so a Connect RPC is issued but no DescribeCollection/Insert.
        MutationResp response = await client.InsertAsync(
            new InsertReq
            {
                CollectionName = "dml_coll",
                RowsData = []
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(0, response.InsertCount);
        Assert.True(server.Service.Requests.ContainsKey("Connect"));
        Assert.False(server.Service.Requests.ContainsKey("DescribeCollection"));
        Assert.False(server.Service.Requests.ContainsKey("Insert"));
    }

    [Fact]
    public async Task Upsert_empty_data_short_circuits_without_rpc()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        SchemaCache.Instance.Clear();
        CollectionTsCache.Instance.Clear();

        // Empty column data returns an empty result without issuing the DML RPC (mirroring the Java SDK);
        // the connection check still runs first, so a Connect RPC is issued but no DescribeCollection/Upsert.
        MutationResp response = await client.UpsertAsync(
            new UpsertReq
            {
                CollectionName = "dml_coll",
                ColumnsData = []
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(0, response.UpsertCount);
        Assert.Equal(0UL, response.Timestamp);
        Assert.True(server.Service.Requests.ContainsKey("Connect"));
        Assert.False(server.Service.Requests.ContainsKey("DescribeCollection"));
        Assert.False(server.Service.Requests.ContainsKey("Upsert"));
    }

    [Fact]
    public async Task Upsert_forwards_write_condition_and_implies_partial_update()
    {
        using var server = new MockMilvusServer { Service = { NextMutationTimestamp = 200 } };
        using MilvusClientV2 client = server.CreateClient();

        server.Service.DescribeSchema = new CollectionSchema
        {
            Name = "dml_coll",
            Fields =
            {
                new FieldSchema("id", DataType.Int64, isPrimaryKey: true),
                new FieldSchema("version", DataType.Int64),
                new FieldSchema("name", DataType.VarChar) { MaxLength = 128 }
            }
        };
        SchemaCache.Instance.Clear();
        CollectionTsCache.Instance.Clear();

        MutationResp response = await client.UpsertAsync(
            new UpsertReq
            {
                CollectionName = "dml_coll",
                ColumnsData =
                [
                    FieldData.Create("id", new long[] { 1L, 2L }),
                    FieldData.Create("version", new long[] { 5L, 6L }),
                    FieldData.CreateVarChar("name", new[] { "a", "b" })
                ],
                WriteCondition = new WriteCondition
                {
                    Field = "version",
                    Op = WriteConditionOp.Gt,
                    OnMissing = WriteConditionMissingRowPolicy.SkipIfMissing
                }
            },
            TestContext.Current.CancellationToken);

        var grpcRequest = Assert.IsType<Milvus.Client.Grpc.UpsertRequest>(server.Service.Requests["Upsert"]);
        Assert.True(grpcRequest.PartialUpdate);
        Assert.NotNull(grpcRequest.WriteCondition);
        Assert.Equal("version", grpcRequest.WriteCondition.Field);
        Assert.Equal(Milvus.Client.Grpc.WriteCondition.Types.Op.Gt, grpcRequest.WriteCondition.Op);
        Assert.Equal(
            Milvus.Client.Grpc.WriteCondition.Types.MissingRowPolicy.SkipIfMissing,
            grpcRequest.WriteCondition.OnMissing);
        Assert.Equal(2, response.UpsertCount);
    }

    [Fact]
    public async Task Upsert_write_condition_defaults_to_insert_if_missing()
    {
        using var server = new MockMilvusServer { Service = { NextMutationTimestamp = 200 } };
        using MilvusClientV2 client = server.CreateClient();

        server.Service.DescribeSchema = new CollectionSchema
        {
            Name = "dml_coll",
            Fields =
            {
                new FieldSchema("id", DataType.Int64, isPrimaryKey: true),
                new FieldSchema("version", DataType.Int64)
            }
        };
        SchemaCache.Instance.Clear();
        CollectionTsCache.Instance.Clear();

        await client.UpsertAsync(
            new UpsertReq
            {
                CollectionName = "dml_coll",
                ColumnsData =
                [
                    FieldData.Create("id", new long[] { 1L }),
                    FieldData.Create("version", new long[] { 5L })
                ],
                WriteCondition = new WriteCondition { Field = "version", Op = WriteConditionOp.Gt }
            },
            TestContext.Current.CancellationToken);

        var grpcRequest = Assert.IsType<Milvus.Client.Grpc.UpsertRequest>(server.Service.Requests["Upsert"]);
        Assert.Equal(
            Milvus.Client.Grpc.WriteCondition.Types.MissingRowPolicy.InsertIfMissing,
            grpcRequest.WriteCondition.OnMissing);
    }

    [Fact]
    public async Task Upsert_write_condition_rejects_missing_version_column()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        server.Service.DescribeSchema = new CollectionSchema
        {
            Name = "dml_coll",
            Fields =
            {
                new FieldSchema("id", DataType.Int64, isPrimaryKey: true),
                new FieldSchema("version", DataType.Int64)
            }
        };
        SchemaCache.Instance.Clear();

        await Assert.ThrowsAsync<ArgumentException>(() => client.UpsertAsync(
            new UpsertReq
            {
                CollectionName = "dml_coll",
                ColumnsData = [FieldData.Create("id", new long[] { 1L })],
                WriteCondition = new WriteCondition { Field = "version", Op = WriteConditionOp.Gt }
            },
            TestContext.Current.CancellationToken));

        Assert.False(server.Service.Requests.ContainsKey("Upsert"));
    }

    [Fact]
    public async Task Upsert_write_condition_rejects_incompatible_field_ops()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        server.Service.DescribeSchema = new CollectionSchema
        {
            Name = "dml_coll",
            Fields =
            {
                new FieldSchema("id", DataType.Int64, isPrimaryKey: true),
                new FieldSchema("version", DataType.Int64),
                new FieldSchema("tags", DataType.Array)
                {
                    ElementDataType = DataType.VarChar,
                    MaxCapacity = 8
                }
            }
        };
        SchemaCache.Instance.Clear();

        // A GTE condition permits only REPLACE field operations; a non-REPLACE op anywhere is rejected.
        await Assert.ThrowsAsync<ArgumentException>(() => client.UpsertAsync(
            new UpsertReq
            {
                CollectionName = "dml_coll",
                ColumnsData =
                [
                    FieldData.Create("id", new long[] { 1L }),
                    FieldData.Create("version", new long[] { 5L }),
                    new ArrayFieldData<string>("tags", [(IReadOnlyList<string>)["a"]])
                ],
                FieldOps = [new FieldPartialUpdateOp("tags", FieldPartialUpdateOpType.ArrayAppend)],
                WriteCondition = new WriteCondition { Field = "version", Op = WriteConditionOp.Gte }
            },
            TestContext.Current.CancellationToken));

        Assert.False(server.Service.Requests.ContainsKey("Upsert"));
    }

    [Fact]
    public async Task Upsert_write_condition_permits_non_replace_ops_under_gt_on_other_fields()
    {
        using var server = new MockMilvusServer { Service = { NextMutationTimestamp = 200 } };
        using MilvusClientV2 client = server.CreateClient();

        server.Service.DescribeSchema = new CollectionSchema
        {
            Name = "dml_coll",
            Fields =
            {
                new FieldSchema("id", DataType.Int64, isPrimaryKey: true),
                new FieldSchema("version", DataType.Int64),
                new FieldSchema("tags", DataType.Array)
                {
                    ElementDataType = DataType.VarChar,
                    MaxCapacity = 8
                }
            }
        };
        SchemaCache.Instance.Clear();

        // A GT condition restricts only the version field to REPLACE; a non-REPLACE op on an unrelated field
        // (tags) is allowed and the upsert reaches the server.
        await client.UpsertAsync(
            new UpsertReq
            {
                CollectionName = "dml_coll",
                ColumnsData =
                [
                    FieldData.Create("id", new long[] { 1L }),
                    FieldData.Create("version", new long[] { 5L }),
                    new ArrayFieldData<string>("tags", [(IReadOnlyList<string>)["a"]])
                ],
                FieldOps = [new FieldPartialUpdateOp("tags", FieldPartialUpdateOpType.ArrayAppend)],
                WriteCondition = new WriteCondition { Field = "version", Op = WriteConditionOp.Gt }
            },
            TestContext.Current.CancellationToken);

        var grpcRequest = Assert.IsType<Milvus.Client.Grpc.UpsertRequest>(server.Service.Requests["Upsert"]);
        Grpc.FieldPartialUpdateOp op = Assert.Single(grpcRequest.FieldOps);
        Assert.Equal(Grpc.FieldPartialUpdateOp.Types.OpType.ArrayAppend, op.Op);
        Assert.Equal(Milvus.Client.Grpc.WriteCondition.Types.Op.Gt, grpcRequest.WriteCondition.Op);
    }

    [Fact]
    public async Task Upsert_write_condition_rejects_non_replace_op_on_version_field_under_gt()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        server.Service.DescribeSchema = new CollectionSchema
        {
            Name = "dml_coll",
            Fields =
            {
                new FieldSchema("id", DataType.Int64, isPrimaryKey: true),
                new FieldSchema("version", DataType.Int64)
            }
        };
        SchemaCache.Instance.Clear();

        // Even under GT the version field itself permits only REPLACE: a non-REPLACE op on it is rejected.
        await Assert.ThrowsAsync<ArgumentException>(() => client.UpsertAsync(
            new UpsertReq
            {
                CollectionName = "dml_coll",
                ColumnsData =
                [
                    FieldData.Create("id", new long[] { 1L }),
                    FieldData.Create("version", new long[] { 5L })
                ],
                FieldOps = [new FieldPartialUpdateOp("version", FieldPartialUpdateOpType.ArrayAppend)],
                WriteCondition = new WriteCondition { Field = "version", Op = WriteConditionOp.Gt }
            },
            TestContext.Current.CancellationToken));

        Assert.False(server.Service.Requests.ContainsKey("Upsert"));
    }

    [Fact]
    public async Task Upsert_write_condition_maps_error_policy_to_proto()
    {
        using var server = new MockMilvusServer { Service = { NextMutationTimestamp = 200 } };
        using MilvusClientV2 client = server.CreateClient();

        server.Service.DescribeSchema = new CollectionSchema
        {
            Name = "dml_coll",
            Fields =
            {
                new FieldSchema("id", DataType.Int64, isPrimaryKey: true),
                new FieldSchema("version", DataType.Int64)
            }
        };
        SchemaCache.Instance.Clear();

        await client.UpsertAsync(
            new UpsertReq
            {
                CollectionName = "dml_coll",
                ColumnsData =
                [
                    FieldData.Create("id", new long[] { 1L }),
                    FieldData.Create("version", new long[] { 5L })
                ],
                WriteCondition = new WriteCondition
                {
                    Field = "version",
                    Op = WriteConditionOp.Gt,
                    OnMissing = WriteConditionMissingRowPolicy.ErrorIfMissing
                }
            },
            TestContext.Current.CancellationToken);

        var grpcRequest = Assert.IsType<Milvus.Client.Grpc.UpsertRequest>(server.Service.Requests["Upsert"]);
        Assert.Equal(
            Milvus.Client.Grpc.WriteCondition.Types.MissingRowPolicy.ErrorIfMissing,
            grpcRequest.WriteCondition.OnMissing);
    }

    [Fact]
    public async Task Upsert_write_condition_does_not_replay_after_transport_failure()
    {
        using var server = new MockMilvusServer { Service = { NextMutationTimestamp = 200 } };
        using MilvusClientV2 client = server.CreateClient();

        server.Service.DescribeSchema = new CollectionSchema
        {
            Name = "dml_coll",
            Fields =
            {
                new FieldSchema("id", DataType.Int64, isPrimaryKey: true),
                new FieldSchema("version", DataType.Int64)
            }
        };
        SchemaCache.Instance.Clear();
        CollectionTsCache.Instance.Clear();

        // Warm the schema cache so the Upsert path does not re-describe, isolating the Upsert RPC.
        await client.DescribeCollectionAsync(
            new DescribeCollectionReq { CollectionName = "dml_coll" }, TestContext.Current.CancellationToken);

        // A retryable transport failure (Unavailable) on the next RPC. For a conditional upsert the transport
        // retry is disabled (terminal after send), so the request must NOT be replayed to success.
        server.Service.RpcFailure = new RpcException(new Status(StatusCode.Unavailable, "unavailable"));
        server.Service.FailNextCalls = 1;

        MilvusException exception = await Assert.ThrowsAsync<MilvusException>(() => client.UpsertAsync(
            new UpsertReq
            {
                CollectionName = "dml_coll",
                ColumnsData =
                [
                    FieldData.Create("id", new long[] { 1L }),
                    FieldData.Create("version", new long[] { 5L })
                ],
                WriteCondition = new WriteCondition { Field = "version", Op = WriteConditionOp.Gt }
            },
            TestContext.Current.CancellationToken));

        // The transport error surfaced without any replay: exactly the initial Upsert attempt was made
        // (TotalCalls = Connect + warm Describe + the single Upsert attempt).
        Assert.Equal(StatusCode.Unavailable, exception.GrpcStatusCode);
        Assert.Equal(3, server.Service.TotalCalls);
    }

    [Fact]
    public async Task Upsert_write_condition_still_retries_on_rate_limit()
    {
        using var server = new MockMilvusServer { Service = { NextMutationTimestamp = 200 } };
        using MilvusClientV2 client = server.CreateClient();

        server.Service.DescribeSchema = new CollectionSchema
        {
            Name = "dml_coll",
            Fields =
            {
                new FieldSchema("id", DataType.Int64, isPrimaryKey: true),
                new FieldSchema("version", DataType.Int64)
            }
        };
        SchemaCache.Instance.Clear();
        CollectionTsCache.Instance.Clear();

        await client.DescribeCollectionAsync(
            new DescribeCollectionReq { CollectionName = "dml_coll" }, TestContext.Current.CancellationToken);

        // RateLimit is an admission-level server status, not a transport failure: it must still be retried.
        server.Service.FailureStatus = new Milvus.Client.Grpc.Status { Code = (int)MilvusErrorCode.RateLimit, Reason = "rate limited" };
        server.Service.FailNextCalls = 1;

        MutationResp response = await client.UpsertAsync(
            new UpsertReq
            {
                CollectionName = "dml_coll",
                ColumnsData =
                [
                    FieldData.Create("id", new long[] { 1L }),
                    FieldData.Create("version", new long[] { 5L })
                ],
                WriteCondition = new WriteCondition { Field = "version", Op = WriteConditionOp.Gt }
            },
            TestContext.Current.CancellationToken);

        // The first attempt hit RateLimit and was retried to success.
        Assert.Equal(1, response.UpsertCount);
        Assert.True(server.Service.TotalCalls >= 3); // warm describe + rate-limited attempt + retried success
    }

    [Fact]
    public async Task Upsert_write_condition_preserves_user_retry_policy_settings()
    {
        // The per-call retry config for a conditional upsert must clone the client's configured policy and flip
        // only the transport-retry flag: user settings such as RetryOnRateLimit=false survive (they must not be
        // replaced by a fresh all-default config).
        using var server = new MockMilvusServer { Service = { NextMutationTimestamp = 200 } };
        using MilvusClientV2 client = new(new ConnectConfig
        {
            Uri = server.Uri,
            ChannelOptions = server.ChannelOptions,
            Retry = new RetryConfig { RetryOnRateLimit = false }
        });

        server.Service.DescribeSchema = new CollectionSchema
        {
            Name = "dml_coll",
            Fields =
            {
                new FieldSchema("id", DataType.Int64, isPrimaryKey: true),
                new FieldSchema("version", DataType.Int64)
            }
        };
        SchemaCache.Instance.Clear();
        CollectionTsCache.Instance.Clear();

        await client.DescribeCollectionAsync(
            new DescribeCollectionReq { CollectionName = "dml_coll" }, TestContext.Current.CancellationToken);

        // The user disabled RateLimit retries; a conditional upsert must honor that (a single attempt, then throw).
        server.Service.FailureStatus = new Milvus.Client.Grpc.Status { Code = (int)MilvusErrorCode.RateLimit, Reason = "rate limited" };
        server.Service.FailNextCalls = 1;

        MilvusException exception = await Assert.ThrowsAsync<MilvusException>(() => client.UpsertAsync(
            new UpsertReq
            {
                CollectionName = "dml_coll",
                ColumnsData =
                [
                    FieldData.Create("id", new long[] { 1L }),
                    FieldData.Create("version", new long[] { 5L })
                ],
                WriteCondition = new WriteCondition { Field = "version", Op = WriteConditionOp.Gt }
            },
            TestContext.Current.CancellationToken));

        Assert.Equal(MilvusErrorCode.RateLimit, exception.ErrorCode);
        Assert.Equal(3, server.Service.TotalCalls); // warm describe + single RateLimit attempt, no retry
    }

    [Fact]
    public async Task Upsert_write_condition_recovers_stale_schema_cache()
    {
        using var server = new MockMilvusServer { Service = { NextMutationTimestamp = 200 } };
        using MilvusClientV2 client = server.CreateClient();

        SchemaCache.Instance.Clear();
        CollectionTsCache.Instance.Clear();

        // Seed the cache with a stale schema that lacks the version column.
        server.Service.DescribeSchema = new CollectionSchema
        {
            Name = "dml_coll",
            Fields = { new FieldSchema("id", DataType.Int64, isPrimaryKey: true) }
        };
        await client.DescribeCollectionAsync(
            new DescribeCollectionReq { CollectionName = "dml_coll" }, TestContext.Current.CancellationToken);

        // The collection gains a version column; the cached schema is now stale.
        server.Service.DescribeSchema = new CollectionSchema
        {
            Name = "dml_coll",
            Fields =
            {
                new FieldSchema("id", DataType.Int64, isPrimaryKey: true),
                new FieldSchema("version", DataType.Int64)
            }
        };

        MutationResp response = await client.UpsertAsync(
            new UpsertReq
            {
                CollectionName = "dml_coll",
                ColumnsData =
                [
                    FieldData.Create("id", new long[] { 1L }),
                    FieldData.Create("version", new long[] { 5L })
                ],
                WriteCondition = new WriteCondition { Field = "version", Op = WriteConditionOp.Gt }
            },
            TestContext.Current.CancellationToken);

        // The stale cache was invalidated and the schema re-described before the upsert succeeded.
        Assert.Equal(2, server.Service.DescribeCollectionCount);
        var grpcRequest = Assert.IsType<Milvus.Client.Grpc.UpsertRequest>(server.Service.Requests["Upsert"]);
        Assert.Equal("version", grpcRequest.WriteCondition.Field);
        Assert.Equal(1, response.UpsertCount);
    }

    [Fact]
    public async Task Upsert_write_condition_retries_once_on_server_schema_mismatch()
    {
        // A server-side SchemaMismatch (109) on a conditional upsert must trigger exactly one schema-refresh
        // retry (the design's "one schema refresh allowed" recovery), mirroring the plain upsert path.
        using var server = new MockMilvusServer { Service = { NextMutationTimestamp = 200 } };
        using MilvusClientV2 client = server.CreateClient();

        SchemaCache.Instance.Clear();
        CollectionTsCache.Instance.Clear();

        // Connect explicitly so the lazy connect does not consume the schema-mismatch flag below.
        await client.ConnectAsync(TestContext.Current.CancellationToken);

        server.Service.DescribeSchema = new CollectionSchema
        {
            Name = "dml_coll",
            Fields =
            {
                new FieldSchema("id", DataType.Int64, isPrimaryKey: true),
                new FieldSchema("version", DataType.Int64)
            }
        };

        // The first conditional Upsert RPC fails with SchemaMismatch; the retry succeeds.
        server.Service.FailNextMutationsWithSchemaMismatch = 1;

        MutationResp response = await client.UpsertAsync(
            new UpsertReq
            {
                CollectionName = "dml_coll",
                ColumnsData =
                [
                    FieldData.Create("id", new long[] { 1L }),
                    FieldData.Create("version", new long[] { 5L })
                ],
                WriteCondition = new WriteCondition { Field = "version", Op = WriteConditionOp.Gt }
            },
            TestContext.Current.CancellationToken);

        // Connect + Describe (cache miss) + Upsert fail + Describe (cache re-populated) + Upsert success:
        // exactly two Upsert attempts, one refresh.
        Assert.Equal(1, response.UpsertCount);
        Assert.Equal(5, server.Service.TotalCalls);
        Assert.Equal(2, server.Service.DescribeCollectionCount);
    }

    [Fact]
    public async Task Upsert_write_condition_surfaces_terminal_conditional_upsert_execution()
    {
        // The terminal ConditionalUpsertExecution (112) status must surface as
        // MilvusErrorCode.ConditionalUpsertExecution and must not be retried (the design treats any error after
        // the conditional write RPC is sent as terminal).
        using var server = new MockMilvusServer { Service = { NextMutationTimestamp = 200 } };
        using MilvusClientV2 client = server.CreateClient();

        server.Service.DescribeSchema = new CollectionSchema
        {
            Name = "dml_coll",
            Fields =
            {
                new FieldSchema("id", DataType.Int64, isPrimaryKey: true),
                new FieldSchema("version", DataType.Int64)
            }
        };
        SchemaCache.Instance.Clear();
        CollectionTsCache.Instance.Clear();

        // Warm the schema cache so the Upsert path does not re-describe, isolating the Upsert RPC.
        await client.DescribeCollectionAsync(
            new DescribeCollectionReq { CollectionName = "dml_coll" }, TestContext.Current.CancellationToken);

        // The server reports ConditionalUpsertExecution (112) on the next (and only) Upsert attempt.
        server.Service.FailureStatus = new Milvus.Client.Grpc.Status
        {
            Code = (int)MilvusErrorCode.ConditionalUpsertExecution,
            Reason = "conditional upsert executed"
        };
        server.Service.FailNextCalls = 1;

        MilvusException exception = await Assert.ThrowsAsync<MilvusException>(() => client.UpsertAsync(
            new UpsertReq
            {
                CollectionName = "dml_coll",
                ColumnsData =
                [
                    FieldData.Create("id", new long[] { 1L }),
                    FieldData.Create("version", new long[] { 5L })
                ],
                WriteCondition = new WriteCondition { Field = "version", Op = WriteConditionOp.Gt }
            },
            TestContext.Current.CancellationToken));

        Assert.Equal(MilvusErrorCode.ConditionalUpsertExecution, exception.ErrorCode);
        // Connect + warm Describe + the single Upsert attempt: the terminal 112 was not retried.
        Assert.Equal(3, server.Service.TotalCalls);
    }

    [Fact]
    public async Task Upsert_write_condition_reports_only_written_rows_in_success_index()
    {
        using var server = new MockMilvusServer { Service = { NextMutationTimestamp = 200 } };
        using MilvusClientV2 client = server.CreateClient();

        server.Service.DescribeSchema = new CollectionSchema
        {
            Name = "dml_coll",
            Fields =
            {
                new FieldSchema("id", DataType.Int64, isPrimaryKey: true),
                new FieldSchema("version", DataType.Int64)
            }
        };
        SchemaCache.Instance.Clear();
        CollectionTsCache.Instance.Clear();

        // Rows 1 and 3 pass the condition; row 2 is skipped, so the server reports succ_index [0, 2] — the
        // defining response behavior of a conditional upsert (only written rows appear, aligned with ids).
        server.Service.MutationSuccIndex = new[] { 0U, 2U };

        MutationResp response = await client.UpsertAsync(
            new UpsertReq
            {
                CollectionName = "dml_coll",
                ColumnsData =
                [
                    FieldData.Create("id", new long[] { 1L, 2L, 3L }),
                    FieldData.Create("version", new long[] { 5L, 5L, 5L })
                ],
                WriteCondition = new WriteCondition { Field = "version", Op = WriteConditionOp.Gt }
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(new long[] { 0, 2 }, response.SuccessIndex);
        Assert.Equal(2, response.UpsertCount);
    }

    [Fact]
    public async Task Upsert_write_condition_all_skipped_reports_zero_count_and_null_index()
    {
        using var server = new MockMilvusServer { Service = { NextMutationTimestamp = 200 } };
        using MilvusClientV2 client = server.CreateClient();

        server.Service.DescribeSchema = new CollectionSchema
        {
            Name = "dml_coll",
            Fields =
            {
                new FieldSchema("id", DataType.Int64, isPrimaryKey: true),
                new FieldSchema("version", DataType.Int64)
            }
        };
        SchemaCache.Instance.Clear();
        CollectionTsCache.Instance.Clear();

        // Every row fails the condition, so the server reports an empty succ_index: upsert_count == 0 and the
        // empty list surfaces as a null SuccessIndex (protobuf repeated fields do not distinguish empty/absent).
        server.Service.MutationSuccIndex = Array.Empty<uint>();

        MutationResp response = await client.UpsertAsync(
            new UpsertReq
            {
                CollectionName = "dml_coll",
                ColumnsData =
                [
                    FieldData.Create("id", new long[] { 1L }),
                    FieldData.Create("version", new long[] { 5L })
                ],
                WriteCondition = new WriteCondition { Field = "version", Op = WriteConditionOp.Gt }
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(0, response.UpsertCount);
        Assert.Null(response.SuccessIndex);
    }

    [Fact]
    public async Task Upsert_write_condition_rejects_unspecified_op()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        server.Service.DescribeSchema = new CollectionSchema
        {
            Name = "dml_coll",
            Fields =
            {
                new FieldSchema("id", DataType.Int64, isPrimaryKey: true),
                new FieldSchema("version", DataType.Int64)
            }
        };
        SchemaCache.Instance.Clear();

        // An explicit Unspecified comparison must not be cast onto the wire as OP_UNSPECIFIED.
        await Assert.ThrowsAsync<ArgumentException>(() => client.UpsertAsync(
            new UpsertReq
            {
                CollectionName = "dml_coll",
                ColumnsData =
                [
                    FieldData.Create("id", new long[] { 1L }),
                    FieldData.Create("version", new long[] { 5L })
                ],
                WriteCondition = new WriteCondition { Field = "version", Op = WriteConditionOp.Unspecified }
            },
            TestContext.Current.CancellationToken));

        Assert.False(server.Service.Requests.ContainsKey("Upsert"));
    }

    [Fact]
    public async Task Upsert_write_condition_rejects_null_field_ops_entry()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        server.Service.DescribeSchema = new CollectionSchema
        {
            Name = "dml_coll",
            Fields =
            {
                new FieldSchema("id", DataType.Int64, isPrimaryKey: true),
                new FieldSchema("version", DataType.Int64)
            }
        };
        SchemaCache.Instance.Clear();

        // A null FieldOps entry must surface as a clear ArgumentException (mirroring ToGrpcUpsertRequest)
        // rather than a raw NullReferenceException in the effectivePartialUpdate scan or write-condition
        // validation that run before the wire conversion.
        await Assert.ThrowsAsync<ArgumentException>(() => client.UpsertAsync(
            new UpsertReq
            {
                CollectionName = "dml_coll",
                ColumnsData =
                [
                    FieldData.Create("id", new long[] { 1L }),
                    FieldData.Create("version", new long[] { 5L })
                ],
                FieldOps = [null!],
                WriteCondition = new WriteCondition { Field = "version", Op = WriteConditionOp.Gt }
            },
            TestContext.Current.CancellationToken));

        Assert.False(server.Service.Requests.ContainsKey("Upsert"));
    }

    [Fact]
    public async Task Upsert_write_condition_rejects_out_of_range_on_missing()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        server.Service.DescribeSchema = new CollectionSchema
        {
            Name = "dml_coll",
            Fields =
            {
                new FieldSchema("id", DataType.Int64, isPrimaryKey: true),
                new FieldSchema("version", DataType.Int64)
            }
        };
        SchemaCache.Instance.Clear();

        // An out-of-range OnMissing enum value must not be cast onto the wire; it fails early like the Op guard.
        await Assert.ThrowsAsync<ArgumentException>(() => client.UpsertAsync(
            new UpsertReq
            {
                CollectionName = "dml_coll",
                ColumnsData =
                [
                    FieldData.Create("id", new long[] { 1L }),
                    FieldData.Create("version", new long[] { 5L })
                ],
                WriteCondition = new WriteCondition
                {
                    Field = "version",
                    Op = WriteConditionOp.Gt,
                    OnMissing = (WriteConditionMissingRowPolicy)99
                }
            },
            TestContext.Current.CancellationToken));

        Assert.False(server.Service.Requests.ContainsKey("Upsert"));
    }

    [Fact]
    public async Task Upsert_write_condition_rejects_out_of_range_op()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        server.Service.DescribeSchema = new CollectionSchema
        {
            Name = "dml_coll",
            Fields =
            {
                new FieldSchema("id", DataType.Int64, isPrimaryKey: true),
                new FieldSchema("version", DataType.Int64)
            }
        };
        SchemaCache.Instance.Clear();

        // An out-of-range Op enum value must not be cast onto the wire; it fails early like the OnMissing guard.
        await Assert.ThrowsAsync<ArgumentException>(() => client.UpsertAsync(
            new UpsertReq
            {
                CollectionName = "dml_coll",
                ColumnsData =
                [
                    FieldData.Create("id", new long[] { 1L }),
                    FieldData.Create("version", new long[] { 5L })
                ],
                WriteCondition = new WriteCondition { Field = "version", Op = (WriteConditionOp)99 }
            },
            TestContext.Current.CancellationToken));

        Assert.False(server.Service.Requests.ContainsKey("Upsert"));
    }

    [Fact]
    public async Task Upsert_write_condition_rejects_primary_key_field()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        server.Service.DescribeSchema = new CollectionSchema
        {
            Name = "dml_coll",
            Fields =
            {
                new FieldSchema("id", DataType.Int64, isPrimaryKey: true),
                new FieldSchema("version", DataType.Int64)
            }
        };
        SchemaCache.Instance.Clear();

        // The version column must not be a primary key (enforced client-side against the described schema).
        await Assert.ThrowsAsync<ArgumentException>(() => client.UpsertAsync(
            new UpsertReq
            {
                CollectionName = "dml_coll",
                ColumnsData =
                [
                    FieldData.Create("id", new long[] { 1L }),
                    FieldData.Create("version", new long[] { 5L })
                ],
                WriteCondition = new WriteCondition { Field = "id", Op = WriteConditionOp.Gt }
            },
            TestContext.Current.CancellationToken));

        Assert.False(server.Service.Requests.ContainsKey("Upsert"));
    }

    [Fact]
    public async Task Upsert_write_condition_rejects_non_integer_field()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        server.Service.DescribeSchema = new CollectionSchema
        {
            Name = "dml_coll",
            Fields =
            {
                new FieldSchema("id", DataType.Int64, isPrimaryKey: true),
                new FieldSchema("version", DataType.Int64),
                new FieldSchema("name", DataType.VarChar) { MaxLength = 128 }
            }
        };
        SchemaCache.Instance.Clear();

        // The version column must be an ordinary Int8/Int16/Int32/Int64 scalar; a VarChar is rejected.
        await Assert.ThrowsAsync<ArgumentException>(() => client.UpsertAsync(
            new UpsertReq
            {
                CollectionName = "dml_coll",
                ColumnsData =
                [
                    FieldData.Create("id", new long[] { 1L }),
                    FieldData.CreateVarChar("name", new[] { "a" })
                ],
                WriteCondition = new WriteCondition { Field = "name", Op = WriteConditionOp.Gt }
            },
            TestContext.Current.CancellationToken));

        Assert.False(server.Service.Requests.ContainsKey("Upsert"));
    }

    [Fact]
    public async Task Upsert_write_condition_validates_row_based_data()
    {
        using var server = new MockMilvusServer { Service = { NextMutationTimestamp = 200 } };
        using MilvusClientV2 client = server.CreateClient();

        server.Service.DescribeSchema = new CollectionSchema
        {
            Name = "dml_coll",
            Fields =
            {
                new FieldSchema("id", DataType.Int64, isPrimaryKey: true),
                new FieldSchema("version", DataType.Int64)
            }
        };
        SchemaCache.Instance.Clear();

        // Row-based data flows through ApplyRowData before ValidateWriteConditionData; the version column
        // supplied in RowsData must satisfy the write-condition check and reach the wire.
        await client.UpsertAsync(
            new UpsertReq
            {
                CollectionName = "dml_coll",
                RowsData =
                [
                    new Dictionary<string, object?> { ["id"] = 1L, ["version"] = 5L }
                ],
                WriteCondition = new WriteCondition { Field = "version", Op = WriteConditionOp.Gt }
            },
            TestContext.Current.CancellationToken);

        var grpcRequest = Assert.IsType<Milvus.Client.Grpc.UpsertRequest>(server.Service.Requests["Upsert"]);
        Assert.Equal("version", grpcRequest.WriteCondition.Field);
        Assert.Equal(1U, grpcRequest.NumRows);
    }

    [Fact]
    public async Task Upsert_write_condition_rejects_row_data_missing_version_column()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        server.Service.DescribeSchema = new CollectionSchema
        {
            Name = "dml_coll",
            Fields =
            {
                new FieldSchema("id", DataType.Int64, isPrimaryKey: true),
                new FieldSchema("version", DataType.Int64)
            }
        };
        SchemaCache.Instance.Clear();

        // After row conversion the version column is absent from the columns, so the write-condition check throws.
        await Assert.ThrowsAsync<ArgumentException>(() => client.UpsertAsync(
            new UpsertReq
            {
                CollectionName = "dml_coll",
                RowsData = [new Dictionary<string, object?> { ["id"] = 1L }],
                WriteCondition = new WriteCondition { Field = "version", Op = WriteConditionOp.Gt }
            },
            TestContext.Current.CancellationToken));

        Assert.False(server.Service.Requests.ContainsKey("Upsert"));
    }

    [Fact]
    public async Task Upsert_write_condition_throws_when_version_column_absent_after_re_describe()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        // The schema never gains the version column: the first describe (cached) misses, the one re-describe
        // misses too, and the write-condition validation throws instead of issuing the upsert.
        server.Service.DescribeSchema = new CollectionSchema
        {
            Name = "dml_coll",
            Fields = { new FieldSchema("id", DataType.Int64, isPrimaryKey: true) }
        };
        SchemaCache.Instance.Clear();

        await Assert.ThrowsAsync<ArgumentException>(() => client.UpsertAsync(
            new UpsertReq
            {
                CollectionName = "dml_coll",
                ColumnsData = [FieldData.Create("id", new long[] { 1L })],
                WriteCondition = new WriteCondition { Field = "version", Op = WriteConditionOp.Gt }
            },
            TestContext.Current.CancellationToken));

        Assert.False(server.Service.Requests.ContainsKey("Upsert"));
        Assert.Equal(2, server.Service.DescribeCollectionCount); // cached miss + one re-describe
    }

    [Fact]
    public async Task Upsert_write_condition_rejects_partition_and_clustering_key_fields()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        server.Service.DescribeSchema = new CollectionSchema
        {
            Name = "dml_coll",
            Fields =
            {
                new FieldSchema("id", DataType.Int64, isPrimaryKey: true),
                new FieldSchema("tenant", DataType.Int64, isPartitionKey: true),
                new FieldSchema("version", DataType.Int64) { IsClusteringKey = true }
            }
        };
        SchemaCache.Instance.Clear();

        // A partition-key or clustering-key field cannot be the write-condition version column.
        await Assert.ThrowsAsync<ArgumentException>(() => client.UpsertAsync(
            new UpsertReq
            {
                CollectionName = "dml_coll",
                ColumnsData =
                [
                    FieldData.Create("id", new long[] { 1L }),
                    FieldData.Create("tenant", new long[] { 1L })
                ],
                WriteCondition = new WriteCondition { Field = "tenant", Op = WriteConditionOp.Gt }
            },
            TestContext.Current.CancellationToken));

        Assert.False(server.Service.Requests.ContainsKey("Upsert"));

        SchemaCache.Instance.Clear();
        await Assert.ThrowsAsync<ArgumentException>(() => client.UpsertAsync(
            new UpsertReq
            {
                CollectionName = "dml_coll",
                ColumnsData =
                [
                    FieldData.Create("id", new long[] { 1L }),
                    FieldData.Create("version", new long[] { 5L })
                ],
                WriteCondition = new WriteCondition { Field = "version", Op = WriteConditionOp.Gt }
            },
            TestContext.Current.CancellationToken));

        Assert.False(server.Service.Requests.ContainsKey("Upsert"));
    }

    private static CollectionSchema BuildSchema()
    {
        var schema = new CollectionSchema { Name = "dml_coll" };
        schema.Fields.Add(new FieldSchema("id", DataType.Int64, isPrimaryKey: true));
        return schema;
    }
}
