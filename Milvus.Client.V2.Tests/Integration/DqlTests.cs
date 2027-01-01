using Xunit;

using Google.Protobuf;

using Milvus.Client.V2;
using Milvus.Client.V2.Requests.Dml;
using Milvus.Client.V2.Requests.Dql;
using Milvus.Client.V2.Responses.Dql;
using Milvus.Client.V2.Types;
using Milvus.Client.V2.Utils;

namespace Milvus.Client.V2.Tests.Integration;

[Trait("Category", "Integration")]
public class DqlTests
{
    [Fact]
    public async Task Search_forwards_request()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        SearchResp response = await client.SearchAsync(
            new SearchReq
            {
                CollectionName = "coll",
                VectorFieldName = "embedding",
                Vectors = new[] { new ReadOnlyMemory<float>(new[] { 1f, 2f, 3f, 4f }) },
                MetricType = MetricType.L2,
                Limit = 2
            },
            TestContext.Current.CancellationToken);

        Assert.Equal("coll", server.Service.LastSearchedCollection);
        Assert.Equal(2, server.Service.LastSearchTopK);
        Assert.Equal(2, response.Ids.LongIds!.Count);
        Assert.Equal(2, response.Scores.Count);
        Assert.Equal(0.5f, response.Scores[0]);
    }

    [Fact]
    public async Task Search_forwards_large_topk_limit()
    {
        // query_mode=large_topk collections allow a top-K beyond the default 16384 (up to 1,000,000); the SDK
        // must not cap it client-side.
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        await client.SearchAsync(
            new SearchReq
            {
                CollectionName = "coll",
                VectorFieldName = "embedding",
                Vectors = new[] { new ReadOnlyMemory<float>(new[] { 1f, 2f, 3f, 4f }) },
                MetricType = MetricType.L2,
                Limit = 500000
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(500000, server.Service.LastSearchTopK);
    }

    [Fact]
    public async Task Search_rejects_non_positive_limit_and_negative_offset()
    {
        // The large-topk upper cap is removed, but the lower-bound guards kept by the Java/C++/Rust/Python
        // SDKs remain (limit > 0, offset >= 0).
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.SearchAsync(
            new SearchReq
            {
                CollectionName = "coll",
                VectorFieldName = "embedding",
                Vectors = new[] { new ReadOnlyMemory<float>(new[] { 1f, 2f, 3f, 4f }) },
                MetricType = MetricType.L2,
                Limit = 0
            },
            TestContext.Current.CancellationToken));

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.SearchAsync(
            new SearchReq
            {
                CollectionName = "coll",
                VectorFieldName = "embedding",
                Vectors = new[] { new ReadOnlyMemory<float>(new[] { 1f, 2f, 3f, 4f }) },
                MetricType = MetricType.L2,
                Limit = 10,
                Parameters = new SearchParameters { Offset = -1 }
            },
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Search_forwards_request_level_database_name()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        await client.SearchAsync(
            new SearchReq
            {
                CollectionName = "coll",
                DatabaseName = "other_db",
                VectorFieldName = "embedding",
                Vectors = new[] { new ReadOnlyMemory<float>(new[] { 1f, 2f, 3f, 4f }) },
                MetricType = MetricType.L2,
                Limit = 2
            },
            TestContext.Current.CancellationToken);

        Grpc.SearchRequest request = Assert.IsType<Grpc.SearchRequest>(server.Service.Requests["Search"]);
        Assert.Equal("other_db", request.DbName);
        Assert.Equal("coll", request.CollectionName);
    }

    [Fact]
    public async Task Search_uses_ts_cache_for_session_consistency()
    {
        using var server = new MockMilvusServer { Service = { NextMutationTimestamp = 100 } };
        using MilvusClientV2 client = server.CreateClient();

        // Simulate a prior DML so the ts cache is populated.
        CollectionTsCache.Instance.Clear();
        CollectionTsCache.Instance.Set(server.Uri, "default", "session_coll", 100);

        await client.SearchAsync(
            new SearchReq
            {
                CollectionName = "session_coll",
                VectorFieldName = "embedding",
                Vectors = new[] { new ReadOnlyMemory<float>(new[] { 1f, 2f }) },
                MetricType = MetricType.L2,
                Limit = 1,
                Parameters = new SearchParameters { ConsistencyLevel = ConsistencyLevel.Session }
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(100UL, server.Service.LastSearchGuaranteeTimestamp);
    }

    [Fact]
    public async Task Search_unset_consistency_still_sends_session_guarantee_timestamp()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        CollectionTsCache.Instance.Clear();
        CollectionTsCache.Instance.Set(server.Uri, "default", "session_coll", 200);

        await client.SearchAsync(
            new SearchReq
            {
                CollectionName = "session_coll",
                VectorFieldName = "embedding",
                Vectors = new[] { new ReadOnlyMemory<float>(new[] { 1f, 2f }) },
                MetricType = MetricType.L2,
                Limit = 1
            },
            TestContext.Current.CancellationToken);

        // Unset consistency still carries the Session-style cached timestamp (matching C++ DeduceGuaranteeTimestamp
        // on NONE and the design doc §4.6), so insert-then-search honors read-your-writes.
        Assert.Equal(200UL, server.Service.LastSearchGuaranteeTimestamp);
        Assert.True(server.Service.LastSearchUseDefaultConsistency);
    }

    [Fact]
    public async Task Search_serializes_ignore_growing()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        var parameters = new SearchParameters { IgnoreGrowing = true };

        await client.SearchAsync(
            new SearchReq
            {
                CollectionName = "coll",
                VectorFieldName = "embedding",
                Vectors = new[] { new ReadOnlyMemory<float>(new[] { 1f, 2f }) },
                MetricType = MetricType.L2,
                Limit = 1,
                Parameters = parameters
            },
            TestContext.Current.CancellationToken);

        var byKey = server.Service.LastSearchParams.ToDictionary(p => p.Key, p => p.Value);
        Assert.Equal("true", byKey["ignore_growing"]);
    }

    [Fact]
    public async Task Search_serializes_timezone_radius_range_filter_and_rerank()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        await client.SearchAsync(
            new SearchReq
            {
                CollectionName = "coll",
                VectorFieldName = "embedding",
                Vectors = new[] { new ReadOnlyMemory<float>(new[] { 1f, 2f }) },
                MetricType = MetricType.L2,
                Limit = 1,
                Parameters = new SearchParameters
                {
                    Timezone = "+08:00",
                    Radius = "0.5",
                    RangeFilter = "1.0"
                }
            },
            TestContext.Current.CancellationToken);

        var byKey = server.Service.LastSearchParams.ToDictionary(p => p.Key, p => p.Value);
        Assert.Equal("+08:00", byKey["timezone"]);
        Assert.Equal("0.5", byKey["radius"]);
        Assert.Equal("1.0", byKey["range_filter"]);

        // The proxy detects range search from the "params" JSON string, so radius/range_filter must also be
        // embedded there (as numbers, since string-typed radius/range_filter is rejected server-side).
        using var paramsJson = System.Text.Json.JsonDocument.Parse(byKey["params"]);
        Assert.Equal(0.5, paramsJson.RootElement.GetProperty("radius").GetDouble());
        Assert.Equal(1.0, paramsJson.RootElement.GetProperty("range_filter").GetDouble());
    }

    [Fact]
    public async Task Search_serializes_group_by_parameters()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        await client.SearchAsync(
            new SearchReq
            {
                CollectionName = "coll",
                VectorFieldName = "embedding",
                Vectors = new[] { new ReadOnlyMemory<float>(new[] { 1f, 2f }) },
                MetricType = MetricType.L2,
                Limit = 1,
                Parameters = new SearchParameters
                {
                    GroupByField = "category",
                    GroupSize = 5,
                    StrictGroupSize = true
                }
            },
            TestContext.Current.CancellationToken);

        var byKey = server.Service.LastSearchParams.ToDictionary(p => p.Key, p => p.Value);
        Assert.Equal("category", byKey["group_by_field"]);
        Assert.Equal("5", byKey["group_size"]);
        Assert.Equal("true", byKey["strict_group_size"]);
    }

    [Fact]
    public async Task HybridSearch_serializes_group_by_on_sub_request()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        await client.HybridSearchAsync(
            new HybridSearchReq
            {
                CollectionName = "coll",
                Limit = 1,
                SearchRequests =
                [
                    new AnnSearchReq
                    {
                        VectorFieldName = "embedding",
                        Vectors = new[] { new ReadOnlyMemory<float>(new[] { 1f, 2f }) },
                        MetricType = MetricType.L2,
                        Limit = 1,
                        GroupByField = "category",
                        GroupSize = 3
                    }
                ]
            },
            TestContext.Current.CancellationToken);

        var search = Assert.IsType<Milvus.Client.Grpc.HybridSearchRequest>(server.Service.Requests["HybridSearch"]);
        var subByKey = search.Requests[0].SearchParams.ToDictionary(p => p.Key, p => p.Value);
        Assert.Equal("category", subByKey["group_by_field"]);
        Assert.Equal("3", subByKey["group_size"]);
    }

    [Fact]
    public async Task Search_forwards_function_chains_and_search_aggregation()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        await client.SearchAsync(
            new SearchReq
            {
                CollectionName = "coll",
                VectorFieldName = "embedding",
                Vectors = new[] { new ReadOnlyMemory<float>(new[] { 1f, 2f }) },
                MetricType = MetricType.L2,
                Limit = 2,
                FunctionChains =
                {
                    new FunctionChain
                    {
                        Stage = FunctionChainStage.L2Rerank,
                        Name = "rerank",
                        Ops = { FunctionChainOp.Limit(10) }
                    }
                },
                SearchAggregation = new SearchAggregation
                {
                    Fields = { "color" },
                    Size = 10
                }
            },
            TestContext.Current.CancellationToken);

        var request = Assert.IsType<Milvus.Client.Grpc.SearchRequest>(server.Service.Requests["Search"]);
        Grpc.FunctionChain chain = Assert.Single(request.FunctionChains);
        Assert.Equal(Grpc.FunctionChainStage.L2Rerank, chain.Stage);
        Assert.Equal("rerank", chain.Name);
        Assert.Equal("limit", Assert.Single(chain.Ops).Op);
        Assert.Equal(new[] { "color" }, request.SearchAggregation.Fields);
        Assert.Equal(10, request.SearchAggregation.Size);
    }

    [Fact]
    public async Task Search_forwards_typed_index_params()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        await client.SearchAsync(
            new SearchReq
            {
                CollectionName = "coll",
                VectorFieldName = "embedding",
                Vectors = new[] { new ReadOnlyMemory<float>(new[] { 1f, 2f }) },
                MetricType = MetricType.Cosine,
                Limit = 2,
                Parameters = new SearchParameters
                {
                    Ef = 64,
                    Nprobe = 8,
                    DropRatioSearch = 0.5,
                    AnalyzerName = "english",
                    Hints = "L2HINT:True",
                    JsonPath = "$.price",
                    JsonType = "Int64",
                    PageRetainOrder = true
                }
            },
            TestContext.Current.CancellationToken);

        var request = Assert.IsType<Milvus.Client.Grpc.SearchRequest>(server.Service.Requests["Search"]);
        var flat = request.SearchParams.ToDictionary(p => p.Key, p => p.Value);

        // The typed params ride as flat search_params keys (mirroring ExtraParameters) ...
        Assert.Equal("64", flat["ef"]);
        Assert.Equal("8", flat["nprobe"]);
        Assert.Equal("L2HINT:True", flat["hints"]);
        Assert.Equal("Int64", flat["json_type"]);
        Assert.Equal("true", flat["page_retain_order"]);

        // ... and are embedded in the "params" JSON with their native types.
        using var doc = System.Text.Json.JsonDocument.Parse(flat["params"]);
        Assert.Equal(64, doc.RootElement.GetProperty("ef").GetInt32());
        Assert.Equal(8, doc.RootElement.GetProperty("nprobe").GetInt32());
        Assert.Equal(0.5, doc.RootElement.GetProperty("drop_ratio_search").GetDouble());
        Assert.Equal("english", doc.RootElement.GetProperty("analyzer_name").GetString());
        Assert.Equal("$.price", doc.RootElement.GetProperty("json_path").GetString());
        Assert.True(doc.RootElement.GetProperty("page_retain_order").GetBoolean());
    }

    [Fact]
    public async Task Search_writes_the_params_json_with_native_types_and_escaping()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        var parameters = new SearchParameters
        {
            Radius = "0.5",
            RangeFilter = "1.0",
            Ef = 64,
            DropRatioSearch = 0.5,
            AnalyzerName = "english",
            PageRetainOrder = true
        };
        parameters.ExtraParameters["note"] = "a\"b<\u00e9";

        await client.SearchAsync(
            new SearchReq
            {
                CollectionName = "coll",
                VectorFieldName = "embedding",
                Vectors = new[] { new ReadOnlyMemory<float>(new[] { 1f, 2f }) },
                MetricType = MetricType.L2,
                Limit = 1,
                Parameters = parameters
            },
            TestContext.Current.CancellationToken);

        var byKey = server.Service.LastSearchParams.ToDictionary(p => p.Key, p => p.Value);

        // The exact text: the JSON is written by hand (no reflection-based serialization, which trimmed and
        // NativeAOT apps disable), and must stay what JsonSerializer produced for the same values.
        // The text also fixes the member order, which is the order Combine adds them in: ExtraParameters,
        // then radius/range_filter, then TypedIndexParams. The server does not depend on that order, so a
        // reorder in Combine only needs this expected text updated.
        Assert.Equal(
            @"{""note"":""a\u0022b\u003C\u00E9"",""radius"":0.5,""range_filter"":1,""ef"":64," +
            @"""drop_ratio_search"":0.5,""analyzer_name"":""english"",""page_retain_order"":true}",
            byKey["params"]);
    }

    [Fact]
    public async Task HybridSearch_rejects_typed_index_params_on_top_level()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        // The typed index params have no wire slot at the hybrid top level (java/pymilvus put them on each
        // AnnSearchRequest leg); they must fail fast instead of being silently dropped.
        await Assert.ThrowsAsync<ArgumentException>(async () => await client.HybridSearchAsync(
            new HybridSearchReq
            {
                CollectionName = "coll",
                Limit = 10,
                SearchRequests =
                [
                    new AnnSearchReq
                    {
                        VectorFieldName = "embedding",
                        Vectors = new[] { new ReadOnlyMemory<float>(new[] { 1f, 2f }) },
                        Limit = 10
                    }
                ],
                Parameters = new SearchParameters { Ef = 64 }
            },
            TestContext.Current.CancellationToken));

        Assert.DoesNotContain("HybridSearch", server.Service.Requests.Keys);
    }

    [Fact]
    public async Task SearchIterator_typed_ef_guard_rejects_ef_smaller_than_batch_size()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        // The HNSW ef guard must apply to the typed Ef too, not only ExtraParameters["ef"] (pymilvus reads
        // ef from its params bag regardless of surface).
        server.Service.DescribeIndexHnsw = true;
        var iterator = client.SearchIteratorAsync(new SearchIteratorReq
        {
            CollectionName = "coll",
            VectorFieldName = "embedding",
            Vectors = new[] { new ReadOnlyMemory<float>(new[] { 1f, 2f }) },
            MetricType = MetricType.L2,
            Limit = 100,
            BatchSize = 100,
            Parameters = new SearchParameters { Ef = 10 }
        });

        await Assert.ThrowsAsync<ArgumentException>(async () =>
        {
            await foreach (var _ in iterator.WithCancellation(TestContext.Current.CancellationToken))
            {
            }
        });
    }

    [Theory]
    [InlineData(MetricType.L2, "1.0", "0.5")]
    [InlineData(MetricType.Hamming, "1.0", "0.5")]
    [InlineData(MetricType.Jaccard, "1.0", "0.5")]
    [InlineData(MetricType.MaxSimL2, "1.0", "0.5")]
    [InlineData(MetricType.Ip, "0.5", "1.0")]
    [InlineData(MetricType.Cosine, "0.5", "1.0")]
    [InlineData(MetricType.Bm25, "0.5", "1.0")]
    [InlineData(MetricType.MhJaccard, "0.5", "1.0")]
    [InlineData(MetricType.MaxSim, "0.5", "1.0")]
    [InlineData(MetricType.MaxSimCosine, "0.5", "1.0")]
    [InlineData(MetricType.MaxSimIp, "0.5", "1.0")]
    public async Task SearchIterator_accepts_valid_radius_and_range_filter(
        MetricType metricType, string radius, string rangeFilter)
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();
        server.Service.SearchIteratorToken = "tok-1";

        int pages = 0;
        await foreach (SingleResult _ in CreateRangeIterator(client, metricType, radius, rangeFilter)
            .WithCancellation(TestContext.Current.CancellationToken))
        {
            pages++;
        }

        Assert.Equal(1, pages);
        var request = Assert.Single(server.Service.SearchRequests);
        var searchParams = request.SearchParams.ToDictionary(p => p.Key, p => p.Value);
        Assert.Equal(radius, searchParams["radius"]);
        Assert.Equal(rangeFilter, searchParams["range_filter"]);
    }

    [Theory]
    [InlineData(MetricType.L2, "0.5", "1.0")]
    [InlineData(MetricType.L2, "1.0", "1.0")]
    [InlineData(MetricType.Ip, "1.0", "0.5")]
    [InlineData(MetricType.Ip, "1.0", "1.0")]
    [InlineData(MetricType.Cosine, "1.0", "0.5")]
    [InlineData(MetricType.Bm25, "1.0", "0.5")]
    public async Task SearchIterator_rejects_invalid_radius_and_range_filter(
        MetricType metricType, string radius, string rangeFilter)
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();
        server.Service.SearchIteratorToken = "tok-1";

        await Assert.ThrowsAsync<ArgumentException>(async () =>
        {
            await foreach (SingleResult _ in CreateRangeIterator(client, metricType, radius, rangeFilter)
                .WithCancellation(TestContext.Current.CancellationToken))
            {
            }
        });
        Assert.Empty(server.Service.SearchRequests);
    }

    private static SearchIterator CreateRangeIterator(
        MilvusClientV2 client, MetricType metricType, string radius, string rangeFilter)
        => client.SearchIteratorAsync(new SearchIteratorReq
        {
            CollectionName = "coll",
            VectorFieldName = "embedding",
            Vectors = new[] { new ReadOnlyMemory<float>(new[] { 1f, 2f }) },
            MetricType = metricType,
            Limit = 1,
            BatchSize = 1,
            Parameters = new SearchParameters { Radius = radius, RangeFilter = rangeFilter }
        });

    [Fact]
    public async Task HybridSearch_forwards_top_level_and_leg_function_chains()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        await client.HybridSearchAsync(
            new HybridSearchReq
            {
                CollectionName = "coll",
                Limit = 10,
                SearchRequests =
                [
                    new AnnSearchReq
                    {
                        VectorFieldName = "embedding",
                        Vectors = new[] { new ReadOnlyMemory<float>(new[] { 1f, 2f }) },
                        Limit = 10,
                        FunctionChains =
                        {
                            new FunctionChain
                            {
                                Stage = FunctionChainStage.L1Rerank,
                                Ops = { FunctionChainOp.Sort("$score", desc: true) }
                            }
                        }
                    }
                ],
                FunctionChains =
                {
                    new FunctionChain
                    {
                        Stage = FunctionChainStage.L2Rerank,
                        Ops = { FunctionChainOp.Limit(10) }
                    }
                }
            },
            TestContext.Current.CancellationToken);

        var request = Assert.IsType<Milvus.Client.Grpc.HybridSearchRequest>(server.Service.Requests["HybridSearch"]);
        Grpc.FunctionChain top = Assert.Single(request.FunctionChains);
        Assert.Equal(Grpc.FunctionChainStage.L2Rerank, top.Stage);
        Grpc.FunctionChain leg = Assert.Single(request.Requests[0].FunctionChains);
        Assert.Equal(Grpc.FunctionChainStage.L1Rerank, leg.Stage);
        Assert.Equal("sort", Assert.Single(leg.Ops).Op);
    }

    [Fact]
    public async Task Search_rejects_Rerank_as_having_no_wire_representation()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        var parameters = new SearchParameters { Rerank = "rrf" };

        await Assert.ThrowsAsync<ArgumentException>(async () => await client.SearchAsync(
            new SearchReq
            {
                CollectionName = "coll",
                VectorFieldName = "embedding",
                Vectors = new[] { new ReadOnlyMemory<float>(new[] { 1f, 2f }) },
                MetricType = MetricType.L2,
                Limit = 1,
                Parameters = parameters
            },
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Search_by_ids_sends_ids_instead_of_placeholder()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        await client.SearchAsync(
            new SearchReq
            {
                CollectionName = "coll",
                VectorFieldName = "embedding",
                Ids = new object[] { 1L, 2L, 3L },
                MetricType = MetricType.L2,
                Limit = 3
            },
            TestContext.Current.CancellationToken);

        var request = Assert.IsType<Milvus.Client.Grpc.SearchRequest>(server.Service.Requests["Search"]);
        Assert.NotNull(request.Ids);
        Assert.Equal(new long[] { 1L, 2L, 3L }, request.Ids.IntId.Data);
        Assert.True(string.IsNullOrEmpty(request.PlaceholderGroup.ToStringUtf8()) || request.PlaceholderGroup.Length == 0);
    }

    [Theory]
    [InlineData((sbyte)1)]
    [InlineData((ushort)1)]
    [InlineData(1UL)]
    public async Task Search_by_ids_accepts_full_integral_widths(object first)
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        await client.SearchAsync(
            new SearchReq
            {
                CollectionName = "coll",
                VectorFieldName = "embedding",
                Ids = new object[] { first, Convert.ChangeType(first, first.GetType(), System.Globalization.CultureInfo.InvariantCulture)! },
                MetricType = MetricType.L2,
                Limit = 2
            },
            TestContext.Current.CancellationToken);

        var request = Assert.IsType<Milvus.Client.Grpc.SearchRequest>(server.Service.Requests["Search"]);
        Assert.NotNull(request.Ids);
        Assert.Equal(new long[] { 1L, 1L }, request.Ids.IntId.Data);
    }

    [Fact]
    public async Task Search_forwards_large_topk_limit_with_offset()
    {
        // No client-side topK/offset+limit cap (mirroring the sibling SDKs); the server enforces the bound.
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        await client.SearchAsync(
            new SearchReq
            {
                CollectionName = "coll",
                VectorFieldName = "embedding",
                Vectors = new[] { new ReadOnlyMemory<float>(new[] { 1f, 2f, 3f, 4f }) },
                MetricType = MetricType.L2,
                Limit = 2,
                Parameters = new SearchParameters { Offset = 1000000 }
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(2, server.Service.LastSearchTopK);
        Grpc.SearchRequest request = Assert.IsType<Grpc.SearchRequest>(server.Service.Requests["Search"]);
        Assert.Contains(request.SearchParams, p => p.Key == "offset" && p.Value == "1000000");
    }

    [Fact]
    public async Task Query_forwards_expression()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        QueryResp response = await client.QueryAsync(
            new QueryReq
            {
                CollectionName = "coll",
                Expression = "id in [1, 2]",
                Parameters = new QueryParameters { OutputFields = { "id" } }
            },
            TestContext.Current.CancellationToken);

        Assert.Equal("coll", server.Service.LastQueriedCollection);
        Assert.Equal("id in [1, 2]", server.Service.LastQueryExpression);
        Assert.Single(response.FieldsData);
    }

    [Fact]
    public async Task Query_forwards_large_topk_limit()
    {
        // query_mode=large_topk collections allow a limit beyond the default 16384 (up to 1,000,000); the SDK
        // must not cap it client-side.
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        await client.QueryAsync(
            new QueryReq
            {
                CollectionName = "coll",
                Expression = "id in [1, 2]",
                Parameters = new QueryParameters { Limit = 500000 }
            },
            TestContext.Current.CancellationToken);

        Assert.Contains(server.Service.LastQueryLimit, limit => limit == "500000");
    }

    [Fact]
    public async Task Query_forwards_offset_without_limit()
    {
        // An offset with no limit is not rejected client-side (parity with the sibling SDKs); it is forwarded
        // and the server silently ignores it.
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        await client.QueryAsync(
            new QueryReq
            {
                CollectionName = "coll",
                Expression = "id > 0",
                Parameters = new QueryParameters { Offset = 5 }
            },
            TestContext.Current.CancellationToken);

        Grpc.QueryRequest request = Assert.IsType<Grpc.QueryRequest>(server.Service.Requests["Query"]);
        Assert.Contains(request.QueryParams, p => p.Key == "offset" && p.Value == "5");
        Assert.DoesNotContain(request.QueryParams, p => p.Key == "limit");
    }

    [Fact]
    public async Task Query_uses_ts_cache_for_session_consistency()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        CollectionTsCache.Instance.Clear();
        CollectionTsCache.Instance.Set(server.Uri, "default", "session_coll", 300);

        await client.QueryAsync(
            new QueryReq
            {
                CollectionName = "session_coll",
                Expression = "id in [1, 2]",
                Parameters = new QueryParameters { ConsistencyLevel = ConsistencyLevel.Session }
            },
            TestContext.Current.CancellationToken);

        // The Query path must stamp the Session guarantee timestamp for read-your-writes, like Search.
        Assert.Equal(300UL, server.Service.LastQueryGuaranteeTimestamp);
    }

    [Fact]
    public async Task Get_uses_ts_cache_for_session_consistency()
    {
        using var server = new MockMilvusServer { Service = { DescribeSchema = BuildSchema() } };
        using MilvusClientV2 client = server.CreateClient();

        SchemaCache.Instance.Clear();
        CollectionTsCache.Instance.Clear();
        CollectionTsCache.Instance.Set(server.Uri, "default", "coll", 400);

        await client.GetAsync(
            new GetReq { CollectionName = "coll", Ids = new object[] { 1L, 2L } },
            TestContext.Current.CancellationToken);

        // The Get path must stamp the Session guarantee timestamp for read-your-writes, like Query/Search.
        Assert.Equal(400UL, server.Service.LastQueryGuaranteeTimestamp);
    }

    [Fact]
    public async Task Get_builds_query_by_primary_key()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        // The mock DescribeCollection has no schema, so Get needs one via the (mock) describe path.
        // Give the mock a describable schema by adding a primary-key field through DescribeCollectionResp.
        SchemaCache.Instance.Clear();
        server.Service.DescribeSchema = BuildSchema();

        GetResp response = await client.GetAsync(
            new GetReq { CollectionName = "coll", Ids = new object[] { 1L, 2L } },
            TestContext.Current.CancellationToken);

        Assert.Single(response.FieldsData);
        Assert.Equal("id in [1, 2]", server.Service.LastQueryExpression);
    }

    [Fact]
    public async Task Get_forwards_extra_parameters()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        SchemaCache.Instance.Clear();
        server.Service.DescribeSchema = BuildSchema();

        await client.GetAsync(
            new GetReq
            {
                CollectionName = "coll",
                Ids = new object[] { 1L, 2L },
                ExtraParameters =
                {
                    ["timezone"] = "America/Chicago",
                    ["ignore_growing"] = "true"
                }
            },
            TestContext.Current.CancellationToken);

        var grpcRequest = Assert.IsType<Milvus.Client.Grpc.QueryRequest>(server.Service.Requests["Query"]);
        var queryParams = grpcRequest.QueryParams.ToDictionary(p => p.Key, p => p.Value);
        Assert.Equal("America/Chicago", queryParams["timezone"]);
        Assert.Equal("true", queryParams["ignore_growing"]);
    }

    [Fact]
    public async Task Get_empty_ids_short_circuits_without_rpc()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        SchemaCache.Instance.Clear();
        CollectionTsCache.Instance.Clear();

        // An empty id list returns an empty result without issuing the Query/Describe RPC (mirroring the
        // Java SDK); the connection check still runs first, so a Connect RPC is issued.
        GetResp response = await client.GetAsync(
            new GetReq { CollectionName = "coll", Ids = [] },
            TestContext.Current.CancellationToken);

        Assert.Empty(response.FieldsData);
        Assert.True(server.Service.Requests.ContainsKey("Connect"));
        Assert.False(server.Service.Requests.ContainsKey("DescribeCollection"));
        Assert.False(server.Service.Requests.ContainsKey("Query"));
    }

    [Fact]
    public async Task Search_forwards_highlighter_type()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        var parameters = new SearchParameters
        {
            HighlightType = HighlightType.Semantic
        };
        parameters.Highlighter["max_length"] = "20";

        await client.SearchAsync(
            new SearchReq
            {
                CollectionName = "coll",
                VectorFieldName = "embedding",
                Vectors = new[] { new ReadOnlyMemory<float>(new[] { 1f, 2f, 3f, 4f }) },
                MetricType = MetricType.L2,
                Limit = 1,
                Parameters = parameters
            },
            TestContext.Current.CancellationToken);

        var grpcRequest = Assert.IsType<Milvus.Client.Grpc.SearchRequest>(server.Service.Requests["Search"]);
        Assert.Equal(Grpc.HighlightType.Semantic, grpcRequest.Highlighter.Type);
        Assert.Equal("20", grpcRequest.Highlighter.Params.Single(p => p.Key == "max_length").Value);
    }

    [Fact]
    public async Task Search_parses_metrics_from_status_extra_info()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        server.Service.SearchMetricsStatus = new Milvus.Client.Grpc.Status
        {
            ExtraInfo =
            {
                { "report_value", "7" },
                { "scanned_remote_bytes", "30" },
                { "scanned_total_bytes", "60" },
                { "cache_hit_ratio", "0.9" }
            }
        };

        SearchResp response = await client.SearchAsync(
            new SearchReq
            {
                CollectionName = "coll",
                VectorFieldName = "embedding",
                Vectors = new[] { new ReadOnlyMemory<float>(new[] { 1f, 2f, 3f, 4f }) },
                MetricType = MetricType.L2,
                Limit = 1
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(7, response.Cost);
        Assert.Equal(30, response.ScannedRemoteBytes);
        Assert.Equal(60, response.ScannedTotalBytes);
        Assert.Equal(0.9f, response.CacheHitRatio);
    }

    [Fact]
    public async Task HybridSearch_forwards_sub_requests_and_reranker()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        SearchResp response = await client.HybridSearchAsync(
            new HybridSearchReq
            {
                CollectionName = "coll",
                SearchRequests =
                [
                    new AnnSearchReq
                    {
                        VectorFieldName = "embedding",
                        Vectors = new[] { new ReadOnlyMemory<float>(new[] { 1f, 2f, 3f, 4f }) },
                        MetricType = MetricType.L2,
                        Limit = 10
                    },
                    new AnnSearchReq
                    {
                        VectorFieldName = "embedding",
                        Vectors = new[] { new ReadOnlyMemory<float>(new[] { 1f, 2f, 3f, 4f }) },
                        MetricType = MetricType.Ip,
                        Limit = 10
                    }
                ],
                Limit = 3
            },
            TestContext.Current.CancellationToken);

        var grpcRequest =
            Assert.IsType<Milvus.Client.Grpc.HybridSearchRequest>(server.Service.Requests["HybridSearch"]);
        Assert.Equal("coll", grpcRequest.CollectionName);
        Assert.Equal(2, grpcRequest.Requests.Count);
        Assert.Equal(2, grpcRequest.Requests.Count(r => r.PlaceholderGroup.Length > 0));

        var rankParams = grpcRequest.RankParams.ToDictionary(p => p.Key, p => p.Value);
        Assert.Equal("3", rankParams["limit"]);
        Assert.Equal("rrf", rankParams["strategy"]);

        Assert.Equal(3, response.Ids.LongIds!.Count);
        Assert.Equal(3, response.Scores.Count);
    }

    [Fact]
    public async Task HybridSearch_forwards_embedding_list_sub_request()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        await client.HybridSearchAsync(
            new HybridSearchReq
            {
                CollectionName = "coll",
                SearchRequests =
                [
                    new AnnSearchReq
                    {
                        VectorFieldName = "clips[vector]",
                        EmbeddingLists =
                        [
                            new EmbeddingList(new[]
                            {
                                new ReadOnlyMemory<float>(new[] { 1f, 2f, 3f, 4f }),
                                new ReadOnlyMemory<float>(new[] { 0.1f, 0.2f, 0.3f, 0.4f })
                            })
                        ],
                        MetricType = MetricType.MaxSimCosine,
                        Limit = 5
                    }
                ],
                Limit = 5
            },
            TestContext.Current.CancellationToken);

        var grpcRequest =
            Assert.IsType<Milvus.Client.Grpc.HybridSearchRequest>(server.Service.Requests["HybridSearch"]);
        Grpc.SearchRequest sub = Assert.Single(grpcRequest.Requests);
        Assert.Equal("clips[vector]", sub.SearchParams.Single(p => p.Key == "anns_field").Value);
        Assert.Equal("MAX_SIM_COSINE", sub.SearchParams.Single(p => p.Key == "metric_type").Value);
        // nq is the embedding-list count (the struct elements to score), and the placeholder type is EmbListFloatVector.
        Assert.Equal(1, sub.Nq);
        Grpc.PlaceholderGroup group = Grpc.PlaceholderGroup.Parser.ParseFrom(sub.PlaceholderGroup);
        Grpc.PlaceholderValue value = Assert.Single(group.Placeholders);
        Assert.Equal(Grpc.PlaceholderType.EmbListFloatVector, value.Type);
    }

    [Fact]
    public async Task QueryIterator_pages_over_results_with_pk_cursor()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        SchemaCache.Instance.Clear();
        server.Service.DescribeSchema = BuildIteratorSchema();

        await client.InsertAsync(
            new InsertReq
            {
                CollectionName = "iter_coll",
                ColumnsData =
                [
                    FieldData.Create("id", new long[] { 1L }),
                    FieldData.CreateFloatVector("embedding", new[] { new ReadOnlyMemory<float>(new[] { 1f, 2f, 3f, 4f }) })
                ]
            },
            TestContext.Current.CancellationToken);

        // A Limit of 1 bounds the cursor-driven loop to a single page against the mock.
        int batches = 0;
        await foreach (IReadOnlyList<FieldData> batch in client
            .QueryIteratorAsync(new QueryIteratorReq
            {
                CollectionName = "iter_coll",
                BatchSize = 1000,
                Parameters = new QueryParameters { Limit = 1 }
            })
            .WithCancellation(TestContext.Current.CancellationToken))
        {
            batches++;
            Assert.NotNull(batch);
        }

        Assert.Equal(1, batches);
        Assert.True(server.Service.Requests.ContainsKey("DescribeCollection"));
        Assert.True(server.Service.Requests.ContainsKey("Query"));

        var grpcRequest = Assert.IsType<Milvus.Client.Grpc.QueryRequest>(server.Service.Requests["Query"]);
        Assert.Equal("iter_coll", grpcRequest.CollectionName);
        Assert.Equal("", grpcRequest.Expr);   // no user expression -> full-range first page, no min-bound literal
        // With an empty output-field list the server returns all fields (including the pk), so the
        // iterator does not add the pk to OutputFields explicitly.
        Assert.Empty(grpcRequest.OutputFields);

        var queryParams = grpcRequest.QueryParams.ToDictionary(p => p.Key, p => p.Value);
        Assert.Equal("True", queryParams["iterator"]);
        Assert.Equal("1", queryParams["batch_size"]);
        Assert.Equal("1", queryParams["limit"]);
    }

    [Fact]
    public async Task QueryIterator_pages_with_pk_cursor_advancement()
    {
        using var server = new MockMilvusServer();
        server.Service.DescribeSchema = BuildIteratorSchema();
        server.Service.QueryIteratorTotalRows = 5;
        using MilvusClientV2 client = server.CreateClient();

        SchemaCache.Instance.Clear();

        var expressions = new List<string>();
        await foreach (IReadOnlyList<FieldData> batch in client
            .QueryIteratorAsync(new QueryIteratorReq
            {
                CollectionName = "iter_coll",
                BatchSize = 2
            })
            .WithCancellation(TestContext.Current.CancellationToken))
        {
            Assert.Single(batch);
            expressions.Add(server.Service.LastQueryExpression!);
        }

        // 5 rows at batch size 2: three non-empty pages plus a final empty page that ends the iteration.
        Assert.Equal(4, server.Service.LastQueryCount);
        Assert.Equal("", expressions[0]);
        Assert.StartsWith("id > 1", expressions[1]);
        Assert.StartsWith("id > 3", expressions[2]);
        Assert.Equal(new[] { "2", "2", "2", "2" }, server.Service.LastQueryLimit);
    }

    [Fact]
    public async Task QueryIterator_advances_varchar_pk_cursor_with_escaped_literal()
    {
        using var server = new MockMilvusServer();
        server.Service.DescribeSchema = BuildIteratorStringSchema();
        // pks contain a single quote (and one contains a backslash), so the iterator's EscapeStringLiteral
        // path is genuinely exercised in the cursor expression.
        server.Service.QueryIteratorStringPkRows = 5;
        server.Service.QueryIteratorStringPkValues = ["pk_1", "pk'2", "pk_3", "pk\\4", "pk_5"];
        using MilvusClientV2 client = server.CreateClient();

        SchemaCache.Instance.Clear();

        var expressions = new List<string>();
        await foreach (IReadOnlyList<FieldData> batch in client
            .QueryIteratorAsync(new QueryIteratorReq
            {
                CollectionName = "iter_coll",
                BatchSize = 2
            })
            .WithCancellation(TestContext.Current.CancellationToken))
        {
            Assert.Single(batch);
            expressions.Add(server.Service.LastQueryExpression!);
        }

        // 5 pks at batch size 2: three non-empty pages plus a final empty page that ends the iteration.
        Assert.Equal(4, server.Service.LastQueryCount);
        Assert.Equal("", expressions[0]);
        // The quote is escaped as \' and the backslash as \\ in the cursor literal.
        Assert.Equal("id > 'pk\\'2'", expressions[1]);
        Assert.Equal("id > 'pk\\\\4'", expressions[2]);
        Assert.Equal(new[] { "2", "2", "2", "2" }, server.Service.LastQueryLimit);
    }

    [Fact]
    public async Task QueryIterator_forwards_ignore_growing_timezone_and_filter_templates()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        SchemaCache.Instance.Clear();
        server.Service.DescribeSchema = BuildIteratorSchema();

        var parameters = new QueryParameters
        {
            Limit = 1,
            IgnoreGrowing = true,
            Timezone = "+08:00"
        };
        parameters.FilterTemplates["status"] = "active";

        await foreach (IReadOnlyList<FieldData> batch in client
            .QueryIteratorAsync(new QueryIteratorReq
            {
                CollectionName = "iter_coll",
                Expression = "status == @status",
                BatchSize = 1000,
                Parameters = parameters
            })
            .WithCancellation(TestContext.Current.CancellationToken))
        {
            Assert.NotNull(batch);
        }

        var grpcRequest = Assert.IsType<Milvus.Client.Grpc.QueryRequest>(server.Service.Requests["Query"]);
        var queryParams = grpcRequest.QueryParams.ToDictionary(p => p.Key, p => p.Value);
        Assert.Equal("true", queryParams["ignore_growing"]);
        Assert.Equal("+08:00", queryParams["timezone"]);
        Assert.True(grpcRequest.ExprTemplateValues.ContainsKey("status"));
        Assert.Equal("active", grpcRequest.ExprTemplateValues["status"].StringVal);
    }

    [Fact]
    public async Task QueryIterator_rejects_ids_parameter()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        SchemaCache.Instance.Clear();
        server.Service.DescribeSchema = BuildIteratorSchema();

        await Assert.ThrowsAsync<ArgumentException>(async () =>
        {
            await foreach (IReadOnlyList<FieldData> batch in client
                .QueryIteratorAsync(new QueryIteratorReq
                {
                    CollectionName = "iter_coll",
                    BatchSize = 1000,
                    Parameters = new QueryParameters { Ids = new object[] { 1L } }
                })
                .WithCancellation(TestContext.Current.CancellationToken))
            {
                Assert.NotNull(batch);
            }
        });
    }

    [Fact]
    public async Task SearchIterator_issues_search_with_iterator_params()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        SchemaCache.Instance.Clear();
        server.Service.DescribeSchema = BuildIteratorSchema();

        // The mock cannot produce a search_iter_v2 token, so enumeration throws after issuing the
        // DescribeCollection + Search RPCs; assert those RPCs and their iterator parameters instead.
        await Assert.ThrowsAsync<MilvusException>(async () =>
        {
            await foreach (SingleResult page in client
                .SearchIteratorAsync(new SearchIteratorReq
                {
                    CollectionName = "iter_coll",
                    VectorFieldName = "embedding",
                    Vectors = new[] { new ReadOnlyMemory<float>(new[] { 1f, 2f, 3f, 4f }) },
                    MetricType = MetricType.L2,
                    Limit = 1,
                    BatchSize = 10
                })
                .WithCancellation(TestContext.Current.CancellationToken))
            {
                Assert.NotNull(page);
            }
        });

        Assert.True(server.Service.Requests.ContainsKey("DescribeCollection"));
        Assert.True(server.Service.Requests.ContainsKey("Search"));

        var grpcRequest = Assert.IsType<Milvus.Client.Grpc.SearchRequest>(server.Service.Requests["Search"]);
        Assert.Equal("iter_coll", grpcRequest.CollectionName);
        Assert.Equal("embedding", grpcRequest.SearchParams.Single(p => p.Key == "anns_field").Value);

        var searchParams = grpcRequest.SearchParams.ToDictionary(p => p.Key, p => p.Value);
        Assert.Equal("True", searchParams["iterator"]);
        Assert.Equal("True", searchParams["search_iter_v2"]);
        // The server page is requested at the fixed BatchSize (10), matching Java/C++; Limit=1 only
        // controls how many rows are yielded from the page.
        Assert.Equal("10", searchParams["topk"]);
        Assert.Equal("10", searchParams["search_iter_batch_size"]);
    }

    [Fact]
    public async Task SearchIterator_embedding_lists_forwards_struct_subfield()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        SchemaCache.Instance.Clear();
        server.Service.DescribeSchema = BuildIteratorSchema();

        await Assert.ThrowsAsync<MilvusException>(async () =>
        {
            await foreach (SingleResult page in client
                .SearchIteratorAsync(new SearchIteratorReq
                {
                    CollectionName = "iter_coll",
                    VectorFieldName = "clips[vector]",
                    EmbeddingLists =
                    [
                        new EmbeddingList().Add(new ReadOnlyMemory<float>(new[] { 1f, 2f, 3f, 4f }))
                    ],
                    MetricType = MetricType.MaxSimCosine,
                    Limit = 1,
                    BatchSize = 10
                })
                .WithCancellation(TestContext.Current.CancellationToken))
            {
                Assert.NotNull(page);
            }
        });

        Assert.True(server.Service.Requests.ContainsKey("Search"));
        var grpcRequest = Assert.IsType<Milvus.Client.Grpc.SearchRequest>(server.Service.Requests["Search"]);
        Assert.Equal("clips[vector]", grpcRequest.SearchParams.Single(p => p.Key == "anns_field").Value);

        var searchParams = grpcRequest.SearchParams.ToDictionary(p => p.Key, p => p.Value);
        Assert.Equal("True", searchParams["iterator"]);
        Assert.Equal("True", searchParams["search_iter_v2"]);

        // The embedding list is packed as a single EmbListFloatVector placeholder value; nq = 1.
        Grpc.PlaceholderGroup placeholderGroup = Grpc.PlaceholderGroup.Parser.ParseFrom(grpcRequest.PlaceholderGroup);
        Grpc.PlaceholderValue placeholder = Assert.Single(placeholderGroup.Placeholders);
        Assert.Equal(Grpc.PlaceholderType.EmbListFloatVector, placeholder.Type);
        Assert.Single(placeholder.Values);
        Assert.Equal(1, grpcRequest.Nq);
    }

    [Fact]
    public async Task SearchIterator_embedding_lists_rejects_multiple_queries()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        SchemaCache.Instance.Clear();
        server.Service.DescribeSchema = BuildIteratorSchema();

        await Assert.ThrowsAsync<ArgumentException>(async () =>
        {
            await foreach (SingleResult page in client
                .SearchIteratorAsync(new SearchIteratorReq
                {
                    CollectionName = "iter_coll",
                    VectorFieldName = "clips[vector]",
                    EmbeddingLists =
                    [
                        new EmbeddingList().Add(new ReadOnlyMemory<float>(new[] { 1f, 2f, 3f, 4f })),
                        new EmbeddingList().Add(new ReadOnlyMemory<float>(new[] { 5f, 6f, 7f, 8f }))
                    ],
                    MetricType = MetricType.MaxSimCosine,
                    Limit = 1,
                    BatchSize = 10
                })
                .WithCancellation(TestContext.Current.CancellationToken))
            {
                Assert.NotNull(page);
            }
        });

        Assert.False(server.Service.Requests.ContainsKey("Search"));
    }

    [Fact]
    public async Task SearchIterator_embedding_lists_rejects_empty_inner_list()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        SchemaCache.Instance.Clear();
        server.Service.DescribeSchema = BuildIteratorSchema();

        await Assert.ThrowsAsync<ArgumentException>(async () =>
        {
            await foreach (SingleResult page in client
                .SearchIteratorAsync(new SearchIteratorReq
                {
                    CollectionName = "iter_coll",
                    VectorFieldName = "clips[vector]",
                    EmbeddingLists = [new EmbeddingList()],
                    MetricType = MetricType.MaxSimCosine,
                    Limit = 1,
                    BatchSize = 10
                })
                .WithCancellation(TestContext.Current.CancellationToken))
            {
                Assert.NotNull(page);
            }
        });

        Assert.False(server.Service.Requests.ContainsKey("Search"));
    }

    [Fact]
    public async Task QueryIterator_caps_over_delivered_pages_to_the_limit()
    {
        using var server = new MockMilvusServer();
        server.Service.DescribeSchema = BuildIteratorSchema();
        server.Service.QueryIteratorTotalRows = 10;
        // Simulate reduce_stop_for_best over-delivery: the mock returns 5 extra rows beyond the requested limit.
        server.Service.QueryOverDeliver = 5;
        using MilvusClientV2 client = server.CreateClient();

        SchemaCache.Instance.Clear();

        var rows = new List<long>();
        await foreach (IReadOnlyList<FieldData> batch in client
            .QueryIteratorAsync(new QueryIteratorReq
            {
                CollectionName = "iter_coll",
                BatchSize = 2,
                Parameters = new QueryParameters { Limit = 3 }
            })
            .WithCancellation(TestContext.Current.CancellationToken))
        {
            var idColumn = (FieldData<long>)batch.Single(f => f.FieldName == "id");
            rows.AddRange(idColumn.Data);
        }

        // Even though page 1 over-delivers 7 rows, the iterator yields only the 3 the user asked for.
        Assert.Equal(3, rows.Count);
    }

    [Fact]
    public async Task SearchIterator_success_path_pins_token_and_iterates()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        SchemaCache.Instance.Clear();
        server.Service.DescribeSchema = BuildIteratorSchema();
        // The mock returns a search-iterator token on every page; the loop ends via the remaining count.
        server.Service.SearchIteratorToken = "tok-1";
        // The server pins a snapshot timestamp for the iterator, which the client must forward on page 2.
        server.Service.NextSearchSessionTs = 999;
        server.Service.SearchIteratorCursorForCall = call => call == 0 ? "c1:call-0" : "";

        var pages = new List<SingleResult>();
        await foreach (SingleResult page in client
            .SearchIteratorAsync(new SearchIteratorReq
            {
                CollectionName = "iter_coll_success",
                VectorFieldName = "embedding",
                Vectors = new[] { new ReadOnlyMemory<float>(new[] { 1f, 2f, 3f, 4f }) },
                MetricType = MetricType.L2,
                Limit = 3,
                BatchSize = 1
            })
            .WithCancellation(TestContext.Current.CancellationToken))
        {
            pages.Add(page);
        }

        // The mock returns 1 hit per call; Limit=3 + BatchSize=1 drives three pages, then the loop ends.
        Assert.Equal(3, pages.Count);
        // Each page exposes the hit's score and primary key (the mock returns one hit with score 0.5 and id 1).
        Assert.Equal(new[] { 0.5f }, pages[0].Scores);
        Assert.Equal(1L, pages[0].Ids.LongIds![0]);
        Assert.True(server.Service.Requests.ContainsKey("DescribeCollection"));
        Assert.True(server.Service.Requests.ContainsKey("Search"));
        Assert.Equal(3, server.Service.SearchRequests.Count);

        // Page 1 carries no cursor; page 2 forwards page 1's cursor; page 2 returns "" so page 3 drops it.
        var page1 = server.Service.SearchRequests[0];
        var page1Params = page1.SearchParams.ToDictionary(p => p.Key, p => p.Value);
        Assert.Equal("True", page1Params["iterator"]);
        Assert.Equal("True", page1Params["search_iter_v2"]);
        Assert.Equal("1", page1Params["topk"]);
        Assert.Equal("1", page1Params["search_iter_batch_size"]);
        Assert.DoesNotContain("search_iter_id", page1Params);
        Assert.DoesNotContain("search_iter_cursor", page1Params);

        var page2 = server.Service.SearchRequests[1];
        var page2Params = page2.SearchParams.ToDictionary(p => p.Key, p => p.Value);
        Assert.Equal("tok-1", page2Params["search_iter_id"]);
        Assert.Equal("1.500000000000000", page2Params["search_iter_last_bound"]);
        Assert.Equal("c1:call-0", page2Params["search_iter_cursor"]);
        // The snapshot timestamp returned by page 1 is pinned for page 2.
        Assert.Equal(999UL, page2.GuaranteeTimestamp);

        var page3 = server.Service.SearchRequests[2];
        var page3Params = page3.SearchParams.ToDictionary(p => p.Key, p => p.Value);
        Assert.Equal("tok-1", page3Params["search_iter_id"]);
        Assert.Equal("1.500000000000000", page3Params["search_iter_last_bound"]);
        Assert.DoesNotContain("search_iter_cursor", page3Params);
        Assert.Equal(999UL, page3.GuaranteeTimestamp);
    }

    [Fact]
    public async Task SearchIterator_zero_limit_yields_no_rows()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        SchemaCache.Instance.Clear();
        server.Service.DescribeSchema = BuildIteratorSchema();
        server.Service.SearchIteratorToken = "tok-1";

        // Limit=0 yields zero rows and skips the paging search calls (a DescribeCollection RPC is still
        // issued up front); matching the C++/Java/Rust iterators where 0 means no rows.
        int pages = 0;
        await foreach (SingleResult page in client
            .SearchIteratorAsync(new SearchIteratorReq
            {
                CollectionName = "iter_coll",
                VectorFieldName = "embedding",
                Vectors = new[] { new ReadOnlyMemory<float>(new[] { 1f, 2f, 3f, 4f }) },
                MetricType = MetricType.L2,
                Limit = 0,
                BatchSize = 1
            })
            .WithCancellation(TestContext.Current.CancellationToken))
        {
            pages++;
        }

        Assert.Equal(0, pages);
        Assert.Empty(server.Service.SearchRequests);
        Assert.True(server.Service.Requests.ContainsKey("DescribeCollection"));
    }

    [Fact]
    public async Task SearchIterator_applies_external_filter_per_page()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        SchemaCache.Instance.Clear();
        server.Service.DescribeSchema = BuildIteratorSchema();
        // The mock returns 1 hit per page with score 0.5 and id 1; two pages are driven by Limit=2 + BatchSize=1.
        server.Service.SearchIteratorToken = "tok-1";

        var pages = new List<SingleResult>();
        await foreach (SingleResult page in client
            .SearchIteratorAsync(new SearchIteratorReq
            {
                CollectionName = "iter_coll",
                VectorFieldName = "embedding",
                Vectors = new[] { new ReadOnlyMemory<float>(new[] { 1f, 2f, 3f, 4f }) },
                MetricType = MetricType.L2,
                Limit = 2,
                BatchSize = 1,
                // Keep only hits whose score is at least 0.5, i.e. every page here; the callback still runs
                // per page and returns the kept row indices.
                ExternalFilterFunc = page => Enumerable.Range(0, page.Scores.Count)
                    .Where(i => page.Scores[i] >= 0.5f)
                    .ToList()
            })
            .WithCancellation(TestContext.Current.CancellationToken))
        {
            pages.Add(page);
        }

        Assert.Equal(2, pages.Count);
        Assert.All(pages, page => Assert.Equal(new[] { 0.5f }, page.Scores));
        Assert.Equal(2, server.Service.SearchRequests.Count);
    }

    [Fact]
    public async Task SearchIterator_external_filter_skips_fully_filtered_pages()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        SchemaCache.Instance.Clear();
        server.Service.DescribeSchema = BuildIteratorSchema();
        server.Service.SearchIteratorToken = "tok-1";

        // Drop every hit of the first page; keep the second. The iterator must skip the fully-filtered page
        // and keep pulling until a page satisfies the filter.
        int callCount = 0;
        var pages = new List<SingleResult>();
        await foreach (SingleResult page in client
            .SearchIteratorAsync(new SearchIteratorReq
            {
                CollectionName = "iter_coll",
                VectorFieldName = "embedding",
                Vectors = new[] { new ReadOnlyMemory<float>(new[] { 1f, 2f, 3f, 4f }) },
                MetricType = MetricType.L2,
                Limit = 1,
                BatchSize = 1,
                ExternalFilterFunc = page =>
                {
                    callCount++;
                    return callCount > 1
                        ? Enumerable.Range(0, page.Scores.Count).ToList()
                        : Array.Empty<int>();
                }
            })
            .WithCancellation(TestContext.Current.CancellationToken))
        {
            pages.Add(page);
        }

        // Page 1 was filtered to zero rows and skipped; only page 2 is yielded.
        Assert.Single(pages);
        Assert.Equal(new[] { 0.5f }, pages[0].Scores);
        Assert.Equal(2, server.Service.SearchRequests.Count);
    }

    [Fact]
    public async Task SearchIterator_external_filter_partial_selection_of_multi_row_page()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        SchemaCache.Instance.Clear();
        server.Service.DescribeSchema = BuildIteratorSchema();
        server.Service.SearchIteratorToken = "tok-1";

        // The mock returns one page of 4 hits (ids 1..4, scores 0.5) per call. Keep only the even-id rows
        // (ids 2 and 4), which halves each page; with BatchSize=4 / Limit=8 the iterator accumulates two
        // pages before yielding a full batch, and every yielded row must be an even id.
        var pages = new List<SingleResult>();
        await foreach (SingleResult page in client
            .SearchIteratorAsync(new SearchIteratorReq
            {
                CollectionName = "iter_coll",
                VectorFieldName = "embedding",
                Vectors = new[] { new ReadOnlyMemory<float>(new[] { 1f, 2f, 3f, 4f }) },
                MetricType = MetricType.L2,
                Limit = 8,
                BatchSize = 4,
                ExternalFilterFunc = page => Enumerable.Range(0, page.Scores.Count)
                    .Where(i => page.Ids.LongIds![i] % 2 == 0)
                    .ToList()
            })
            .WithCancellation(TestContext.Current.CancellationToken))
        {
            pages.Add(page);
        }

        Assert.All(pages, page =>
        {
            Assert.Equal(new[] { 0.5f, 0.5f, 0.5f, 0.5f }, page.Scores);
            Assert.All(page.Ids.LongIds!, id => Assert.Equal(0, id % 2));
        });
        // Two full batches of 4 accumulated from four 4-row pages filtered down to 2 rows each.
        Assert.Equal(4, server.Service.SearchRequests.Count);
    }

    [Fact]
    public async Task SearchIterator_external_filter_accumulates_pages_to_full_batches()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        SchemaCache.Instance.Clear();
        server.Service.DescribeSchema = BuildIteratorSchema();
        server.Service.SearchIteratorToken = "tok-1";

        // Keep only the first hit of each 2-hit page. A single page (1 kept row) is below the batch size, so
        // the iterator must pull the next page and accumulate 2 kept rows before yielding a full batch of 2.
        // Limit=4 drives two such accumulated batches; with the old per-page model this would yield four
        // single-row pages (and the two-batch semantics match the Java SearchIteratorV2 cache).
        var pages = new List<SingleResult>();
        await foreach (SingleResult page in client
            .SearchIteratorAsync(new SearchIteratorReq
            {
                CollectionName = "iter_coll",
                VectorFieldName = "embedding",
                Vectors = new[] { new ReadOnlyMemory<float>(new[] { 1f, 2f, 3f, 4f }) },
                MetricType = MetricType.L2,
                Limit = 4,
                BatchSize = 2,
                ExternalFilterFunc = page => new[] { 0 }
            })
            .WithCancellation(TestContext.Current.CancellationToken))
        {
            pages.Add(page);
        }

        // Two full batches of 2 rows each, accumulated across 4 server calls.
        Assert.Equal(2, pages.Count);
        Assert.All(pages, page => Assert.Equal(new[] { 0.5f, 0.5f }, page.Scores));
        Assert.Equal(4, server.Service.SearchRequests.Count);
    }

    [Fact]
    public async Task SearchIterator_external_filter_merges_output_columns_by_name_across_pages()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        SchemaCache.Instance.Clear();
        server.Service.DescribeSchema = BuildIteratorSchema();
        server.Service.SearchIteratorToken = "tok-1";

        // The real server does not guarantee a stable output-column order across pages (observed:
        // page 1 returned user_age,$meta,user_name while page 3 returned user_name,user_age,$meta), so the
        // external-filter cache merge must pair columns by name rather than positionally. Return the columns
        // in a different order per page to prove it; a positional zip would pair the Int8 "user_age" column
        // with the VarChar "user_name" column and throw InvalidCastException.
        string[] orders = { "user_age,user_name", "user_name,user_age", "user_age,user_name", "user_name,user_age" };
        server.Service.SearchOutputFieldsForCall = callIndex =>
        {
            string order = orders[callIndex % orders.Length];
            var fields = new List<Grpc.FieldData>();

            Grpc.FieldData Age() => new()
            {
                FieldName = "user_age",
                Type = Grpc.DataType.Int8,
                Scalars = new Grpc.ScalarField
                {
                    IntData = new Grpc.IntArray { Data = { 10 + callIndex, 20 + callIndex } }
                }
            };

            Grpc.FieldData Name() => new()
            {
                FieldName = "user_name",
                Type = Grpc.DataType.VarChar,
                Scalars = new Grpc.ScalarField
                {
                    StringData = new Grpc.StringArray { Data = { $"name-{callIndex}-a", $"name-{callIndex}-b" } }
                }
            };

            foreach (string fieldName in order.Split(','))
            {
                fields.Add(fieldName == "user_age" ? Age() : Name());
            }

            return fields;
        };

        // Keep the first hit of each 2-hit page, so one row per page is cached and two pages must be merged
        // into a full batch (BatchSize=2), exercising SingleResult.Merge across pages with shuffled columns.
        var pages = new List<SingleResult>();
        await foreach (SingleResult page in client
            .SearchIteratorAsync(new SearchIteratorReq
            {
                CollectionName = "iter_coll",
                VectorFieldName = "embedding",
                Vectors = new[] { new ReadOnlyMemory<float>(new[] { 1f, 2f, 3f, 4f }) },
                MetricType = MetricType.L2,
                Limit = 4,
                BatchSize = 2,
                Parameters = new SearchParameters { OutputFields = { "user_age", "user_name" } },
                ExternalFilterFunc = page => new[] { 0 }
            })
            .WithCancellation(TestContext.Current.CancellationToken))
        {
            pages.Add(page);
        }

        // Two full batches of 2 rows each, merged from 4 pages. Each merged page carries both output columns
        // with the values of the two cached pages concatenated in the order the pages arrived.
        Assert.Equal(2, pages.Count);
        foreach (SingleResult page in pages)
        {
            Assert.Equal(new[] { "user_age", "user_name" }, page.OutputFields.Select(f => f.FieldName));

            var age = Assert.IsType<FieldData<sbyte>>(page.OutputFields.First(f => f.FieldName == "user_age"));
            var name = Assert.IsType<FieldData<string>>(page.OutputFields.First(f => f.FieldName == "user_name"));
            Assert.Equal(2, age.Data.Count);
            Assert.Equal(2, name.Data.Count);
        }
    }

    [Fact]
    public async Task SearchIterator_external_filter_out_of_range_index_throws()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        SchemaCache.Instance.Clear();
        server.Service.DescribeSchema = BuildIteratorSchema();
        server.Service.SearchIteratorToken = "tok-1";

        // The mock returns one hit per page; returning an index beyond the page's row count must surface the
        // validation error through the iterator enumeration.
        await Assert.ThrowsAsync<ArgumentException>(async () =>
        {
            await foreach (SingleResult page in client
                .SearchIteratorAsync(new SearchIteratorReq
                {
                    CollectionName = "iter_coll",
                    VectorFieldName = "embedding",
                    Vectors = new[] { new ReadOnlyMemory<float>(new[] { 1f, 2f, 3f, 4f }) },
                    MetricType = MetricType.L2,
                    Limit = 1,
                    BatchSize = 1,
                    ExternalFilterFunc = page => new[] { 5 }
                })
                .WithCancellation(TestContext.Current.CancellationToken))
            {
                Assert.NotNull(page);
            }
        });
    }

    [Fact]
    public async Task QueryIterator_seeks_past_offset_with_plain_queries()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        SchemaCache.Instance.Clear();
        server.Service.DescribeSchema = BuildIteratorSchema();

        // 10 rows; the iterator seeks past offset 5 with a plain (iterator=False) query, then pages from id=5.
        server.Service.QueryIteratorTotalRows = 10;

        int batches = 0;
        await foreach (IReadOnlyList<FieldData> batch in client
            .QueryIteratorAsync(new QueryIteratorReq
            {
                CollectionName = "iter_coll",
                BatchSize = 1000,
                Parameters = new QueryParameters { Offset = 5, Limit = 2 }
            })
            .WithCancellation(TestContext.Current.CancellationToken))
        {
            batches++;
            Assert.NotNull(batch);
        }

        // Offset 5 + Limit 2: the seek consumes rows 0-4 with a plain query, then the single iterator page
        // (rows 5-6) satisfies the limit, so one batch is yielded.
        Assert.Equal(1, batches);

        // A seek query plus one iterator page.
        Assert.Equal(2, server.Service.LastQueryCount);
    }

    [Fact]
    public async Task QueryIterator_pages_with_negative_limit_as_unlimited()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        SchemaCache.Instance.Clear();
        server.Service.DescribeSchema = BuildIteratorSchema();
        server.Service.QueryIteratorTotalRows = 10;

        // A negative Limit means no limit (matching the C++/Rust/Java iterators), normalized to int.MaxValue
        // in the paging loop; the loop must cap pages at BatchSize and terminate once the server stops
        // delivering rows (no overflow).
        int batches = 0;
        await foreach (IReadOnlyList<FieldData> batch in client
            .QueryIteratorAsync(new QueryIteratorReq
            {
                CollectionName = "iter_coll",
                BatchSize = 3,
                Parameters = new QueryParameters { Limit = -1 }
            })
            .WithCancellation(TestContext.Current.CancellationToken))
        {
            batches++;
            Assert.NotNull(batch);
        }

        // 10 rows at BatchSize 3 => 3 + 3 + 3 + 1 = 4 pages, then the loop ends.
        Assert.Equal(4, batches);
    }

    [Fact]
    public async Task QueryIterator_zero_limit_yields_no_rows()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        SchemaCache.Instance.Clear();
        server.Service.DescribeSchema = BuildIteratorSchema();
        server.Service.QueryIteratorTotalRows = 10;

        // Limit=0 yields zero rows and skips the paging query calls (a DescribeCollection RPC is still
        // issued up front); matching the C++/Java/Rust iterators where 0 means no rows and only a negative
        // limit is unlimited.
        int batches = 0;
        await foreach (IReadOnlyList<FieldData> batch in client
            .QueryIteratorAsync(new QueryIteratorReq
            {
                CollectionName = "iter_coll",
                BatchSize = 3,
                Parameters = new QueryParameters { Limit = 0 }
            })
            .WithCancellation(TestContext.Current.CancellationToken))
        {
            batches++;
            Assert.NotNull(batch);
        }

        Assert.Equal(0, batches);
        Assert.Empty(server.Service.QueryRequests);
    }

    [Fact]
    public async Task QueryIterator_treats_negative_offset_as_zero()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        SchemaCache.Instance.Clear();
        server.Service.DescribeSchema = BuildIteratorSchema();
        server.Service.QueryIteratorTotalRows = 10;

        // A negative Offset is treated as zero (no seek), matching the Rust SDK's clamp; Limit 3 yields one
        // page with no preceding seek query.
        int batches = 0;
        await foreach (IReadOnlyList<FieldData> batch in client
            .QueryIteratorAsync(new QueryIteratorReq
            {
                CollectionName = "iter_coll",
                BatchSize = 3,
                Parameters = new QueryParameters { Offset = -1, Limit = 3 }
            })
            .WithCancellation(TestContext.Current.CancellationToken))
        {
            batches++;
            Assert.NotNull(batch);
        }

        Assert.Equal(1, batches);
        Assert.Equal(1, server.Service.LastQueryCount);
    }

    [Fact]
    public async Task QueryIterator_pins_server_session_ts_when_returned()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        SchemaCache.Instance.Clear();
        server.Service.DescribeSchema = BuildIteratorSchema();
        // A non-zero SessionTs lets the iterator pin the server-reported snapshot instead of a client-side one.
        server.Service.NextQuerySessionTs = 100;
        // Limit exceeds the row count so a second page (carrying the pinned timestamp) is actually issued.
        server.Service.QueryIteratorTotalRows = 3;

        int batches = 0;
        await foreach (IReadOnlyList<FieldData> batch in client
            .QueryIteratorAsync(new QueryIteratorReq
            {
                CollectionName = "iter_coll",
                BatchSize = 1000,
                Parameters = new QueryParameters { Limit = 5 }
            })
            .WithCancellation(TestContext.Current.CancellationToken))
        {
            batches++;
            Assert.NotNull(batch);
        }

        Assert.Equal(1, batches);

        // Page 1 reported SessionTs 100 and the iterator pinned it; page 2 (the only subsequent Query) must
        // carry GuaranteeTimestamp == 100, not the client-side fallback timestamp.
        var grpcRequest = Assert.IsType<Milvus.Client.Grpc.QueryRequest>(server.Service.Requests["Query"]);
        Assert.Equal(100UL, grpcRequest.GuaranteeTimestamp);
    }

    [Fact]
    public async Task Grep_forwards_query_scan_chain_and_query_params()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        QueryResp response = await client.GrepAsync(
            "coll",
            textField: "content",
            args: "-i -e 'timeout'",
            expression: "author == \"tolkien\"",
            outputFields: new[] { "id", "title" },
            limit: 50,
            offset: 10,
            matchField: "matches",
            partitionName: "p1",
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.NotNull(response);
        var grpcRequest = Assert.IsType<Milvus.Client.Grpc.QueryRequest>(server.Service.Requests["Query"]);
        Assert.Equal("author == \"tolkien\"", grpcRequest.Expr);
        Assert.Equal(new[] { "p1" }, grpcRequest.PartitionNames);
        Assert.Equal(new[] { "id", "title" }, grpcRequest.OutputFields);
        Dictionary<string, string> queryParams = grpcRequest.QueryParams.ToDictionary(p => p.Key, p => p.Value);
        Assert.Equal("50", queryParams["limit"]);
        Assert.Equal("10", queryParams["offset"]);

        Milvus.Client.Grpc.FunctionChain chain = Assert.Single(grpcRequest.FunctionChains);
        Assert.Equal(Milvus.Client.Grpc.FunctionChainStage.QueryScan, chain.Stage);
        Assert.Equal("grep", chain.Name);
        Assert.Equal(new[] { "matches" }, chain.OutputColumns);
        Milvus.Client.Grpc.FunctionChainOp op = Assert.Single(chain.Ops);
        Assert.Equal("grep", op.Op);
        Assert.Equal(new[] { "content" }, op.Inputs);
        Assert.Equal(new[] { "matches" }, op.Outputs);
        Assert.Equal("-i -e 'timeout'", op.Params["arguments"].StringValue);
    }

    [Fact]
    public async Task Query_forwards_function_chains()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        var chain = new FunctionChain
        {
            Stage = FunctionChainStage.QueryScan,
            Name = "grep"
        };
        chain.OutputColumns.Add("matches");
        chain.Ops.Add(FunctionChainOp.Grep("content", "-i", "matches"));

        await client.QueryAsync(
            new QueryReq
            {
                CollectionName = "coll",
                Parameters = new QueryParameters { Limit = 10 },
                FunctionChains = { chain }
            },
            TestContext.Current.CancellationToken);

        var grpcRequest = Assert.IsType<Milvus.Client.Grpc.QueryRequest>(server.Service.Requests["Query"]);
        Milvus.Client.Grpc.FunctionChain forwarded = Assert.Single(grpcRequest.FunctionChains);
        Assert.Equal(Milvus.Client.Grpc.FunctionChainStage.QueryScan, forwarded.Stage);
        Assert.Equal("grep", forwarded.Name);
        Assert.Single(forwarded.Ops, op => op.Op == "grep");
        Assert.Equal(new[] { "matches" }, forwarded.OutputColumns);
    }

    [Fact]
    public async Task Query_rejects_function_chain_output_columns_without_named_query_scan()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        // Exporting output columns requires a named QUERY_SCAN chain (mirroring pymilvus's output_columns rule).
        var chain = new FunctionChain
        {
            Stage = FunctionChainStage.L2Rerank,
            Name = "foo"
        };
        chain.OutputColumns.Add("matches");

        await Assert.ThrowsAsync<ArgumentException>(() => client.QueryAsync(
            new QueryReq
            {
                CollectionName = "coll",
                FunctionChains = { chain }
            },
            TestContext.Current.CancellationToken));

        Assert.False(server.Service.Requests.ContainsKey("Query"));
    }

    [Fact]
    public async Task Query_rejects_multiple_or_non_query_scan_function_chains()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        // QueryReq only supports a single QUERY_SCAN chain (mirroring pymilvus's query_request validation):
        // a second chain, a rerank-staged chain, and an op-less chain are all rejected client-side.
        var grepChain = new FunctionChain
        {
            Stage = FunctionChainStage.QueryScan,
            Name = "grep"
        };
        grepChain.OutputColumns.Add("matches");
        grepChain.Ops.Add(FunctionChainOp.Grep("content", "-i", "matches"));

        var rerankChain = new FunctionChain { Stage = FunctionChainStage.L2Rerank, Name = "rerank" };
        rerankChain.Ops.Add(FunctionChainOp.Limit(10));

        // More than one chain.
        await Assert.ThrowsAsync<ArgumentException>(() => client.QueryAsync(
            new QueryReq
            {
                CollectionName = "coll",
                FunctionChains = { grepChain, rerankChain }
            },
            TestContext.Current.CancellationToken));

        // A non-QUERY_SCAN chain.
        await Assert.ThrowsAsync<ArgumentException>(() => client.QueryAsync(
            new QueryReq
            {
                CollectionName = "coll",
                FunctionChains = { rerankChain }
            },
            TestContext.Current.CancellationToken));

        // An op-less chain.
        var opLess = new FunctionChain { Stage = FunctionChainStage.QueryScan, Name = "grep" };
        await Assert.ThrowsAsync<ArgumentException>(() => client.QueryAsync(
            new QueryReq
            {
                CollectionName = "coll",
                FunctionChains = { opLess }
            },
            TestContext.Current.CancellationToken));

        Assert.False(server.Service.Requests.ContainsKey("Query"));
    }

    [Fact]
    public async Task Grep_rejects_blank_arguments()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        await Assert.ThrowsAsync<ArgumentException>(() =>
            client.GrepAsync("coll", "content", args: " ", cancellationToken: TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            client.GrepAsync("coll", " ", args: "-i", cancellationToken: TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            client.GrepAsync("", "content", args: "-i", cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Grep_surfaces_exported_match_column_in_fields_data()
    {
        using var server = new MockMilvusServer();
        using MilvusClientV2 client = server.CreateClient();

        // The proxy echoes the exported matchField (JSON) column: prove it surfaces in QueryResp.FieldsData so
        // the request/response loop of the grep feature is closed end-to-end.
        server.Service.QueryExtraFields =
        [
            new Grpc.FieldData
            {
                FieldName = "matches",
                Type = Grpc.DataType.Json,
                Scalars = new Grpc.ScalarField
                {
                    JsonData = new Grpc.JSONArray
                    {
                        Data = { ByteString.CopyFromUtf8("{\"content\":\"timeout\",\"line_number\":1}") }
                    }
                }
            }
        ];

        QueryResp response = await client.GrepAsync(
            "coll",
            textField: "content",
            args: "-i -e 'timeout'",
            matchField: "matches",
            cancellationToken: TestContext.Current.CancellationToken);

        var matches = Assert.IsType<FieldData<string>>(Assert.Single(response.FieldsData, f => f.FieldName == "matches"));
        Assert.Equal(DataType.Json, matches.DataType);
        Assert.Equal(new[] { "{\"content\":\"timeout\",\"line_number\":1}" }, matches.Data);
    }

    private static CollectionSchema BuildIteratorSchema()
    {
        var schema = new CollectionSchema { Name = "iter_coll" };
        schema.Fields.Add(new FieldSchema("id", DataType.Int64, isPrimaryKey: true));
        schema.Fields.Add(FieldSchema.CreateFloatVector("embedding", 4));
        return schema;
    }

    private static CollectionSchema BuildIteratorStringSchema()
    {
        var schema = new CollectionSchema { Name = "iter_coll" };
        schema.Fields.Add(new FieldSchema("id", DataType.VarChar, isPrimaryKey: true));
        schema.Fields.Add(FieldSchema.CreateFloatVector("embedding", 4));
        return schema;
    }

    private static CollectionSchema BuildSchema()
    {
        var schema = new CollectionSchema { Name = "coll" };
        schema.Fields.Add(new FieldSchema("id", DataType.Int64, isPrimaryKey: true));
        return schema;
    }
}
