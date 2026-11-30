using Xunit;

using Milvus.Client.V2;
using Milvus.Client.V2.Types;

namespace Milvus.Client.V2.Tests.Unit.Types;

[Trait("Category", "Unit")]
public class TypesModelsTests
{
    [Fact]
    public void Function_constructor_sets_all_properties()
    {
        var schema = new Function("bm25_fn", FunctionType.Bm25, inputFieldNames: new[] { "text" }, outputFieldNames: new[] { "sparse" }, description: "Full-text search");

        Assert.Equal(0, schema.Id); // never assigned, defaults to 0
        Assert.Equal("bm25_fn", schema.Name);
        Assert.Equal(FunctionType.Bm25, schema.Type);
        Assert.Equal("Full-text search", schema.Description);
        Assert.Equal(new[] { "text" }, schema.InputFieldNames);
        Assert.Equal(new[] { "sparse" }, schema.OutputFieldNames);
    }

    [Fact]
    public void Function_default_description_is_empty_string()
    {
        var schema = new Function("embed", FunctionType.TextEmbedding, inputFieldNames: new[] { "in" }, outputFieldNames: new[] { "out" });

        Assert.Equal("", schema.Description);
    }

    [Fact]
    public void Function_generic_constructor_builds_bm25_schema()
    {
        var schema = new Function("bm25", FunctionType.Bm25, inputFieldNames: new[] { "input" }, outputFieldNames: new[] { "output" }, description: "desc");

        Assert.Equal("bm25", schema.Name);
        Assert.Equal(FunctionType.Bm25, schema.Type);
        Assert.Equal("desc", schema.Description);
        Assert.Equal(new[] { "input" }, schema.InputFieldNames);
        Assert.Equal(new[] { "output" }, schema.OutputFieldNames);
    }

    [Fact]
    public void Function_rejects_null_or_blank_name()
    {
        Assert.Throws<ArgumentNullException>(() => new Function(null!, FunctionType.Bm25, new[] { "i" }, new[] { "o" }));
        Assert.Throws<ArgumentException>(() => new Function(" ", FunctionType.Bm25, inputFieldNames: new[] { "i" }, outputFieldNames: new[] { "o" }));
    }

    [Fact]
    public void Function_rejects_null_field_name_lists()
    {
        Assert.Throws<ArgumentNullException>(() => new Function("f", FunctionType.Bm25, null!, new[] { "o" }));
        Assert.Throws<ArgumentNullException>(() => new Function("f", FunctionType.Bm25, new[] { "i" }, null!));
    }

    [Fact]
    public void CreateVarchar_validates_max_length()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => FieldSchema.CreateVarchar("title", maxLength: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => FieldSchema.CreateVarchar("title", maxLength: -1));
    }

    [Fact]
    public void CreateFloatVector_validates_dimension()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => FieldSchema.CreateFloatVector("embedding", dimension: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => FieldSchema.CreateFloatVector("embedding", dimension: 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => FieldSchema.CreateFloatVector("embedding", dimension: -4));
    }

    [Fact]
    public void Function_roundtrips_server_assigned_id()
    {
        var grpc = new Grpc.FunctionSchema
        {
            Name = "bm25_fn",
            Id = 42,
            Type = Grpc.FunctionType.Bm25,
            Description = "desc"
        };
        grpc.InputFieldNames.Add("text");
        grpc.OutputFieldNames.Add("sparse");
        grpc.InputFieldIds.Add(101);
        grpc.OutputFieldIds.Add(202);

        Function schema = Function.FromGrpc(grpc);

        Assert.Equal(42, schema.Id);
        Assert.Equal("bm25_fn", schema.Name);
        Assert.Equal(FunctionType.Bm25, schema.Type);
        Assert.Equal(new[] { 101L }, schema.InputFieldIds);
        Assert.Equal(new[] { 202L }, schema.OutputFieldIds);

        Grpc.FunctionSchema back = schema.ToGrpcFunctionSchema();

        Assert.Equal(42, back.Id);
        Assert.Equal(Grpc.FunctionType.Bm25, back.Type);
        Assert.Equal(new[] { "text" }, back.InputFieldNames);
        Assert.Equal(new[] { "sparse" }, back.OutputFieldNames);
        // Field IDs are server-assigned describe-only metadata; create (ToGrpc) does not send them.
        Assert.Empty(back.InputFieldIds);
        Assert.Empty(back.OutputFieldIds);
    }

    [Fact]
    public void Function_ToGrpc_maps_all_members()
    {
        var schema = new Function("bm25_fn", FunctionType.Bm25, inputFieldNames: new[] { "a", "b" }, outputFieldNames: new[] { "c" }, description: "desc");

        Grpc.FunctionSchema grpc = schema.ToGrpcFunctionSchema();

        Assert.Equal("bm25_fn", grpc.Name);
        Assert.Equal(Grpc.FunctionType.Bm25, grpc.Type);
        Assert.Equal("desc", grpc.Description);
        Assert.Equal(new[] { "a", "b" }, grpc.InputFieldNames);
        Assert.Equal(new[] { "c" }, grpc.OutputFieldNames);
    }

    [Fact]
    public void Function_roundtrips_params_from_grpc()
    {
        // Describe/round-trip direction: FromGrpc must surface non-empty wire params (not just the setter ->
        // ToGrpc direction covered by Function_params_are_settable_for_any_function_type).
        var grpc = new Grpc.FunctionSchema
        {
            Name = "emb",
            Type = Grpc.FunctionType.TextEmbedding
        };
        grpc.InputFieldNames.Add("text");
        grpc.OutputFieldNames.Add("vector");
        grpc.Params.Add(new Grpc.KeyValuePair { Key = "model_name", Value = "bge-large-en-v1.5" });
        grpc.Params.Add(new Grpc.KeyValuePair { Key = "dim", Value = "1024" });

        Function schema = Function.FromGrpc(grpc);

        Assert.Equal(
            new Dictionary<string, string> { ["model_name"] = "bge-large-en-v1.5", ["dim"] = "1024" },
            schema.Params);

        Grpc.FunctionSchema back = schema.ToGrpcFunctionSchema();
        Assert.Equal("bge-large-en-v1.5", back.Params.Single(p => p.Key == "model_name").Value);
        Assert.Equal("1024", back.Params.Single(p => p.Key == "dim").Value);
    }

    [Fact]
    public void Function_params_are_settable_for_any_function_type()
    {
        // The generic creation path is open: any function type can carry free-form params (e.g. a
        // TextEmbedding function's model_name), not just BM25.
        var schema = new Function("emb", FunctionType.TextEmbedding, inputFieldNames: new[] { "text" }, outputFieldNames: new[] { "vector" })
        {
            Params = new Dictionary<string, string>
            {
                ["model_name"] = "bge-large-en-v1.5",
                ["dim"] = "1024"
            }
        };

        Assert.Equal(
            new Dictionary<string, string> { ["model_name"] = "bge-large-en-v1.5", ["dim"] = "1024" },
            schema.Params);

        Grpc.FunctionSchema grpc = schema.ToGrpcFunctionSchema();
        Assert.Equal("bge-large-en-v1.5", grpc.Params.Single(p => p.Key == "model_name").Value);
        Assert.Equal("1024", grpc.Params.Single(p => p.Key == "dim").Value);
    }

    [Fact]
    public void Function_params_default_to_null()
    {
        var schema = new Function("bm25_fn", FunctionType.Bm25, inputFieldNames: new[] { "text" }, outputFieldNames: new[] { "sparse" });

        Assert.Null(schema.Params);
    }

    [Fact]
    public void HealthState_constructor_sets_properties()
    {
        var state = new HealthState(true, "healthy", MilvusErrorCode.Success);

        Assert.True(state.IsHealthy);
        Assert.Equal("healthy", state.Reason);
        Assert.Equal(MilvusErrorCode.Success, state.ErrorCode);
    }

    [Fact]
    public void HealthState_implements_record_equality()
    {
        var a = new HealthState(false, "unhealthy", MilvusErrorCode.UnexpectedError);
        var b = new HealthState(false, "unhealthy", MilvusErrorCode.UnexpectedError);
        var c = new HealthState(true, "unhealthy", MilvusErrorCode.UnexpectedError);

        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
    }

    [Fact]
    public void FromGrpc_long_ids_populates_long_ids()
    {
        var grpc = new Grpc.IDs { IntId = new Grpc.LongArray { Data = { 1, 2, 3 } } };

        Ids ids = Ids.FromGrpc(grpc);

        IReadOnlyList<long>? longIds = ids.LongIds;
        Assert.NotNull(longIds);
        Assert.Equal(new long[] { 1, 2, 3 }, longIds);
        Assert.Null(ids.StringIds);
    }

    [Fact]
    public void FromGrpc_string_ids_populates_string_ids()
    {
        var grpc = new Grpc.IDs { StrId = new Grpc.StringArray { Data = { "a", "b" } } };

        Ids ids = Ids.FromGrpc(grpc);

        IReadOnlyList<string>? stringIds = ids.StringIds;
        Assert.NotNull(stringIds);
        Assert.Equal(new[] { "a", "b" }, stringIds);
        Assert.Null(ids.LongIds);
    }

    [Fact]
    public void FromGrpc_none_id_field_yields_default()
    {
        Ids ids = Ids.FromGrpc(new Grpc.IDs());

        Assert.Null(ids.LongIds);
        Assert.Null(ids.StringIds);
    }

    [Fact]
    public void Ids_equality_compares_long_ids_by_content()
    {
        var a = Ids.FromGrpc(new Grpc.IDs { IntId = new Grpc.LongArray { Data = { 1, 2 } } });
        var b = Ids.FromGrpc(new Grpc.IDs { IntId = new Grpc.LongArray { Data = { 1, 2 } } });
        var c = Ids.FromGrpc(new Grpc.IDs { IntId = new Grpc.LongArray { Data = { 1, 3 } } });

        Assert.True(a == b);
        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());

        Assert.True(a != c);
        Assert.NotEqual(a, c);
    }

    [Fact]
    public void Ids_long_and_string_ids_are_never_equal()
    {
        var longs = Ids.FromGrpc(new Grpc.IDs { IntId = new Grpc.LongArray { Data = { 1 } } });
        var strings = Ids.FromGrpc(new Grpc.IDs { StrId = new Grpc.StringArray { Data = { "1" } } });

        Assert.NotEqual(longs, strings);
        Assert.False(longs == strings);
        Assert.True(longs != strings);
    }

    [Fact]
    public void Ids_default_instances_are_equal()
    {
        Ids a = default;
        Ids b = Ids.FromGrpc(new Grpc.IDs());

        Assert.True(a == b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
    }

    [Fact]
    public void ReplicaInfo_FromGrpc_maps_all_properties()
    {
        var grpc = new Grpc.ReplicaInfo
        {
            ReplicaID = 100,
            CollectionID = 42,
            ResourceGroupName = "rg1"
        };
        grpc.PartitionIds.AddRange(new long[] { 1, 2 });
        grpc.NodeIds.AddRange(new long[] { 5, 6 });
        grpc.NumOutboundNode.Add("rg2", 3);
        grpc.ShardReplicas.Add(new Grpc.ShardReplica
        {
            LeaderID = 10,
            LeaderAddr = "host:port",
            DmChannelName = "ch-0"
        });

        ReplicaInfo info = ReplicaInfo.FromGrpc(grpc);

        Assert.Equal(100, info.ReplicaId);
        Assert.Equal(42, info.CollectionId);
        Assert.Equal(new long[] { 1, 2 }, info.PartitionIds);
        Assert.Equal(new long[] { 5, 6 }, info.NodeIds);
        Assert.Equal("rg1", info.ResourceGroupName);
        Assert.Equal(3, info.NumOutboundNode["rg2"]);

        ShardReplica shard = Assert.IsType<ShardReplica>(Assert.Single(info.ShardReplicas));
        Assert.Equal(10, shard.LeaderId);
        Assert.Equal("host:port", shard.LeaderAddress);
        Assert.Equal("ch-0", shard.DmChannelName);
    }

    [Fact]
    public void ReplicateCheckpoint_FromGrpc_maps_all_properties()
    {
        var grpc = new Grpc.ReplicateCheckpoint
        {
            ClusterId = "cluster-1",
            Pchannel = "by-dev-rootcoord-dml_0",
            TimeTick = 42
        };
        grpc.MessageId = new Grpc.MessageID { Id = "msg-123", WALName = Grpc.WALName.RocksMq };

        ReplicateCheckpoint checkpoint = ReplicateCheckpoint.FromGrpc(grpc);

        Assert.Equal("cluster-1", checkpoint.ClusterId);
        Assert.Equal("by-dev-rootcoord-dml_0", checkpoint.Pchannel);
        Assert.Equal("msg-123", checkpoint.MessageId);
        Assert.Equal(WalName.RocksMq, checkpoint.WalName);
        Assert.Equal(42UL, checkpoint.TimeTick);
    }

    [Fact]
    public void ReplicateCheckpoint_missing_message_id_yields_empty_string()
    {
        var grpc = new Grpc.ReplicateCheckpoint { ClusterId = "c", Pchannel = "p", TimeTick = 0 };

        ReplicateCheckpoint checkpoint = ReplicateCheckpoint.FromGrpc(grpc);

        Assert.Equal("", checkpoint.MessageId);
        Assert.Equal(0UL, checkpoint.TimeTick);
    }

    [Fact]
    public void ShardReplica_FromGrpc_maps_all_properties()
    {
        var grpc = new Grpc.ShardReplica
        {
            LeaderID = 10,
            LeaderAddr = "10.0.0.1:19530",
            DmChannelName = "by-dev-rootcoord-dml_0"
        };
        grpc.NodeIds.AddRange(new long[] { 10, 11 });

        ShardReplica replica = ShardReplica.FromGrpc(grpc);

        Assert.Equal(10, replica.LeaderId);
        Assert.Equal("10.0.0.1:19530", replica.LeaderAddress);
        Assert.Equal("by-dev-rootcoord-dml_0", replica.DmChannelName);
        Assert.Equal(new long[] { 10, 11 }, replica.NodeIds);
    }

    [Fact]
    public void Ids_equality_and_hash_code()
    {
        Ids a = Ids.FromGrpc(new Grpc.IDs { IntId = new Grpc.LongArray { Data = { 1, 2, 3 } } });
        Ids b = Ids.FromGrpc(new Grpc.IDs { IntId = new Grpc.LongArray { Data = { 1, 2, 3 } } });
        Ids different = Ids.FromGrpc(new Grpc.IDs { IntId = new Grpc.LongArray { Data = { 1, 2 } } });
        Ids strings = Ids.FromGrpc(new Grpc.IDs { StrId = new Grpc.StringArray { Data = { "a" } } });

        Assert.True(a.Equals(b));
        Assert.True(a == b);
        Assert.False(a.Equals(different));
        Assert.False(a.Equals(strings));
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
    }
}
