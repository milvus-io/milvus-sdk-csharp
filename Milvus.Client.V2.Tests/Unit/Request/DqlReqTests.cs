using Xunit;

using Milvus.Client.V2.Requests.Dql;
using Milvus.Client.V2.Types;

namespace Milvus.Client.V2.Tests.Unit.Request;

[Trait("Category", "Unit")]
public class DqlReqTests
{
    [Fact]
    public void QueryReq_forwards_request_level_database_name()
    {
        var request = new QueryReq
        {
            CollectionName = "book",
            Expression = "id > 0",
            DatabaseName = "other_db"
        };

        Grpc.QueryRequest grpc = request.ToGrpcQueryRequest("id");

        Assert.Equal("other_db", grpc.DbName);
    }

    [Fact]
    public void QueryReq_leaves_database_name_empty_when_unset()
    {
        var request = new QueryReq { CollectionName = "book", Expression = "id > 0" };

        Grpc.QueryRequest grpc = request.ToGrpcQueryRequest("id");

        Assert.Equal("", grpc.DbName);
    }

    [Fact]
    public void GetReq_forwards_request_level_database_name()
    {
        var request = new GetReq
        {
            CollectionName = "book",
            Ids = new object[] { 1L },
            DatabaseName = "other_db"
        };

        Grpc.QueryRequest grpc = request.ToGrpcQueryRequest("id");

        Assert.Equal("other_db", grpc.DbName);
    }

    [Fact]
    public void QueryIterator_accepts_offset()
    {
        var request = new QueryIteratorReq
        {
            CollectionName = "book",
            Parameters = new QueryParameters { Offset = 10 }
        };

        request.Validate(); // should not throw
    }

    [Fact]
    public void QueryIterator_accepts_offset_and_limit_beyond_server_bound()
    {
        // Unlike a one-shot query/search, the iterator seeks an arbitrary offset by paging through
        // primary-key-cursor batches (the C++ QueryIteratorImpl::seek supports offset > 16384), so a large
        // offset+limit sum must not be rejected. Mirrors the C++/Java iterator examples.
        var request = new QueryIteratorReq
        {
            CollectionName = "book",
            Parameters = new QueryParameters { Offset = 25000, Limit = 100000 }
        };

        request.Validate(); // should not throw
    }

    [Fact]
    public void QueryIterator_passes_negative_and_zero_limit_through()
    {
        // No client-side limit/offset validation (a non-positive Limit means no limit, a negative Offset is
        // treated as zero), matching the Java/C++/Rust/Python query iterators.
        foreach (int limit in new[] { -1, 0 })
        {
            var request = new QueryIteratorReq
            {
                CollectionName = "book",
                Parameters = new QueryParameters { Limit = limit }
            };
            request.Validate(); // should not throw
        }

        var negativeOffset = new QueryIteratorReq
        {
            CollectionName = "book",
            Parameters = new QueryParameters { Offset = -1 }
        };
        negativeOffset.Validate(); // should not throw
    }

    [Fact]
    public void QueryIterator_accepts_defaults()
    {
        var request = new QueryIteratorReq { CollectionName = "book" };
        request.Validate(); // should not throw
        Assert.Equal(1000, request.BatchSize);
    }

    [Fact]
    public void QueryIterator_rejects_batch_size_out_of_range()
    {
        var request = new QueryIteratorReq { CollectionName = "book", BatchSize = 20000 };
        Assert.Throws<ArgumentOutOfRangeException>(() => request.Validate());
    }

    [Fact]
    public void SearchIterator_passes_negative_limit_through()
    {
        // No client-side limit validation (a negative value means no limit), matching the sibling SDKs.
        var request = new SearchIteratorReq
        {
            CollectionName = "book",
            VectorFieldName = "embedding",
            Vectors = new[] { new ReadOnlyMemory<float>(new[] { 0.1f, 0.2f }) },
            MetricType = MetricType.L2,
            Limit = -1
        };
        request.Validate(); // should not throw
    }

    [Fact]
    public void SearchIterator_defaults_to_unlimited_limit()
    {
        // The default Limit is -1 (a no-limit sentinel, matching Java's UNLIMITED), so an unset Limit keeps
        // the historical "iterate all rows" behavior rather than flipping to zero rows.
        var request = new SearchIteratorReq { CollectionName = "book" };
        Assert.Equal(-1, request.Limit);
    }

    [Fact]
    public void SearchIterator_rejects_offset_and_multi_vector()
    {
        var multi = new SearchIteratorReq
        {
            CollectionName = "book",
            VectorFieldName = "embedding",
            Vectors = new[]
            {
                new ReadOnlyMemory<float>(new[] { 0.1f, 0.2f }),
                new ReadOnlyMemory<float>(new[] { 0.3f, 0.4f })
            },
            MetricType = MetricType.L2
        };
        Assert.Throws<ArgumentException>(() => multi.Validate());

        var offset = new SearchIteratorReq
        {
            CollectionName = "book",
            VectorFieldName = "embedding",
            Vectors = new[] { new ReadOnlyMemory<float>(new[] { 0.1f, 0.2f }) },
            MetricType = MetricType.L2,
            Parameters = new SearchParameters { Offset = 5 }
        };
        Assert.Throws<ArgumentException>(() => offset.Validate());
    }

    [Fact]
    public void SearchIterator_requires_exactly_one_vector_input()
    {
        var request = new SearchIteratorReq
        {
            CollectionName = "book",
            VectorFieldName = "embedding",
            MetricType = MetricType.L2
        };
        Assert.Throws<ArgumentException>(() => request.Validate());
    }

    [Fact]
    public void HybridSearch_validates_empty_requests()
    {
        var request = new HybridSearchReq { CollectionName = "book" };
        Assert.Throws<ArgumentException>(() => request.Validate());
    }

    [Fact]
    public void AnnSearchReq_encodes_binary_embedding_list_placeholder()
    {
        // The hybrid-search ANN leg must encode binary/int8 embedding lists the same way as the standalone
        // SearchReq (type detection, validation and packing are shared via EmbeddingListCodec).
        var request = new AnnSearchReq
        {
            VectorFieldName = "clips[binary]",
            EmbeddingLists =
            [
                new EmbeddingList()
                    .AddBinary(new ReadOnlyMemory<byte>(new byte[] { 1, 2, 3, 4 }))
                    .AddBinary(new ReadOnlyMemory<byte>(new byte[] { 5, 6, 7, 8 }))
            ],
            MetricType = MetricType.MaxSimHamming,
            Limit = 1
        };

        Grpc.PlaceholderValue placeholder = request.ToPlaceholderValue();

        Assert.Equal(Grpc.PlaceholderType.EmbListBinaryVector, placeholder.Type);
        Assert.Single(placeholder.Values);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }, placeholder.Values[0].ToByteArray());
    }

    [Fact]
    public void AnnSearchReq_rejects_mixed_embedding_list_types()
    {
        var request = new AnnSearchReq
        {
            VectorFieldName = "clips[vector]",
            EmbeddingLists =
            [
                new EmbeddingList().AddBinary(new ReadOnlyMemory<byte>(new byte[] { 1, 2, 3, 4 })),
                new EmbeddingList(new[] { new ReadOnlyMemory<float>(new[] { 1f, 2f }) })
            ],
            MetricType = MetricType.MaxSimCosine,
            Limit = 1
        };

        Assert.Throws<ArgumentException>(() => request.ToPlaceholderValue());
    }

    [Fact]
    public void AnnSearchReq_rejects_empty_embedding_list()
    {
        // The hybrid-search ANN leg shares EmbeddingListCodec with SearchReq, so the empty-list, dimension
        // and type-consistency validations must hold through this entry point too (not only the mixed-type
        // rejection exercised above).
        var request = new AnnSearchReq
        {
            VectorFieldName = "clips[vector]",
            EmbeddingLists =
            [
                new EmbeddingList(),
                new EmbeddingList(new[] { new ReadOnlyMemory<float>(new[] { 1f, 2f }) })
            ],
            MetricType = MetricType.MaxSimCosine,
            Limit = 1
        };

        Assert.Throws<ArgumentException>(() => request.ToPlaceholderValue());
    }

    [Fact]
    public void AnnSearchReq_rejects_embedding_lists_with_cross_list_dimension_mismatch()
    {
        var request = new AnnSearchReq
        {
            VectorFieldName = "clips[vector]",
            EmbeddingLists =
            [
                new EmbeddingList(new[] { new ReadOnlyMemory<float>(new[] { 1f, 2f, 3f, 4f }) }),
                new EmbeddingList(new[] { new ReadOnlyMemory<float>(new[] { 1f, 2f }) })
            ],
            MetricType = MetricType.MaxSimCosine,
            Limit = 1
        };

        Assert.Throws<ArgumentException>(() => request.ToPlaceholderValue());
    }

    [Fact]
    public void HybridSearch_requires_weighted_reranker_match()
    {
        var request = new HybridSearchReq
        {
            CollectionName = "book",
            SearchRequests = new[]
            {
                new AnnSearchReq
                {
                    VectorFieldName = "embedding",
                    Vectors = new[] { new ReadOnlyMemory<float>(new[] { 0.1f, 0.2f }) },
                    MetricType = MetricType.L2,
                    Limit = 10
                }
            },
            Limit = 10,
            Reranker = new WeightedReranker(0.5f, 0.5f)
        };

        Assert.Throws<ArgumentException>(() => request.Validate());
    }

    [Fact]
    public void HybridSearch_accepts_large_topk_limit()
    {
        // The large-topk upper cap is removed, but the lower-bound guard kept by the Java/C++/Rust/Python SDKs
        // remains (limit > 0).
        var request = new HybridSearchReq
        {
            CollectionName = "book",
            SearchRequests = new[]
            {
                new AnnSearchReq
                {
                    VectorFieldName = "embedding",
                    Vectors = new[] { new ReadOnlyMemory<float>(new[] { 0.1f, 0.2f }) },
                    MetricType = MetricType.L2,
                    Limit = 10
                }
            },
            Limit = 500000,
            Reranker = new WeightedReranker(1.0f)
        };

        request.Validate(); // should not throw
    }

    [Fact]
    public void HybridSearch_rejects_non_positive_limit_and_negative_offset()
    {
        foreach (int limit in new[] { 0, -1 })
        {
            var request = new HybridSearchReq
            {
                CollectionName = "book",
                SearchRequests = new[]
                {
                    new AnnSearchReq
                    {
                        VectorFieldName = "embedding",
                        Vectors = new[] { new ReadOnlyMemory<float>(new[] { 0.1f, 0.2f }) },
                        MetricType = MetricType.L2,
                        Limit = 10
                    }
                },
                Limit = limit,
                Reranker = new WeightedReranker(1.0f)
            };
            Assert.Throws<ArgumentOutOfRangeException>(() => request.Validate());
        }

        var negativeOffset = new HybridSearchReq
        {
            CollectionName = "book",
            SearchRequests = new[]
            {
                new AnnSearchReq
                {
                    VectorFieldName = "embedding",
                    Vectors = new[] { new ReadOnlyMemory<float>(new[] { 0.1f, 0.2f }) },
                    MetricType = MetricType.L2,
                    Limit = 10
                }
            },
            Limit = 10,
            Parameters = new SearchParameters { Offset = -1 },
            Reranker = new WeightedReranker(1.0f)
        };
        Assert.Throws<ArgumentOutOfRangeException>(() => negativeOffset.Validate());
    }

    [Fact]
    public void AnnSearchReq_accepts_large_topk_limit_with_offset()
    {
        // The large-topk upper cap is removed, but the lower-bound guards kept by the Java/C++/Rust/Python SDKs
        // remain (limit > 0, offset >= 0).
        var request = new AnnSearchReq
        {
            VectorFieldName = "embedding",
            Vectors = new[] { new ReadOnlyMemory<float>(new[] { 0.1f, 0.2f }) },
            MetricType = MetricType.L2,
            Limit = 500000,
            Offset = 1000000
        };
        request.Validate(); // should not throw
    }

    [Fact]
    public void AnnSearchReq_rejects_zero_or_negative_limit_and_negative_offset()
    {
        foreach (int limit in new[] { 0, -1 })
        {
            var request = new AnnSearchReq
            {
                VectorFieldName = "embedding",
                Vectors = new[] { new ReadOnlyMemory<float>(new[] { 0.1f, 0.2f }) },
                MetricType = MetricType.L2,
                Limit = limit
            };
            Assert.Throws<ArgumentOutOfRangeException>(() => request.Validate());
        }

        var negativeOffset = new AnnSearchReq
        {
            VectorFieldName = "embedding",
            Vectors = new[] { new ReadOnlyMemory<float>(new[] { 0.1f, 0.2f }) },
            MetricType = MetricType.L2,
            Limit = 1,
            Offset = -1
        };
        Assert.Throws<ArgumentOutOfRangeException>(() => negativeOffset.Validate());
    }

    [Fact]
    public void QueryReq_unset_consistency_uses_collection_default()
    {
        var request = new QueryReq
        {
            CollectionName = "book",
            Expression = "id > 0",
            Parameters = new QueryParameters() // ConsistencyLevel left unset
        };

        Grpc.QueryRequest grpc = request.ToGrpcQueryRequest();

        Assert.True(grpc.UseDefaultConsistency); // collection default, not forced Session

        request.Parameters.ConsistencyLevel = ConsistencyLevel.Strong;
        grpc = request.ToGrpcQueryRequest();
        Assert.False(grpc.UseDefaultConsistency);
        Assert.Equal(Grpc.ConsistencyLevel.Strong, grpc.ConsistencyLevel);
    }

    [Fact]
    public void QueryReq_maps_ignore_growing_timezone_and_filter_templates()
    {
        var parameters = new QueryParameters
        {
            IgnoreGrowing = true,
            Timezone = "+08:00"
        };
        parameters.FilterTemplates["status"] = "active";
        var request = new QueryReq
        {
            CollectionName = "book",
            Expression = "status == @status",
            Parameters = parameters
        };

        Grpc.QueryRequest grpc = request.ToGrpcQueryRequest();

        var queryParams = grpc.QueryParams.ToDictionary(p => p.Key, p => p.Value);
        Assert.Equal("true", queryParams["ignore_growing"]);
        Assert.Equal("+08:00", queryParams["timezone"]);
        Assert.True(grpc.ExprTemplateValues.ContainsKey("status"));
        Assert.Equal("active", grpc.ExprTemplateValues["status"].StringVal);
    }

    [Fact]
    public void QueryReq_maps_numeric_filter_template_array()
    {
        var parameters = new QueryParameters();
        parameters.FilterTemplates["ids"] = new long[] { 1, 2, 3 };
        var request = new QueryReq
        {
            CollectionName = "book",
            Expression = "id in {ids}",
            Parameters = parameters
        };

        Grpc.QueryRequest grpc = request.ToGrpcQueryRequest();

        Grpc.TemplateValue template = grpc.ExprTemplateValues["ids"];
        Assert.Equal(new long[] { 1, 2, 3 }, template.ArrayVal.LongData.Data);
    }

    [Fact]
    public void QueryReq_accepts_short_first_element_filter_template_array()
    {
        var parameters = new QueryParameters();
        parameters.FilterTemplates["ids"] = new object[] { (short)1, 2 };
        var request = new QueryReq
        {
            CollectionName = "book",
            Expression = "id in {ids}",
            Parameters = parameters
        };

        Grpc.QueryRequest grpc = request.ToGrpcQueryRequest();

        Grpc.TemplateValue template = grpc.ExprTemplateValues["ids"];
        Assert.Equal(new long[] { 1, 2 }, template.ArrayVal.LongData.Data);
    }

    [Theory]
    [InlineData((sbyte)1)]
    [InlineData((ushort)1)]
    [InlineData(1UL)]
    public void QueryReq_accepts_full_integral_filter_template_array(object first)
    {
        var parameters = new QueryParameters();
        parameters.FilterTemplates["ids"] = new object[] { first, Convert.ChangeType(first, first.GetType(), System.Globalization.CultureInfo.InvariantCulture)! };
        var request = new QueryReq
        {
            CollectionName = "book",
            Expression = "id in {ids}",
            Parameters = parameters
        };

        Grpc.QueryRequest grpc = request.ToGrpcQueryRequest();

        Grpc.TemplateValue template = grpc.ExprTemplateValues["ids"];
        Assert.Equal(2, template.ArrayVal.LongData.Data.Count);
        Assert.Equal(Convert.ToInt64(first, System.Globalization.CultureInfo.InvariantCulture), template.ArrayVal.LongData.Data[0]);
    }

    [Fact]
    public void QueryReq_maps_byte_filter_template_array()
    {
        var parameters = new QueryParameters();
        parameters.FilterTemplates["ids"] = new byte[] { 1, 2, 3 };
        var request = new QueryReq
        {
            CollectionName = "book",
            Expression = "id in {ids}",
            Parameters = parameters
        };

        Grpc.QueryRequest grpc = request.ToGrpcQueryRequest();

        Grpc.TemplateValue template = grpc.ExprTemplateValues["ids"];
        Assert.Equal(new long[] { 1, 2, 3 }, template.ArrayVal.LongData.Data);
    }

    [Fact]
    public void QueryReq_rejects_mixed_type_filter_template_array()
    {
        var parameters = new QueryParameters();
        parameters.FilterTemplates["ids"] = new object[] { 1L, "x" };
        var request = new QueryReq
        {
            CollectionName = "book",
            Expression = "id in {ids}",
            Parameters = parameters
        };

        // Mixed-type arrays must fail with a clear ArgumentException (matching C++), not a raw FormatException.
        Assert.Throws<ArgumentException>(() => request.ToGrpcQueryRequest());
    }

    [Fact]
    public void QueryReq_builds_expression_from_parameters_ids_using_primary_key_field()
    {
        var request = new QueryReq
        {
            CollectionName = "book",
            Parameters = new QueryParameters
            {
                Ids = new object[] { 1, 2, 3 }
            }
        };

        Grpc.QueryRequest grpc = request.ToGrpcQueryRequest("id");

        Assert.Equal("id in [1, 2, 3]", grpc.Expr);
        Assert.True(grpc.UseDefaultConsistency);
    }

    [Fact]
    public void QueryReq_quotes_and_escapes_string_ids()
    {
        var request = new QueryReq
        {
            CollectionName = "book",
            Parameters = new QueryParameters
            {
                Ids = new object[] { "a\"b", "c\\d" }
            }
        };

        Grpc.QueryRequest grpc = request.ToGrpcQueryRequest("id");

        Assert.Equal("id in [\"a\\\"b\", \"c\\\\d\"]", grpc.Expr);
    }

    [Fact]
    public void QueryReq_throws_when_expression_and_ids_both_set()
    {
        var request = new QueryReq
        {
            CollectionName = "book",
            Expression = "id > 0",
            Parameters = new QueryParameters { Ids = new object[] { 1 } }
        };

        Assert.Throws<ArgumentException>(() => request.ToGrpcQueryRequest("id"));
    }

    [Fact]
    public void QueryReq_allows_fetch_all_when_expression_and_ids_unset()
    {
        // An empty expression with no ids means fetch-all, matching the C++/Java SDKs (the proxy treats an
        // empty expr as "all rows").
        var request = new QueryReq { CollectionName = "book" };

        Grpc.QueryRequest grpc = request.ToGrpcQueryRequest();

        Assert.Equal("", grpc.Expr);
    }

    [Fact]
    public void QueryReq_normalizes_whitespace_only_expression_to_empty()
    {
        // A whitespace-only expression is treated as "no expression" (fetch-all); the wire must carry an empty
        // expr, not the literal whitespace that would fail the proxy's expression parser.
        var request = new QueryReq { CollectionName = "book", Expression = "   " };

        Grpc.QueryRequest grpc = request.ToGrpcQueryRequest();

        Assert.Equal("", grpc.Expr);
    }

    [Fact]
    public void QueryReq_throws_when_ids_set_without_primary_key_field()
    {
        var request = new QueryReq
        {
            CollectionName = "book",
            Parameters = new QueryParameters { Ids = new object[] { 1 } }
        };

        Assert.Throws<ArgumentException>(() => request.ToGrpcQueryRequest());
    }

    [Fact]
    public void QueryReq_rejects_null_id_elements()
    {
        var request = new QueryReq
        {
            CollectionName = "book",
            Parameters = new QueryParameters { Ids = new object[] { 1L, null!, 3L } }
        };

        Assert.Throws<ArgumentException>(() => request.ToGrpcQueryRequest("id"));
    }

    [Fact]
    public void GetReq_maps_partition_name()
    {
        var request = new GetReq
        {
            CollectionName = "book",
            Ids = new object[] { 1L },
            PartitionName = "p1"
        };

        Grpc.QueryRequest grpc = request.ToGrpcQueryRequest("id");

        Assert.Equal(new[] { "p1" }, grpc.PartitionNames);
    }

    [Fact]
    public void GetReq_omits_partition_names_when_not_set()
    {
        var request = new GetReq { CollectionName = "book", Ids = new object[] { 1L } };

        Grpc.QueryRequest grpc = request.ToGrpcQueryRequest("id");

        Assert.Empty(grpc.PartitionNames);
    }

    [Fact]
    public void GetReq_forwards_extra_parameters_to_query_request()
    {
        var request = new GetReq
        {
            CollectionName = "book",
            Ids = new object[] { 1L },
            ExtraParameters =
            {
                ["timezone"] = "America/Chicago",
                ["ignore_growing"] = "true"
            }
        };

        Grpc.QueryRequest grpc = request.ToGrpcQueryRequest("id");

        var queryParams = grpc.QueryParams.ToDictionary(p => p.Key, p => p.Value);
        Assert.Equal("America/Chicago", queryParams["timezone"]);
        Assert.Equal("true", queryParams["ignore_growing"]);
    }

    [Fact]
    public void GetReq_omits_extra_parameters_when_not_set()
    {
        var request = new GetReq { CollectionName = "book", Ids = new object[] { 1L } };

        Grpc.QueryRequest grpc = request.ToGrpcQueryRequest("id");

        Assert.Empty(grpc.QueryParams);
    }

    [Fact]
    public void QueryReq_accepts_large_topk_limit_with_offset()
    {
        // The large-topk upper cap is removed (no offset+limit window check), but the lower-bound guards
        // kept by the Java/C++/Rust/Python SDKs remain (limit > 0, offset >= 0).
        var request = new QueryReq
        {
            CollectionName = "book",
            Expression = "id > 0",
            Parameters = new QueryParameters { Limit = 500000, Offset = 1000000 }
        };
        Grpc.QueryRequest grpc = request.ToGrpcQueryRequest(); // should not throw
        Assert.NotEmpty(grpc.QueryParams);
    }

    [Fact]
    public void QueryReq_rejects_zero_or_negative_limit_and_negative_offset()
    {
        foreach (int limit in new[] { 0, -1 })
        {
            var request = new QueryReq
            {
                CollectionName = "book",
                Expression = "id > 0",
                Parameters = new QueryParameters { Limit = limit }
            };
            Assert.Throws<ArgumentOutOfRangeException>(() => request.ToGrpcQueryRequest());
        }

        var negativeOffset = new QueryReq
        {
            CollectionName = "book",
            Expression = "id > 0",
            Parameters = new QueryParameters { Offset = -1 }
        };
        Assert.Throws<ArgumentOutOfRangeException>(() => negativeOffset.ToGrpcQueryRequest());
    }

    [Fact]
    public void QueryReq_accepts_unset_limit_and_offset()
    {
        var request = new QueryReq { CollectionName = "book", Expression = "id > 0" };
        Grpc.QueryRequest grpc = request.ToGrpcQueryRequest();
        Assert.Empty(grpc.QueryParams);
    }

    [Fact]
    public void QueryReq_passes_offset_without_limit_through()
    {
        // An offset with no limit is not rejected client-side (parity with the sibling SDKs); it is forwarded
        // and the server silently ignores it (it only parses offset when a limit is present).
        var request = new QueryReq
        {
            CollectionName = "book",
            Expression = "id > 0",
            Parameters = new QueryParameters { Offset = 5 }
        };

        Grpc.QueryRequest grpc = request.ToGrpcQueryRequest(); // should not throw
        Assert.Contains(new Grpc.KeyValuePair { Key = "offset", Value = "5" }, grpc.QueryParams);
    }

    [Fact]
    public void QueryReq_forwards_extra_parameters()
    {
        var request = new QueryReq
        {
            CollectionName = "book",
            Expression = "id > 0",
            Parameters = new QueryParameters
            {
                ExtraParameters = { ["advanced_query"] = "text_match(title, 'time')" }
            }
        };

        Grpc.QueryRequest grpc = request.ToGrpcQueryRequest();

        Assert.Contains(new Grpc.KeyValuePair { Key = "advanced_query", Value = "text_match(title, 'time')" },
            grpc.QueryParams);
    }

    [Fact]
    public void SearchReq_encodes_dense_float_placeholder_little_endian()
    {
        // 1.0f = 0x3F800000 in little-endian bytes (00 00 80 3F), independent of host byte order.
        var request = new SearchReq
        {
            CollectionName = "book",
            VectorFieldName = "embedding",
            Vectors = new[] { new ReadOnlyMemory<float>(new[] { 1.0f, 2.0f }) },
            MetricType = MetricType.L2,
            Limit = 1
        };

        Grpc.PlaceholderValue placeholder = request.ToPlaceholderValue();

        Assert.Equal(Grpc.PlaceholderType.FloatVector, placeholder.Type);
        byte[] raw = placeholder.Values[0].ToByteArray();
        Assert.Equal(new byte[] { 0x00, 0x00, 0x80, 0x3F, 0x00, 0x00, 0x00, 0x40 }, raw);
    }

    [Fact]
    public void SearchReq_encodes_embedding_list_placeholder()
    {
        // An embedding list packs its vectors' floats into a single EmbListFloatVector placeholder value.
        var request = new SearchReq
        {
            CollectionName = "book",
            VectorFieldName = "clips[vector]",
            EmbeddingLists =
            [
                new EmbeddingList(new[]
                {
                    new ReadOnlyMemory<float>(new[] { 1.0f, 2.0f }),
                    new ReadOnlyMemory<float>(new[] { 3.0f, 4.0f })
                })
            ],
            MetricType = MetricType.MaxSimCosine,
            Limit = 1
        };

        Grpc.PlaceholderValue placeholder = request.ToPlaceholderValue();

        Assert.Equal(Grpc.PlaceholderType.EmbListFloatVector, placeholder.Type);
        Assert.Single(placeholder.Values);
        byte[] raw = placeholder.Values[0].ToByteArray();
        Assert.Equal(new byte[] { 0x00, 0x00, 0x80, 0x3F, 0x00, 0x00, 0x00, 0x40, 0x00, 0x00, 0x40, 0x40, 0x00, 0x00, 0x80, 0x40 }, raw);
    }

    [Fact]
    public void SearchReq_encodes_binary_embedding_list_placeholder()
    {
        // A binary embedding list packs all of its vectors' bytes into a single EmbListBinaryVector placeholder
        // value (matching the float branch and the Java SDK's flattened encoding), with one value per list.
        var request = new SearchReq
        {
            CollectionName = "book",
            VectorFieldName = "clips[binary]",
            EmbeddingLists =
            [
                new EmbeddingList()
                    .AddBinary(new ReadOnlyMemory<byte>(new byte[] { 1, 2, 3, 4 }))
                    .AddBinary(new ReadOnlyMemory<byte>(new byte[] { 5, 6, 7, 8 }))
            ],
            MetricType = MetricType.MaxSimHamming,
            Limit = 1
        };

        Grpc.PlaceholderValue placeholder = request.ToPlaceholderValue();

        Assert.Equal(Grpc.PlaceholderType.EmbListBinaryVector, placeholder.Type);
        Assert.Single(placeholder.Values);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }, placeholder.Values[0].ToByteArray());
    }

    [Fact]
    public void SearchReq_rejects_zero_length_vector_in_embedding_list()
    {
        // A zero-length vector would be flattened into an empty placeholder value the server must split by the
        // schema dimension; reject it like an empty list.
        var request = new SearchReq
        {
            CollectionName = "book",
            VectorFieldName = "clips[vector]",
            EmbeddingLists =
            [
                new EmbeddingList(new[]
                {
                    new ReadOnlyMemory<float>(Array.Empty<float>()),
                    new ReadOnlyMemory<float>(new[] { 1f, 2f })
                })
            ],
            MetricType = MetricType.MaxSimCosine,
            Limit = 1
        };

        Assert.Throws<ArgumentException>(() => request.ToPlaceholderValue());
    }

    [Fact]
    public void SearchReq_rejects_empty_embedding_list()
    {
        // An empty embedding list would still be encoded as an empty placeholder value and counted towards nq,
        // which the server may reject opaquely; reject it up front (pymilvus rejects an empty EmbeddingList).
        var request = new SearchReq
        {
            CollectionName = "book",
            VectorFieldName = "clips[vector]",
            EmbeddingLists =
            [
                new EmbeddingList(new[]
                {
                    new ReadOnlyMemory<float>(new[] { 1f, 2f })
                }),
                new EmbeddingList()
            ],
            MetricType = MetricType.MaxSimCosine,
            Limit = 1
        };

        Assert.Throws<ArgumentException>(() => request.ToPlaceholderValue());
    }

    [Fact]
    public void SearchReq_rejects_embedding_list_with_mismatched_dimensions()
    {
        // All vectors within one embedding list must share the same dimension: the list is flattened into one
        // placeholder value that the server splits by the schema dimension, so mixed sizes would be
        // silently mis-split.
        var request = new SearchReq
        {
            CollectionName = "book",
            VectorFieldName = "clips[vector]",
            EmbeddingLists =
            [
                new EmbeddingList(new[]
                {
                    new ReadOnlyMemory<float>(new[] { 1f, 2f }),
                    new ReadOnlyMemory<float>(new[] { 1f, 2f, 3f })
                })
            ],
            MetricType = MetricType.MaxSimCosine,
            Limit = 1
        };

        Assert.Throws<ArgumentException>(() => request.ToPlaceholderValue());
    }

    [Fact]
    public void SearchReq_rejects_embedding_lists_with_cross_list_dimension_mismatch()
    {
        // Each list is flattened into one placeholder value the server splits by the schema dimension, so all
        // lists in one search must share the same vector dimension too; mixing dims across lists would silently
        // mis-split one of them.
        var request = new SearchReq
        {
            CollectionName = "book",
            VectorFieldName = "clips[vector]",
            EmbeddingLists =
            [
                new EmbeddingList(new[]
                {
                    new ReadOnlyMemory<float>(new[] { 1f, 2f, 3f, 4f })
                }),
                new EmbeddingList(new[]
                {
                    new ReadOnlyMemory<float>(new[] { 1f, 2f })
                })
            ],
            MetricType = MetricType.MaxSimCosine,
            Limit = 1
        };

        Assert.Throws<ArgumentException>(() => request.ToPlaceholderValue());
    }

    [Fact]
    public void SearchReq_rejects_embedding_list_that_mixes_vector_types()
    {
        // A single embedding list must carry exactly one vector type: the encode switch packs only one
        // category, so a list mixing float and binary would silently drop one side.
        var request = new SearchReq
        {
            CollectionName = "book",
            VectorFieldName = "clips[vector]",
            EmbeddingLists =
            [
                new EmbeddingList()
                    .Add(new ReadOnlyMemory<float>(new[] { 1f, 2f }))
                    .AddBinary(new ReadOnlyMemory<byte>(new byte[] { 1, 2, 3, 4 }))
            ],
            MetricType = MetricType.MaxSimCosine,
            Limit = 1
        };

        Assert.Throws<ArgumentException>(() => request.ToPlaceholderValue());
    }

    [Fact]
    public void SearchReq_rejects_mixed_embedding_list_types()
    {
        // All embedding lists in one search must share one vector type; the placeholder type is derived from
        // the first non-empty list, so a mixed request would silently mis-encode the others. Reject up front.
        var request = new SearchReq
        {
            CollectionName = "book",
            VectorFieldName = "clips[vector]",
            EmbeddingLists =
            [
                new EmbeddingList().AddBinary(new ReadOnlyMemory<byte>(new byte[] { 1, 2, 3, 4 })),
                new EmbeddingList(new[] { new ReadOnlyMemory<float>(new[] { 1f, 2f }) })
            ],
            MetricType = MetricType.MaxSimHamming,
            Limit = 1
        };

        Assert.Throws<ArgumentException>(() => request.ToPlaceholderValue());
    }

    [Fact]
    public void SearchReq_encodes_int8_embedding_list_placeholder()
    {
        // An int8 embedding list packs all of its vectors into a single EmbListInt8Vector placeholder value.
        var request = new SearchReq
        {
            CollectionName = "book",
            VectorFieldName = "clips[int8]",
            EmbeddingLists =
            [
                new EmbeddingList()
                    .AddInt8(new ReadOnlyMemory<sbyte>(new sbyte[] { 1, -2, 3, -4 }))
                    .AddInt8(new ReadOnlyMemory<sbyte>(new sbyte[] { -5, 6, 7, -8 }))
            ],
            MetricType = MetricType.MaxSimL2,
            Limit = 1
        };

        Grpc.PlaceholderValue placeholder = request.ToPlaceholderValue();

        Assert.Equal(Grpc.PlaceholderType.EmbListInt8Vector, placeholder.Type);
        Assert.Single(placeholder.Values);
        Assert.Equal(new byte[] { 1, 0xFE, 3, 0xFC, 0xFB, 6, 7, 0xF8 }, placeholder.Values[0].ToByteArray());
    }

    [Fact]
    public void SearchReq_encodes_sparse_placeholder()
    {
        // Sparse wire format: one (uint32 LE index, float32 LE value) pair per non-zero element, ascending.
        var request = new SearchReq
        {
            CollectionName = "book",
            VectorFieldName = "sparse",
            SparseVectors = [new SparseVector<float>(new[] { 0, 1 }, new[] { 1.0f, 2.0f })],
            MetricType = MetricType.Ip,
            Limit = 1
        };

        Grpc.PlaceholderValue placeholder = request.ToPlaceholderValue();

        Assert.Equal(Grpc.PlaceholderType.SparseFloatVector, placeholder.Type);
        byte[] raw = Assert.Single(placeholder.Values).ToByteArray();
        Assert.Equal(
            new byte[]
            {
                0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x80, 0x3F, // (0, 1.0f)
                0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x40  // (1, 2.0f)
            },
            raw);
    }

    [Fact]
    public void SearchReq_encodes_float16_placeholder()
    {
        // 1.0 in FP16 = 0x3C00, written little-endian (00 3C).
        var request = new SearchReq
        {
            CollectionName = "book",
            VectorFieldName = "fp16",
            Float16Vectors = [(ReadOnlyMemory<ushort>)new ushort[] { 0x3C00, 0x0000 }],
            MetricType = MetricType.L2,
            Limit = 1
        };

        Grpc.PlaceholderValue placeholder = request.ToPlaceholderValue();

        Assert.Equal(Grpc.PlaceholderType.Float16Vector, placeholder.Type);
        Assert.Equal(new byte[] { 0x00, 0x3C, 0x00, 0x00 }, Assert.Single(placeholder.Values).ToByteArray());
    }

    [Fact]
    public void SearchReq_encodes_bfloat16_placeholder()
    {
        // 1.0 in BF16 = 0x3F80, written little-endian (80 3F).
        var request = new SearchReq
        {
            CollectionName = "book",
            VectorFieldName = "bf16",
            BFloat16Vectors = [(ReadOnlyMemory<ushort>)new ushort[] { 0x3F80, 0x0000 }],
            MetricType = MetricType.L2,
            Limit = 1
        };

        Grpc.PlaceholderValue placeholder = request.ToPlaceholderValue();

        Assert.Equal(Grpc.PlaceholderType.Bfloat16Vector, placeholder.Type);
        Assert.Equal(new byte[] { 0x80, 0x3F, 0x00, 0x00 }, Assert.Single(placeholder.Values).ToByteArray());
    }

    [Fact]
    public void SearchReq_encodes_binary_placeholder()
    {
        var request = new SearchReq
        {
            CollectionName = "book",
            VectorFieldName = "bin",
            BinaryVectors = [(ReadOnlyMemory<byte>)new byte[] { 0x0F, 0xF0 }],
            MetricType = MetricType.Jaccard,
            Limit = 1
        };

        Grpc.PlaceholderValue placeholder = request.ToPlaceholderValue();

        Assert.Equal(Grpc.PlaceholderType.BinaryVector, placeholder.Type);
        Assert.Equal(new byte[] { 0x0F, 0xF0 }, Assert.Single(placeholder.Values).ToByteArray());
    }

    [Fact]
    public void SearchReq_encodes_int8_placeholder()
    {
        var request = new SearchReq
        {
            CollectionName = "book",
            VectorFieldName = "i8",
            Int8Vectors = [(ReadOnlyMemory<sbyte>)new sbyte[] { 1, -2 }],
            MetricType = MetricType.L2,
            Limit = 1
        };

        Grpc.PlaceholderValue placeholder = request.ToPlaceholderValue();

        Assert.Equal(Grpc.PlaceholderType.Int8Vector, placeholder.Type);
        Assert.Equal(new byte[] { 0x01, 0xFE }, Assert.Single(placeholder.Values).ToByteArray());
    }

    [Fact]
    public void QueryReq_forwards_rls_principal_and_skip_rls()
    {
        var request = new QueryReq
        {
            CollectionName = "book",
            Expression = "id > 0",
            RlsPrincipal = "alice",
            SkipRls = true
        };

        Grpc.QueryRequest grpc = request.ToGrpcQueryRequest("id");

        Assert.Equal("alice", grpc.RlsPrincipal);
        Assert.True(grpc.SkipRls);
    }

    [Fact]
    public void QueryReq_omits_rls_fields_when_unset()
    {
        var request = new QueryReq { CollectionName = "book", Expression = "id > 0" };

        Grpc.QueryRequest grpc = request.ToGrpcQueryRequest("id");

        Assert.Equal("", grpc.RlsPrincipal);
        Assert.False(grpc.SkipRls);
    }

    [Fact]
    public void SearchParameters_exposes_typed_index_params()
    {
        var parameters = new SearchParameters
        {
            Ef = 64,
            Nprobe = 8,
            DropRatioSearch = 0.5,
            AnalyzerName = "english",
            Hints = "L2HINT:True",
            JsonPath = "$.price",
            JsonType = "Int64",
            PageRetainOrder = true
        };

        var byKey = parameters.TypedIndexParams.ToDictionary(p => p.Key, p => p.Value);

        Assert.Equal(64, byKey["ef"]);
        Assert.Equal(8, byKey["nprobe"]);
        Assert.Equal(0.5, byKey["drop_ratio_search"]);
        Assert.Equal("english", byKey["analyzer_name"]);
        Assert.Equal("L2HINT:True", byKey["hints"]);
        Assert.Equal("$.price", byKey["json_path"]);
        Assert.Equal("Int64", byKey["json_type"]);
        Assert.Equal(true, byKey["page_retain_order"]);
    }

    [Fact]
    public void SearchParameters_validate_rejects_out_of_range_round_decimal()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SearchParameters { RoundDecimal = -2 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new SearchParameters { RoundDecimal = 7 }.Validate());
        // -1 (disable) and 0..6 are valid.
        new SearchParameters { RoundDecimal = -1 }.Validate();
        new SearchParameters { RoundDecimal = 6 }.Validate();
    }

    [Fact]
    public void SearchParameters_validate_rejects_bad_drop_ratio()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SearchParameters { DropRatioSearch = 1 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new SearchParameters { DropRatioSearch = -0.1 }.Validate());
        new SearchParameters { DropRatioSearch = 0.5 }.Validate();
    }

    [Fact]
    public void SearchParameters_validate_rejects_unknown_json_type()
    {
        Assert.Throws<ArgumentException>(() => new SearchParameters { JsonType = "Float" }.Validate());
        new SearchParameters { JsonType = "VarChar" }.Validate();
    }

    [Fact]
    public void SearchParameters_validate_rejects_dual_supplied_key()
    {
        // A key set through both the typed property and ExtraParameters would be sent twice with disagreeing
        // flat/JSON values; pymilvus rejects exactly this dual supply ("expect just one").
        var parameters = new SearchParameters { Ef = 64 };
        parameters.ExtraParameters["ef"] = "128";

        ArgumentException ex = Assert.Throws<ArgumentException>(() => parameters.Validate());
        Assert.Contains("provide it only once", ex.Message);
    }
}
